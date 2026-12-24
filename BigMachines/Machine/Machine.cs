// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Arc.Threading;
using BigMachines.Control;
using Tinyhand;
using Tinyhand.IO;

#pragma warning disable SA1202
#pragma warning disable SA1401 // Fields should be private
#pragma warning disable SA1300 // Element should begin with upper-case letter
#pragma warning disable SA1309 // Field names should not begin with underscore

namespace BigMachines;

/// <summary>
/// Provides the base class of machines without an identifier. A control manages at most one instance of such a machine; derive from <see cref="Machine{TIdentifier}"/> to manage several.
/// </summary>
/// <remarks>
/// <para>
/// Mark a derived <c>partial</c> class with <see cref="MachineObjectAttribute"/>, and add methods marked with <see cref="StateMethodAttribute"/> and <see cref="CommandMethodAttribute"/>.
/// </para>
/// <para>
/// <b>Schedule.</b> The timer of the root runs the current state method when <see cref="TimeUntilRun"/> reaches zero or <see cref="NextRunTime"/> has passed. <see cref="DefaultInterval"/> makes the runs periodic.
/// Without any of them, the machine runs only when <see cref="MachineHandle.RunAsync"/> is called or a dedicated worker of a sequential control takes it. A machine without state methods terminates when it runs.
/// </para>
/// <para>
/// <b>Life.</b> The constructor, <see cref="OnCreate"/>, and <see cref="OnStart"/> run when the machine is created; the constructor and <see cref="OnStart"/> when it is deserialized.
/// The machine terminates when a state method returns <see cref="StateResult.Terminate"/> or throws, when <see cref="Lifespan"/> or <see cref="TerminationTime"/> expires, or when <see cref="MachineHandle.Terminate"/> is called.
/// Then <see cref="OnTerminate"/> runs, the control removes the machine, and <see cref="IDisposable.Dispose"/> is called if the class implements it.
/// </para>
/// <para>
/// <b>Concurrency.</b> State methods and locked commands of one machine never overlap, but different machines run in parallel.
/// Code outside the machine uses the <see cref="MachineHandle"/>. State methods and locked commands must use the protected members of this class instead, because the handle would wait for the lock that they already hold.
/// </para>
/// <para>
/// Members with names such as <c>__machineState__</c> are for generated code.
/// </para>
/// </remarks>
// TinyhandObject must be applied to each serializable concrete machine. Applying it here
// makes Tinyhand's NativeAOT registration treat every derived machine as serializable.
public abstract partial class Machine
{
    internal const int ReservedKeyCount = 9;
    private static readonly Task<StateResult> ContinueTask = Task.FromResult(StateResult.Continue);
    private static readonly Task<StateResult> TerminateTask = Task.FromResult(StateResult.Terminate);
    private static uint serialNumber;
    private int runQueued;

    private static void DecreaseRemaining(ref long remaining, long elapsed)
    {
        var current = Volatile.Read(ref remaining);
        while (current > 0 && current != long.MaxValue && elapsed > 0)
        {
            var next = current <= elapsed ? 0 : current - elapsed;
            var observed = Interlocked.CompareExchange(ref remaining, next, current);
            if (observed == current)
            {
                return;
            }

            current = observed;
        }
    }

    /// <summary>
    /// For generated code. Converts the result of a synchronous state method to a completed task.
    /// </summary>
    /// <param name="result">The result of the state method.</param>
    /// <returns>A completed task that contains the result.</returns>
    protected static Task<StateResult> __FromStateResult__(StateResult result)
        => result switch
        {
            StateResult.Continue => ContinueTask,
            StateResult.Terminate => TerminateTask,
            _ => Task.FromResult(result),
        };

    /// <summary>
    /// Initializes a new instance of the <see cref="Machine"/> class. Create machines with the methods of a control, not with <c>new</c>.
    /// </summary>
    /// <remarks>
    /// Set <see cref="DefaultInterval"/> and other initial values in the constructor of the derived class.
    /// <see cref="BigMachine"/>, <see cref="MachineControl"/>, <see cref="CancellationToken"/>, and the identifier are not available there. Use them from <see cref="OnCreate"/> or <see cref="OnStart"/> on.
    /// </remarks>
    public Machine()
    {
        this.__machineSerial__ = Interlocked.Increment(ref serialNumber);
    }

    private void Prepare(MachineControl control)
    {// Deserialize
        if (Interlocked.CompareExchange(ref this.__machineControl__, control, null!) is not null)
        {
            throw new InvalidOperationException("A machine instance cannot be attached more than once. Register machine services as transient.");
        }

        // The control sets up the structure after publishing the machine; changes made by OnCreate/OnStart are persisted by its addition record.
        this.__operationalState__ = default; // Operational flags are not persisted.
        if (this.DefaultInterval > TimeSpan.Zero && this.__timeUntilRun__ == long.MaxValue)
        {
            this.__timeUntilRun__ = 0;
        }
    }

    internal void PrepareStart(MachineControl control)
    {// Deserialize
        this.Prepare(control);
        this.OnStart();
    }

    internal void PrepareCreateStart(MachineControl control, object? createParameter)
    {// Create machine
        this.Prepare(control);
        this.OnCreate(createParameter);
        this.OnStart();
    }

    #region Keys

    // Defined in Machine<TIdentifier>
    // [Key(0)]
    // public TIdentifier Identifier { get; protected set; }

    /// <summary>
    /// For generated code. The number of the current state.
    /// </summary>
    [Key(1)]
    protected int __machineState__;

    /// <summary>
    /// Gets or sets the number of the current state. Use the generated <c>GetState</c> and <c>ChangeState</c> methods instead, because this property skips the <c>CanExit</c> and <c>CanEnter</c> methods.
    /// </summary>
    [IgnoreMember]
    protected int MachineState
    {
        get
        {
            return this.__machineState__;
        }

        set
        {
            if (this.__machineState__ == value)
            {
                return;
            }

            this.WriteJournal(1, value);
            this.__machineState__ = value;
        }
    }

    /// <summary>
    /// For generated code. The remaining time until the next run, in ticks.
    /// </summary>
    [Key(2)]
    protected long __timeUntilRun__ = long.MaxValue; // TimeSpan.Ticks (for interlocked)

    /// <summary>
    /// Gets or sets the remaining time until the timer runs this machine. The default is <see cref="TimeSpan.MaxValue"/>, which means that no run is scheduled.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Before each scheduled run, it is reset to <see cref="DefaultInterval"/>, or to <see cref="TimeSpan.MaxValue"/> if there is no interval. Set it in the state method to choose the delay of the next run only.
    /// </para>
    /// <para>
    /// If <see cref="DefaultInterval"/> is set in the constructor and this property is not, the first run is due at the first timer pass.
    /// To delay the first run, set this property in the constructor, <see cref="OnCreate"/>, or <see cref="OnStart"/>.
    /// </para>
    /// <para>
    /// The time does not count down while the machine runs or is paused, or while the root is stopped. Zero or a negative value makes the machine run at the next timer pass.
    /// <see cref="MachineHandle.RunAsync"/> does not change it.
    /// </para>
    /// </remarks>
    [IgnoreMember]
    protected TimeSpan TimeUntilRun
    {
        get
        {
            return new(Volatile.Read(ref this.__timeUntilRun__));
        }

        set
        {
            if (this.__timeUntilRun__ == value.Ticks)
            {
                return;
            }

            this.WriteJournal(2, value.Ticks);
            Volatile.Write(ref this.__timeUntilRun__, value.Ticks);
        }
    }

    /// <summary>
    /// For generated code. The UTC time at which the last completed run started.
    /// </summary>
    [Key(3)]
    protected DateTime __lastRunTime__;

    /// <summary>
    /// Gets or sets the UTC time at which the last completed run started. The default value means that the machine has not run.
    /// </summary>
    /// <remarks>The runtime sets it when a run ends, so a state method reads the time of the previous run.</remarks>
    [IgnoreMember]
    protected DateTime LastRunTime
    {
        get
        {
            return this.__lastRunTime__;
        }

        set
        {
            if (this.__lastRunTime__ == value)
            {
                return;
            }

            this.WriteJournal(3, value);
            this.__lastRunTime__ = value;
        }
    }

    /// <summary>
    /// For generated code. The UTC time of the next scheduled run.
    /// </summary>
    [Key(4)]
    protected DateTime __nextRunTime__;

    /// <summary>
    /// Gets or sets the UTC time at which the timer runs this machine once. The default value means that no time is set.
    /// </summary>
    /// <remarks>
    /// It works independently of <see cref="TimeUntilRun"/>: the machine runs when either is due. It is reset to the default value when that run starts.
    /// Always use UTC, for example <c>DateTime.UtcNow + TimeSpan.FromMinutes(5)</c>. A time that passes while the machine is paused or the root is stopped is due as soon as the machine can run again.
    /// </remarks>
    [IgnoreMember]
    protected DateTime NextRunTime
    {
        get
        {
            return this.__nextRunTime__;
        }

        set
        {
            if (this.__nextRunTime__ == value)
            {
                return;
            }

            this.WriteJournal(4, value);
            this.__nextRunTime__ = value;
        }
    }

    /// <summary>
    /// For generated code. The remaining lifespan, in ticks.
    /// </summary>
    [Key(5)]
    protected long __lifespan__ = long.MaxValue; // TimeSpan.Ticks (for interlocked)

    /// <summary>
    /// Gets or sets the remaining time until this machine terminates automatically. The default is <see cref="TimeSpan.MaxValue"/>, which means no limit.
    /// </summary>
    /// <remarks>
    /// It counts down while the timer of the root works, even if the machine is running or paused. A busy machine terminates after its current state method or command.
    /// To terminate the machine from a command, set <see cref="TimeSpan.Zero"/>.
    /// </remarks>
    [IgnoreMember]
    protected TimeSpan Lifespan
    {
        get
        {
            return new(Volatile.Read(ref this.__lifespan__));
        }

        set
        {
            if (this.__lifespan__ == value.Ticks)
            {
                return;
            }

            this.WriteJournal(5, value.Ticks);
            Volatile.Write(ref this.__lifespan__, value.Ticks);
        }
    }

    /// <summary>
    /// For generated code. The UTC time of the automatic termination.
    /// </summary>
    [Key(6)]
    protected DateTime __terminationTime__ = DateTime.MaxValue;

    /// <summary>
    /// Gets or sets the UTC time at which this machine terminates automatically. The default is <see cref="DateTime.MaxValue"/>, which means no limit.
    /// </summary>
    /// <remarks>Unlike <see cref="Lifespan"/>, it also expires while the application is not running. A restored machine whose time has passed terminates at the first timer pass.</remarks>
    [IgnoreMember]
    protected DateTime TerminationTime
    {
        get
        {
            return this.__terminationTime__;
        }

        set
        {
            if (this.__terminationTime__ == value)
            {
                return;
            }

            this.WriteJournal(6, value);
            this.__terminationTime__ = value;
        }
    }

    private void WriteJournal(int key, long value)
    {
        if (this is IStructuralObject structuralObject &&
            structuralObject.TryGetJournalWriter(out var root, out var writer, true))
        {
            writer.WriteKeyRecord();
            writer.Write(key);
            writer.WriteValueRecord();
            writer.Write(value);
            root.AddJournalAndDispose(ref writer);
        }
    }

    private void WriteJournal(int key, DateTime value)
    {
        if (this is IStructuralObject structuralObject &&
            structuralObject.TryGetJournalWriter(out var root, out var writer, true))
        {
            writer.WriteKeyRecord();
            writer.Write(key);
            writer.WriteValueRecord();
            writer.Write(value);
            root.AddJournalAndDispose(ref writer);
        }
    }

    #endregion

    #region FieldAndProperty

    /// <summary>
    /// Gets the root that owns this machine. Cast it to the root class to use other machines.
    /// </summary>
    /// <remarks>
    /// Not available in the constructor. Do not create or look up other machines in <see cref="OnCreate"/> or <see cref="OnStart"/>, see <see cref="OnStart"/>.
    /// </remarks>
    /// <example>
    /// <code>
    /// [StateMethod]
    /// protected async Task&lt;StateResult&gt; Notify(StateParameter parameter)
    /// {
    ///     var machines = (AppMachines)this.BigMachine;
    ///     await machines.LogMachine.GetOrCreate().Command.Write("Finished");
    ///     return StateResult.Terminate;
    /// }
    /// </code>
    /// </example>
    public BigMachineBase BigMachine => ((MachineControl)this.__machineControl__).BigMachine;

    /// <summary>
    /// Gets the token that is canceled when the root is stopped. Pass it to the asynchronous operations of state methods and commands.
    /// </summary>
    /// <remarks>
    /// An <see cref="OperationCanceledException"/> that leaves a state method terminates the machine like any other exception, and a terminated machine is not persisted.
    /// To keep the machine, catch the exception and return <see cref="StateResult.Continue"/>.
    /// </remarks>
    public CancellationToken CancellationToken => this.BigMachine.CancellationToken;

    /// <summary>
    /// Gets the control that manages this machine. The generated class overrides this property with the type of its own control.
    /// </summary>
    /// <remarks>It is <see langword="null"/> in the constructor, and if <see cref="BigMachineBase.ManualControl"/> created the machine.</remarks>
    public virtual MachineControl? MachineControl => this.__machineControl__ as MachineControl;

    /// <summary>
    /// Gets the handle of this machine, which is an instance of the generated <c>Handle</c> class. Every call returns the same instance.
    /// </summary>
    /// <remarks>Pass the handle to other objects instead of the machine itself. State methods and locked commands of this machine must not call its waiting members, see <see cref="MachineHandle"/>.</remarks>
    public virtual MachineHandle HandleInstance => default!;

    internal OperationalFlags OperationalState => this.__operationalState__;

    internal bool IsActive
    {
        get
        {
            var state = this.__operationalState__;
            return (state & OperationalFlags.Terminated) == 0 &&
                ((state & OperationalFlags.Running) != 0 || this.DefaultInterval > TimeSpan.Zero ||
                    Volatile.Read(ref this.__timeUntilRun__) != long.MaxValue || this.__nextRunTime__ != default);
        }
    }

    internal bool IsRunning =>
        (this.__operationalState__ & (OperationalFlags.Running | OperationalFlags.Terminated)) == OperationalFlags.Running;

    internal bool IsTerminated
        => (this.__operationalState__ & OperationalFlags.Terminated) != 0;

    /// <summary>
    /// The lock of this machine. State methods, commands with <see cref="CommandMethodAttribute.WithLock"/>, and <see cref="OnTerminate"/> run while it is held.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The lock is not reentrant. Acquiring it in code that already holds it causes a deadlock.
    /// An unlocked command can acquire it for a short access: <c>using (this.Semaphore.EnterScope()) { ... }</c>.
    /// </para>
    /// <para>
    /// <c>[TinyhandObject(LockMemberName = nameof(Semaphore))]</c> makes serialization wait for the running method.
    /// Do not combine it with properties whose setters Tinyhand generates (<c>partial</c> properties and <c>AddProperty</c>): these setters acquire the lock too, so assigning them in a state method or a locked command causes a deadlock.
    /// Do not use the control of this machine in these methods either, because serialization locks the control first, and then the machine.
    /// </para>
    /// </remarks>
    protected readonly SemaphoreLock Semaphore = new();

    /// <summary>
    /// Gets the interval of periodic runs. The default is zero, which means that the machine does not run periodically. Set it in the constructor.
    /// </summary>
    /// <remarks>
    /// The interval is the pause between the end of a run and the start of the next one, and is rounded up to the polling interval of the timer (500 ms by default, see <see cref="BigMachineBase.BigMachineCore.TimeIntervalInMilliseconds"/>).
    /// It is not serialized; the constructor sets it again when the machine is restored.
    /// </remarks>
    [IgnoreMember]
    protected TimeSpan DefaultInterval { get; init; }

    /// <summary>
    /// For generated code. The operational state.
    /// </summary>
    [IgnoreMember]
    protected volatile OperationalFlags __operationalState__;

    /// <summary>
    /// For generated code. The control that manages this machine.
    /// </summary>
    [IgnoreMember]
    protected object __machineControl__ = default!;

    /// <summary>
    /// For generated code. The handle of this machine.
    /// </summary>
    [IgnoreMember]
    protected object? __handleInstance__;

    /// <summary>
    /// For generated code. Indicates whether to call the method of the new state right after the current state method.
    /// </summary>
    [IgnoreMember]
    protected bool __requestRerun__;

    /// <summary>
    /// For generated code. The number of this instance, unique in the process.
    /// </summary>
    [IgnoreMember]
    protected uint __machineSerial__;

    #endregion

    /// <summary>
    /// Advances the timers without running user code or waiting for the machine semaphore, since the control is locked during a timer pass.
    /// </summary>
    /// <param name="now">Current time.</param>
    /// <param name="elapsed">The time since the previous timer pass.</param>
    /// <returns><see langword="true"/> if the machine has expired or is due to run.</returns>
    internal bool AdvanceTimers(DateTime now, TimeSpan elapsed)
    {
        if (this.AdvanceLifespan(now, elapsed))
        {
            return true;
        }

        if (this.__operationalState__ != 0)
        {
            return false;
        }

        // Stand-by
        DecreaseRemaining(ref this.__timeUntilRun__, elapsed.Ticks);
        return this.IsDue(now);
    }

    /// <summary>
    /// Advances only the lifespan; see <see cref="AdvanceTimers"/>.
    /// </summary>
    /// <param name="now">Current time.</param>
    /// <param name="elapsed">The time since the previous timer pass.</param>
    /// <returns><see langword="true"/> if the machine has expired.</returns>
    internal bool AdvanceLifespan(DateTime now, TimeSpan elapsed)
    {
        DecreaseRemaining(ref this.__lifespan__, elapsed.Ticks);
        return this.IsExpired(now);
    }

    /// <summary>
    /// Terminates this machine if it has expired, or queues a run if it is due.
    /// </summary>
    /// <param name="now">Current time.</param>
    internal void Process(DateTime now)
    {
        if (this.IsExpired(now))
        {// Terminate
            this.TryTerminate(now);
        }
        else if (this.__operationalState__ == 0 && this.IsDue(now))
        {// Screening
            this.RunAndForget(now);
        }
    }

    private bool IsExpired(DateTime now)
        => Volatile.Read(ref this.__lifespan__) <= 0 || this.__terminationTime__ <= now;

    private bool IsDue(DateTime now)
        => Volatile.Read(ref this.__timeUntilRun__) <= 0 || this.IsScheduled(now);

    private bool IsScheduled(DateTime now)
        => this.__nextRunTime__ != default && this.__nextRunTime__ <= now;

    /// <summary>
    /// Terminates and removes this machine from the shared timer loop without waiting for its semaphore.<br/>
    /// A busy machine keeps its expired lifespan or termination time and is retried on the next pass, so it cannot stall other machines.
    /// </summary>
    /// <param name="now">Current time.</param>
    internal void TryTerminate(DateTime now)
    {
        if (!this.Semaphore.TryEnter())
        {
            return;
        }

        var terminate = false;
        try
        {// The deadline may have been extended before the semaphore was acquired.
            terminate = !this.IsTerminated && this.IsExpired(now);
            if (terminate)
            {
                this.Terminate();
            }
        }
        finally
        {
            this.Semaphore.Exit();
        }

        if (terminate)
        {
            this.RemoveFromControl();
        }
    }

    internal bool TryReserveRun()
        => Interlocked.CompareExchange(ref this.runQueued, 1, 0) == 0;

    /// <summary>
    /// Notifies the control that this machine is no longer paused or running.
    /// </summary>
    private void NotifyAvailable()
        => (this.__machineControl__ as MachineControl)?.OnMachineAvailable();

    private void RunAndForget(DateTime now)
    {
        if (this.TryReserveRun())
        {
            ThreadPool.QueueUserWorkItem(static x => _ = x.Machine.RunReservedAsync(x.Now, false, x.Machine.CancellationToken).AsTask(), (Machine: this, Now: now), preferLocal: true);
        }
    }

    /// <summary>
    /// Runs this machine after <see cref="TryReserveRun"/> succeeded, and releases the reservation.
    /// </summary>
    /// <param name="now">Current time.</param>
    /// <param name="immediately">Whether to run regardless of the timers.</param>
    /// <param name="cancellationToken">The token of the timer or the dedicated worker that runs this machine. A run that has not started yet is dropped if it is canceled, and the machine remains due.</param>
    /// <returns>A task that completes after dispatch and any resulting termination. The pooled task must be consumed exactly once.</returns>
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    internal async ValueTask RunReservedAsync(DateTime now, bool immediately, CancellationToken cancellationToken)
    {
        await this.Semaphore.EnterAsync().ConfigureAwait(false);
        var terminate = false;
        try
        {
            if (!this.IsTerminated && !cancellationToken.IsCancellationRequested)
            {
                terminate = this.IsExpired(now) || await this.TryRun(now, immediately).ConfigureAwait(false) == StateResult.Terminate;
                if (terminate)
                {
                    this.Terminate();
                }
            }
        }
        finally
        {
            this.Semaphore.Exit();

            try
            {
                if (terminate)
                {
                    this.RemoveFromControl();
                }
            }
            finally
            {
                Volatile.Write(ref this.runQueued, 0);
            }
        }
    }

    private ValueTask<StateResult> TryRun(DateTime now, bool immediately)
    {// Locked
        if (this.__operationalState__ != 0)
        {
            return new(StateResult.Continue);
        }

        var runFlag = false;
        if (immediately || this.__timeUntilRun__ <= 0)
        {// Timeout
            this.TimeUntilRun = this.DefaultInterval > TimeSpan.Zero ? this.DefaultInterval : TimeSpan.MaxValue;
            runFlag = true;
        }

        if (this.IsScheduled(now))
        {
            this.NextRunTime = default;
            runFlag = true;
        }

        if (!runFlag)
        {
            return new(StateResult.Continue);
        }

        return this.RunMachine(RunType.Timer, now);
    }

    /// <summary>
    /// Runs the machine while its semaphore is held.
    /// </summary>
    /// <param name="runType">A trigger of the machine running.</param>
    /// <param name="now">Current time.</param>
    /// <returns>The state-method result. The pooled task must be consumed exactly once.</returns>
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<StateResult> RunMachine(RunType runType, DateTime now)
    {// Called: Machine.DistributeCommand(), BigMachine.MainLoop()
        if ((this.__operationalState__ & (OperationalFlags.Running | OperationalFlags.Paused | OperationalFlags.Terminated)) != 0)
        {// Machine cannot run
            return StateResult.Continue;
        }

        this.__operationalState__ |= OperationalFlags.Running;

        StateResult result;
        do
        {
            this.__requestRerun__ = false;

            try
            {
                result = await this.__InternalRun__(new(runType)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                result = StateResult.Terminate;
                ((IBigMachine)this.BigMachine).ReportException(new(this, ex));
            }
        }
        while (result != StateResult.Terminate && this.__requestRerun__);

        this.LastRunTime = now;
        this.__operationalState__ &= ~OperationalFlags.Running;
        return result;
    }

    /// <summary>
    /// Removes this machine from its control and disposes it. Only the caller of <see cref="Terminate"/> calls this method, after releasing the semaphore.
    /// </summary>
    /// <returns>Whether the machine was removed from its control.</returns>
    private bool RemoveFromControl()
    {
        var control = this.__machineControl__ as MachineControl;
        try
        {
            var result = control?.RemoveMachine(this) == true;

            if (this is IDisposable disposable)
            {
                try
                {
                    disposable.Dispose();
                }
                catch (Exception exception)
                {
                    ((IBigMachine)this.BigMachine).ReportException(new(this, exception));
                }
            }

            return result;
        }
        finally
        {
            control?.BigMachine?.EndTermination();
        }
    }

    // Called with the machine semaphore held; callbacks cannot prevent removal.
    private void Terminate()
    {
        (this.__machineControl__ as MachineControl)?.BigMachine?.BeginTermination(); // RemoveFromControl() ends it.
        this.__operationalState__ |= OperationalFlags.Terminated;
        try
        {
            this.OnTerminate();
        }
        catch (Exception exception)
        {
            ((IBigMachine)this.BigMachine).ReportException(new(this, exception));
        }
    }

    /// <summary>
    /// For generated code. Calls the method of the current state.
    /// </summary>
    /// <param name="parameter">The information passed to the state method.</param>
    /// <returns>The result of the state method.</returns>
    protected virtual Task<StateResult> __InternalRun__(StateParameter parameter)
    {// Called: Machine.RunMachine()
        return TerminateTask;
    }

    /// <summary>
    /// For generated code. Changes the state after calling the <c>CanExit</c> and <c>CanEnter</c> methods.
    /// </summary>
    /// <param name="state">The number of the new state.</param>
    /// <param name="rerun">Whether to call the method of the new state right after the current state method returns <see cref="StateResult.Continue"/>.</param>
    /// <returns>The result of the state change.</returns>
    protected virtual ChangeStateResult __InternalChangeState__(int state, bool rerun)
        => ChangeStateResult.Terminated;

    /// <summary>
    /// Called once when a control creates the machine, before <see cref="OnStart"/>. It is not called when the machine is deserialized.
    /// </summary>
    /// <param name="createParameter">The value passed to the control, for example by <c>GetOrCreate(identifier, createParameter)</c>, or <see langword="null"/>.</param>
    /// <remarks>
    /// Initialize the machine from <paramref name="createParameter"/> here. The identifier, <see cref="BigMachine"/>, and <see cref="MachineControl"/> are available.
    /// If this method throws, the machine is not created, and the exception propagates to the caller of the control.
    /// The restrictions of <see cref="OnStart"/> apply.
    /// </remarks>
    protected virtual void OnCreate(object? createParameter)
    {
    }

    /// <summary>
    /// Called once when the machine is created or deserialized, before any state method or command. Initialize members that are not serialized here.
    /// </summary>
    /// <remarks>
    /// Return quickly, and initialize only this machine: the control is locked during the call.
    /// Using the control of this machine causes a deadlock or endless recursion, and a machine created in another control can be lost while a root is being deserialized. Do such work in the first state method instead.
    /// </remarks>
    protected virtual void OnStart()
    {
    }

    /// <summary>
    /// Called once when the machine terminates, whatever the reason. The control removes the machine after this method.
    /// </summary>
    /// <remarks>
    /// The lock of the machine is held, so do not call the waiting members of its own handle. An exception is passed to the exception handler and does not prevent the termination.
    /// Stopping the root or the process does not terminate machines, so this method is not called then.
    /// </remarks>
    protected virtual void OnTerminate()
    {
    }

    /// <summary>
    /// Returns the name of the machine class.
    /// </summary>
    /// <returns>A text such as <c>Machine: CounterMachine</c>.</returns>
    public override string ToString()
        => $"Machine: {this.GetType().Name}";
}

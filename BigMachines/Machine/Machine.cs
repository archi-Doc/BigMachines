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
/// Provides the runtime base for generated state machines.
/// </summary>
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
    /// Returns a completed task, reusing cached tasks for the standard state results.
    /// </summary>
    /// <param name="result">The result of a synchronous state method.</param>
    /// <returns>A completed task containing the result.</returns>
    protected static Task<StateResult> __FromStateResult__(StateResult result)
        => result switch
        {
            StateResult.Continue => ContinueTask,
            StateResult.Terminate => TerminateTask,
            _ => Task.FromResult(result),
        };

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
    /// Gets or sets the current state of this machine.
    /// </summary>
    [Key(1)]
    protected int __machineState__;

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
    /// The remaining time until the machine runs.
    /// </summary>
    [Key(2)]
    protected long __timeUntilRun__ = long.MaxValue; // TimeSpan.Ticks (for interlocked)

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
    /// The UTC time when this machine last ran.
    /// </summary>
    [Key(3)]
    protected DateTime __lastRunTime__;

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
    /// The next scheduled UTC time for this machine to run.
    /// </summary>
    [Key(4)]
    protected DateTime __nextRunTime__;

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
    /// The remaining lifespan of the machine.<br/>
    /// When it reaches 0, the machine will terminate.
    /// </summary>
    [Key(5)]
    protected long __lifespan__ = long.MaxValue; // TimeSpan.Ticks (for interlocked)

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
    /// Stores the UTC time at which the machine terminates automatically.
    /// </summary>
    [Key(6)]
    protected DateTime __terminationTime__ = DateTime.MaxValue;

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
    /// Gets an instance of <see cref="BigMachineBase"/>.
    /// </summary>
    public BigMachineBase BigMachine => ((MachineControl)this.__machineControl__).BigMachine;

    /// <summary>
    /// Gets <see cref="System.Threading.CancellationToken"/> of the <see cref="BigMachineBase"/>.
    /// </summary>
    public CancellationToken CancellationToken => this.BigMachine.CancellationToken;

    /// <summary>
    /// Gets an instance of <see cref="Control.MachineControl"/>.
    /// </summary>
    public virtual MachineControl? MachineControl => this.__machineControl__ as MachineControl;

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

    protected readonly SemaphoreLock Semaphore = new();

    /// <summary>
    /// Gets the default interval between timer runs. Zero or a negative value disables periodic execution; this value is not serialized.
    /// </summary>
    [IgnoreMember]
    protected TimeSpan DefaultInterval { get; init; }

    [IgnoreMember]
    protected volatile OperationalFlags __operationalState__;

    [IgnoreMember]
    protected object __machineControl__ = default!;

    [IgnoreMember]
    protected object? __handleInstance__;

    /// <summary>
    /// Indicates whether the current state dispatch should run again.
    /// </summary>
    [IgnoreMember]
    protected bool __requestRerun__;

    /// <summary>
    /// Stores the process-local serial number of this machine.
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
            ThreadPool.QueueUserWorkItem(static x => _ = x.Machine.RunReservedAsync(x.Now, false).AsTask(), (Machine: this, Now: now), preferLocal: true);
        }
    }

    /// <summary>
    /// Runs this machine after <see cref="TryReserveRun"/> succeeded, and releases the reservation.
    /// </summary>
    /// <param name="now">Current time.</param>
    /// <param name="immediately">Whether to run regardless of the timers.</param>
    /// <returns>A task that completes after dispatch and any resulting termination. The pooled task must be consumed exactly once.</returns>
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    internal async ValueTask RunReservedAsync(DateTime now, bool immediately)
    {
        await this.Semaphore.EnterAsync().ConfigureAwait(false);
        var terminate = false;
        try
        {
            if (!this.IsTerminated)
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
        var result = (this.__machineControl__ as MachineControl)?.RemoveMachine(this) == true;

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

    // Called with the machine semaphore held; callbacks cannot prevent removal.
    private void Terminate()
    {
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
    /// Represents the generated dispatch method called when the machine executes.
    /// </summary>
    /// <param name="parameter">The state invocation context.</param>
    /// <returns>The state-method result.</returns>
    protected virtual Task<StateResult> __InternalRun__(StateParameter parameter)
    {// Called: Machine.RunMachine()
        return TerminateTask;
    }

    /// <summary>
    /// Represents the generated dispatch method called when the state changes.
    /// </summary>
    /// <param name="state">The next state.</param>
    /// <param name="rerun">Whether to dispatch the changed state again after the current handler returns <see cref="StateResult.Continue"/>.</param>
    /// <returns>The result of the transition.</returns>
    protected virtual ChangeStateResult __InternalChangeState__(int state, bool rerun)
        => ChangeStateResult.Terminated;

    /// <summary>
    /// Called once when the machine is newly created, including creation without a parameter.<br/>
    /// Note that it is not called after deserialization.<br/>
    /// <see cref="OnCreate(object?)"/> -> <see cref="OnStart()"/> -> <see cref="OnTerminate"/>.
    /// </summary>
    /// <param name="createParameter">The parameters used when creating a machine.</param>
    protected virtual void OnCreate(object? createParameter)
    {
    }

    /// <summary>
    /// Called after creation or deserialization, before any state method runs.
    /// Newly created machines receive <see cref="OnCreate(object?)"/> first; restored machines do not.
    /// </summary>
    protected virtual void OnStart()
    {
    }

    /// <summary>
    /// Called when the machine is terminating.<br/>
    /// This method runs once while the machine semaphore is held. Exceptions are queued on the root.<br/>
    /// <see cref="OnCreate(object?)"/> -> <see cref="OnStart()"/> -> <see cref="OnTerminate"/>.
    /// </summary>
    protected virtual void OnTerminate()
    {
    }

    public override string ToString()
        => $"Machine: {this.GetType().Name}";
}

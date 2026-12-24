// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Arc.Threading;
using BigMachines.Control;

#pragma warning disable SA1202

namespace BigMachines;

/// <summary>
/// Provides the runtime of a big-machine root, which owns the controls, the timer, and the exception queue.
/// </summary>
/// <remarks>
/// <para>
/// Do not derive from this class directly. Mark a partial class with <see cref="BigMachineObjectAttribute"/>, and the source generator derives it from this class.
/// </para>
/// <para>
/// Life cycle: create the root with an <see cref="ExecutionRoot"/>, call <see cref="Start"/>, and stop it with <see cref="StopAsync(CancellationToken)"/>.
/// Machines can be created, sent commands, and run with <see cref="Machine.MachineHandle.RunAsync"/> at any time.
/// Schedules, lifespans, dedicated workers, and the exception handler work only between start and stop. A stopped root cannot be started again.
/// </para>
/// <para>
/// The controls of the root and the handles of the machines can be used from any thread.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// var root = new ExecutionRoot();
/// var machines = new AppMachines(root); // A class marked with [BigMachineObject].
/// machines.Start();
///
/// // Use the controls, for example machines.CounterMachine.GetOrCreate(1).
///
/// await machines.StopAsync(); // Waits for the running methods.
/// </code>
/// </example>
public abstract partial class BigMachineBase : IBigMachine
{
    /// <summary>
    /// The name of <see cref="ExecutionGroup"/>.
    /// </summary>
    public const string ExecutionGroupName = "BigMachine";

    private static readonly TimeSpan StopExceptionInterval = TimeSpan.FromMilliseconds(100); // How often a stop handles exceptions while it waits
    private static readonly TimeSpan StopPollingInterval = TimeSpan.FromMilliseconds(10);

    #region FieldAndProperty

    /// <summary>
    /// Gets the execution group that owns the timer and the dedicated workers. It is a child of the <see cref="ExecutionRoot"/> passed to the constructor.
    /// </summary>
    /// <remarks>
    /// To stop this root, use <see cref="StopAsync(CancellationToken)"/>. <c>ExecutionGroup.RequestTermination()</c> only requests the stop,
    /// and <c>ExecutionGroup.WaitForTerminationAsync()</c> waits until the timer and the dedicated workers have ended, but not for the state methods started by the timer or for commands.
    /// Other executions that you add to this group are stopped and waited for together with the root.
    /// </remarks>
    public ExecutionGroup ExecutionGroup { get; }

    BigMachineCore IBigMachine.Core => this.core;

    /// <summary>
    /// Gets the token that is canceled when this root is stopped. Machines get the same token from <see cref="Machine.CancellationToken"/>.
    /// </summary>
    public CancellationToken CancellationToken => this.core.CancellationToken;

    DateTime IBigMachine.LastRunTime => this.lastRun;

    // RecursiveDetectionMode IBigMachine.RecursiveDetectionMode { get; set; }

    private readonly BigMachineCore core;
    private readonly ConcurrentQueue<MachineExceptionInfo> exceptionQueue = new();
    private readonly Lock stopLock = new();
    private DateTime lastRun;
    private MachineExceptionHandler exceptionHandler = DefaultExceptionHandler;
    private Task? stopTask; // Set once, by the first call to StopAsync()
    private int terminatingCount; // Terminated machines that are still being removed or disposed

    #endregion

    /// <summary>
    /// Initializes a new instance of the <see cref="BigMachineBase"/> class. The generated constructor of the root calls it.
    /// </summary>
    /// <param name="root">The execution root that owns this root. Terminating it stops the timer and the dedicated workers.</param>
    public BigMachineBase(ExecutionRoot root)
    {
        this.ExecutionGroup = new(root, false, ExecutionGroupName);
        this.core = new(this.ExecutionGroup, this);
        this.ManualControl.Attach(this);
    }

    /// <summary>
    /// Gets the control for machines without a control property in this root. It manages at most one machine per machine type and does not persist them.
    /// </summary>
    public ManualMachineControl ManualControl { get; } = new();

    /// <summary>
    /// Returns all controls of this root: <see cref="ManualControl"/> first, followed by the generated controls.
    /// </summary>
    /// <returns>A new array of the controls.</returns>
    public abstract MachineControl[] GetControls();

    /// <summary>
    /// Returns the controls for internal processing. The generated class overrides this method to avoid copying the array.
    /// </summary>
    /// <returns>The controls, including <see cref="ManualControl"/>. The array must not be modified.</returns>
    protected virtual MachineControl[] GetControlsCore() => this.GetControls();

    /// <summary>
    /// Starts the timer and the dedicated workers, and creates the machines marked with <see cref="MachineObjectAttribute.CreateOnStart"/>.
    /// </summary>
    /// <remarks>
    /// Without this call, machines do not run on their schedules and the exception handler is not called.
    /// Calling it again only creates the <see cref="MachineObjectAttribute.CreateOnStart"/> machines that no longer exist.
    /// </remarks>
    public void Start()
    {
        this.core.SendSignal(ExecutionSignal.Start);
        this.OnStart();
    }

    /// <summary>
    /// Stops this root, and waits without a time limit until the running state methods and locked commands have ended. Call it before saving the root or leaving the process.
    /// </summary>
    /// <param name="cancellationToken">A token that ends the wait. The root is stopped anyway.</param>
    /// <returns><see langword="true"/> if the stop is complete; <see langword="false"/> if <paramref name="cancellationToken"/> was canceled first.</returns>
    /// <remarks>
    /// See <see cref="StopAsync(TimeSpan, CancellationToken)"/> for the details. Use that overload if a machine might not end, because it ignores <see cref="Machine.CancellationToken"/> or is blocked.
    /// </remarks>
    /// <example>
    /// <code>
    /// await machines.StopAsync();
    /// var bytes = TinyhandSerializer.Serialize(machines); // No state method is running.
    /// </code>
    /// </example>
    public Task<bool> StopAsync(CancellationToken cancellationToken = default)
        => this.StopAsync(Timeout.InfiniteTimeSpan, cancellationToken);

    /// <summary>
    /// Stops this root, and waits up to the specified time until the running state methods and locked commands have ended.
    /// </summary>
    /// <param name="timeout">The maximum time to wait, or <see cref="Timeout.InfiniteTimeSpan"/> to wait without a limit.</param>
    /// <param name="cancellationToken">A token that ends the wait. The root is stopped anyway.</param>
    /// <returns><see langword="true"/> if the stop is complete; <see langword="false"/> if the timeout elapsed or <paramref name="cancellationToken"/> was canceled first.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeout"/> is negative other than <see cref="Timeout.InfiniteTimeSpan"/>.</exception>
    /// <remarks>
    /// <para>
    /// The stop cancels <see cref="CancellationToken"/>, and the timer and the dedicated workers start no further run.
    /// It then waits for the running state methods and locked commands, pauses all machines, waits until terminated machines have been removed and disposed, and passes the remaining exceptions to the exception handler.
    /// </para>
    /// <para>
    /// If the result is <see langword="false"/>, the stop continues in the background. Call this method again to wait for it. All calls wait for the same stop.
    /// </para>
    /// <para>
    /// The machines are not terminated, so <see cref="Machine.OnTerminate"/> is not called. Commands still work.
    /// Commands with <see cref="CommandMethodAttribute.WithLock"/> set to <see langword="false"/> are not waited for.
    /// </para>
    /// <para>
    /// Do not await this method in a machine or in the exception handler, because the stop waits for them. Start it there without awaiting: <c>_ = this.BigMachine.StopAsync();</c>.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// if (!await machines.StopAsync(TimeSpan.FromSeconds(10)))
    /// {
    ///     Console.WriteLine("A machine is still running.");
    /// }
    /// </code>
    /// </example>
    public async Task<bool> StopAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (timeout < TimeSpan.Zero && timeout != Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }
        else if (timeout.TotalMilliseconds >= uint.MaxValue)
        {// Task.WaitAsync does not support more than 49 days.
            timeout = Timeout.InfiniteTimeSpan;
        }

        this.ExecutionGroup.RequestTermination();

        Task task;
        using (this.stopLock.EnterScope())
        {
            task = this.stopTask ??= Task.Run(this.StopCore);
        }

        await task.WaitAsync(timeout, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (!task.IsCompleted)
        {// Timeout or cancellation
            return false;
        }

        await task.ConfigureAwait(false); // Does not wait, but throws if the stop failed.
        return true;
    }

    bool IBigMachine.HasPendingWork(Type? excludedMachineType)
    {
        foreach (var x in this.GetControlsCore())
        {
            if (x is ManualMachineControl manual)
            {
                if (manual.ContainsActiveMachine(excludedMachineType))
                {
                    return true;
                }
            }
            else if (x.MachineInformation.MachineType != excludedMachineType && x.ContainsActiveMachine())
            {
                return true;
            }
        }

        return !this.exceptionQueue.IsEmpty;
    }

    /// <summary>
    /// Called before a machine terminates, while its lock is held.
    /// </summary>
    internal void BeginTermination()
        => Interlocked.Increment(ref this.terminatingCount);

    /// <summary>
    /// Called after a terminated machine has been removed and disposed.
    /// </summary>
    internal void EndTermination()
        => Interlocked.Decrement(ref this.terminatingCount);

    int IBigMachine.CheckCircularCommand(uint machineSerial, ulong commandId)
    {
        /*if (((IBigMachine)this).RecursiveDetectionMode == RecursiveDetectionMode.Disabled)
        {
            return -1;
        }*/

        var detection = RecursiveChecker.AsyncLocalInstance.Value;
        var result = detection.TryAdd(machineSerial, commandId, out var newDetection); // -1: Id collision, 0: Machine collision, 1: No collision
        if (result < 0)
        {
            // this.exceptionQueue.Enqueue(new MachineExceptionInfo(default!, new CircularCommandException($"Circular commands detected")));
            throw new CircularCommandException("Circular commands detected");
        }

        RecursiveChecker.AsyncLocalInstance.Value = newDetection;
        return result;
    }

    /// <summary>
    /// Runs when <see cref="Start"/> is called. The generated class overrides this method, so a root class cannot declare it.
    /// </summary>
    protected virtual void OnStart()
    {
    }

    #region Stop

    private async Task StopCore()
    {
        await this.core.WaitForTerminationAsync().ConfigureAwait(false); // From here on, this method handles the exceptions instead of the timer.

        var task = this.WaitForMachines();
        while (!task.IsCompleted)
        {
            await task.WaitAsync(StopExceptionInterval).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            this.HandleExceptions();
        }

        await task.ConfigureAwait(false);
        this.HandleExceptions(); // The task may have completed during the last call.
    }

    private async Task WaitForMachines()
    {
        // Do not pause a machine while others are running: they may await its RunAsync(), which would do nothing.
        await this.WaitForIdle(false).ConfigureAwait(false);
        await this.WaitForIdle(true).ConfigureAwait(false);

        await this.ExecutionGroup.WaitForTerminationAsync().ConfigureAwait(false); // Dedicated workers

        while (Volatile.Read(ref this.terminatingCount) > 0)
        {// Machines are removed and disposed after their locks are released.
            await Task.Delay(StopPollingInterval).ConfigureAwait(false);
        }
    }

    private async Task WaitForIdle(bool pause)
    {
        foreach (var x in this.GetControlsCore())
        {
            foreach (var y in x.GetHandles())
            {
                await y.WaitForIdleAsync(pause).ConfigureAwait(false);
            }
        }
    }

    #endregion

    #region Exception

    /// <inheritdoc/>
    int IBigMachine.GetExceptionCount()
        => this.exceptionQueue.Count;

    /// <inheritdoc/>
    void IBigMachine.ReportException(MachineExceptionInfo exception)
        => this.exceptionQueue.Enqueue(exception);

    /// <inheritdoc/>
    void IBigMachine.SetExceptionHandler(MachineExceptionHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        Volatile.Write(ref this.exceptionHandler, handler);
    }

    /// <inheritdoc/>
    void IBigMachine.ProcessExceptions()
    {
        while (this.exceptionQueue.TryDequeue(out var exception))
        {
            Volatile.Read(ref this.exceptionHandler)(exception);
        }
    }

    private static void DefaultExceptionHandler(MachineExceptionInfo exception)
    {// throw exception.Exception;
        Console.WriteLine(exception.ToString());
    }

    private void HandleExceptions()
    {
        while (this.exceptionQueue.TryDequeue(out var exception))
        {
            try
            {
                Volatile.Read(ref this.exceptionHandler)(exception);
            }
            catch (Exception handlerException)
            {// A failing handler must not stop the timer.
                DefaultExceptionHandler(new(exception.Machine, handlerException));
            }
        }
    }

    #endregion
}

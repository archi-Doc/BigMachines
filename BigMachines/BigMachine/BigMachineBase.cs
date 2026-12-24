// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Collections.Concurrent;
using System.Threading;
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
/// Life cycle: create the root with an <see cref="ExecutionRoot"/>, call <see cref="Start"/>, and stop it by requesting the termination of the <see cref="ExecutionRoot"/>.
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
/// root.RequestTermination();
/// await root.WaitForTerminationAsync();
/// </code>
/// </example>
public abstract partial class BigMachineBase : IBigMachine
{
    /// <summary>
    /// The name of <see cref="ExecutionGroup"/>.
    /// </summary>
    public const string ExecutionGroupName = "BigMachine";

    #region FieldAndProperty

    /// <summary>
    /// Gets the execution group that owns the timer and the dedicated workers. It is a child of the <see cref="ExecutionRoot"/> passed to the constructor.
    /// </summary>
    /// <remarks>
    /// To stop only this root, call <c>ExecutionGroup.RequestTermination()</c> and await <c>ExecutionGroup.WaitForTerminationAsync()</c>.
    /// Waiting covers the timer and the dedicated workers, but not the state methods started by the timer or the commands that are still running.
    /// Stopping does not terminate the machines, so <see cref="Machine.OnTerminate"/> is not called.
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
    private DateTime lastRun;
    private MachineExceptionHandler exceptionHandler = DefaultExceptionHandler;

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

    #endregion
}

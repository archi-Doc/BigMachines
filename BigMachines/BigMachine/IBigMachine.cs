// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;

namespace BigMachines;

/// <summary>
/// Provides exception handling, timer settings, and monitoring of a big-machine root.
/// </summary>
/// <remarks>
/// Every root implements this interface explicitly, so cast the root to use it. The settings are not serialized; set them again on a restored root.
/// </remarks>
/// <example>
/// <code>
/// var control = (IBigMachine)machines;
/// control.Core.TimeIntervalInMilliseconds = 100;
/// control.SetExceptionHandler(x =&gt; Console.WriteLine($"{x.Machine.GetType().Name}: {x.Exception.Message}"));
/// </code>
/// </example>
public interface IBigMachine
{
    /// <summary>
    /// Gets the timer of the root. Set <see cref="BigMachineBase.BigMachineCore.TimeIntervalInMilliseconds"/> to change its polling interval.
    /// </summary>
    public BigMachineBase.BigMachineCore Core { get; }

    /// <inheritdoc cref="BigMachineBase.Start"/>
    public void Start();

    /// <summary>
    /// Records a command in the current asynchronous call context and detects circular calls. Reserved: generated commands do not call it.
    /// </summary>
    /// <param name="machineSerial">The serial number of the machine.</param>
    /// <param name="commandId">The combined number of the machine and the command.</param>
    /// <returns>0 if the machine is already in the context; otherwise, 1.</returns>
    /// <exception cref="CircularCommandException">The command is already in the context.</exception>
    public int CheckCircularCommand(uint machineSerial, ulong commandId);

    /// <summary>
    /// Gets the UTC time of the last timer pass, or the default value if the timer has not run yet.
    /// </summary>
    public DateTime LastRunTime { get; }

    /// <summary>
    /// Determines whether the root has an active machine or an exception that has not been handled.
    /// </summary>
    /// <param name="excludedMachineType">The machine type to ignore, or <see langword="null"/> to check all machines.</param>
    /// <returns><see langword="true"/> if work remains; otherwise, <see langword="false"/>.</returns>
    /// <remarks>
    /// A machine is active while it runs or has a schedule, see <see cref="Machine.MachineHandle.IsActive"/>, so a periodic machine is always active.
    /// In a sequential control with dedicated workers, every machine is active. Running commands are not considered.
    /// </remarks>
    public bool HasPendingWork(Type? excludedMachineType = null);

    /// <summary>
    /// Gets the number of exceptions that wait for the exception handler.
    /// </summary>
    /// <returns>The number of queued exceptions.</returns>
    public int GetExceptionCount();

    /// <summary>
    /// Queues an exception for the exception handler.
    /// </summary>
    /// <param name="exception">The exception and its machine.</param>
    /// <remarks>
    /// The runtime calls this method if a state method, a command, <see cref="Machine.OnTerminate"/>, or <see cref="IDisposable.Dispose"/> of a machine throws.
    /// </remarks>
    public void ReportException(MachineExceptionInfo exception);

    /// <summary>
    /// Sets the handler for the exceptions thrown by machines. The default handler writes them to the console.
    /// </summary>
    /// <param name="handler">The new handler. It replaces the previous one.</param>
    /// <exception cref="ArgumentNullException"><paramref name="handler"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// The timer calls the handler for one exception after another, so the handler must return quickly. Before the root is started, exceptions stay in the queue.
    /// During a stop, <see cref="BigMachineBase.StopAsync(System.Threading.CancellationToken)"/> passes the remaining exceptions to the handler. The handler must not wait for that method.
    /// An exception thrown by the handler itself is written to the console.
    /// </remarks>
    public void SetExceptionHandler(MachineExceptionHandler handler);

    /// <summary>
    /// Passes all queued exceptions to the exception handler on the calling thread.
    /// </summary>
    /// <remarks>
    /// The timer and <see cref="BigMachineBase.StopAsync(System.Threading.CancellationToken)"/> do this automatically. Call this method only while neither is active: before the root is started, or after the stop is complete.
    /// An exception thrown by the handler propagates to the caller.
    /// </remarks>
    public void ProcessExceptions();
}

// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;

namespace BigMachines;

/// <summary>
/// Handles an exception thrown by a machine. Set the handler with <see cref="IBigMachine.SetExceptionHandler"/>.
/// </summary>
/// <param name="exception">The exception and its machine.</param>
public delegate void MachineExceptionHandler(MachineExceptionInfo exception);

/// <summary>
/// Contains an exception and the machine that threw it.
/// </summary>
public class MachineExceptionInfo
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MachineExceptionInfo"/> class.
    /// </summary>
    /// <param name="machine">The machine that threw the exception.</param>
    /// <param name="exception">The exception.</param>
    public MachineExceptionInfo(Machine machine, Exception exception)
    {
        this.Machine = machine;
        this.Exception = exception;
    }

    /// <summary>
    /// Gets the machine that threw the exception. The machine terminates if a state method threw the exception, but not if a command did.
    /// </summary>
    /// <remarks>
    /// Use the handle to get the identifier or to use the machine, for example <c>if (exception.Machine.HandleInstance is CounterMachine.Handle handle)</c>.
    /// The handler can be called shortly before the machine is terminated and removed from its control.
    /// </remarks>
    public Machine Machine { get; }

    /// <summary>
    /// Gets the exception.
    /// </summary>
    public Exception Exception { get; }

    /// <summary>
    /// Returns the machine and the exception, including its stack trace, as text.
    /// </summary>
    /// <returns>The text that the default exception handler writes to the console.</returns>
    public override string ToString()
        => $"{this.Machine} Exception: {this.Exception}";
}

/// <summary>
/// Represents an error caused by a circular command call. Reserved: generated commands do not throw it.
/// </summary>
public class CircularCommandException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="CircularCommandException"/> class.
    /// </summary>
    /// <param name="message">The message that describes the error.</param>
    public CircularCommandException(string message)
        : base(message)
    {
    }
}

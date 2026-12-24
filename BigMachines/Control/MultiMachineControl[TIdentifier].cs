// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

namespace BigMachines.Control;

/// <summary>
/// Provides the common operations of the controls that manage one machine per identifier.
/// </summary>
/// <typeparam name="TIdentifier">The type of the machine identifier.</typeparam>
public abstract class MultiMachineControl<TIdentifier> : MachineControl
    where TIdentifier : notnull
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MultiMachineControl{TIdentifier}"/> class.
    /// </summary>
    public MultiMachineControl()
        : base()
    {
    }

    /// <summary>
    /// Returns the identifiers of all machines in this control.
    /// </summary>
    /// <returns>A snapshot of the identifiers. It is empty if there are no machines.</returns>
    public abstract TIdentifier[] GetIdentifiers();
}

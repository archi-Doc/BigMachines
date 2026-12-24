// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System.Threading.Tasks;

namespace BigMachines.Control;

/// <summary>
/// Provides the common operations of the controls that manage one machine per identifier, with typed handles.
/// </summary>
/// <typeparam name="TIdentifier">The type of the machine identifier.</typeparam>
/// <typeparam name="THandle">The generated <c>Handle</c> class of the machine.</typeparam>
public abstract class MultiMachineControl<TIdentifier, THandle> : MultiMachineControl<TIdentifier>
    where TIdentifier : notnull
    where THandle : Machine.MachineHandle
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MultiMachineControl{TIdentifier, THandle}"/> class.
    /// </summary>
    public MultiMachineControl()
        : base()
    {
    }

    /// <summary>
    /// Runs all machines in this control now, one after another, see <see cref="Machine.MachineHandle.RunAsync"/>.
    /// </summary>
    /// <returns>A task that completes after the last run.</returns>
    /// <remarks>Uses a snapshot of the machines. Paused and terminated machines are skipped.</remarks>
    public async Task RunAllAsync()
    {
        var machines = this.GetHandles();
        foreach (var x in machines)
        {
            await x.RunAsync().ConfigureAwait(false);
        }
    }

    /// <inheritdoc/>
    public override abstract THandle[] GetHandles();
}

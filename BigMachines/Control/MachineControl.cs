// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using Tinyhand;
using Tinyhand.IO;

namespace BigMachines.Control;

/// <summary>
/// Provides the common operations of the controls. A control creates, finds, and enumerates machines; the root has one control property per machine type.
/// </summary>
/// <remarks>
/// All members can be used from any thread. The methods that return arrays return snapshots, which do not change when machines are created or terminated later.
/// A machine must not use its own control in <see cref="Machine.OnCreate(object?)"/> or <see cref="Machine.OnStart"/>, because the control is locked then.
/// </remarks>
public abstract class MachineControl : IStructuralObject
{
    IStructuralRoot? IStructuralObject.StructuralRoot { get; set; }

    IStructuralObject? IStructuralObject.StructuralParent { get; set; }

    int IStructuralObject.StructuralKey { get; set; } = -1;

    void IStructuralObject.SetupStructure(IStructuralObject? parent, int key)
    {
        ((IStructuralObject)this).SetParentAndKey(parent, key);
        this.RestoreStructure();
    }

    void IStructuralObject.WriteLocator(ref TinyhandWriter writer)
    {
        writer.WriteKeyRecord();
        writer.Write(((IStructuralObject)this).StructuralKey);
    }

    bool IStructuralObject.ProcessJournalRecord(ref TinyhandReader reader)
        => this is ITinyhandCustomJournal custom && custom.ReadCustomRecord(ref reader);

    /// <summary>
    /// Initializes a new instance of the <see cref="MachineControl"/> class.
    /// </summary>
    public MachineControl()
    {
    }

    /// <summary>
    /// Gets or sets the root that owns this control. The runtime sets it once.
    /// </summary>
    [IgnoreMember]
    public BigMachineBase BigMachine { get; protected set; } = default!;

    /// <summary>
    /// Gets the number of machines in this control. Paused machines are included; terminated machines are removed immediately.
    /// </summary>
    public abstract int Count { get; }

    /// <summary>
    /// Gets the metadata of the machine type.
    /// </summary>
    [IgnoreMember]
    public abstract MachineInformation MachineInformation { get; }

    /// <summary>
    /// Returns the handles of all machines in this control.
    /// </summary>
    /// <returns>A snapshot of the handles. It is empty if there are no machines.</returns>
    public abstract Machine.MachineHandle[] GetHandles();

    /// <summary>
    /// Determines whether at least one machine in this control is running or has a schedule, see <see cref="Machine.MachineHandle.IsActive"/>.
    /// </summary>
    /// <returns><see langword="true"/> if there is an active machine; otherwise, <see langword="false"/>.</returns>
    public abstract bool ContainsActiveMachine();

    /// <summary>
    /// Removes the specified machine from this control.
    /// </summary>
    /// <param name="machine">The <see cref="Machine"/> instance to remove.</param>
    /// <returns><see langword="true"/> if the machine was successfully removed; otherwise, <see langword="false"/>.</returns>
    internal abstract bool RemoveMachine(Machine machine);

    /// <summary>
    /// Processes all machines managed by this control using the specified runner.
    /// </summary>
    /// <param name="runner">The <see cref="MachineRunner"/> instance used to execute machine processing.</param>
    internal abstract void Process(MachineRunner runner);

    /// <summary>
    /// Called when a paused or manually run machine becomes available for processing again.
    /// </summary>
    internal virtual void OnMachineAvailable()
    {
    }

    /// <summary>
    /// For the runtime. Connects the machines to the structure that records journals.
    /// </summary>
    protected virtual void RestoreStructure()
    {
    }
}

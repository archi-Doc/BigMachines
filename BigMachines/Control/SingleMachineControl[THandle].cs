// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using Arc.Threading;
using Tinyhand;
using Tinyhand.IO;

#pragma warning disable SA1202

namespace BigMachines.Control;

/// <summary>
/// Manages at most one machine. The root has a property of this type for each machine that derives from <see cref="Machine"/>.
/// </summary>
/// <typeparam name="TMachine">The machine type.</typeparam>
/// <typeparam name="THandle">The generated <c>Handle</c> class of the machine.</typeparam>
/// <example>
/// <code>
/// var handle = machines.LogMachine.GetOrCreate();
/// if (machines.LogMachine.TryGet(out var existing))
/// {
///     existing.Terminate();
/// }
/// </code>
/// </example>
[TinyhandObject]
public partial class SingleMachineControl<TMachine, THandle> : MachineControl, ITinyhandSerializable<SingleMachineControl<TMachine, THandle>>, ITinyhandCustomJournal, ITinyhandSingleLayoutSerializable
    where TMachine : Machine
    where THandle : Machine.MachineHandle
{
    #region FieldAndProperty

    private readonly Lock lockObject = new();
    private TMachine? machine;

    /// <inheritdoc/>
    public override int Count
        => Volatile.Read(ref this.machine) is null ? 0 : 1;

    #endregion

    /// <summary>
    /// Initializes a new instance of the <see cref="SingleMachineControl{TMachine, THandle}"/> class. The generated root creates its controls.
    /// </summary>
    /// <exception cref="InvalidOperationException">The machine type is not registered.</exception>
    public SingleMachineControl()
    {
        this.MachineInformation = MachineRegistry.GetInformation<TMachine>();
    }

    /// <summary>
    /// For generated code. Connects this control to its root.
    /// </summary>
    /// <param name="bigMachine">The root that owns this control.</param>
    public void Attach(BigMachineBase bigMachine)
    {
        this.BigMachine = bigMachine;
    }

    /// <inheritdoc/>
    public override MachineInformation MachineInformation { get; }

    /// <inheritdoc/>
    protected override void RestoreStructure()
    {
        if (Volatile.Read(ref this.machine) is IStructuralObject child)
        {
            child.SetupStructure(this);
        }
    }

    private void Publish(TMachine machine)
    {// Set up the structure after creation callbacks and the addition journal.
        if (machine is IStructuralObject child)
        {
            child.SetupStructure(this);
        }

        Volatile.Write(ref this.machine, machine);
    }

    /// <summary>
    /// Gets the handle of the machine if it exists. Does not create a machine.
    /// </summary>
    /// <param name="handle">The handle, or <see langword="null"/> if there is no machine.</param>
    /// <returns><see langword="true"/> if the machine exists; otherwise, <see langword="false"/>.</returns>
    public bool TryGet([MaybeNullWhen(false)] out THandle handle)
    {
        handle = Volatile.Read(ref this.machine)?.HandleInstance as THandle;
        return handle is not null;
    }

    /// <summary>
    /// Gets the handle of the machine, and creates the machine if it does not exist.
    /// </summary>
    /// <param name="createParameter">The value passed to <see cref="Machine.OnCreate(object?)"/>. It is ignored if the machine already exists.</param>
    /// <returns>The handle of the existing or new machine.</returns>
    /// <remarks>
    /// Creating a machine calls its <see cref="Machine.OnCreate(object?)"/> and <see cref="Machine.OnStart"/>. If they throw, the exception propagates to the caller and no machine is created.
    /// Creating does not run the machine: it runs on its schedule or with <see cref="Machine.MachineHandle.RunAsync"/>.
    /// </remarks>
    public THandle GetOrCreate(object? createParameter = null)
        => (THandle)this.GetOrCreateMachine(createParameter).HandleInstance;

    /// <inheritdoc cref="GetOrCreate(object?)"/>
    public THandle GetOrCreate()
        => this.GetOrCreate(null);

    /// <summary>
    /// Terminates the existing machine, if any, and creates a new one.
    /// </summary>
    /// <param name="createParameter">The value passed to <see cref="Machine.OnCreate(object?)"/>.</param>
    /// <returns>The handle of the new machine.</returns>
    /// <remarks>
    /// Waits for the running state method or locked command of the existing machine, so a machine must not replace itself with this method.
    /// Handles of the old machine report that it is terminated.
    /// </remarks>
    public THandle CreateOrReplace(object? createParameter = null)
        => (THandle)this.CreateOrReplaceMachine(createParameter).HandleInstance;

    /// <inheritdoc cref="CreateOrReplace(object?)"/>
    public THandle CreateOrReplace()
        => this.CreateOrReplace(null);

    /// <inheritdoc/>
    public override bool ContainsActiveMachine()
    {
        if (Volatile.Read(ref this.machine)?.IsActive == true)
        {
            return true;
        }

        return false;
    }

    /// <inheritdoc/>
    public override Machine.MachineHandle[] GetHandles()
    {
        if (Volatile.Read(ref this.machine)?.HandleInstance is { } obj)
        {
            return new Machine.MachineHandle[] { obj, };
        }
        else
        {
            return Array.Empty<Machine.MachineHandle>();
        }
    }

    internal override bool RemoveMachine(Machine machine)
    {
        using (this.lockObject.EnterScope())
        {
            if (this.machine == machine)
            {
                this.WriteJournal(null);
                Volatile.Write(ref this.machine, null);
                if (machine is IStructuralObject child)
                {// Changes made through a remaining handle must not be recorded; replaying them would recreate the machine.
                    child.SetupStructure(null);
                }

                return true;
            }
            else
            {
                return false;
            }
        }
    }

    internal override void Process(MachineRunner runner)
    {
        if (Volatile.Read(ref this.machine) is { } machine)
        {
            runner.Add(machine);
        }
    }

    private TMachine GetOrCreateMachine(object? createParameter)
    {
        if (Volatile.Read(ref this.machine) is { } existing)
        {// Fast path
            return existing;
        }

        using (this.lockObject.EnterScope())
        {
            return this.machine ?? this.CreateMachine(createParameter);
        }
    }

    private TMachine CreateMachine(object? createParameter)
    {// Locked
        var machine = MachineRegistry.CreateMachine<TMachine>(this.MachineInformation);
        machine.PrepareCreateStart(this, createParameter);
        this.WriteJournal(machine);
        this.Publish(machine);
        return machine;
    }

    private TMachine CreateOrReplaceMachine(object? createParameter)
    {
        Machine.MachineHandle? handle = default;

Loop:
        if (handle is not null)
        {
            handle.Terminate();
        }

        using (this.lockObject.EnterScope())
        {
            handle = this.machine?.HandleInstance;
            if (handle is not null)
            {
                goto Loop;
            }

            return this.CreateMachine(createParameter);
        }
    }

    static void ITinyhandSerializable<SingleMachineControl<TMachine, THandle>>.Serialize(ref TinyhandWriter writer, scoped ref SingleMachineControl<TMachine, THandle>? value, TinyhandSerializerOptions options)
    {
        var machine = value is null ? null : Volatile.Read(ref value.machine);
        TinyhandSerializer.Serialize(ref writer, machine, options);

        /*if (value?.machine is ITinyhandSerializable obj)
        {
            obj.Serialize(ref writer, options);
        }
        else
        {
            writer.WriteNil();
        }*/
    }

    static void ITinyhandSerializable<SingleMachineControl<TMachine, THandle>>.Deserialize(ref TinyhandReader reader, scoped ref SingleMachineControl<TMachine, THandle>? value, TinyhandSerializerOptions options)
    {
        value ??= new();
        var restored = TinyhandSerializer.Deserialize<TMachine>(ref reader, options);
        restored?.PrepareStart(value);
        Volatile.Write(ref value.machine, restored);
        value.RestoreStructure();

        /*value ??= new();
        if (value.BigMachine is not null &&
            value.MachineInformation is not null)
        {
            var machine = value.BigMachine.CreateMachine(value.MachineInformation);
            if (machine is ITinyhandSerializable obj)
            {
                obj.Deserialize(ref reader, options);
                value.machine = machine;
            }
        }*/
    }

    bool ITinyhandCustomJournal.ReadCustomRecord(ref TinyhandReader reader)
    {
        var fork = reader.Fork();
        if (fork.TryReadJournalRecord(out var record))
        {
            if (record == JournalRecordType.AddItem)
            {
                var restored = TinyhandSerializer.Deserialize<TMachine>(ref fork);
                if (restored is null)
                {
                    return false;
                }

                restored.PrepareStart(this);
                this.Publish(restored);
                reader = fork;
                return true;
            }
            else if (record == JournalRecordType.DeleteItem)
            {
                Volatile.Write(ref this.machine, null);
                reader = fork;
                return true;
            }
        }

        TMachine machine;
        using (this.lockObject.EnterScope())
        {
            machine = this.machine!;
            if (machine is null)
            {
                machine = MachineRegistry.CreateMachine<TMachine>(this.MachineInformation);
                machine.PrepareStart(this);
                this.Publish(machine);
            }
        }

        if (machine is IStructuralObject obj)
        {
            return obj.ProcessJournalRecord(ref reader);
        }

        return false;
    }

    private void WriteJournal(TMachine? machine)
    {
        var structural = (IStructuralObject)this;
        if (structural.TryGetJournalWriter(out var root, out var writer, true))
        {
            writer.Write(machine is null ? JournalRecordType.DeleteItem : JournalRecordType.AddItem);
            if (machine is not null)
            {
                TinyhandSerializer.Serialize(ref writer, machine);
            }

            root.AddJournalAndDispose(ref writer);
        }

        structural.StructuralRoot?.AddToSaveQueue();
    }
}

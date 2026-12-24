// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Diagnostics.CodeAnalysis;
using Tinyhand;
using Tinyhand.IO;
using ValueLink;

#pragma warning disable SA1202
#pragma warning disable SA1204

namespace BigMachines.Control;

/// <summary>
/// Manages one machine per identifier. The machines run independently of each other and in parallel. The root has a property of this type for each machine that derives from <see cref="Machine{TIdentifier}"/>, unless another control is selected.
/// </summary>
/// <typeparam name="TIdentifier">The type of the machine identifier.</typeparam>
/// <typeparam name="TMachine">The machine type.</typeparam>
/// <typeparam name="THandle">The generated <c>Handle</c> class of the machine.</typeparam>
/// <example>
/// <code>
/// var handle = machines.CounterMachine.GetOrCreate(1);
/// if (machines.CounterMachine.TryGet(2, out var other))
/// {
///     other.Terminate();
/// }
///
/// foreach (var x in machines.CounterMachine.GetHandles())
/// {
///     Console.WriteLine(x.Identifier);
/// }
/// </code>
/// </example>
[TinyhandObject]
public sealed partial class UnorderedMachineControl<TIdentifier, TMachine, THandle> : MultiMachineControl<TIdentifier, THandle>, ITinyhandSerializable<UnorderedMachineControl<TIdentifier, TMachine, THandle>>, ITinyhandCustomJournal, ITinyhandSingleLayoutSerializable
    where TIdentifier : notnull
    where TMachine : Machine<TIdentifier>
    where THandle : Machine.MachineHandle
{
    #region FieldAndProperty

    /// <inheritdoc/>
    public override MachineInformation MachineInformation { get; }

    private Item.GoshujinClass items;

    #endregion

    /// <summary>
    /// Initializes a new instance of the <see cref="UnorderedMachineControl{TIdentifier, TMachine, THandle}"/> class. The generated root creates its controls.
    /// </summary>
    /// <exception cref="InvalidOperationException">The machine type is not registered.</exception>
    public UnorderedMachineControl()
        : base()
    {
        this.MachineInformation = MachineRegistry.GetInformation<TMachine>();
        this.items = new();
    }

    /// <summary>
    /// For generated code. Connects this control to its root.
    /// </summary>
    /// <param name="bigMachine">The root that owns this control.</param>
    public void Attach(BigMachineBase bigMachine)
    {
        this.BigMachine = bigMachine;
        this.RestoreStructure();
    }

    /// <summary>
    /// For generated code. Registers the formatter that serializes the machines of this control.
    /// </summary>
    public static void RegisterTinyhandFormatter()
        => Tinyhand.Resolvers.GeneratedResolver.RegisterObject<Item>();

    /// <inheritdoc/>
    protected override void RestoreStructure()
    {
        using (this.items.LockObject.EnterScope())
        {
            ((IStructuralObject)this.items).SetupStructure(this);
            foreach (var item in this.items.IdentifierChain)
            {
                item.RestoreStructure();
            }
        }
    }

    [TinyhandObject(Structural = true)]
    [ValueLinkObject(Isolation = IsolationLevel.Serializable)]
    private partial class Item
    {
        public Item()
        {
            this.Identifier = default!;
            this.Machine = default!;
        }

        public Item(TIdentifier identifier, TMachine machine)
        {
            this.Identifier = identifier;
            this.Machine = machine;
        }

        public void RestoreStructure()
        {
            if (this.Machine is IStructuralObject child)
            {
                child.SetupStructure(this, 1);
            }
        }

        public static TIdentifier? ReadIdentifier(ref TinyhandReader reader)
        {// Item: [Identifier, Machine]
            reader.ReadArrayHeader();
            return TinyhandSerializer.Deserialize<TIdentifier>(ref reader);
        }

        public bool ReadMachineRecord(ref TinyhandReader reader)
        {
            return reader.TryReadJournalRecord(out var record) &&
                record == JournalRecordType.Key &&
                reader.ReadInt32() == 1 &&
                this.Machine is IStructuralObject child &&
                child.ProcessJournalRecord(ref reader);
        }

#pragma warning disable SA1401 // Fields should be private

        [Key(0)]
        [Link(Primary = true, Unique = true, Type = ChainType.Unordered)]
        public TIdentifier Identifier;

        [Key(1)]
        public TMachine Machine;

#pragma warning restore SA1401 // Fields should be private
    }

    #region Abstract

    /// <inheritdoc/>
    public override int Count
    {
        get
        {
            using (this.items.LockObject.EnterScope())
            {
                return this.items.Count;
            }
        }
    }

    /// <summary>
    /// Returns the identifiers of all machines in this control, in no particular order.
    /// </summary>
    /// <returns>A snapshot of the identifiers. It is empty if there are no machines.</returns>
    public override TIdentifier[] GetIdentifiers()
    {
        using (this.items.LockObject.EnterScope())
        {
            var result = this.items.Count == 0 ? Array.Empty<TIdentifier>() : new TIdentifier[this.items.Count];
            var index = 0;
            foreach (var item in this.items.IdentifierChain)
            {
                result[index++] = item.Identifier;
            }

            return result;
        }
    }

    /// <inheritdoc/>
    public override bool ContainsActiveMachine()
    {
        using (this.items.LockObject.EnterScope())
        {
            foreach (var x in this.items.IdentifierChain)
            {
                if (x.Machine.IsActive)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Returns the handles of all machines in this control, in no particular order.
    /// </summary>
    /// <returns>A snapshot of the handles. It is empty if there are no machines.</returns>
    public override THandle[] GetHandles()
    {
        using (this.items.LockObject.EnterScope())
        {
            var result = this.items.Count == 0 ? Array.Empty<THandle>() : new THandle[this.items.Count];
            var index = 0;
            foreach (var item in this.items.IdentifierChain)
            {
                result[index++] = (THandle)item.Machine.HandleInstance;
            }

            return result;
        }
    }

    internal override bool RemoveMachine(Machine machine)
    {
        if (machine is not Machine<TIdentifier> m)
        {
            return false;
        }

        using (this.items.LockObject.EnterScope())
        {
            if (this.items.IdentifierChain.TryGetValue(m.Identifier, out var item) && ReferenceEquals(item.Machine, machine))
            {
                item.Goshujin = null;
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
        using (this.items.LockObject.EnterScope())
        {
            foreach (var x in this.items.IdentifierChain)
            {
                runner.Add(x.Machine);
            }
        }
    }

    #endregion

    #region Main

    /// <summary>
    /// Gets the handle of the machine with the specified identifier if it exists. Does not create a machine.
    /// </summary>
    /// <param name="identifier">The identifier of the machine.</param>
    /// <param name="handle">The handle, or <see langword="null"/> if there is no machine.</param>
    /// <returns><see langword="true"/> if the machine exists; otherwise, <see langword="false"/>.</returns>
    public bool TryGet(TIdentifier identifier, [MaybeNullWhen(false)] out THandle handle)
    {
        using (this.items.LockObject.EnterScope())
        {
            if (this.items.IdentifierChain.TryGetValue(identifier, out var item))
            {
                handle = (THandle)item.Machine.HandleInstance;
                return true;
            }
            else
            {
                handle = default;
                return false;
            }
        }
    }

    /// <summary>
    /// Gets the handle of the machine with the specified identifier, and creates the machine if it does not exist.
    /// </summary>
    /// <param name="identifier">The identifier of the machine.</param>
    /// <param name="createParameter">The value passed to <see cref="Machine.OnCreate(object?)"/>. It is ignored if the machine already exists.</param>
    /// <returns>The handle of the existing or new machine.</returns>
    /// <remarks>
    /// Creating a machine calls its <see cref="Machine.OnCreate(object?)"/> and <see cref="Machine.OnStart"/>. If they throw, the exception propagates to the caller and no machine is created.
    /// Creating does not run the machine: it runs on its schedule or with <see cref="Machine.MachineHandle.RunAsync"/>.
    /// </remarks>
    public THandle GetOrCreate(TIdentifier identifier, object? createParameter)
    {
        using (this.items.LockObject.EnterScope())
        {
            if (this.items.IdentifierChain.TryGetValue(identifier, out var item))
            {
                return (THandle)item.Machine.HandleInstance;
            }

            return this.CreateMachine(identifier, createParameter);
        }
    }

    /// <inheritdoc cref="GetOrCreate(TIdentifier, object?)"/>
    public THandle GetOrCreate(TIdentifier identifier)
        => this.GetOrCreate(identifier, null);

    /// <summary>
    /// Terminates the machine with the specified identifier, if any, and creates a new one.
    /// </summary>
    /// <param name="identifier">The identifier of the machine.</param>
    /// <param name="createParameter">The value passed to <see cref="Machine.OnCreate(object?)"/>.</param>
    /// <returns>The handle of the new machine.</returns>
    /// <remarks>
    /// Waits for the running state method or locked command of the existing machine, so a machine must not replace itself with this method.
    /// Handles of the old machine report that it is terminated.
    /// </remarks>
    public THandle CreateOrReplace(TIdentifier identifier, object? createParameter)
    {
        Machine.MachineHandle? handle = default;

Loop:
        if (handle is not null)
        {
            handle.Terminate();
        }

        using (this.items.LockObject.EnterScope())
        {
            if (this.items.IdentifierChain.TryGetValue(identifier, out var item))
            {
                handle = (THandle)item.Machine.HandleInstance;
                goto Loop;
            }

            return this.CreateMachine(identifier, createParameter);
        }
    }

    /// <inheritdoc cref="CreateOrReplace(TIdentifier, object?)"/>
    public THandle CreateOrReplace(TIdentifier identifier)
        => this.CreateOrReplace(identifier, null);

    private THandle CreateMachine(TIdentifier identifier, object? createParameter)
    {// Locked
        var machine = MachineRegistry.CreateMachine<TMachine>(this.MachineInformation);
        machine.Identifier = identifier;
        machine.PrepareCreateStart(this, createParameter);
        Item item = new(identifier, machine);
        item.Goshujin = this.items;
        item.RestoreStructure();
        return (THandle)machine.HandleInstance;
    }

    #endregion

    #region Tinyhand

    static void ITinyhandSerializable<UnorderedMachineControl<TIdentifier, TMachine, THandle>>.Serialize(ref TinyhandWriter writer, scoped ref UnorderedMachineControl<TIdentifier, TMachine, THandle>? value, TinyhandSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNil();
            return;
        }

        TinyhandSerializer.SerializeObject(ref writer, value.items, options);
    }

    static void ITinyhandSerializable<UnorderedMachineControl<TIdentifier, TMachine, THandle>>.Deserialize(ref TinyhandReader reader, scoped ref UnorderedMachineControl<TIdentifier, TMachine, THandle>? value, TinyhandSerializerOptions options)
    {
        if (reader.TryReadNil())
        {
            if (value is not null)
            {
                value.items = new();
                value.RestoreStructure();
            }

            return;
        }

        value ??= new();
        var restored = TinyhandSerializer.DeserializeObject<Item.GoshujinClass>(ref reader, options) ?? new();
        foreach (var x in restored.IdentifierChain)
        {
            if (x.Machine is null || !System.Collections.Generic.EqualityComparer<TIdentifier>.Default.Equals(x.Identifier, x.Machine.Identifier))
            {
                throw new TinyhandException("The stored machine and control identifiers do not match.");
            }
        }

        foreach (var item in restored.IdentifierChain)
        {
            item.Machine.PrepareStart(value);
        }

        value.items = restored;
        value.RestoreStructure();
    }

    bool ITinyhandCustomJournal.ReadCustomRecord(ref TinyhandReader reader)
    {
        using (this.items.LockObject.EnterScope())
        {
            var fork = reader.Fork();
            if (fork.TryReadJournalRecord(out var record) && record == JournalRecordType.Locator)
            {
                var identifier = TinyhandSerializer.Deserialize<TIdentifier>(ref fork);
                if (identifier is null || !this.items.IdentifierChain.TryGetValue(identifier, out var item) ||
                    !item.ReadMachineRecord(ref fork))
                {
                    return false;
                }

                reader = fork;
                return true;
            }

            if (!((IStructuralObject)this.items).ProcessJournalRecord(ref reader))
            {
                return false;
            }

            if (record == JournalRecordType.AddItem)
            {// Only the added item needs to be started and attached.
                var identifier = Item.ReadIdentifier(ref fork);
                if (identifier is null || !this.items.IdentifierChain.TryGetValue(identifier, out var item))
                {
                    return false;
                }

                item.Machine.PrepareStart(this);
                item.RestoreStructure();
            }
        }

        return true;
    }

    #endregion
}

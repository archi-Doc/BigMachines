// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Runtime.CompilerServices;
using Arc.Threading;
using Tinyhand;
using Tinyhand.IO;
using ValueLink;

#pragma warning disable SA1202
#pragma warning disable SA1204

namespace BigMachines.Control;

/// <summary>
/// Provides the operations of a sequential control that do not depend on its type parameters.
/// </summary>
public interface ISequentialMachineControl
{
    /// <summary>
    /// Starts the dedicated workers. <see cref="BigMachineBase.Start"/> calls this method; applications do not need to.
    /// </summary>
    void Start();

    /// <summary>
    /// Gets the handle of the first machine in the queue without removing the machine.
    /// </summary>
    /// <returns>The handle, or <see langword="null"/> if the queue is empty.</returns>
    Machine.MachineHandle? PeekFirst();
}

/// <summary>
/// Manages one machine per identifier in a queue, which is processed in creation order. A machine leaves the queue when it terminates. Select this control with <see cref="MachineControlKind.Sequential"/>.
/// </summary>
/// <typeparam name="TIdentifier">The type of the machine identifier.</typeparam>
/// <typeparam name="TMachine">The machine type.</typeparam>
/// <typeparam name="THandle">The generated <c>Handle</c> class of the machine.</typeparam>
/// <remarks>
/// <para>
/// <b>Without workers</b> (<see cref="MachineObjectAttribute.WorkerCount"/> is 0): the timer of the root runs only the first machine, on its schedule. The machine needs a schedule, such as <see cref="Machine.DefaultInterval"/>.
/// A first machine that is paused or has no schedule blocks the queue.
/// </para>
/// <para>
/// <b>With dedicated workers</b>: each worker takes the first machine that is neither running nor paused, and runs it immediately. Schedules are ignored, and a machine runs again and again until it terminates.
/// With several workers, that many machines run in parallel.
/// </para>
/// <para>
/// <see cref="Machine.MachineHandle.RunAsync"/> runs any machine immediately, regardless of its position. Lifespans expire for all machines in the queue.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// [MachineObject(Control = MachineControlKind.Sequential, WorkerCount = 1)]
/// public partial class JobMachine : Machine&lt;int&gt;
/// {
///     [StateMethod(0)]
///     protected async Task&lt;StateResult&gt; Execute(StateParameter parameter)
///     {
///         await Task.Delay(100, this.CancellationToken); // The work of this job.
///         return StateResult.Terminate; // Remove the job from the queue.
///     }
/// }
///
/// machines.JobMachine.TryCreate(1);
/// machines.JobMachine.TryCreate(2); // Starts after job 1 has ended.
/// </code>
/// </example>
[TinyhandObject]
public sealed partial class SequentialMachineControl<TIdentifier, TMachine, THandle> : MultiMachineControl<TIdentifier, THandle>, ISequentialMachineControl, ITinyhandSerializable<SequentialMachineControl<TIdentifier, TMachine, THandle>>, ITinyhandCustomJournal, ITinyhandSingleLayoutSerializable
    where TIdentifier : notnull
    where TMachine : Machine<TIdentifier>
    where THandle : Machine.MachineHandle
{
    /// <summary>
    /// Initializes a new instance of the <see cref="SequentialMachineControl{TIdentifier, TMachine, THandle}"/> class. The generated root creates its controls.
    /// </summary>
    /// <exception cref="InvalidOperationException">The machine type is not registered.</exception>
    public SequentialMachineControl()
        : base()
    {
        this.MachineInformation = MachineRegistry.GetInformation<TMachine>();
        this.cores = [];
        this.items = new();
    }

    /// <summary>
    /// For generated code. Connects this control to its root.
    /// </summary>
    /// <param name="bigMachine">The root that owns this control.</param>
    public void Attach(BigMachineBase bigMachine)
    {
        this.BigMachine = bigMachine;
        this.cores = new SequentialCore[Math.Max(0, this.MachineInformation.WorkerCount)];
        for (var i = 0; i < this.cores.Length; i++)
        {
            this.cores[i] = new(this.BigMachine.ExecutionGroup, this);
        }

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
            foreach (var item in this.items.SequentialChain)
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
        [Link(Primary = true, Name = "Sequential", Type = ChainType.QueueList)]
        [Link(Unique = true, Type = ChainType.Unordered)]
        public TIdentifier Identifier;

        [Key(1)]
        public TMachine Machine;

#pragma warning restore SA1401 // Fields should be private
    }

    /// <inheritdoc/>
    public override MachineInformation MachineInformation { get; }

    private SequentialCore[] cores;
    private Item.GoshujinClass items;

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

    /// <inheritdoc/>
    public void Start()
    {
        foreach (var x in this.cores)
        {
            x.Start();
        }

        this.PulseCore();
    }

    /// <inheritdoc/>
    public Machine.MachineHandle? PeekFirst()
    {
        using (this.items.LockObject.EnterScope())
        {
            if (this.items.SequentialChain.TryPeek(out var item))
            {
                return item.Machine.HandleInstance;
            }

            return default;
        }
    }

    /// <summary>
    /// Determines whether at least one machine in this control is active. With dedicated workers, every machine in the queue is active, even if it is paused.
    /// </summary>
    /// <returns><see langword="true"/> if there is an active machine; otherwise, <see langword="false"/>.</returns>
    public override bool ContainsActiveMachine()
    {
        using (this.items.LockObject.EnterScope())
        {
            foreach (var x in this.items.SequentialChain)
            {
                if (this.MachineInformation.WorkerCount > 0 ? !x.Machine.IsTerminated : x.Machine.IsActive)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Returns the identifiers of all machines in this control, in the order of the queue.
    /// </summary>
    /// <returns>A snapshot of the identifiers. It is empty if there are no machines.</returns>
    public override TIdentifier[] GetIdentifiers()
    {
        using (this.items.LockObject.EnterScope())
        {
            var result = this.items.Count == 0 ? Array.Empty<TIdentifier>() : new TIdentifier[this.items.Count];
            var index = 0;
            foreach (var item in this.items.SequentialChain)
            {
                result[index++] = item.Identifier;
            }

            return result;
        }
    }

    /// <summary>
    /// Returns the handles of all machines in this control, in the order of the queue.
    /// </summary>
    /// <returns>A snapshot of the handles. It is empty if there are no machines.</returns>
    public override THandle[] GetHandles()
    {
        using (this.items.LockObject.EnterScope())
        {
            var result = this.items.Count == 0 ? Array.Empty<THandle>() : new THandle[this.items.Count];
            var index = 0;
            foreach (var item in this.items.SequentialChain)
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

        var result = false;
        using (this.items.LockObject.EnterScope())
        {
            if (this.items.IdentifierChain.TryGetValue(m.Identifier, out var item) && ReferenceEquals(item.Machine, machine))
            {
                item.Goshujin = null;
                result = true;
            }

            /*if (this.MachineInformation.WorkerCount <= 0)
            {// No dedicated tasks
                if (this.items.SequentialChain.TryPeek(out var first))
                {
                    var next = first.Machine;
                    if (next.InternalLifespan > 0 &&
                        next.OperationalState == 0 &&
                        next.InternalTimeUntilRun == 0)
                    {// Stand-by
                        next.RunAndForget(DateTime.UtcNow);
                    }
                }
            }*/
        }

        return result;
    }

    internal override void Process(MachineRunner runner)
    {
        using (this.items.LockObject.EnterScope())
        {
            if (this.MachineInformation.WorkerCount > 0)
            {// Have dedicated tasks
                foreach (var x in this.items.SequentialChain)
                {
                    runner.AddLifespan(x.Machine);
                }
            }
            else
            {
                var first = true;
                foreach (var item in this.items.SequentialChain)
                {
                    if (first)
                    {
                        runner.Add(item.Machine);
                        first = false;
                    }
                    else
                    {
                        runner.AddLifespan(item.Machine);
                    }
                }
            }
        }
    }

    #endregion

    #region Main

    /// <summary>
    /// Gets the handle of the machine with the specified identifier. Does not create a machine.
    /// </summary>
    /// <param name="identifier">The identifier of the machine.</param>
    /// <returns>The handle, or <see langword="null"/> if there is no machine.</returns>
    public THandle? Find(TIdentifier identifier)
    {
        using (this.items.LockObject.EnterScope())
        {
            if (this.items.IdentifierChain.TryGetValue(identifier, out var item))
            {
                return (THandle)item.Machine.HandleInstance;
            }
            else
            {
                return default;
            }
        }
    }

    /// <summary>
    /// Creates a machine and adds it to the end of the queue if the identifier is not in use.
    /// </summary>
    /// <param name="identifier">The identifier of the machine.</param>
    /// <param name="createParameter">The value passed to <see cref="Machine.OnCreate(object?)"/>.</param>
    /// <returns>The handle of the new machine, or <see langword="null"/> if a machine with the identifier already exists.</returns>
    public THandle? TryCreate(TIdentifier identifier, object? createParameter = null)
    {
        THandle handle;
        using (this.items.LockObject.EnterScope())
        {
            if (this.items.IdentifierChain.TryGetValue(identifier, out _))
            {
                return default;
            }

            handle = this.CreateMachine(identifier, createParameter);
        }

        this.PulseCore();
        return handle;
    }

    /// <summary>
    /// Gets the handle of the machine with the specified identifier. If the machine does not exist, creates it and adds it to the end of the queue.
    /// </summary>
    /// <param name="identifier">The identifier of the machine.</param>
    /// <param name="createParameter">The value passed to <see cref="Machine.OnCreate(object?)"/>. It is ignored if the machine already exists.</param>
    /// <returns>The handle of the existing or new machine.</returns>
    public THandle GetOrCreate(TIdentifier identifier, object? createParameter = null)
    {
        THandle handle;
        using (this.items.LockObject.EnterScope())
        {
            if (this.items.IdentifierChain.TryGetValue(identifier, out var item))
            {
                return (THandle)item.Machine.HandleInstance;
            }

            handle = this.CreateMachine(identifier, createParameter);
        }

        this.PulseCore();
        return handle;
    }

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

    internal override void OnMachineAvailable()
        => this.PulseCore();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void PulseCore()
    {
        foreach (var x in this.cores)
        {
            x.Pulse();
        }
    }

    private TMachine? GetMachineToProcess()
    {
        using (this.items.LockObject.EnterScope())
        {
            if (!this.items.SequentialChain.TryPeek(out var item))
            {
                return default;
            }

            while (item.Machine.OperationalState != 0 || !item.Machine.TryReserveRun())
            {
                item = item.SequentialLink.Next;
                if (item is null)
                {
                    return default;
                }
            }

            return item.Machine;
        }
    }

    #region Tinyhand

    static void ITinyhandSerializable<SequentialMachineControl<TIdentifier, TMachine, THandle>>.Serialize(ref TinyhandWriter writer, scoped ref SequentialMachineControl<TIdentifier, TMachine, THandle>? value, TinyhandSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNil();
            return;
        }

        TinyhandSerializer.SerializeObject(ref writer, value.items, options);
    }

    static void ITinyhandSerializable<SequentialMachineControl<TIdentifier, TMachine, THandle>>.Deserialize(ref TinyhandReader reader, scoped ref SequentialMachineControl<TIdentifier, TMachine, THandle>? value, TinyhandSerializerOptions options)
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
        foreach (var x in restored.SequentialChain)
        {
            if (x.Machine is null || !System.Collections.Generic.EqualityComparer<TIdentifier>.Default.Equals(x.Identifier, x.Machine.Identifier))
            {
                throw new TinyhandException("The stored machine and control identifiers do not match.");
            }
        }

        foreach (var item in restored.SequentialChain)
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

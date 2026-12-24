// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Threading;
using Tinyhand;
using Tinyhand.IO;
using ValueLink;

#pragma warning disable SA1202
#pragma warning disable SA1204

namespace BigMachines.Control;

/// <summary>
/// Manages machines that have no control property in the root: at most one machine per machine type. Get it from <see cref="BigMachineBase.ManualControl"/>.
/// </summary>
/// <remarks>
/// <para>
/// The machine type must be marked with <see cref="MachineObjectAttribute"/>, but does not need <see cref="AddMachineAttribute{TMachine}"/>.
/// Register a closed generic type first with its generated static method, for example <c>CacheMachine&lt;string&gt;.RegisterMachine()</c>.
/// </para>
/// <para>
/// The machines are never persisted. If the machine type has an identifier, the identifier keeps its default value.
/// The methods return the base handle; cast it to the generated <c>Handle</c> class to use commands and states.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// var handle = (ToolMachine.Handle)machines.ManualControl.GetOrCreate&lt;ToolMachine&gt;();
/// await handle.Command.Reset();
/// </code>
/// </example>
[TinyhandObject]
public sealed partial class ManualMachineControl : MachineControl // , ITinyhandSerializable<ManualMachineControl>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ManualMachineControl"/> class. Each root creates its own manual control.
    /// </summary>
    public ManualMachineControl()
        : base()
    {
    }

    /// <summary>
    /// For the runtime. Connects this control to its root.
    /// </summary>
    /// <param name="bigMachine">The root that owns this control.</param>
    public void Attach(BigMachineBase bigMachine)
    {
        this.BigMachine = bigMachine;
    }

    /*[ValueLinkObject(Isolation = IsolationLevel.Serializable)]
    private partial class Item
    {
        public Item()
        {
        }

        public Item(Type machineType, Machine machine)
        {
            this.MachineType = machineType;
            this.Machine = machine;
        }

#pragma warning disable SA1401 // Fields should be private

        [Link(Primary = true, Type = ChainType.Unordered)]
        public Type MachineType = default!;

        public Machine Machine = default!;

#pragma warning restore SA1401 // Fields should be private
    }*/

    /// <summary>
    /// Gets <see cref="MachineInformation.Default"/>, because this control is not bound to one machine type.
    /// </summary>
    public override MachineInformation MachineInformation => MachineInformation.Default;

    private readonly Lock lockObject = new();
    private readonly Dictionary<Type, Machine> typeToMachine = new();
    // private Item.GoshujinClass items = new();

    #region Abstract

    /// <inheritdoc/>
    public override int Count
    {
        get
        {
            using (this.lockObject.EnterScope())
            {
                return this.typeToMachine.Count;
            }
        }
    }

    /// <inheritdoc/>
    public override bool ContainsActiveMachine()
        => this.ContainsActiveMachine(null);

    internal bool ContainsActiveMachine(Type? excludedMachineType)
    {
        using (this.lockObject.EnterScope())
        {
            foreach (var x in this.typeToMachine)
            {
                if (x.Key != excludedMachineType && x.Value.IsActive)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <inheritdoc/>
    public override Machine.MachineHandle[] GetHandles()
    {
        using (this.lockObject.EnterScope())
        {
            if (this.typeToMachine.Count == 0)
            {
                return Array.Empty<Machine.MachineHandle>();
            }

            var result = new Machine.MachineHandle[this.typeToMachine.Count];
            var index = 0;
            foreach (var x in this.typeToMachine.Values)
            {
                result[index++] = x.HandleInstance;
            }

            return result;
        }
    }

    internal override bool RemoveMachine(Machine machine)
    {
        using (this.lockObject.EnterScope())
        {// Machines are keyed by the requested type, which differs from the runtime type when a service provider returns a derived instance.
            foreach (var x in this.typeToMachine)
            {
                if (ReferenceEquals(x.Value, machine))
                {
                    return this.typeToMachine.Remove(x.Key);
                }
            }

            return false;
        }
    }

    internal override void Process(MachineRunner runner)
    {
        using (this.lockObject.EnterScope())
        {
            foreach (var x in this.typeToMachine.Values)
            {
                runner.Add(x);
            }
        }
    }

    #endregion

    #region Main

    /// <summary>
    /// Gets the handle of the machine of the specified type. Does not create a machine.
    /// </summary>
    /// <typeparam name="TMachine">The machine type.</typeparam>
    /// <returns>The handle, or <see langword="null"/> if there is no machine.</returns>
    public Machine.MachineHandle? Find<TMachine>()
        where TMachine : Machine
    {
        using (this.lockObject.EnterScope())
        {
            if (this.typeToMachine.TryGetValue(typeof(TMachine), out var item))
            {
                return item.HandleInstance;
            }
            else
            {
                return default;
            }
        }
    }

    /// <summary>
    /// Creates a machine of the specified type if there is none.
    /// </summary>
    /// <typeparam name="TMachine">The machine type.</typeparam>
    /// <param name="createParameter">The value passed to <see cref="Machine.OnCreate(object?)"/>.</param>
    /// <returns>The handle of the new machine, or <see langword="null"/> if a machine of this type already exists.</returns>
    /// <exception cref="InvalidOperationException">The machine type is not registered.</exception>
    public Machine.MachineHandle? TryCreate<TMachine>(object? createParameter = null)
        where TMachine : Machine
    {
        using (this.lockObject.EnterScope())
        {
            if (this.typeToMachine.TryGetValue(typeof(TMachine), out var machine))
            {
                return default;
            }
            else
            {
                machine = MachineRegistry.CreateMachine<TMachine>();
                machine.PrepareCreateStart(this, createParameter);
                this.typeToMachine.TryAdd(typeof(TMachine), machine);
            }

            return machine.HandleInstance;
        }
    }

    /// <summary>
    /// Gets the handle of the machine of the specified type, and creates the machine if it does not exist.
    /// </summary>
    /// <typeparam name="TMachine">The machine type.</typeparam>
    /// <param name="createParameter">The value passed to <see cref="Machine.OnCreate(object?)"/>. It is ignored if the machine already exists.</param>
    /// <returns>The handle of the existing or new machine.</returns>
    /// <exception cref="InvalidOperationException">The machine type is not registered.</exception>
    public Machine.MachineHandle GetOrCreate<TMachine>(object? createParameter = null)
        where TMachine : Machine
    {
        using (this.lockObject.EnterScope())
        {
            if (!this.typeToMachine.TryGetValue(typeof(TMachine), out var machine))
            {
                machine = MachineRegistry.CreateMachine<TMachine>();
                machine.PrepareCreateStart(this, createParameter);
                this.typeToMachine.TryAdd(typeof(TMachine), machine);
            }

            return machine.HandleInstance;
        }
    }

    #endregion

    #region Tinyhand

    /*static void ITinyhandSerializable<ManualMachineControl>.Serialize(ref TinyhandWriter writer, scoped ref ManualMachineControl? value, TinyhandSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNil();
            return;
        }

        TinyhandSerializer.SerializeObject(ref writer, value.items, options);
    }

    static void ITinyhandSerializable<ManualMachineControl>.Deserialize(ref TinyhandReader reader, scoped ref ManualMachineControl? value, TinyhandSerializerOptions options)
    {
        if (reader.TryReadNil())
        {
            return;
        }

        value ??= new();
        value.items = TinyhandSerializer.DeserializeObject<Item.GoshujinClass>(ref reader, options) ?? new();
        foreach (var x in value.items)
        {
            x.Machine.Prepare(value);
        }
    }*/

    #endregion
}

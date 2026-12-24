// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System.Runtime.CompilerServices;
using BigMachines.Control;
using Tinyhand;
using Tinyhand.IO;

#pragma warning disable SA1309 // Field names should not begin with underscore
#pragma warning disable SA1401

namespace BigMachines;

/// <summary>
/// Provides the base class of machines with an identifier. A control manages one instance per identifier. See <see cref="Machine"/> for the common features.
/// </summary>
/// <typeparam name="TIdentifier">
/// The type of the identifier. It is used as a key, so it must be immutable and compare by value, such as a number, a string, an enum, or a record.
/// A class or struct declared in the same project must have <see cref="TinyhandObjectAttribute"/> (error BMG012).
/// </typeparam>
// See Machine for why TinyhandObject is intentionally applied only to concrete machines.
public abstract partial class Machine<TIdentifier> : Machine
    where TIdentifier : notnull
{
    /// <summary>
    /// Initializes a new instance of the <see cref="Machine{TIdentifier}"/> class. Create machines with the methods of a control, not with <c>new</c>.
    /// </summary>
    public Machine()
    {
        this.__identifier__ = default!;
    }

    /// <summary>
    /// Gets the control that manages this machine. The generated class overrides this property with the type of its own control.
    /// </summary>
    /// <remarks>It is <see langword="null"/> in the constructor, and if <see cref="BigMachineBase.ManualControl"/> created the machine.</remarks>
    public override MultiMachineControl<TIdentifier>? MachineControl => this.__machineControl__ as MultiMachineControl<TIdentifier>;

    /// <summary>
    /// For generated code. The identifier.
    /// </summary>
    [Key(0, IgnoreKeyReservation = true)]
    protected TIdentifier __identifier__;

    /// <summary>
    /// Gets the identifier of this machine. It is unique in the control and does not change.
    /// </summary>
    /// <remarks>
    /// It has the default value in the constructor, and if <see cref="BigMachineBase.ManualControl"/> created the machine.
    /// Code outside the machine uses the property of the handle.
    /// </remarks>
    [IgnoreMember]
    protected internal TIdentifier Identifier
    {
        get => this.__identifier__;
        internal set => this.__identifier__ = value;
    }
}

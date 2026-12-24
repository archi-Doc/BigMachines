// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;

namespace BigMachines;

/// <summary>
/// Describes a machine type. Generated code registers one instance per type in <see cref="MachineRegistry"/>.
/// </summary>
/// <param name="MachineType">The machine type.</param>
/// <param name="Constructor">The function that creates an instance, or <see langword="null"/> if the service provider creates it.</param>
/// <param name="IsSerializable">Whether the machine type has <c>TinyhandObjectAttribute</c>.</param>
/// <param name="IdentifierType">The type of the identifier, or <see langword="null"/> if the machine has none.</param>
/// <param name="WorkerCount">The number of dedicated workers of a sequential control, see <see cref="MachineObjectAttribute.WorkerCount"/>.</param>
public record MachineInformation(Type MachineType, Func<Machine>? Constructor, bool IsSerializable, Type? IdentifierType, int WorkerCount)
{
    /// <summary>
    /// The metadata of <see cref="Control.ManualMachineControl"/>, which is not bound to one machine type.
    /// </summary>
    public static readonly MachineInformation Default = new(typeof(Machine), null, false, null, 0);
}

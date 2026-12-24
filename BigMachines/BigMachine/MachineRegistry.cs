// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Tinyhand;

namespace BigMachines;

/// <summary>
/// Stores the metadata of the machine types and creates machine instances. Generated code uses this class; applications normally use the controls of a root instead.
/// </summary>
public static class MachineRegistry
{
    /*/// <summary>
    /// Gets or sets <see cref="IServiceProvider"/> used to create an instances of <see cref="Machine"/>.
    /// </summary>
    public static IServiceProvider? ServiceProvider { get; set; }*/

    private static readonly ConcurrentDictionary<Type, MachineInformation> TypeToInformation = new();

    /// <summary>
    /// Registers a machine type. If the type is already registered, the first registration is kept.
    /// </summary>
    /// <param name="information">The metadata of the machine type.</param>
    /// <remarks>
    /// Generated code registers the machine types of a project when its assembly is loaded, and closed generic types when a root that contains them is created.
    /// Register other closed generic types with their generated static method, for example <c>CacheMachine&lt;string&gt;.RegisterMachine()</c>.
    /// </remarks>
    public static void Register(MachineInformation information)
    {
        TypeToInformation.TryAdd(information.MachineType, information);
    }

    /// <summary>
    /// Gets the metadata of a machine type.
    /// </summary>
    /// <typeparam name="TMachine">The machine type.</typeparam>
    /// <returns>The metadata.</returns>
    /// <exception cref="InvalidOperationException">The type is not registered.</exception>
    public static MachineInformation GetInformation<TMachine>()
    {
        if (TypeToInformation.TryGetValue(typeof(TMachine), out var information))
        {
            return information;
        }
        else
        {
            throw new InvalidOperationException($"MachineInformation for type {typeof(TMachine).FullName} has not been registered.");
        }
    }

    /// <summary>
    /// Gets the metadata of a machine type if the type is registered.
    /// </summary>
    /// <typeparam name="TMachine">The machine type.</typeparam>
    /// <param name="information">The metadata, or <see langword="null"/> if the type is not registered.</param>
    /// <returns><see langword="true"/> if the type is registered; otherwise, <see langword="false"/>.</returns>
    public static bool TryGetInformation<TMachine>([MaybeNullWhen(false)] out MachineInformation information)
    {
        return TypeToInformation.TryGetValue(typeof(TMachine), out information);
    }

    /// <summary>
    /// Creates a machine that does not belong to a control. For the runtime; applications create machines with the methods of a control.
    /// </summary>
    /// <typeparam name="TMachine">The machine type.</typeparam>
    /// <returns>The new machine. It cannot run until a control attaches it.</returns>
    /// <exception cref="InvalidOperationException">The type is not registered, or the service provider returned no instance.</exception>
    public static TMachine CreateMachine<TMachine>()
        where TMachine : Machine
    {
        var information = GetInformation<TMachine>();
        return CreateMachine<TMachine>(information);
    }

    /// <summary>
    /// Creates a machine that does not belong to a control from the specified metadata. For the runtime; applications create machines with the methods of a control.
    /// </summary>
    /// <typeparam name="TMachine">The machine type.</typeparam>
    /// <param name="information">The metadata of <typeparamref name="TMachine"/>.</param>
    /// <returns>The new machine. It cannot run until a control attaches it.</returns>
    /// <exception cref="InvalidOperationException">The service provider returned no instance.</exception>
    public static TMachine CreateMachine<TMachine>(MachineInformation information)
        where TMachine : Machine
    {
        TMachine? machine = default;
        if (information.Constructor is not null)
        {
            machine = (TMachine)information.Constructor();
        }
        else
        {
            machine = TinyhandSerializer.ServiceProvider.GetService(information.MachineType) as TMachine;
            if (machine is null)
            {
                throw new InvalidOperationException("Service provider was unable to create an instance of the machine.");
            }
        }

        return machine;
    }
}

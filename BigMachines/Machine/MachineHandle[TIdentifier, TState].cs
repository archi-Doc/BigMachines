// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

namespace BigMachines;

public partial class Machine
{
    /// <summary>
    /// Adds the identifier of the machine to <see cref="MachineHandle{TState}"/>. The generated <c>Handle</c> class of a machine with an identifier derives from this class.
    /// </summary>
    /// <typeparam name="TIdentifier">The type of the identifier.</typeparam>
    /// <typeparam name="TState">The generated <c>State</c> enum of the machine.</typeparam>
    public abstract class MachineHandle<TIdentifier, TState> : MachineHandle<TState>
        where TIdentifier : notnull
        where TState : struct
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="MachineHandle{TIdentifier, TState}"/> class. Generated code calls it; get handles from a control.
        /// </summary>
        /// <param name="machine">The machine to control.</param>
        public MachineHandle(Machine<TIdentifier> machine)
            : base(machine)
        {
        }

        /// <summary>
        /// Gets the identifier of the machine. It is still available after the machine has terminated.
        /// </summary>
        public TIdentifier Identifier => ((Machine<TIdentifier>)this.Machine).Identifier;
    }
}

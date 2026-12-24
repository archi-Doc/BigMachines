// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System.Runtime.CompilerServices;

namespace BigMachines;

public partial class Machine
{
    /// <summary>
    /// Adds the state of the machine to <see cref="MachineHandle"/>. The generated <c>Handle</c> class of a machine without an identifier derives from this class.
    /// </summary>
    /// <typeparam name="TState">The generated <c>State</c> enum of the machine.</typeparam>
    public abstract class MachineHandle<TState> : MachineHandle
        where TState : struct
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="MachineHandle{TState}"/> class. Generated code calls it; get handles from a control.
        /// </summary>
        /// <param name="machine">The machine to control.</param>
        public MachineHandle(Machine machine)
            : base(machine)
        {
        }

        /// <summary>
        /// Gets the current state without waiting for the machine.
        /// </summary>
        /// <param name="state">The current state, or the default value if the machine is terminated.</param>
        /// <returns><see langword="true"/> if the state was read; <see langword="false"/> if the machine is terminated.</returns>
        public bool TryGetState(out TState state)
        {
            if (this.Machine.IsTerminated)
            {
                state = default;
                return false;
            }

            state = Unsafe.As<int, TState>(ref this.Machine.__machineState__);
            return true;
        }

        /// <summary>
        /// Changes the current state. The machine does not run immediately; its next run calls the method of the new state.
        /// </summary>
        /// <param name="state">The new state.</param>
        /// <returns>
        /// <see cref="ChangeStateResult.Success"/>, or the reason why the state is unchanged: the machine is terminated, or a <c>CanExit</c> or <c>CanEnter</c> method rejected the change.
        /// </returns>
        /// <remarks>
        /// Waits for the running state method or locked command. Inside the machine, use the generated <c>ChangeState</c> method of the machine instead.
        /// To run the new state at once, await <see cref="MachineHandle.RunAsync"/> after this method.
        /// </remarks>
        public ChangeStateResult ChangeState(TState state)
        {
            var result = ChangeStateResult.Terminated;
            var i = Unsafe.As<TState, int>(ref state);

            using (this.Machine.Semaphore.EnterScope())
            {
                if (this.Machine.IsTerminated)
                {// Terminated
                    result = ChangeStateResult.Terminated;
                }
                else
                {
                    result = this.Machine.__InternalChangeState__(i, false);
                }
            }

            return result;
        }
    }
}

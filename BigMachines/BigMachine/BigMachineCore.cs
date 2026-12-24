// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Threading;
using System.Threading.Tasks;
using Arc.Threading;

namespace BigMachines;

public partial class BigMachineBase
{
    /// <summary>
    /// Represents the timer of a root. It checks all machines at a fixed interval and starts the runs that are due. Get it from <see cref="IBigMachine.Core"/>.
    /// </summary>
    public class BigMachineCore : TaskCore<BigMachineCore>
    {
        /// <summary>
        /// Gets or sets the polling interval of the timer in milliseconds. The default is 500.
        /// </summary>
        /// <remarks>
        /// <para>
        /// This is the resolution of all schedules: a due run starts up to one interval late, and a machine cannot run periodically at a shorter interval.
        /// Set a smaller value, for example 10, for tests and short schedules. A new value applies from the next wait.
        /// </para>
        /// <para>
        /// Do not use 0, because the timer then loops without waiting.
        /// <see cref="Timeout.Infinite"/> permanently disables schedules, lifespans, and the exception handler of the root. Dedicated workers and commands still work.
        /// </para>
        /// </remarks>
        /// <exception cref="ArgumentOutOfRangeException">The value is less than <see cref="Timeout.Infinite"/> (-1).</exception>
        public int TimeIntervalInMilliseconds
        {
            get;
            set
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(value, Timeout.Infinite);
                field = value;
            }
        } = 500; // 500 ms

        /// <summary>
        /// Initializes a new instance of the <see cref="BigMachineCore"/> class. Each root creates its own timer; applications do not create one.
        /// </summary>
        /// <param name="group">The execution group that owns the timer.</param>
        /// <param name="bigMachine">The root to process.</param>
        public BigMachineCore(ExecutionGroup group, BigMachineBase bigMachine)
            : base(group, Process, ExecutionCoreOptions.DelayedStart)
        {
            this.bigMachine = bigMachine;
        }

        private readonly BigMachineBase bigMachine;

        private static async Task Process(BigMachineCore core)
        {
            var bigMachine = core.bigMachine;
            var controls = bigMachine.GetControlsCore();
            var runner = new MachineRunner();
            while (core.CanContinue)
            {
                if (await core.TryDelay(core.TimeIntervalInMilliseconds).ConfigureAwait(false) == false)
                {// Terminated
                    break;
                }

                while (bigMachine.exceptionQueue.TryDequeue(out var exception))
                {
                    try
                    {
                        Volatile.Read(ref bigMachine.exceptionHandler)(exception);
                    }
                    catch (Exception handlerException)
                    {// A failing handler must not stop the timer.
                        DefaultExceptionHandler(new(exception.Machine, handlerException));
                    }
                }

                var utcNow = DateTime.UtcNow;
                if (bigMachine.lastRun == default)
                {
                    bigMachine.lastRun = utcNow;
                }

                var elapsed = utcNow - bigMachine.lastRun;
                if (elapsed.Ticks < 0)
                {
                    elapsed = default;
                }

                runner.Prepare(utcNow, elapsed);
                foreach (var x in controls)
                {
                    x.Process(runner);
                }

                runner.RunAndClear();

                bigMachine.lastRun = utcNow;
            }
        }
    }
}

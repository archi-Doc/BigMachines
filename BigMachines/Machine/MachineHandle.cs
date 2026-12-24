// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Threading;
using System.Threading.Tasks;

#pragma warning disable SA1401
#pragma warning disable SA1514 // Element documentation header should be preceded by blank line

namespace BigMachines;

public partial class Machine
{
    /// <summary>
    /// Controls a machine from outside: its commands, state, schedule, and life. The source generator derives a typed <c>Handle</c> class for each machine.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Get a handle from a control of the root. A handle can be stored and used from any thread. It always refers to the same machine instance, also after that instance has terminated:
    /// then <see cref="IsTerminated"/> is <see langword="true"/>, commands return <see cref="CommandStatus.Terminated"/>, and the other methods have no effect.
    /// </para>
    /// <para>
    /// <b>Waiting members.</b> <see cref="Terminate"/>, <see cref="Pause"/>, <see cref="Resume"/>, <c>ChangeState</c>, and the <c>Set...</c> methods block the calling thread until the running state method or locked command of the machine ends.
    /// <see cref="RunAsync"/> and locked commands wait asynchronously.
    /// Do not use any of them on a machine from its own state methods, locked commands, or <see cref="OnTerminate"/>, because that causes a deadlock. Use the protected members of <see cref="Machine"/> there.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// var counter = machines.CounterMachine.GetOrCreate(1);
    /// counter.SetTimeUntilRun(TimeSpan.FromSeconds(5));        // Run on the timer after five seconds.
    /// await counter.RunAsync();                                // Run now, and wait until the state method ends.
    /// var result = await counter.Command.GetCount();           // Call a command.
    /// counter.ChangeState(CounterMachine.State.Finishing);     // The next run calls Finishing.
    /// counter.Terminate();
    /// </code>
    /// </example>
    public abstract class MachineHandle
    {// MANMACHINE INTERFACE by Shirow.
        /// <summary>
        /// Initializes a new instance of the <see cref="MachineHandle"/> class. Generated code calls it; get handles from a control.
        /// </summary>
        /// <param name="machine">The machine to control.</param>
        public MachineHandle(Machine machine)
        {
            this.Machine = machine;
        }

        /// <summary>
        /// The machine of this handle, for generated code.
        /// </summary>
        protected internal readonly Machine Machine;

        /// <summary>
        /// Gets whether the machine is running, paused, or terminated.
        /// </summary>
        /// <returns>A combination of flags, or 0 if the machine is idle.</returns>
        public OperationalFlags GetOperationalState()
            => this.Machine.__operationalState__;

        /// <summary>
        /// Terminates the machine and removes it from its control.
        /// </summary>
        /// <returns><see langword="true"/> if this call terminated the machine; <see langword="false"/> if it was already terminated.</returns>
        /// <remarks>
        /// Waits for the running state method or locked command, then calls <see cref="OnTerminate"/>, and <see cref="IDisposable.Dispose"/> if the machine implements it. Their exceptions are passed to the exception handler.
        /// Inside the machine, return <see cref="StateResult.Terminate"/> from the state method, or set <see cref="Lifespan"/> to zero in a command.
        /// </remarks>
        public bool Terminate()
        {
            using (this.Machine.Semaphore.EnterScope())
            {
                if (this.Machine.IsTerminated)
                {
                    return false;
                }

                this.Machine.Terminate();
            }

            return this.Machine.RemoveFromControl();
        }

        /// <summary>
        /// Prevents state methods from running until <see cref="Resume"/> is called. Commands still work.
        /// </summary>
        /// <returns><see langword="true"/> if the machine is paused; <see langword="false"/> if it is terminated.</returns>
        /// <remarks>
        /// Waits for the running state method or locked command. While the machine is paused, <see cref="TimeUntilRun"/> does not count down, but <see cref="Lifespan"/> does.
        /// The first machine of a sequential control without workers blocks the queue while it is paused. The paused status is not persisted.
        /// </remarks>
        public bool Pause()
        {
            using (this.Machine.Semaphore.EnterScope())
            {
                if (this.Machine.IsTerminated)
                {
                    return false;
                }

                this.Machine.__operationalState__ |= OperationalFlags.Paused;
            }

            return true;
        }

        /// <summary>
        /// Allows state methods to run again after <see cref="Pause"/>.
        /// </summary>
        /// <returns><see langword="true"/> if the machine is not paused anymore; <see langword="false"/> if it is terminated.</returns>
        /// <remarks>Resuming continues the schedule. In a sequential control with dedicated workers, the next free worker runs the machine.</remarks>
        public bool Resume()
        {
            using (this.Machine.Semaphore.EnterScope())
            {
                if (this.Machine.IsTerminated)
                {
                    return false;
                }

                this.Machine.__operationalState__ &= ~OperationalFlags.Paused;
            }

            this.Machine.NotifyAvailable();
            return true;
        }

        /// <summary>
        /// Gets a value indicating whether a state method is running. Commands are not considered.
        /// </summary>
        public bool IsRunning => this.Machine.IsRunning;

        /// <summary>
        /// Gets a value indicating whether the machine is running or has a schedule: a default interval, a time until the next run, or a next run time. A paused machine can be active.
        /// </summary>
        public bool IsActive => this.Machine.IsActive;

        /// <summary>
        /// Gets a value indicating whether the machine is terminated. A terminated machine never runs again.
        /// </summary>
        public bool IsTerminated => this.Machine.IsTerminated;

        /// <summary>
        /// Gets the remaining time until the timer runs the machine, see <see cref="TimeUntilRun"/>.
        /// </summary>
        /// <returns>The remaining time, or <see cref="TimeSpan.MaxValue"/> if it is not set.</returns>
        public TimeSpan GetTimeUntilRun()
            => this.Machine.TimeUntilRun;

        /// <summary>
        /// Sets the remaining time until the timer runs the machine, see <see cref="TimeUntilRun"/>.
        /// </summary>
        /// <param name="timeUntilRun">
        /// The time from now. <see cref="TimeSpan.Zero"/> runs the machine at the next timer pass. <see cref="TimeSpan.MaxValue"/> cancels the scheduled run, and thereby also stops periodic runs.
        /// </param>
        public void SetTimeUntilRun(TimeSpan timeUntilRun)
        {
            using (this.Machine.Semaphore.EnterScope())
            {
                this.Machine.TimeUntilRun = timeUntilRun;
            }
        }

        /// <summary>
        /// Gets the UTC time at which the last completed run started.
        /// </summary>
        /// <returns>The UTC time, or the default value if the machine has not run.</returns>
        public DateTime GetLastRunTime()
            => this.Machine.LastRunTime;

        /// <summary>
        /// Gets the UTC time at which the timer runs the machine, see <see cref="NextRunTime"/>.
        /// </summary>
        /// <returns>The UTC time, or the default value if it is not set.</returns>
        public DateTime GetNextRunTime()
            => this.Machine.NextRunTime;

        /// <summary>
        /// Sets the UTC time at which the timer runs the machine once, in addition to <see cref="SetTimeUntilRun"/> and periodic runs.
        /// </summary>
        /// <param name="nextRunTime">The UTC time, not a local time, or the default value to cancel it.</param>
        public void SetNextRunTime(DateTime nextRunTime)
        {
            using (this.Machine.Semaphore.EnterScope())
            {
                this.Machine.NextRunTime = nextRunTime;
            }
        }

        /// <summary>
        /// Sets the next run time to the current time plus the specified time, see <see cref="SetNextRunTime"/>.
        /// </summary>
        /// <param name="timeFromNow">The time from now.</param>
        /// <exception cref="ArgumentOutOfRangeException">The resulting time is outside the range of <see cref="DateTime"/>.</exception>
        public void SetNextRunTimeFromNow(TimeSpan timeFromNow)
            => this.SetNextRunTime(DateTime.UtcNow + timeFromNow);

        /// <summary>
        /// Gets the remaining time until the machine terminates automatically, see <see cref="Lifespan"/>.
        /// </summary>
        /// <returns>The remaining time, or <see cref="TimeSpan.MaxValue"/> if there is no limit.</returns>
        public TimeSpan GetLifespan()
            => this.Machine.Lifespan;

        /// <summary>
        /// Sets the remaining time until the machine terminates automatically, see <see cref="Lifespan"/>.
        /// </summary>
        /// <param name="lifespan">The time from now, or <see cref="TimeSpan.MaxValue"/> to remove the limit.</param>
        public void SetLifespan(TimeSpan lifespan)
        {
            using (this.Machine.Semaphore.EnterScope())
            {
                this.Machine.Lifespan = lifespan;
            }
        }

        /// <summary>
        /// Gets the UTC time at which the machine terminates automatically, see <see cref="TerminationTime"/>.
        /// </summary>
        /// <returns>The UTC time, or <see cref="DateTime.MaxValue"/> if there is no limit.</returns>
        public DateTime GetTerminationTime()
            => this.Machine.TerminationTime;

        /// <summary>
        /// Sets the UTC time at which the machine terminates automatically, see <see cref="TerminationTime"/>.
        /// </summary>
        /// <param name="terminationTime">The UTC time, not a local time, or <see cref="DateTime.MaxValue"/> to remove the limit.</param>
        public void SetTerminationTime(DateTime terminationTime)
        {
            using (this.Machine.Semaphore.EnterScope())
            {
                this.Machine.TerminationTime = terminationTime;
            }
        }

        /// <summary>
        /// Sets the termination time to the current time plus the specified time, see <see cref="SetTerminationTime"/>.
        /// </summary>
        /// <param name="timeFromNow">The time from now.</param>
        /// <exception cref="ArgumentOutOfRangeException">The resulting time is outside the range of <see cref="DateTime"/>.</exception>
        public void SetTerminationTimeFromNow(TimeSpan timeFromNow)
            => this.SetTerminationTime(DateTime.UtcNow + timeFromNow);

        /// <summary>
        /// Gets the interval of periodic runs, which only the constructor of the machine can set, see <see cref="DefaultInterval"/>.
        /// </summary>
        /// <returns>The interval. Zero or a negative value means that the machine does not run periodically.</returns>
        public TimeSpan GetDefaultInterval()
            => this.Machine.DefaultInterval;

        /// <summary>
        /// Calls the current state method now, regardless of the schedule, and waits until it ends.
        /// </summary>
        /// <returns>A task that completes after the run, including the termination of the machine if the run causes it.</returns>
        /// <remarks>
        /// <para>
        /// Waits for the running state method or locked command first. Does nothing if the machine is paused or terminated.
        /// The schedule does not change, and the state method receives <see cref="RunType.Manual"/>.
        /// </para>
        /// <para>
        /// The returned task does not throw if the state method throws. The exception terminates the machine and is passed to the exception handler, so check <see cref="IsTerminated"/> if needed.
        /// </para>
        /// </remarks>
        public async Task RunAsync()
        {
            await this.Machine.Semaphore.EnterAsync().ConfigureAwait(false);
            var terminate = false;
            try
            {
                terminate = await this.Machine.RunMachine(RunType.Manual, DateTime.UtcNow).ConfigureAwait(false) == StateResult.Terminate;
                if (terminate)
                {
                    this.Machine.Terminate();
                }
            }
            finally
            {
                this.Machine.Semaphore.Exit();

                if (terminate)
                {
                    this.Machine.RemoveFromControl();
                }
                else
                {// Dedicated workers skipped this machine while it was running.
                    this.Machine.NotifyAvailable();
                }
            }

            /*if (command.LoopChecker is { } checker)
            {
                const uint MachineNumberMask = ~(1u << 31);
                var id = (run << 63) | (ulong)(this.machine.machineNumber & MachineNumberMask) << 32 | this.TypeId; // Not a perfect solution, though it works in most cases.
                if (checker.FindId(id))
                {
                    if (this.machine.Control.BigMachine.LoopCheckerMode != LoopCheckerMode.EnabledAndThrowException)
                    {
                        return true;
                    }

                    var s = string.Join('-', checker.EnumerateId().Select(x => this.BigMachine.GetMachineInfoFromTypeId((uint)x)?.MachineType.Name + "." + IdToString(x)));
                    throw new CircularCommandException($"Circular commands detected ({s})");
                }

                checker = checker.Clone();
                checker.AddId(id);
                LoopChecker.AsyncLocalInstance.Value = checker;
            }

            return false;

            static string IdToString(ulong id) => (id & (1ul << 63)) == 0 ? "Command" : "Run";*/
        }

        /// <summary>
        /// Waits until no state method or locked command of the machine is running, without blocking the thread.
        /// </summary>
        /// <param name="pause">Whether to pause the machine then, as <see cref="Pause"/> does.</param>
        /// <returns>A task that completes after the wait.</returns>
        internal async ValueTask WaitForIdleAsync(bool pause)
        {
            await this.Machine.Semaphore.EnterAsync().ConfigureAwait(false);
            if (pause && !this.Machine.IsTerminated)
            {
                this.Machine.__operationalState__ |= OperationalFlags.Paused;
            }

            this.Machine.Semaphore.Exit();
        }
    }
}

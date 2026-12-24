using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Arc.Threading;
using BigMachines;
using Tinyhand;
using Tinyhand.IO;
using Xunit;

namespace BigMachines.Tests;

public class SchedulingRegressionTests
{
    [Fact]
    public async Task DedicatedWorkerContinuesAMachineAfterItsManualRun()
    {
        var root = new ExecutionRoot();
        var machines = new SchedulingBigMachine(root);
        var signals = new HandoffSignals();
        try
        {
            var first = machines.HandoffMachine.GetOrCreate(1, signals);
            var manualRun = first.RunAsync();
            await signals.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);

            // The worker skips the running machine, drains the rest of the queue, and goes to sleep.
            machines.HandoffMachine.GetOrCreate(2, signals);
            machines.Start();
            await WaitUntil(() => machines.HandoffMachine.Count == 1);
            await Task.Delay(50, TestContext.Current.CancellationToken);
            Assert.Equal(new[] { (1, RunType.Manual), (2, RunType.Timer) }, signals.Runs.ToArray());

            // Nothing else wakes the worker, so the end of the manual run must.
            signals.Release.TrySetResult();
            await manualRun;
            await WaitUntil(() => machines.HandoffMachine.Count == 0);
            Assert.Equal(new[] { (1, RunType.Manual), (2, RunType.Timer), (1, RunType.Timer) }, signals.Runs.ToArray());
        }
        finally
        {
            signals.Release.TrySetResult();
            await Stop(root);
        }
    }

    [Fact]
    public async Task DedicatedWorkerTerminatesAnExpiredMachineWithoutRunningIt()
    {
        var root = new ExecutionRoot();
        var machines = new SchedulingBigMachine(root);
        var signals = new HandoffSignals();
        ((IBigMachine)machines).Core.TimeIntervalInMilliseconds = Timeout.Infinite; // Only the worker processes the machine.
        try
        {
            var handle = machines.HandoffMachine.GetOrCreate(1, signals);
            handle.SetLifespan(TimeSpan.Zero);
            machines.Start();
            await WaitUntil(() => machines.HandoffMachine.Count == 0);
            Assert.True(handle.IsTerminated);
            Assert.Empty(signals.Runs);
        }
        finally
        {
            await Stop(root);
        }
    }

    [Fact]
    public async Task DedicatedWorkerDoesNotRecordAnUnchangedTimerOnEachRun()
    {
        const int Runs = 20;
        var root = new ExecutionRoot();
        var machines = new SchedulingBigMachine(root);
        var journal = new CountingJournal();
        try
        {
            ((IStructuralObject)machines).SetupStructure(journal);
            machines.Start();
            machines.JournalWorkerMachine.GetOrCreate(1, Runs);
            await WaitUntil(() => machines.JournalWorkerMachine.Count == 0);

            // The addition, the last run time of each run, and the deletion.
            Assert.InRange(journal.Records.Count, 3, Runs + 2);
        }
        finally
        {
            await Stop(root);
        }
    }

    [Fact]
    public async Task NegativeWorkerCountUsesTheTimer()
    {
        var root = new ExecutionRoot();
        var machines = new WorkerlessBigMachine(root);
        ((IBigMachine)machines).Core.TimeIntervalInMilliseconds = 10;
        try
        {
            machines.WorkerlessMachine.GetOrCreate(1).SetTimeUntilRun(TimeSpan.Zero);
            machines.Start();
            await WaitUntil(() => machines.WorkerlessMachine.Count == 0);
        }
        finally
        {
            await Stop(root);
        }
    }

    [Fact]
    public async Task TerminateReportsSuccessToTheTerminatingCallerWhileRunsCompete()
    {
        var root = new ExecutionRoot();
        var machines = new SchedulingBigMachine(root);
        var stop = false;
        Machine.MachineHandle? current = null;

        // More threads than processors, so that runs are preempted right after releasing the semaphore.
        var runners = Enumerable.Range(0, (Environment.ProcessorCount * 3 / 2) + 1).Select(_ => new Thread(() =>
        {
            while (!Volatile.Read(ref stop))
            {
                Volatile.Read(ref current)?.RunAsync().GetAwaiter().GetResult();
            }
        })).ToArray();
        try
        {
            foreach (var x in runners)
            {
                x.Start();
            }

            var lost = 0;
            var stopwatch = Stopwatch.StartNew();
            for (var i = 0; i < 200_000 && stopwatch.ElapsedMilliseconds < 2_000; i++)
            {
                var handle = machines.IdleMachine.GetOrCreate(i);
                Volatile.Write(ref current, handle);
                if (!handle.Terminate())
                {
                    lost++;
                }
            }

            Assert.Equal(0, lost);
            Assert.Equal(0, machines.IdleMachine.Count);
        }
        finally
        {
            Volatile.Write(ref stop, true);
            foreach (var x in runners)
            {
                x.Join();
            }

            await Stop(root);
        }
    }

    [Fact]
    public async Task TerminatedSingleMachineNoLongerWritesJournalRecords()
    {
        var root = new ExecutionRoot();
        var source = new SchedulingBigMachine(root);
        var replica = new SchedulingBigMachine(root);
        var journal = new CountingJournal();
        try
        {
            ((IStructuralObject)source).SetupStructure(journal);
            var handle = source.SingleJournalMachine.GetOrCreate();
            Assert.True(handle.Terminate());
            var count = journal.Records.Count;

            // A late record would recreate the terminated machine during replay.
            handle.SetTimeUntilRun(TimeSpan.FromTicks(123));
            foreach (var record in journal.Records)
            {
                Replay(replica, record);
            }

            Assert.False(replica.SingleJournalMachine.TryGet(out _));
            Assert.Equal(count, journal.Records.Count);
        }
        finally
        {
            await Stop(root);
        }
    }

    [Fact]
    public async Task FailingExceptionHandlerDoesNotStopTheTimer()
    {
        var root = new ExecutionRoot();
        var machines = new SchedulingBigMachine(root);
        var api = (IBigMachine)machines;
        api.Core.TimeIntervalInMilliseconds = 10;
        var signals = new HandoffSignals();
        var output = Console.Out;
        using var captured = new StringWriter();
        try
        {
            Console.SetOut(captured);
            var calls = 0;
            api.SetExceptionHandler(x =>
            {
                calls++;
                throw new InvalidOperationException("The handler failed.");
            });
            api.ReportException(new(MachineRegistry.CreateMachine<IdleMachine>(), new InvalidOperationException()));
            machines.Start();
            await WaitUntil(() => Volatile.Read(ref calls) == 1);

            machines.ManualControl.GetOrCreate<ManualTimerMachine>(signals).SetTimeUntilRun(TimeSpan.Zero);
            await signals.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
            Assert.Equal(0, api.GetExceptionCount());
            Assert.Equal(1, calls);
            Assert.Contains("The handler failed.", captured.ToString());
        }
        finally
        {
            Console.SetOut(output);
            await Stop(root);
        }
    }

    [Fact]
    public async Task ManualControlMachinesFollowTheTimerAndObserveCancellation()
    {
        var root = new ExecutionRoot();
        var machines = new SchedulingBigMachine(root);
        ((IBigMachine)machines).Core.TimeIntervalInMilliseconds = 10;
        var signals = new HandoffSignals();
        try
        {
            var handle = machines.ManualControl.GetOrCreate<ManualTimerMachine>(signals);
            Assert.False(machines.ManualControl.ContainsActiveMachine());
            handle.SetTimeUntilRun(TimeSpan.Zero);
            Assert.True(machines.ManualControl.ContainsActiveMachine());
            machines.Start();
            await signals.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
            Assert.True(handle.IsRunning);

            // The handler waits for the cancellation token of its root.
            root.RequestTermination();
            await signals.Release.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
            await WaitUntil(() => !handle.IsRunning);
            Assert.Equal(new[] { (0, RunType.Timer) }, signals.Runs.ToArray());
        }
        finally
        {
            await Stop(root);
        }
    }

    [Fact]
    public async Task TimerIntervalRejectsUndefinedValues()
    {
        var root = new ExecutionRoot();
        var core = ((IBigMachine)new SchedulingBigMachine(root)).Core;
        try
        {
            Assert.Equal(500, core.TimeIntervalInMilliseconds);
            Assert.Throws<ArgumentOutOfRangeException>(() => core.TimeIntervalInMilliseconds = -2);
            Assert.Equal(500, core.TimeIntervalInMilliseconds);
            core.TimeIntervalInMilliseconds = Timeout.Infinite;
            Assert.Equal(Timeout.Infinite, core.TimeIntervalInMilliseconds);
            core.TimeIntervalInMilliseconds = 0;
            Assert.Equal(0, core.TimeIntervalInMilliseconds);
        }
        finally
        {
            await Stop(root);
        }
    }

    [Fact]
    public async Task NegativeDefaultIntervalDisablesPeriodicExecution()
    {
        var root = new ExecutionRoot();
        var machines = new SchedulingBigMachine(root);
        try
        {
            var handle = machines.UnscheduledMachine.GetOrCreate();
            Assert.Equal(Timeout.InfiniteTimeSpan, handle.GetDefaultInterval());
            Assert.Equal(TimeSpan.MaxValue, handle.GetTimeUntilRun());
            Assert.False(handle.IsActive);
        }
        finally
        {
            await Stop(root);
        }
    }

    [Fact]
    public async Task ChangesMadeWhileAMachineIsBusyOverrideItsQueuedRunAndExpiration()
    {
        var root = new ExecutionRoot();
        var machines = new SchedulingBigMachine(root);
        var api = (IBigMachine)machines;
        api.Core.TimeIntervalInMilliseconds = 5;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            // The timer queues runs of the first two machines, and tries to terminate the last one.
            var due = machines.IdleMachine.GetOrCreate(1);
            var paused = machines.IdleMachine.GetOrCreate(2);
            var expired = machines.IdleMachine.GetOrCreate(3);
            due.SetTimeUntilRun(TimeSpan.Zero);
            paused.SetTimeUntilRun(TimeSpan.Zero);
            expired.SetLifespan(TimeSpan.Zero);
            var commands = Task.WhenAll(due.Command.Reschedule(release.Task), paused.Command.PauseAfter(release.Task), expired.Command.Reschedule(release.Task));
            machines.Start();
            await WaitForPasses(api, 5);
            Assert.False(commands.IsCompleted);
            Assert.False(expired.IsTerminated);

            release.TrySetResult();
            Assert.All(await commands, x => Assert.Equal(CommandStatus.Success, x));
            await WaitForPasses(api, 5);
            Assert.Equal(default, due.GetLastRunTime());
            Assert.Equal(TimeSpan.MaxValue, due.GetTimeUntilRun());
            Assert.False(expired.IsTerminated);
            Assert.InRange(expired.GetLifespan(), TimeSpan.FromMinutes(59), TimeSpan.FromMinutes(60));

            // A pending run survives the pause.
            Assert.Equal(default, paused.GetLastRunTime());
            Assert.True(paused.Resume());
            await WaitUntil(() => paused.GetLastRunTime() != default);
        }
        finally
        {
            release.TrySetResult();
            await Stop(root);
        }
    }

    private static void Replay(IStructuralObject target, byte[] bytes)
    {
        var reader = new TinyhandReader(bytes);
        Assert.True(target.ProcessJournalRecord(ref reader));
        Assert.True(reader.End);
    }

    private static async Task WaitForPasses(IBigMachine api, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var last = api.LastRunTime;
            await WaitUntil(() => api.LastRunTime != last);
        }
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    private static async Task Stop(ExecutionRoot root)
    {
        root.RequestTermination();
        await root.WaitForTerminationAsync(TimeSpan.FromSeconds(5));
    }

    private sealed class CountingJournal : IStructuralObject, IStructuralRoot
    {
        public List<byte[]> Records { get; } = new();

        public IStructuralRoot? StructuralRoot { get => this; set { } }

        public IStructuralObject? StructuralParent { get; set; }

        public int StructuralKey { get; set; } = -1;

        public bool TryGetJournalWriter(JournalType recordType, out TinyhandWriter writer)
        {
            writer = TinyhandWriter.CreateFromBytePool();
            return true;
        }

        public ulong AddJournalAndDispose(ref TinyhandWriter writer)
        {
            lock (this.Records)
            {
                this.Records.Add(writer.FlushAndGetArray());
                writer.Dispose();
                return (ulong)this.Records.Count;
            }
        }

        public void AddToSaveQueue(int delaySeconds = 0) { }
    }
}

[BigMachineObject]
[AddMachine<HandoffMachine>]
[AddMachine<IdleMachine>]
[AddMachine<SingleJournalMachine>]
[AddMachine<JournalWorkerMachine>]
[AddMachine<UnscheduledMachine>]
public partial class SchedulingBigMachine;

[BigMachineObject]
[AddMachine<WorkerlessMachine>]
public partial class WorkerlessBigMachine;

public sealed class HandoffSignals
{
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ConcurrentQueue<(int Identifier, RunType RunType)> Runs { get; } = new();
}

[MachineObject(Control = MachineControlKind.Sequential, WorkerCount = 1)]
public partial class HandoffMachine : Machine<int>
{
    private HandoffSignals signals = default!;

    protected override void OnCreate(object? createParameter) => this.signals = (HandoffSignals)createParameter!;

    [StateMethod(0)]
    protected async Task<StateResult> Initial(StateParameter parameter)
    {
        this.signals.Runs.Enqueue((this.Identifier, parameter.RunType));
        if (parameter.RunType != RunType.Manual)
        {
            return StateResult.Terminate;
        }

        this.signals.Entered.TrySetResult();
        await this.signals.Release.Task;
        return StateResult.Continue;
    }
}

[TinyhandObject(Structural = true)]
[MachineObject(Control = MachineControlKind.Sequential, WorkerCount = 1)]
public partial class JournalWorkerMachine : Machine<int>
{
    private int remaining;

    protected override void OnCreate(object? createParameter) => this.remaining = (int)createParameter!;

    [StateMethod(0)]
    protected StateResult Initial(StateParameter parameter)
        => --this.remaining > 0 ? StateResult.Continue : StateResult.Terminate;
}

[MachineObject(Control = MachineControlKind.Sequential, WorkerCount = -1)]
public partial class WorkerlessMachine : Machine<int>
{
    [StateMethod(0)]
    protected StateResult Initial(StateParameter parameter) => StateResult.Terminate;
}

[MachineObject]
public partial class IdleMachine : Machine<int>
{
    [StateMethod(0)]
    protected StateResult Initial(StateParameter parameter) => StateResult.Continue;

    [CommandMethod]
    protected async Task<CommandStatus> Reschedule(Task release)
    {
        await release;
        this.TimeUntilRun = TimeSpan.MaxValue;
        this.Lifespan = TimeSpan.FromHours(1);
        return CommandStatus.Success;
    }

    [CommandMethod]
    protected async Task<CommandStatus> PauseAfter(Task release)
    {
        await release;
        this.__operationalState__ |= OperationalFlags.Paused;
        return CommandStatus.Success;
    }
}

[TinyhandObject(Structural = true)]
[MachineObject]
public partial class SingleJournalMachine : Machine
{
    [StateMethod(0)]
    protected StateResult Initial(StateParameter parameter) => StateResult.Continue;
}

[MachineObject]
public partial class UnscheduledMachine : Machine
{
    public UnscheduledMachine() => this.DefaultInterval = Timeout.InfiniteTimeSpan;

    [StateMethod(0)]
    protected StateResult Initial(StateParameter parameter) => StateResult.Continue;
}

[MachineObject(ExcludeFromIncludeAllMachines = true)]
public partial class ManualTimerMachine : Machine
{
    private HandoffSignals signals = default!;

    protected override void OnCreate(object? createParameter) => this.signals = (HandoffSignals)createParameter!;

    [StateMethod(0)]
    protected async Task<StateResult> Initial(StateParameter parameter)
    {
        this.signals.Runs.Enqueue((0, parameter.RunType));
        this.signals.Entered.TrySetResult();
        try
        {
            await Task.Delay(Timeout.Infinite, this.CancellationToken);
        }
        catch (OperationCanceledException)
        {
            this.signals.Release.TrySetResult();
        }

        return StateResult.Continue;
    }
}

using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Arc.Threading;
using BigMachines;
using Xunit;

namespace BigMachines.Tests;

public class StopTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Moment = TimeSpan.FromMilliseconds(100); // Long enough for a stop that does not wait to end.

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StopWaitsForTheRunningStateMethodAndPausesTheMachine(bool worker)
    {
        var machines = Create();
        var script = new StopScript();
        script.Run = async _ =>
        {
            script.Entered.TrySetResult();
            await script.Release.Task;
            return StateResult.Continue;
        };

        var handle = CreateMachine(machines, worker, 1, script);
        machines.Start();
        await script.Entered.Task.WaitAsync(Limit, TestToken);

        var stop = machines.StopAsync(TestToken);
        Assert.True(machines.CancellationToken.IsCancellationRequested);
        await Task.Delay(Moment, TestToken);
        Assert.False(stop.IsCompleted);
        Assert.True(handle.IsRunning);

        script.Release.TrySetResult();
        Assert.True(await stop.WaitAsync(Limit, TestToken));
        Assert.Equal(OperationalFlags.Paused, handle.GetOperationalState());
        Assert.Equal(1, script.RunCount);

        await handle.RunAsync(); // A paused machine does not run.
        Assert.Equal(1, script.RunCount);
        Assert.False(handle.IsTerminated);
        Assert.False(script.IsTerminated); // Stopping does not terminate machines.
        Assert.False(script.IsDisposed);
    }

    [Fact]
    public async Task StopWaitsForLockedCommandsOnlyAndCommandsStillWorkAfterwards()
    {
        var machines = Create();
        var script = new StopScript();
        var handle = machines.StopMachine.GetOrCreate(1, script);
        var unlockedScript = new StopScript();
        var unlockedHandle = machines.StopMachine.GetOrCreate(2, unlockedScript);
        var locked = handle.Command.WaitLocked();
        var unlocked = unlockedHandle.Command.WaitUnlocked();
        await script.Entered.Task.WaitAsync(Limit, TestToken);
        await unlockedScript.Entered.Task.WaitAsync(Limit, TestToken);

        var stop = machines.StopAsync(TestToken); // Without Start().
        await Task.Delay(Moment, TestToken);
        Assert.False(stop.IsCompleted);

        script.Release.TrySetResult();
        Assert.True(await stop.WaitAsync(Limit, TestToken));
        Assert.Equal(CommandStatus.Success, await locked);
        Assert.False(unlocked.IsCompleted);
        Assert.Equal(CommandStatus.Success, await handle.Command.WaitLocked());

        unlockedScript.Release.TrySetResult();
        Assert.Equal(CommandStatus.Success, await unlocked.WaitAsync(Limit, TestToken));
    }

    [Fact]
    public async Task TimeoutAndCancellationEndTheWaitButNotTheStop()
    {
        var machines = Create();
        var script = new StopScript();
        var handle = machines.StopMachine.GetOrCreate(1, script);
        var command = handle.Command.WaitLocked();
        await script.Entered.Task.WaitAsync(Limit, TestToken);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();

        Assert.False(await machines.StopAsync(canceled.Token));
        Assert.True(machines.CancellationToken.IsCancellationRequested);
        Assert.False(await machines.StopAsync(TimeSpan.Zero, TestToken));
        Assert.False(await machines.StopAsync(TimeSpan.FromMilliseconds(20), TestToken));
        Assert.Equal((OperationalFlags)0, handle.GetOperationalState());

        script.Release.TrySetResult();
        await command;
        Assert.True(await machines.StopAsync(Limit, TestToken));
        Assert.Equal(OperationalFlags.Paused, handle.GetOperationalState());

        // A completed stop does not wait.
        Assert.True(await machines.StopAsync(TimeSpan.Zero, TestToken));
        Assert.True(await machines.StopAsync(canceled.Token));
    }

    [Fact]
    public async Task InvalidTimeoutDoesNotStopTheRoot()
    {
        var machines = Create();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => machines.StopAsync(TimeSpan.FromMilliseconds(-2), TestToken));
        Assert.False(machines.CancellationToken.IsCancellationRequested);
        Assert.True(await machines.StopAsync(TimeSpan.MaxValue, TestToken).WaitAsync(Limit, TestToken));
        Assert.True(machines.CancellationToken.IsCancellationRequested);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QueuedRunIsDroppedAndTheMachineRemainsDue(bool worker)
    {
        var machines = Create();
        var script = new StopScript();
        var handle = CreateMachine(machines, worker, 1, script);
        var command = worker ?
            ((StopWorkerMachine.Handle)handle).Command.WaitLocked() :
            ((StopMachine.Handle)handle).Command.WaitLocked();
        await script.Entered.Task.WaitAsync(Limit, TestToken);

        // The command holds the lock of the machine, so the run of the timer or the worker is reserved but cannot start.
        machines.Start();
        await WaitForTimer(machines);

        var stop = machines.StopAsync(TestToken);
        script.Release.TrySetResult();
        Assert.Equal(CommandStatus.Success, await command);
        Assert.True(await stop.WaitAsync(Limit, TestToken));
        Assert.Equal(0, script.RunCount);
        Assert.False(handle.IsTerminated);
        Assert.Equal(TimeSpan.Zero, handle.GetTimeUntilRun());
    }

    [Fact]
    public async Task ExpiredMachineBehindACommandIsNotTerminatedAfterTheStop()
    {
        var machines = Create();
        var script = new StopScript();
        var handle = machines.StopMachine.GetOrCreate(1, script);
        handle.SetTimeUntilRun(TimeSpan.Zero);
        var command = handle.Command.WaitAndExpire();
        await script.Entered.Task.WaitAsync(Limit, TestToken);
        machines.Start();
        await WaitForTimer(machines);

        var stop = machines.StopAsync(TestToken);
        script.Release.TrySetResult();
        await command;
        Assert.True(await stop.WaitAsync(Limit, TestToken));
        await Task.Delay(Moment, TestToken);
        Assert.False(script.IsTerminated);
        Assert.Equal(1, machines.StopMachine.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StopWaitsUntilTerminatedMachinesAreRemovedAndDisposed(bool worker)
    {
        var machines = Create();
        using var releaseDispose = new ManualResetEventSlim();
        var disposing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var script = new StopScript();
        script.Run = async cancellationToken =>
        {
            script.Entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            return StateResult.Terminate;
        };
        script.Dispose = () =>
        {
            disposing.TrySetResult();
            releaseDispose.Wait(Limit);
        };

        CreateMachine(machines, worker, 1, script);
        machines.Start();
        await script.Entered.Task.WaitAsync(Limit, TestToken);

        var stop = machines.StopAsync(TestToken);
        await disposing.Task.WaitAsync(Limit, TestToken);
        await Task.Delay(Moment, TestToken);
        Assert.True(script.IsTerminated);
        Assert.Equal(0, machines.StopMachine.Count + machines.StopWorkerMachine.Count);
        Assert.False(stop.IsCompleted);

        releaseDispose.Set();
        Assert.True(await stop.WaitAsync(Limit, TestToken));
        Assert.True(script.IsDisposed);
    }

    [Fact]
    public async Task ExceptionsReachTheHandlerDuringAndAtTheEndOfTheStop()
    {
        var machines = Create();
        var handled = new ConcurrentQueue<string>();
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ((IBigMachine)machines).SetExceptionHandler(x =>
        {
            handled.Enqueue(x.Exception.Message);
            first.TrySetResult();
            throw new InvalidOperationException("A failing handler does not affect the stop.");
        });

        var blocked = new StopScript();
        blocked.Run = async _ =>
        {
            blocked.Entered.TrySetResult();
            await blocked.Release.Task;
            throw new InvalidOperationException("Blocked");
        };
        var failing = new StopScript();
        failing.Run = async cancellationToken =>
        {
            failing.Entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            throw new InvalidOperationException("Failing");
        };

        CreateMachine(machines, false, 1, blocked);
        CreateMachine(machines, false, 2, failing);
        machines.Start();
        await Task.WhenAll(blocked.Entered.Task, failing.Entered.Task).WaitAsync(Limit, TestToken);

        var stop = machines.StopAsync(TestToken);
        await first.Task.WaitAsync(Limit, TestToken);
        Assert.False(stop.IsCompleted);
        Assert.Equal(new[] { "Failing" }, handled);

        blocked.Release.TrySetResult();
        Assert.True(await stop.WaitAsync(Limit, TestToken));
        Assert.Equal(new[] { "Failing", "Blocked" }, handled);
        Assert.Equal(0, ((IBigMachine)machines).GetExceptionCount());
    }

    [Fact]
    public async Task RunningMethodCanStillRunIdleMachinesDuringTheStop()
    {
        var machines = Create();
        var childScript = new StopScript();
        var child = machines.ManualControl.GetOrCreate<StopSingleMachine>(childScript); // The first control of the root.
        var script = new StopScript();
        script.Run = async _ =>
        {
            script.Entered.TrySetResult();
            await script.Release.Task;
            await child.RunAsync();
            return StateResult.Continue;
        };

        CreateMachine(machines, false, 1, script);
        machines.Start();
        await script.Entered.Task.WaitAsync(Limit, TestToken);
        var stop = machines.StopAsync(TestToken);
        await Task.Delay(Moment, TestToken); // The stop has passed the idle child, and waits for the running machine.
        Assert.Equal((OperationalFlags)0, child.GetOperationalState());

        script.Release.TrySetResult();
        Assert.True(await stop.WaitAsync(Limit, TestToken));
        Assert.Equal(1, childScript.RunCount);
        Assert.Equal(OperationalFlags.Paused, child.GetOperationalState());
    }

    [Fact]
    public async Task ConcurrentCallsShareOneStopThatPausesEveryControl()
    {
        var machines = Create();
        var handled = 0;
        var active = 0;
        var overlapped = false;
        ((IBigMachine)machines).SetExceptionHandler(_ =>
        {
            overlapped |= Interlocked.Increment(ref active) != 1;
            Thread.Sleep(5);
            handled++;
            Interlocked.Decrement(ref active);
        });

        var handles = new Machine.MachineHandle[]
        {
            machines.ManualControl.GetOrCreate<StopSingleMachine>(new StopScript()),
            machines.StopSingleMachine.GetOrCreate(new StopScript()),
            machines.StopMachine.GetOrCreate(1, new StopScript()),
            machines.StopMachine.GetOrCreate(2, new StopScript()),
            machines.StopWorkerMachine.GetOrCreate(1, new StopScript()),
        };
        for (var i = 0; i < 10; i++)
        {
            ((IBigMachine)machines).ReportException(new(MachineRegistry.CreateMachine<StopSingleMachine>(), new InvalidOperationException()));
        }

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => machines.StopAsync(TestToken), TestToken))).WaitAsync(Limit, TestToken);
        Assert.All(results, Assert.True);
        Assert.Equal(10, handled);
        Assert.False(overlapped);
        Assert.All(handles, x => Assert.Equal(OperationalFlags.Paused, x.GetOperationalState()));
    }

    [Fact]
    public async Task MachineCanStopItsRootWithoutAwaitingAndTheRestIsWaitedFor()
    {
        var machines = Create();
        var script = new StopScript();
        script.Run = async cancellationToken =>
        {
            _ = machines.StopAsync(); // Awaiting it here would never end.
            Assert.True(cancellationToken.IsCancellationRequested);
            await script.Release.Task;
            return StateResult.Continue;
        };

        CreateMachine(machines, false, 1, script);
        machines.Start();
        Assert.True(await machines.ExecutionGroup.WaitForTerminationAsync(Limit, default, TestToken));
        Assert.False(await machines.StopAsync(TimeSpan.FromMilliseconds(20), TestToken));
        script.Release.TrySetResult();
        Assert.True(await machines.StopAsync(Limit, TestToken));
        Assert.Equal(1, script.RunCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StopWaitsAfterTheExecutionRootWasTerminatedOrDisposed(bool dispose)
    {
        var root = new ExecutionRoot();
        var machines = Create(root);
        var script = new StopScript();
        script.Run = async _ =>
        {
            script.Entered.TrySetResult();
            await script.Release.Task;
            return StateResult.Continue;
        };

        var handle = CreateMachine(machines, false, 1, script);
        machines.Start();
        await script.Entered.Task.WaitAsync(Limit, TestToken);
        if (dispose)
        {
            root.Dispose();
        }
        else
        {
            root.RequestTermination();
            Assert.True(await root.WaitForTerminationAsync(Limit, default, TestToken)); // Does not wait for the state method.
        }

        var stop = machines.StopAsync(TestToken);
        await Task.Delay(Moment, TestToken);
        Assert.False(stop.IsCompleted);
        script.Release.TrySetResult();
        Assert.True(await stop.WaitAsync(Limit, TestToken));
        Assert.Equal(OperationalFlags.Paused, handle.GetOperationalState());
    }

    [Fact]
    public async Task StoppingOnlyTheTimerDoesNotAffectDedicatedWorkers()
    {
        var machines = Create();
        ((IBigMachine)machines).Core.RequestTermination();
        machines.Start();
        var script = new StopScript();
        script.Run = _ =>
        {
            script.Entered.TrySetResult();
            return Task.FromResult(StateResult.Terminate);
        };

        machines.StopWorkerMachine.GetOrCreate(1, script);
        await script.Entered.Task.WaitAsync(Limit, TestToken);
        Assert.True(await machines.StopAsync(Limit, TestToken));
        Assert.True(script.IsDisposed);
    }

    [Fact]
    public async Task NothingRunsAfterTheStopOfABusyRoot()
    {
        for (var repeat = 0; repeat < 20; repeat++)
        {
            var machines = Create();
            ((IBigMachine)machines).Core.TimeIntervalInMilliseconds = 1;
            var running = 0;
            var scripts = new StopScript[100];
            for (var i = 0; i < scripts.Length; i++)
            {
                var id = i;
                var script = scripts[i] = new StopScript();
                script.Run = async cancellationToken =>
                {
                    Interlocked.Increment(ref running);
                    try
                    {
                        await Task.Delay(id % 3, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                        return id % 5 == 0 && (script.RunCount > repeat % 4 || cancellationToken.IsCancellationRequested) ? StateResult.Terminate : StateResult.Continue;
                    }
                    finally
                    {
                        Interlocked.Decrement(ref running);
                    }
                };
                script.Dispose = static () => Thread.Sleep(1);
                CreateMachine(machines, id % 4 == 0, id, script).SetTimeUntilRun(TimeSpan.Zero);
            }

            machines.Start();
            await Task.Delay(repeat, TestToken);
            Assert.True(await machines.StopAsync(Limit, TestToken));

            Assert.Equal(0, Volatile.Read(ref running));
            Assert.All(scripts, x => Assert.Equal(x.IsTerminated, x.IsDisposed));
            Assert.Equal(scripts.Count(x => !x.IsTerminated), machines.StopMachine.Count + machines.StopWorkerMachine.Count);
            Assert.All(machines.StopMachine.GetHandles(), x => Assert.Equal(OperationalFlags.Paused, x.GetOperationalState()));
            Assert.All(machines.StopWorkerMachine.GetHandles(), x => Assert.Equal(OperationalFlags.Paused, x.GetOperationalState()));
            var runs = scripts.Sum(x => x.RunCount);
            await Task.Delay(5, TestToken);
            Assert.Equal(runs, scripts.Sum(x => x.RunCount));
        }
    }

    private static StopBigMachine Create(ExecutionRoot? root = null)
    {
        var machines = new StopBigMachine(root ?? new ExecutionRoot());
        ((IBigMachine)machines).Core.TimeIntervalInMilliseconds = 10;
        return machines;
    }

    private static Machine.MachineHandle CreateMachine(StopBigMachine machines, bool worker, int identifier, StopScript script)
    {
        Machine.MachineHandle handle = worker ?
            machines.StopWorkerMachine.GetOrCreate(identifier, script) :
            machines.StopMachine.GetOrCreate(identifier, script);
        handle.SetTimeUntilRun(TimeSpan.Zero);
        return handle;
    }

    private static async Task WaitForTimer(StopBigMachine machines)
    {// Two passes: the first one queues the due runs.
        var api = (IBigMachine)machines;
        for (var i = 0; i < 2; i++)
        {
            var last = api.LastRunTime;
            var start = DateTime.UtcNow;
            while (api.LastRunTime == last)
            {
                Assert.True(DateTime.UtcNow - start < Limit);
                await Task.Delay(5, TestToken);
            }
        }
    }
}

[BigMachineObject]
[AddMachine<StopSingleMachine>]
[AddMachine<StopMachine>]
[AddMachine<StopWorkerMachine>]
public partial class StopBigMachine;

public sealed class StopScript
{
    private int runCount;

    public Func<CancellationToken, Task<StateResult>> Run { get; set; } = static _ => Task.FromResult(StateResult.Continue);

    public Action? Dispose { get; set; }

    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int RunCount => Volatile.Read(ref this.runCount);

    public volatile bool IsTerminated;

    public volatile bool IsDisposed;

    public Task<StateResult> Execute(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref this.runCount);
        return this.Run(cancellationToken);
    }

    public async Task<CommandStatus> Wait()
    {
        this.Entered.TrySetResult();
        await this.Release.Task;
        return CommandStatus.Success;
    }
}

[MachineObject]
public partial class StopSingleMachine : Machine
{
    private StopScript script = default!;

    protected override void OnCreate(object? createParameter)
        => this.script = (StopScript)createParameter!;

    [StateMethod(0)]
    protected Task<StateResult> Initial(StateParameter parameter)
        => this.script.Execute(this.CancellationToken);
}

public abstract class StopMachineBase : Machine<int>, IDisposable
{
    private StopScript script = default!;

    public void Dispose()
    {
        this.script.Dispose?.Invoke();
        this.script.IsDisposed = true;
    }

    protected override void OnCreate(object? createParameter)
        => this.script = (StopScript)createParameter!;

    protected override void OnTerminate()
        => this.script.IsTerminated = true;

    [StateMethod(0)]
    protected Task<StateResult> Initial(StateParameter parameter)
        => this.script.Execute(this.CancellationToken);

    [CommandMethod]
    protected Task<CommandStatus> WaitLocked()
        => this.script.Wait();

    [CommandMethod(WithLock = false)]
    protected Task<CommandStatus> WaitUnlocked()
        => this.script.Wait();

    [CommandMethod]
    protected async Task<CommandStatus> WaitAndExpire()
    {
        var status = await this.script.Wait();
        this.Lifespan = TimeSpan.Zero;
        return status;
    }
}

[MachineObject]
public partial class StopMachine : StopMachineBase;

[MachineObject(Control = MachineControlKind.Sequential, WorkerCount = 1)]
public partial class StopWorkerMachine : StopMachineBase;

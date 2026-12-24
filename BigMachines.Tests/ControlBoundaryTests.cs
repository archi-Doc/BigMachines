using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Arc.Threading;
using BigMachines;
using BigMachines.Control;
using Tinyhand;
using Tinyhand.IO;
using Xunit;

namespace BigMachines.Tests;

public class ControlBoundaryTests
{
    [Fact]
    public async Task EmptyControlsReportMissingMachines()
    {
        var root = new ExecutionRoot();
        var machines = new BoundaryBigMachine(root);
        try
        {
            Assert.False(machines.BoundarySingleMachine.TryGet(out _));
            Assert.False(machines.BoundaryUnorderedMachine.TryGet(1, out _));
            Assert.Null(machines.BoundarySequentialMachine.Find(1));
            Assert.Null(machines.BoundarySequentialMachine.PeekFirst());
            Assert.Null(machines.ManualControl.Find<ManualTestMachine>());
            Assert.Empty(machines.BoundaryUnorderedMachine.GetIdentifiers());
            Assert.Empty(machines.BoundarySequentialMachine.GetIdentifiers());
            foreach (var x in machines.GetControls())
            {
                Assert.Equal(0, x.Count);
                Assert.Empty(x.GetHandles());
                Assert.False(x.ContainsActiveMachine());
            }
        }
        finally
        {
            await Stop(root);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task ExistingMachinesAreReturnedUntilTheyTerminate(int kind)
    {
        var root = new ExecutionRoot();
        var machines = new BoundaryBigMachine(root);
        try
        {
            Func<Machine.MachineHandle> getOrCreate = kind switch
            {
                0 => () => machines.BoundarySingleMachine.GetOrCreate(),
                1 => () => machines.BoundaryUnorderedMachine.GetOrCreate(1),
                2 => () => machines.BoundarySequentialMachine.GetOrCreate(1),
                _ => () => machines.ManualControl.GetOrCreate<ManualTestMachine>(),
            };
            Func<Machine.MachineHandle?> tryCreate = kind switch
            {
                2 => () => machines.BoundarySequentialMachine.TryCreate(1),
                3 => () => machines.ManualControl.TryCreate<ManualTestMachine>(),
                _ => () => null,
            };

            var handle = getOrCreate();
            Assert.Same(handle, getOrCreate());
            Assert.Null(tryCreate());
            Assert.True(handle.Terminate());

            // The old handle no longer controls anything, including its replacement.
            Assert.False(handle.Pause());
            Assert.False(handle.Resume());
            Assert.False(handle.Terminate());
            Assert.False(handle.IsActive);
            Assert.False(handle.IsRunning);
            var replacement = kind < 2 ? getOrCreate() : tryCreate();
            Assert.NotNull(replacement);
            Assert.NotSame(handle, replacement);
            Assert.False(replacement.IsTerminated);
        }
        finally
        {
            await Stop(root);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReplayStartsAndAttachesEachAddedMachineOnce(bool sequential)
    {
        var root = new ExecutionRoot();
        var source = new BoundaryBigMachine(root);
        var replica = new BoundaryBigMachine(root);
        var third = new BoundaryBigMachine(root);
        var journal = new BoundaryJournal();
        var replicaJournal = new BoundaryJournal();
        try
        {
            ((IStructuralObject)source).SetupStructure(journal);
            ((IStructuralObject)replica).SetupStructure(replicaJournal);
            GetOrCreate(source, 1);
            GetOrCreate(source, 2).Terminate();
            GetOrCreate(source, 3);
            GetOrCreate(source, 2);
            Assert.Equal(5, journal.Records.Count);

            // Replaying the journal again replaces the machines without duplicating them.
            for (var i = 0; i < 2; i++)
            {
                BoundaryState.Starts.Clear();
                ReplayAll(replica, journal);
                Assert.Equal(new[] { 1, 2, 3, 2 }, BoundaryState.Starts);
                Assert.Equal(new[] { 1, 2, 3 }, GetIdentifiers(replica).Order());
            }

            Assert.Empty(replicaJournal.Records);

            // Replayed machines record their own changes at the correct location.
            ReplayAll(third, journal);
            foreach (var x in new[] { 1, 2, 3 })
            {
                GetOrCreate(replica, x).SetTimeUntilRun(TimeSpan.FromTicks(x));
            }

            Assert.Equal(3, replicaJournal.Records.Count);
            ReplayAll(third, replicaJournal);
            foreach (var x in new[] { 1, 2, 3 })
            {
                Assert.Equal(TimeSpan.FromTicks(x), GetOrCreate(third, x).GetTimeUntilRun());
            }
        }
        finally
        {
            await Stop(root);
        }

        Machine.MachineHandle GetOrCreate(BoundaryBigMachine machines, int identifier)
            => sequential ? machines.BoundarySequentialMachine.GetOrCreate(identifier) : machines.BoundaryUnorderedMachine.GetOrCreate(identifier);

        int[] GetIdentifiers(BoundaryBigMachine machines)
            => sequential ? machines.BoundarySequentialMachine.GetIdentifiers() : machines.BoundaryUnorderedMachine.GetIdentifiers();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecordsOfUnknownMachinesAreRejectedWithoutChanges(bool sequential)
    {
        var root = new ExecutionRoot();
        var source = new BoundaryBigMachine(root);
        var replica = new BoundaryBigMachine(root);
        var journal = new BoundaryJournal();
        try
        {
            ((IStructuralObject)source).SetupStructure(journal);
            Machine.MachineHandle handle = sequential ? source.BoundarySequentialMachine.GetOrCreate(1) : source.BoundaryUnorderedMachine.GetOrCreate(1);
            journal.Records.Clear();
            handle.SetTimeUntilRun(TimeSpan.FromTicks(1));
            Assert.True(handle.Terminate());
            Assert.Equal(2, journal.Records.Count);
            foreach (var record in journal.Records)
            {
                Assert.False(Replay(replica, record));
            }

            Assert.All(replica.GetControls(), x => Assert.Equal(0, x.Count));
        }
        finally
        {
            await Stop(root);
        }
    }

    [Fact]
    public async Task RecordOfAMissingSingleMachineRestoresIt()
    {
        var root = new ExecutionRoot();
        var source = new BoundaryBigMachine(root);
        var replica = new BoundaryBigMachine(root);
        var journal = new BoundaryJournal();
        try
        {
            var handle = source.BoundarySingleMachine.GetOrCreate();
            ((IStructuralObject)source).SetupStructure(journal); // Attach a control that already has a machine.
            handle.SetTimeUntilRun(TimeSpan.FromTicks(123));
            Assert.True(Replay(replica, Assert.Single(journal.Records)));
            Assert.True(replica.BoundarySingleMachine.TryGet(out var restored));
            Assert.Equal(TimeSpan.FromTicks(123), restored.GetTimeUntilRun());
        }
        finally
        {
            await Stop(root);
        }
    }

    [Fact]
    public async Task MismatchedSequentialIdentifierDoesNotReplaceTheExistingQueue()
    {
        var root = new ExecutionRoot();
        var source = new BoundaryBigMachine(root);
        var target = new BoundaryBigMachine(root);
        try
        {
            var original = target.BoundarySequentialMachine.GetOrCreate(99);
            await source.BoundarySequentialMachine.GetOrCreate(1).Command.CorruptIdentifier(2);
            var data = TinyhandSerializer.Serialize(source);
            Assert.Throws<TinyhandException>(() => TinyhandSerializer.DeserializeObject(data, ref target!));
            Assert.Same(original, target.BoundarySequentialMachine.PeekFirst());
            Assert.Equal(new[] { 99 }, target.BoundarySequentialMachine.GetIdentifiers());
        }
        finally
        {
            await Stop(root);
        }
    }

    [Fact]
    public async Task HandwrittenMachinesResolveTheirControl()
    {
        var root = new ExecutionRoot();
        var machines = new BoundaryBigMachine(root);
        try
        {
            MachineRegistry.Register(new(typeof(HandwrittenMachine), static () => new HandwrittenMachine(), false, null, 0));
            MachineRegistry.Register(new(typeof(HandwrittenIdentifiedMachine), static () => new HandwrittenIdentifiedMachine(), false, typeof(int), 0));
            var controls = new List<MachineControl?>();
            machines.ManualControl.GetOrCreate<HandwrittenMachine>(controls);
            machines.ManualControl.GetOrCreate<HandwrittenIdentifiedMachine>(controls);

            // The manual control does not manage identifiers.
            Assert.Equal(new MachineControl?[] { machines.ManualControl, null }, controls);
            Assert.Same(MachineInformation.Default, machines.ManualControl.MachineInformation);
        }
        finally
        {
            await Stop(root);
        }
    }

    [Fact]
    public async Task MachinesFromReferencedAssembliesAreRegistered()
    {
        var root = new ExecutionRoot();
        var machines = new ExternalBigMachine(root);
        try
        {
            var handle = machines.Machine1.GetOrCreate();
            Assert.Equal(TimeSpan.FromSeconds(1), handle.GetDefaultInterval());
            Assert.True(handle.Terminate());
        }
        finally
        {
            await Stop(root);
        }
    }

    [Fact]
    public void RegistryRejectsAMachineThatTheServiceProviderCannotCreate()
        => Assert.Throws<InvalidOperationException>(() => MachineRegistry.CreateMachine<ReusedServiceMachine>());

    [Fact]
    public void CommandResultsPreserveTheirValues()
    {
        var failure = new CommandResult<int>(CommandStatus.Failure, 1);
        Assert.Equal((CommandStatus.Failure, 1), (failure.Status, failure.Response));

        var success = new IdentifierAndCommandResult<string, int>("a", 2);
        Assert.Equal(("a", CommandStatus.Success, 2), (success.Identifier, success.Result.Status, success.Result.Response));
    }

    private static bool Replay(IStructuralObject target, byte[] bytes)
    {
        var reader = new TinyhandReader(bytes);
        return target.ProcessJournalRecord(ref reader);
    }

    private static void ReplayAll(IStructuralObject target, BoundaryJournal journal)
        => Assert.All(journal.Records, x => Assert.True(Replay(target, x)));

    private static async Task Stop(ExecutionRoot root)
    {
        root.RequestTermination();
        await root.WaitForTerminationAsync(TimeSpan.FromSeconds(5));
    }

    private sealed class BoundaryJournal : IStructuralObject, IStructuralRoot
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
            this.Records.Add(writer.FlushAndGetArray());
            writer.Dispose();
            return (ulong)this.Records.Count;
        }

        public void AddToSaveQueue(int delaySeconds = 0) { }
    }

    private sealed class HandwrittenMachine : Machine
    {
        protected override void OnCreate(object? createParameter) => ((List<MachineControl?>)createParameter!).Add(this.MachineControl);
    }

    private sealed class HandwrittenIdentifiedMachine : Machine<int>
    {
        protected override void OnCreate(object? createParameter) => ((List<MachineControl?>)createParameter!).Add(this.MachineControl);
    }
}

[BigMachineObject]
[AddMachine<BoundarySingleMachine>]
[AddMachine<BoundaryUnorderedMachine>]
[AddMachine<BoundarySequentialMachine>]
public partial class BoundaryBigMachine;

[BigMachineObject]
[AddMachine<ExternalMachine.Machine1>]
public partial class ExternalBigMachine;

public static class BoundaryState
{
    public static List<int> Starts { get; } = new();
}

[TinyhandObject(Structural = true)]
[MachineObject]
public partial class BoundarySingleMachine : Machine;

[TinyhandObject(Structural = true)]
[MachineObject]
public partial class BoundaryUnorderedMachine : Machine<int>
{
    protected override void OnStart() => BoundaryState.Starts.Add(this.Identifier);
}

[TinyhandObject(Structural = true)]
[MachineObject(Control = MachineControlKind.Sequential)]
public partial class BoundarySequentialMachine : Machine<int>
{
    protected override void OnStart() => BoundaryState.Starts.Add(this.Identifier);

    [CommandMethod]
    protected CommandStatus CorruptIdentifier(int identifier)
    {
        this.__identifier__ = identifier;
        return CommandStatus.Success;
    }
}

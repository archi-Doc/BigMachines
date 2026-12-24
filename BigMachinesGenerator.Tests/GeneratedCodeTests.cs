using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Xunit;
using static BigMachinesGenerator.Tests.GeneratorTestHelper;

namespace BigMachinesGenerator.Tests;

public class GeneratedCodeTests
{
    [Fact]
    public void CommandGuardsAvoidBoxingAndRecognizeCombinedFlags()
    {
        var result = Generate("""
            using BigMachines;

            [MachineObject]
            public partial class FlagMachine : Machine
            {
                public int Calls;

                public void SetFlags(OperationalFlags flags) => this.__operationalState__ = flags;

                [CommandMethod(WithLock = false)]
                protected CommandStatus Status()
                {
                    this.Calls++;
                    return CommandStatus.Success;
                }

                [CommandMethod(WithLock = false)]
                protected CommandResult<int> Result()
                {
                    this.Calls++;
                    return new(123);
                }
            }

            public static class Check
            {
                public static bool Run()
                {
                    var machine = new FlagMachine();
                    var commands = ((FlagMachine.Handle)machine.HandleInstance).Command;
                    commands.Status().GetAwaiter().GetResult();
                    var before = System.GC.GetAllocatedBytesForCurrentThread();
                    for (var i = 0; i < 32; i++) commands.Status().GetAwaiter().GetResult();
                    var allocated = System.GC.GetAllocatedBytesForCurrentThread() - before;

                    machine.SetFlags(OperationalFlags.Paused | OperationalFlags.Terminated);
                    var status = commands.Status().GetAwaiter().GetResult();
                    var response = commands.Result().GetAwaiter().GetResult();
                    return allocated == 0 && machine.Calls == 33 && status == CommandStatus.Terminated &&
                        response.Status == CommandStatus.Terminated && response.Response == 0;
                }
            }
            """);

        AssertCompiles(result.Compilation);
        Assert.DoesNotContain("HasFlag", GetGeneratedText(result.Driver));
        Assert.True(Evaluate(result.Compilation));
    }

    [Fact]
    public void NullableCommandResponsesAndBroadcastsPreserveTheirAnnotations()
    {
        var result = Generate("""
            #nullable enable
            using BigMachines;
            using System.Collections.Generic;
            using System.Threading.Tasks;

            [MachineObject]
            public partial class Item : Machine<int>
            {
                [CommandMethod(GenerateAllCommand = true)]
                protected CommandResult<string?> NullableResponse() => new((string?)null);

                [CommandMethod(GenerateAllCommand = true)]
                protected CommandResult<string> Response() => new("value");

                [CommandMethod(GenerateAllCommand = true)]
                protected Task<CommandResult<List<string?>?>> NestedNullableResponse()
                    => Task.FromResult(new CommandResult<List<string?>?>(null));
            }
            """);

        AssertCompiles(result.Compilation);
        Assert.DoesNotContain(result.Compilation.GetDiagnostics(TestContext.Current.CancellationToken), x => x.Id.StartsWith("CS86", StringComparison.Ordinal));
        var command = result.Compilation.GetTypeByMetadataName("Item+Handle+CommandList")!;
        var response = (INamedTypeSymbol)((INamedTypeSymbol)((IMethodSymbol)command.GetMembers("NullableResponse")[0]).ReturnType).TypeArguments[0];
        Assert.Equal(NullableAnnotation.Annotated, response.TypeArguments[0].NullableAnnotation);
    }

    [Fact]
    public void ReservedControlAccessorReportsAClearDiagnostic()
    {
        var result = Generate("using BigMachines; [BigMachineObject] public partial class Root { public void GetControlsCore() {} }");

        Assert.Contains(result.Driver.GetRunResult().Diagnostics, x => x.Id == "BMG004" && x.GetMessage().Contains("GetControlsCore", StringComparison.Ordinal));
        Assert.Empty(result.Driver.GetRunResult().GeneratedTrees);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void KeywordMethodsAndGeneratedLocalNamesCompile(bool withLock)
    {
        var result = Generate($$"""
            using BigMachines;
            using System.Threading.Tasks;

            [BigMachineObject]
            [AddMachine<Item>]
            public partial class Root;

            [MachineObject]
            public partial class Item : Machine<int>
            {
                [StateMethod(0)]
                protected StateResult @default(StateParameter parameter) => StateResult.Continue;
                private bool defaultCanEnter() => true;
                private bool defaultCanExit() => true;

                [StateMethod(1)]
                protected Task<StateResult> @return(StateParameter parameter) => Task.FromResult(StateResult.Terminate);

                [CommandMethod(GenerateAllCommand = true, WithLock = {{withLock.ToString().ToLowerInvariant()}})]
                protected CommandStatus @event(int __exception__, int __locked__, int __control__, int __handles__, int __results__, int __i__, int __gen_bm_command__001, int __gen_bm_command__002, int @class)
                    => CommandStatus.Success;

                [CommandMethod(GenerateAllCommand = true, WithLock = {{withLock.ToString().ToLowerInvariant()}})]
                protected Task<CommandResult<int>> @switch(int __gen_bm_command__001, int __gen_bm_command__003)
                    => Task.FromResult(new CommandResult<int>(1));
            }
            """);

        AssertCompiles(result.Compilation);
    }

    [Theory]
    [InlineData("[StateMethod(0)] protected static StateResult Initial(StateParameter parameter) => StateResult.Continue;", "BMG006")]
    [InlineData("[StateMethod(0)] protected StateResult Initial<T>(StateParameter parameter) => StateResult.Continue;", "BMG006")]
    [InlineData("[StateMethod(0)] protected StateResult Initial(ref StateParameter parameter) => StateResult.Continue;", "BMG006")]
    [InlineData("[CommandMethod] protected static CommandStatus Call() => CommandStatus.Success;", "BMG014")]
    [InlineData("[CommandMethod] protected CommandStatus Call<T>() => CommandStatus.Success;", "BMG014")]
    [InlineData("[CommandMethod] protected CommandStatus Call(ref int value) => CommandStatus.Success;", "BMG014")]
    [InlineData("[CommandMethod] protected CommandStatus Call(System.Span<int> value) => CommandStatus.Success;", "BMG014")]
    [InlineData("[CommandMethod] protected int Call() => 0;", "BMG014")]
    public void UnsupportedMethodsReportGeneratorDiagnostics(string method, string diagnosticId)
    {
        var result = Generate("using BigMachines; [MachineObject] public partial class Item : Machine { " + method + " }");

        Assert.Contains(result.Driver.GetRunResult().Diagnostics, x => x.Id == diagnosticId && x.Severity == DiagnosticSeverity.Error);
        Assert.Empty(result.Driver.GetRunResult().GeneratedTrees);
    }

    [Theory]
    [InlineData("BMG001", "'Item' must be a partial class", "[MachineObject] public class Item : Machine;")]
    [InlineData("BMG001", "'Root' must be a partial class", "[BigMachineObject] public class Root;")]
    [InlineData("BMG002", "'Outer'", "public class Outer { [MachineObject] public partial class Item : Machine; }")]
    [InlineData("BMG004", "'State'", "[MachineObject] public partial class Item : Machine { public int State; }")]
    [InlineData("BMG005", "'Item' must be derived from Machine", "[MachineObject] public partial class Item;")]
    [InlineData("BMG009", "must be unique", "[MachineObject] public partial class Item : Machine { [StateMethod(0)] protected StateResult A(StateParameter p) => default; [StateMethod(0)] protected StateResult B(StateParameter p) => default; }")]
    [InlineData("BMG010", "id of 0", "[MachineObject] public partial class Item : Machine { [StateMethod(1)] protected StateResult A(StateParameter p) => default; }")]
    [InlineData("BMG010", "id of 0", "[MachineObject] public partial class Item : Machine { [StateMethod] protected StateResult Named(StateParameter p) => default; }")]
    [InlineData("BMG012", "'Key'", "public class Key; [MachineObject] public partial class Item : Machine<Key>;")]
    [InlineData("BMG016", "'Item'", "[BigMachineObject] [AddMachine<A.Item>] [AddMachine<B.Item>] public partial class Root; namespace A { [MachineObject] public partial class Item : Machine; } namespace B { [MachineObject] public partial class Item : Machine; }")]
    [InlineData("BMG017", "UseServiceProvider", "[MachineObject] public partial class Item : Machine { public Item(int value) { } }")]
    [InlineData("BMG018", "private", "public partial class Outer { [MachineObject] private partial class Item : Machine; }")]
    [InlineData("BMG019", "top level", "public partial class Outer { [BigMachineObject] public partial class Root; }")]
    [InlineData("BMG020", "explicitly defined", "[BigMachineObject] public partial class Root { public Root() { } }")]
    public void InvalidDeclarationsReportGeneratorDiagnostics(string diagnosticId, string message, string declaration)
    {
        var result = Generate("using BigMachines; " + declaration);

        var diagnostics = result.Driver.GetRunResult().Diagnostics.Where(x => x.Id == diagnosticId).ToArray();
        Assert.NotEmpty(diagnostics);
        Assert.All(diagnostics, x =>
        {
            Assert.Equal(DiagnosticSeverity.Error, x.Severity);
            Assert.Contains(message, x.GetMessage(), StringComparison.Ordinal);
            Assert.DoesNotContain("{0}", x.GetMessage(), StringComparison.Ordinal);
        });
        Assert.Empty(result.Driver.GetRunResult().GeneratedTrees);
    }

    [Theory]
    [InlineData("Unordered")]
    [InlineData("Sequential")]
    public void IdentifiedControlsWithoutAnIdentifierFallBackToTheSingleControl(string control)
    {
        var result = Generate($$"""
            using BigMachines;
            [BigMachineObject]
            [AddMachine<Item>]
            public partial class Root;

            [MachineObject(Control = MachineControlKind.{{control}})]
            public partial class Item : Machine;
            """);

        AssertCompiles(result.Compilation);
        var diagnostic = Assert.Single(result.Driver.GetRunResult().Diagnostics);
        Assert.Equal(("BMG015", DiagnosticSeverity.Warning), (diagnostic.Id, diagnostic.Severity));
        Assert.StartsWith("Since the target machine", diagnostic.GetMessage(), StringComparison.Ordinal);
        Assert.Contains("SingleMachineControl<Item, Item.Handle> Item", GetGeneratedText(result.Driver), StringComparison.Ordinal);
    }

    [Fact]
    public void GenericDerivedNestedAndRenamedMachinesRun()
    {
        var result = Generate("""
            using System;
            using System.Linq;
            using System.Threading;
            using BigMachines;

            [BigMachineObject(IncludeAllMachines = true)]
            [AddMachine<GenericMachine<string>>]
            [AddMachine<Second.Worker>(Name = "Renamed")]
            public partial class ShapesRoot;

            [MachineObject]
            public partial class GenericMachine<TData> : Machine<int>
            {
                private TData data = default!;

                protected override void OnCreate(object createParameter) => this.data = (TData)createParameter;

                [CommandMethod]
                protected CommandResult<TData> GetData() => new(this.data);
            }

            [MachineObject]
            public partial class BaseMachine : Machine<int>
            {
                [StateMethod(0)]
                protected StateResult Initial(StateParameter parameter) => StateResult.Continue;

                [CommandMethod]
                protected CommandResult<string> GetName() => new(this.GetType().Name);
            }

            [MachineObject(Control = MachineControlKind.Sequential)]
            public partial class DerivedMachine : BaseMachine
            {
                protected new StateResult Initial(StateParameter parameter)
                {
                    this.ChangeState(State.Last);
                    return StateResult.Continue;
                }

                [StateMethod(1)]
                protected StateResult Last(StateParameter parameter) => StateResult.Terminate;
            }

            public partial class Outer
            {
                [MachineObject(CreateOnStart = true)]
                public partial class Nested : Machine;
            }

            namespace First
            {
                [MachineObject]
                public partial class Worker : Machine;
            }

            namespace Second
            {
                [MachineObject]
                public partial class Worker : Machine;
            }

            public static class Check
            {
                public static bool Run()
                {
                    using var executionRoot = new Arc.Threading.ExecutionRoot();
                    var root = new ShapesRoot(executionRoot);
                    if (root.GetControls().Length != 7 ||
                        root.GenericMachine.GetOrCreate(1, "a").Command.GetData().GetAwaiter().GetResult().Response != "a" ||
                        root.BaseMachine.GetOrCreate(1).Command.GetName().GetAwaiter().GetResult().Response != "BaseMachine")
                    {
                        return false;
                    }

                    var derived = root.DerivedMachine.GetOrCreate(1);
                    derived.RunAsync().GetAwaiter().GetResult();
                    if (derived.Command.GetName().GetAwaiter().GetResult().Response != "DerivedMachine" ||
                        !derived.TryGetState(out var state) || state != DerivedMachine.State.Last)
                    {
                        return false;
                    }

                    derived.RunAsync().GetAwaiter().GetResult();
                    First.Worker.Handle first = root.Worker.GetOrCreate();
                    Second.Worker.Handle second = root.Renamed.GetOrCreate();
                    if (!derived.IsTerminated || first.IsTerminated || second.IsTerminated || root.Nested.Count != 0)
                    {
                        return false;
                    }

                    root.Start();
                    var created = SpinWait.SpinUntil(() => root.Nested.Count == 1, 3_000);
                    executionRoot.RequestTermination();
                    return created && executionRoot.WaitForTerminationAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                }
            }
            """);

        AssertCompiles(result.Compilation);
        Assert.Empty(result.Driver.GetRunResult().Diagnostics);
        Assert.True(Evaluate(result.Compilation));
    }

    [Fact]
    public void GuardsAreEmittedOnlyForStatesThatDefineThem()
    {
        var result = Generate("""
            using BigMachines;
            [MachineObject]
            public partial class Item : Machine
            {
                [StateMethod(0)]
                protected StateResult First(StateParameter parameter) => StateResult.Continue;

                [StateMethod(1)]
                protected StateResult Second(StateParameter parameter) => StateResult.Continue;

                public ChangeStateResult Change(State state) => this.ChangeState(state);
            }

            public static class Check
            {
                public static bool Run()
                {
                    var machine = new Item();
                    return machine.Change((Item.State)2) == ChangeStateResult.UnableToEnter &&
                        machine.Change(Item.State.Second) == ChangeStateResult.Success &&
                        machine.Change(Item.State.First) == ChangeStateResult.Success;
                }
            }
            """);

        AssertCompiles(result.Compilation);
        Assert.DoesNotContain("canExit", GetGeneratedText(result.Driver), StringComparison.Ordinal);
        Assert.True(Evaluate(result.Compilation));
    }

    [Fact]
    public void SynchronousStatesUseSharedCompletedTasks()
    {
        var result = Generate("""
            using BigMachines;
            [MachineObject]
            public partial class Item : Machine
            {
                [StateMethod(0)]
                protected StateResult Initial(StateParameter parameter) => StateResult.Terminate;

                public System.Threading.Tasks.Task<StateResult> Invoke() => this.__InternalRun__(default);

                public void SetInvalidState() => this.__machineState__ = 123;
            }

            public static class Check
            {
                public static bool Run()
                {
                    var machine = new Item();
                    var result = machine.Invoke();
                    machine.SetInvalidState();
                    return result.Result == StateResult.Terminate && object.ReferenceEquals(result, machine.Invoke());
                }
            }
            """);

        AssertCompiles(result.Compilation);
        Assert.True(Evaluate(result.Compilation));
    }

    [Fact]
    public void RootKeepsPublicSnapshotAndProvidesAllocationFreeInternalAccess()
    {
        var result = Generate("""
            using BigMachines;
            [BigMachineObject]
            [BigMachinesGeneratorOption(UseModuleInitializer = false)]
            public partial class Root
            {
                public bool CheckControls()
                {
                    var snapshot = this.GetControls();
                    snapshot[0] = null!;
                    return this.GetControls()[0] == this.ManualControl &&
                        object.ReferenceEquals(this.GetControlsCore(), this.GetControlsCore());
                }
            }

            public static class Check
            {
                public static bool Run()
                {
                    using var executionRoot = new Arc.Threading.ExecutionRoot();
                    return new Root(executionRoot).CheckControls();
                }
            }
            """);

        AssertCompiles(result.Compilation);
        Assert.True(Evaluate(result.Compilation));
    }

    [Fact]
    public void EmptyBroadcastReusesTheEmptyResultArray()
    {
        var result = Generate("""
            using BigMachines;
            [BigMachineObject]
            [AddMachine<Item>]
            public partial class Root;

            [MachineObject]
            public partial class Item : Machine<int>
            {
                [CommandMethod(GenerateAllCommand = true)]
                protected CommandStatus Ping() => CommandStatus.Success;
            }

            public static class Check
            {
                public static bool Run()
                {
                    using var executionRoot = new Arc.Threading.ExecutionRoot();
                    var root = new Root(executionRoot);
                    var first = root.Item.AllPing().GetAwaiter().GetResult();
                    var second = root.Item.AllPing().GetAwaiter().GetResult();
                    return first.Length == 0 && object.ReferenceEquals(first, second);
                }
            }
            """);

        AssertCompiles(result.Compilation);
        Assert.True(Evaluate(result.Compilation));
    }
}

// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using BigMachines.Control;
using Tinyhand;

namespace BigMachines;

/// <summary>
/// Specifies the control that manages the instances of a machine type. Set it with <see cref="MachineObjectAttribute.Control"/>.
/// </summary>
public enum MachineControlKind
{
    /// <summary>
    /// Uses <see cref="Single"/> for a machine derived from <see cref="Machine"/>, and <see cref="Unordered"/> for a machine derived from <see cref="Machine{TIdentifier}"/>.
    /// </summary>
    Default,

    /// <summary>
    /// Manages at most one instance (<see cref="SingleMachineControl{TMachine, THandle}"/>).
    /// </summary>
    /// <remarks>The machine must derive from <see cref="Machine"/>. A machine derived from <see cref="Machine{TIdentifier}"/> does not compile with this control.</remarks>
    Single,

    /// <summary>
    /// Manages one instance per identifier (<see cref="UnorderedMachineControl{TIdentifier, TMachine, THandle}"/>). The machines run independently of each other.
    /// </summary>
    /// <remarks>The machine must derive from <see cref="Machine{TIdentifier}"/>. Otherwise, <see cref="Single"/> is used and the compiler reports warning BMG015.</remarks>
    Unordered,

    /// <summary>
    /// Manages one instance per identifier in a queue (<see cref="SequentialMachineControl{TIdentifier, TMachine, THandle}"/>) that is processed in creation order.
    /// </summary>
    /// <remarks>
    /// The machine must derive from <see cref="Machine{TIdentifier}"/>. Otherwise, <see cref="Single"/> is used and the compiler reports warning BMG015.
    /// <see cref="MachineObjectAttribute.WorkerCount"/> selects whether the timer of the root or dedicated workers process the queue.
    /// </remarks>
    Sequential,
}

/// <summary>
/// Marks a partial class as a big-machine root: the object that owns the controls, the timer, and the machines of an application.
/// </summary>
/// <remarks>
/// <para>
/// The source generator derives the class from <see cref="BigMachineBase"/> and adds a constructor with one <c>Arc.Threading.ExecutionRoot</c> parameter and one control property per machine type.
/// The property has the name of the machine class, for example <c>machines.CounterMachine</c>.
/// </para>
/// <para>
/// Declare the class as <c>public partial</c>, at the top level and without type parameters. Do not declare another base class, a parameterless constructor, or an <c>OnStart</c> method.
/// Select the machine types with <see cref="AddMachineAttribute{TMachine}"/> or <see cref="IncludeAllMachines"/>.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// [BigMachineObject]
/// [AddMachine&lt;CounterMachine&gt;]
/// public partial class AppMachines;
///
/// var root = new ExecutionRoot();
/// var machines = new AppMachines(root);
/// machines.Start();
/// var counter = machines.CounterMachine.GetOrCreate(42);
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = true)]
public sealed class BigMachineObjectAttribute : Attribute
{
    /// <summary>
    /// Initializes a new instance of the <see cref="BigMachineObjectAttribute"/> class.
    /// </summary>
    public BigMachineObjectAttribute()
    {
    }

    /// <summary>
    /// Gets or sets a value indicating whether the root includes all machine types of the current project. The default is <see langword="false"/>.
    /// </summary>
    /// <remarks>
    /// Machines marked with <see cref="MachineObjectAttribute.ExcludeFromIncludeAllMachines"/> are skipped.
    /// Generic machines and machines of referenced assemblies always need an explicit <see cref="AddMachineAttribute{TMachine}"/>.
    /// </remarks>
    public bool IncludeAllMachines { get; set; } = false;

    /// <summary>
    /// Gets or sets a value indicating whether circular commands are detected. Reserved: it currently has no effect.
    /// </summary>
    public bool EnableRecursiveDetection { get; set; } = false;
}

/// <summary>
/// Adds the control of a machine type to a class marked with <see cref="BigMachineObjectAttribute"/>.
/// </summary>
/// <typeparam name="TMachine">The machine type. It can be a closed generic type, such as <c>CacheMachine&lt;string&gt;</c>, or a type of a referenced assembly.</typeparam>
/// <remarks>
/// Apply the attribute once for each machine type.
/// <typeparamref name="TMachine"/> itself must be marked with <see cref="MachineObjectAttribute"/>. Otherwise it is ignored without a diagnostic, and the root has no property for it.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class AddMachineAttribute<TMachine> : Attribute
    where TMachine : Machine
{
    /// <summary>
    /// Initializes a new instance of the <see cref="AddMachineAttribute{TMachine}"/> class.
    /// </summary>
    public AddMachineAttribute()
    {
    }

    /// <summary>
    /// Gets or sets the name of the generated control property. The default is an empty string, which uses the name of the machine class without type arguments.
    /// </summary>
    /// <remarks>Set a name if two machine classes have the same name (error BMG016). Persisted data does not depend on this name.</remarks>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether the machines of this control are excluded from the serialized data and journals of the root. The default is <see langword="false"/>.
    /// </summary>
    /// <remarks>Machines without <see cref="TinyhandObjectAttribute"/> are never persisted, regardless of this value.</remarks>
    public bool NonPersistent { get; set; }
}

/// <summary>
/// Marks a partial class derived from <see cref="Machine"/> or <see cref="Machine{TIdentifier}"/> as a machine, and configures how its instances are created and managed.
/// </summary>
/// <remarks>
/// <para>
/// The source generator adds a nested <c>State</c> enum with one member per state method, a nested <c>Handle</c> class with a <c>Command</c> property for the command methods, and the protected methods <c>ChangeState</c> and <c>GetState</c>.
/// </para>
/// <para>
/// The class must be <c>partial</c>, not abstract, and not private; its containing types must be <c>partial</c> too. It needs a parameterless constructor unless <see cref="UseServiceProvider"/> is set.
/// Every concrete machine class needs its own attribute, even if its base class has one.
/// </para>
/// <para>
/// To use the machine, add it to a root with <see cref="AddMachineAttribute{TMachine}"/> or <see cref="BigMachineObjectAttribute.IncludeAllMachines"/>, or create it with <see cref="BigMachineBase.ManualControl"/>.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// [MachineObject]
/// public partial class CounterMachine : Machine&lt;int&gt;
/// {
///     private int count;
///
///     public CounterMachine()
///     {
///         this.DefaultInterval = TimeSpan.FromSeconds(1); // Run every second.
///     }
///
///     [StateMethod(0)] // The initial state.
///     protected StateResult Counting(StateParameter parameter)
///         =&gt; ++this.count &lt; 10 ? StateResult.Continue : StateResult.Terminate;
///
///     [CommandMethod] // var result = await handle.Command.GetCount();
///     protected CommandResult&lt;int&gt; GetCount()
///         =&gt; new(this.count);
/// }
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = true)]
public sealed class MachineObjectAttribute : Attribute
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MachineObjectAttribute"/> class.
    /// </summary>
    public MachineObjectAttribute()
    {
    }

    /// <summary>
    /// Gets or sets the control that manages the instances. The default is <see cref="MachineControlKind.Default"/>.
    /// </summary>
    public MachineControlKind Control { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether <see cref="TinyhandSerializer.ServiceProvider"/> creates the instances, which enables constructor injection. The default is <see langword="false"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Register the machine as a transient service, and set <see cref="TinyhandSerializer.ServiceProvider"/> before creating machines.
    /// Each creation needs a new instance; a provider that returns the same instance again causes an <see cref="InvalidOperationException"/>.
    /// </para>
    /// <para>
    /// If the machine has <see cref="TinyhandObjectAttribute"/>, set <c>UseServiceProvider = true</c> on that attribute. It applies to both creation and deserialization.
    /// With this property alone, machines are deserialized without their services.
    /// </para>
    /// </remarks>
    public bool UseServiceProvider { get; set; } = false;

    /// <summary>
    /// Gets or sets a value indicating whether <see cref="BigMachineBase.Start"/> creates the machine if it does not exist. The default is <see langword="false"/>.
    /// </summary>
    /// <remarks>This applies only to <see cref="MachineControlKind.Single"/> controls. Other controls ignore it.</remarks>
    public bool CreateOnStart { get; set; } = false;

    /// <summary>
    /// Gets or sets the number of dedicated workers of a <see cref="MachineControlKind.Sequential"/> control. The default is zero. Other controls ignore it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Zero: the timer of the root runs only the first machine of the queue, when its schedule is due. The next machine follows after the first one has terminated.
    /// </para>
    /// <para>
    /// One or more: each worker takes the first machine that is neither running nor paused and runs it immediately, regardless of its schedule.
    /// A machine that returns <see cref="StateResult.Continue"/> is run again at once, so a single worker completes the machines one after another in creation order.
    /// </para>
    /// </remarks>
    public int WorkerCount { get; set; } = 0;

    /// <summary>
    /// Gets or sets a value indicating whether <see cref="BigMachineObjectAttribute.IncludeAllMachines"/> skips this machine. The default is <see langword="false"/>.
    /// </summary>
    /// <remarks>The machine can still be added with <see cref="AddMachineAttribute{TMachine}"/> or created with <see cref="BigMachineBase.ManualControl"/>.</remarks>
    public bool ExcludeFromIncludeAllMachines { get; set; } = false;
}

#pragma warning disable SA1629

/// <summary>
/// Marks a method of a machine as the handler of one state. The method name becomes a member of the generated <c>State</c> enum.
/// </summary>
/// <remarks>
/// <para>
/// The method must be a non-generic instance method with one <see cref="StateParameter"/> parameter that returns <see cref="StateResult"/> or <c>Task&lt;StateResult&gt;</c>. It can have any accessibility.
/// </para>
/// <para>
/// Each run of a machine calls the method of its current state. It holds the lock of the machine (<see cref="Machine.Semaphore"/>), so it never overlaps another state method or locked command of the same machine.
/// If it throws, the machine terminates and the exception is passed to the exception handler of the root.
/// </para>
/// <para>
/// Optional methods named <c>{State}CanExit</c> and <c>{State}CanEnter</c>, without parameters and returning <see cref="bool"/>, can reject a state change.
/// <c>CanExit</c> of the current state is called first, and then <c>CanEnter</c> of the new state. <c>GetState</c> still returns the current state in both.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// [StateMethod(0)]
/// protected StateResult Waiting(StateParameter parameter)
/// {
///     this.ChangeState(State.Working); // The next run calls Working.
///     return StateResult.Continue;
/// }
///
/// [StateMethod(1)]
/// protected async Task&lt;StateResult&gt; Working(StateParameter parameter)
/// {
///     await Task.Delay(100);
///     return StateResult.Terminate;
/// }
/// </code>
/// </example>
#pragma warning restore SA1629
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class StateMethodAttribute : Attribute
{
    /// <summary>
    /// Initializes a new instance of the <see cref="StateMethodAttribute"/> class.
    /// </summary>
    /// <param name="stateId">The unique number of the state. One state must have number 0, the initial state. If omitted, a hash of the method name is used.</param>
    /// <remarks>
    /// Specify the number if the machine is persisted. A hash changes when the method is renamed, and a restored machine with an unknown state terminates when it runs.
    /// </remarks>
    public StateMethodAttribute(uint stateId = uint.MaxValue)
    {
        this.StateId = stateId;
    }

    /// <summary>
    /// Gets the number of the state, or <see cref="uint.MaxValue"/> if a hash of the method name is used.
    /// </summary>
    public uint StateId { get; }
}

#pragma warning disable SA1629
/// <summary>
/// Marks a method of a machine as a command. It is called through the handle of the machine: <c>await handle.Command.MethodName(...)</c>.
/// </summary>
/// <remarks>
/// <para>
/// The method must be a non-generic instance method that returns <see cref="CommandStatus"/>, <see cref="CommandResult{TResponse}"/>, or a <c>Task&lt;T&gt;</c> of either. It can have any accessibility.
/// Parameters are passed by value and cannot be ref structs or pointers. The generated method does not have the default values, <c>params</c> modifier, or tuple element names of the original.
/// </para>
/// <para>
/// The generated method returns <see cref="CommandStatus.Terminated"/> without calling the command if the machine is terminated.
/// It returns <see cref="CommandStatus.Failure"/> if the command throws, and the exception is passed to the exception handler of the root.
/// </para>
/// <para>
/// Commands are independent of the state and the schedule of the machine. They also work while the machine is paused and before the root is started.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// [CommandMethod]
/// protected CommandResult&lt;int&gt; Add(int value)
///     =&gt; new(this.total += value);
///
/// var result = await handle.Command.Add(5);
/// if (result.Status == CommandStatus.Success)
/// {
///     Console.WriteLine(result.Response);
/// }
/// </code>
/// </example>
#pragma warning restore SA1629
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class CommandMethodAttribute : Attribute
{
    /// <summary>
    /// Initializes a new instance of the <see cref="CommandMethodAttribute"/> class.
    /// </summary>
    public CommandMethodAttribute()
    {
        // this.CommandId = commandId;
    }

    /*
    /// <summary>
    /// Gets the identifier for the command method.<br/>
    /// You can set a random number, but it needs to be unique.<br/>
    /// If you specify <see cref="uint.MaxValue"/>, the hash of the method name is used.
    /// </summary>
    public uint CommandId { get; }*/

    /// <summary>
    /// Gets or sets a value indicating whether the command holds the lock of the machine while it runs. The default is <see langword="true"/>.
    /// </summary>
    /// <remarks>
    /// A locked command waits for the running state method or locked command of the machine, and never overlaps one. Do not call it from a method that already holds the lock of the same machine, because that deadlocks.<br/>
    /// An unlocked command starts immediately and can overlap other methods of the machine, so it must synchronize its access to shared data.
    /// </remarks>
    public bool WithLock { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether to generate an extension method named <c>All{MethodName}</c> that runs the command on all machines of a control. The default is <see langword="false"/>.
    /// </summary>
    /// <remarks>
    /// The extension method takes a snapshot of the machines, awaits the command of one machine after another, and returns an array of <see cref="IdentifierAndCommandResult{TIdentifier}"/> or <see cref="IdentifierAndCommandResult{TIdentifier, TResponse}"/>.
    /// It is in the <c>BigMachines</c> namespace unless <see cref="BigMachinesGeneratorOptionAttribute.CustomNamespace"/> is set. It is not generated for <see cref="MachineControlKind.Single"/> controls.
    /// </remarks>
    public bool GenerateAllCommand { get; set; } = false;
}

/// <summary>
/// Represents the result of a state method, which decides whether the machine continues to exist.
/// </summary>
public enum StateResult
{
    /// <summary>
    /// Keeps the machine. It runs again according to its schedule, or immediately if a dedicated worker of a sequential control processes it.
    /// </summary>
    Continue,

    /// <summary>
    /// Terminates the machine: <see cref="Machine.OnTerminate"/> is called, the machine is removed from its control, and it is disposed if it implements <see cref="IDisposable"/>.
    /// </summary>
    Terminate,
}

/// <summary>
/// Represents the outcome of a command.
/// </summary>
public enum CommandStatus
{
    /// <summary>
    /// The command succeeded.
    /// </summary>
    Success,

    /// <summary>
    /// The command returned this value or threw an exception.
    /// </summary>
    Failure,

    /// <summary>
    /// The command was not executed because the machine is terminated.
    /// </summary>
    Terminated,
}

/// <summary>
/// Represents the outcome and the response of a command. Return it from a command method that has a return value.
/// </summary>
/// <typeparam name="TResponse">The type of the response.</typeparam>
public readonly struct CommandResult<TResponse>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="CommandResult{TResponse}"/> struct.
    /// </summary>
    /// <param name="status">The outcome of the command.</param>
    /// <param name="response">The response of the command.</param>
    public CommandResult(CommandStatus status, TResponse response)
    {
        this.Status = status;
        this.Response = response;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="CommandResult{TResponse}"/> struct with <see cref="CommandStatus.Success"/>.
    /// </summary>
    /// <param name="response">The response of the command.</param>
    public CommandResult(TResponse response)
    {
        this.Status = CommandStatus.Success;
        this.Response = response;
    }

    /// <summary>
    /// The outcome of the command. Check it before using <see cref="Response"/>.
    /// </summary>
    public readonly CommandStatus Status;

    /// <summary>
    /// Gets the response of the command. It is the default value if the machine is terminated or the command threw an exception.
    /// </summary>
    public TResponse Response { get; }
}

/// <summary>
/// Represents the outcome of a command for one machine. The generated <c>All{MethodName}</c> methods return it, see <see cref="CommandMethodAttribute.GenerateAllCommand"/>.
/// </summary>
/// <typeparam name="TIdentifier">The type of the machine identifier.</typeparam>
public readonly struct IdentifierAndCommandResult<TIdentifier>
    where TIdentifier : notnull
{
    /// <summary>
    /// Initializes a new instance of the <see cref="IdentifierAndCommandResult{TIdentifier}"/> struct.
    /// </summary>
    /// <param name="identifier">The identifier of the machine.</param>
    /// <param name="status">The outcome of the command.</param>
    public IdentifierAndCommandResult(TIdentifier identifier, CommandStatus status)
    {
        this.Identifier = identifier;
        this.Status = status;
    }

    /// <summary>
    /// The identifier of the machine.
    /// </summary>
    public readonly TIdentifier Identifier;

    /// <summary>
    /// The outcome of the command.
    /// </summary>
    public readonly CommandStatus Status;
}

/// <summary>
/// Represents the outcome and the response of a command for one machine. The generated <c>All{MethodName}</c> methods return it, see <see cref="CommandMethodAttribute.GenerateAllCommand"/>.
/// </summary>
/// <typeparam name="TIdentifier">The type of the machine identifier.</typeparam>
/// <typeparam name="TResponse">The type of the response.</typeparam>
public readonly struct IdentifierAndCommandResult<TIdentifier, TResponse>
    where TIdentifier : notnull
{
    /// <summary>
    /// Initializes a new instance of the <see cref="IdentifierAndCommandResult{TIdentifier, TResponse}"/> struct.
    /// </summary>
    /// <param name="identifier">The identifier of the machine.</param>
    /// <param name="result">The outcome and the response of the command.</param>
    public IdentifierAndCommandResult(TIdentifier identifier, CommandResult<TResponse> result)
    {
        this.Identifier = identifier;
        this.Result = result;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="IdentifierAndCommandResult{TIdentifier, TResponse}"/> struct with <see cref="CommandStatus.Success"/>.
    /// </summary>
    /// <param name="identifier">The identifier of the machine.</param>
    /// <param name="response">The response of the command.</param>
    public IdentifierAndCommandResult(TIdentifier identifier, TResponse response)
    {
        this.Identifier = identifier;
        this.Result = new(response);
    }

    /// <summary>
    /// The identifier of the machine.
    /// </summary>
    public readonly TIdentifier Identifier;

    /// <summary>
    /// The outcome and the response of the command.
    /// </summary>
    public readonly CommandResult<TResponse> Result;
}

/// <summary>
/// Represents the operational state of a machine. The value is 0 while the machine is idle.
/// </summary>
[Flags]
public enum OperationalFlags
{
    /// <summary>
    /// A state method is running. Commands do not set this flag.
    /// </summary>
    Running = 1,

    /// <summary>
    /// The machine is paused by <see cref="Machine.MachineHandle.Pause"/>. State methods do not run, but commands do.
    /// </summary>
    Paused = 2,

    /// <summary>
    /// The machine is terminated. This flag is never cleared.
    /// </summary>
    Terminated = 4,
}

/// <summary>
/// Represents what started a run of a machine.
/// </summary>
public enum RunType
{
    /// <summary>
    /// The default value. State methods do not receive it.
    /// </summary>
    NotRunning,

    /// <summary>
    /// The run was started by <see cref="Machine.MachineHandle.RunAsync"/>.
    /// </summary>
    Manual,

    /// <summary>
    /// The run was started by the timer of the root or by a dedicated worker of a sequential control.
    /// </summary>
    Timer,

    /// <summary>
    /// Reserved. It is currently not used.
    /// </summary>
    Continuous,
}

/// <summary>
/// Provides information about the current run to a state method.
/// </summary>
public struct StateParameter
{
    /*/// <summary>
    /// Initializes a new instance of the <see cref="StateParameter"/> struct.
    /// </summary>
    /// <param name="type">The execution trigger.</param>
    /// <param name="message">Message.</param>
    public StateParameter(RunType type, object? message)
    {
        this.RunType = type;
        this.Message = message;
    }*/

    /// <summary>
    /// Initializes a new instance of the <see cref="StateParameter"/> struct. The runtime creates it; applications only receive it.
    /// </summary>
    /// <param name="type">What started the run.</param>
    public StateParameter(RunType type)
    {
        this.RunType = type;
        // this.CancellationToken = calcellationToken;
        // this.Message = null;
    }

    /// <summary>
    /// Gets what started the run.
    /// </summary>
    public RunType RunType { get; }

    /*/// <summary>
    /// Gets a CancellationToken.
    /// </summary>
    public CancellationToken CancellationToken { get; }*/

    /*/// <summary>
    /// Gets a message.
    /// </summary>
    public object? Message { get; }*/
}

/// <summary>
/// Represents the outcome of a requested state change.
/// </summary>
public enum ChangeStateResult
{
    /// <summary>
    /// The state was changed, or the machine was already in the requested state.
    /// </summary>
    Success,

    /// <summary>
    /// The <c>{State}CanExit</c> method of the current state returned <see langword="false"/>. The state is unchanged.
    /// </summary>
    UnableToExit,

    /// <summary>
    /// The <c>{State}CanEnter</c> method of the requested state returned <see langword="false"/>, or the state does not exist. The state is unchanged.
    /// </summary>
    UnableToEnter,

    /// <summary>
    /// The machine is terminated.
    /// </summary>
    Terminated,
}

/// <summary>
/// Configures the source generator for the current project. Apply it to one class or struct, for example an empty internal class.
/// </summary>
/// <example>
/// <code>
/// [BigMachinesGeneratorOption(CustomNamespace = "MyApp.Generated")]
/// internal class GeneratorOptions;
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, AllowMultiple = false, Inherited = true)]
public sealed class BigMachinesGeneratorOptionAttribute : Attribute
{
    /// <summary>
    /// Gets or sets a value indicating whether a debugger is attached to the source generator. Reserved: it currently has no effect.
    /// </summary>
    public bool AttachDebugger { get; set; } = false;

    /// <summary>
    /// Gets or sets a value indicating whether the generated code is written to files instead of being added to the compilation. The default is <see langword="false"/>.
    /// </summary>
    /// <remarks>
    /// The files are written to a folder named <c>Generated</c> next to the source file that contains this attribute. If the folder does not exist, the code is added to the compilation as usual.
    /// To inspect the generated code without changing the compilation, set the MSBuild property <c>EmitCompilerGeneratedFiles</c> instead.
    /// </remarks>
    public bool GenerateToFile { get; set; } = false;

    /// <summary>
    /// Gets or sets the namespace of the generated <c>BigMachinesModule</c> and <c>AllCommandExtensions</c> classes. The default is <see langword="null"/>, which uses <c>BigMachines</c>.
    /// </summary>
    /// <remarks>
    /// The namespaces of machines and roots do not change.
    /// The module class is named <c>BigMachinesModule</c> in a custom namespace, and <c>BigMachinesModule_{AssemblyName}</c> otherwise.
    /// </remarks>
    public string? CustomNamespace { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the machine types of the project are registered automatically when its assembly is loaded. The default is <see langword="true"/>.
    /// </summary>
    /// <remarks>If <see langword="false"/>, call the <c>Initialize</c> method of the generated <c>BigMachinesModule</c> class before using machines or serialization.</remarks>
    public bool UseModuleInitializer { get; set; } = true;

    /// <summary>
    /// Initializes a new instance of the <see cref="BigMachinesGeneratorOptionAttribute"/> class.
    /// </summary>
    public BigMachinesGeneratorOptionAttribute()
    {
    }
}

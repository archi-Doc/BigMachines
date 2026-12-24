# BigMachines

A source-generated state-machine library for .NET 11.

[![NuGet](https://img.shields.io/nuget/v/BigMachines)](https://www.nuget.org/packages/BigMachines) [![Build and Test](https://github.com/archi-Doc/BigMachines/actions/workflows/test.yml/badge.svg)](https://github.com/archi-Doc/BigMachines/actions/workflows/test.yml)

Write a machine as a class and each of its states as a method. A source generator adds typed states, handles, and commands. The runtime creates the machines, runs them on their schedules, and can save and restore them.

- **Schedules**: run a machine periodically, after a delay, at a given time, on demand, or one after another in a queue.
- **Commands**: call a machine from any thread with typed, asynchronous methods.
- **Safe by default**: the state methods and commands of one machine never overlap. Different machines run in parallel.
- **Lifecycle**: callbacks for creation and termination, automatic termination, pause and resume, a stop that waits for running methods, and a central exception handler.
- **Persistence**: serialize machines with [Tinyhand](https://github.com/archi-Doc/Tinyhand), or keep them in files with [CrystalData](https://github.com/archi-Doc/CrystalData).
- **Dependency injection**, **generic machines**, and **Native AOT** are supported.



## Table of Contents

- [Requirements](#requirements)
- [Installation](#installation)
- [Quick Start](#quick-start)
- [Cheat sheet](#cheat-sheet)
- [Features](#features)
  - [Attributes](#attributes)
  - [Generated members](#generated-members)
  - [States](#states)
  - [Schedules](#schedules)
  - [Commands](#commands)
  - [Controls](#controls)
  - [Handles](#handles)
  - [Lifecycle](#lifecycle)
  - [Exceptions](#exceptions)
  - [Stopping](#stopping)
  - [Dependency injection](#dependency-injection)
  - [Serialization](#serialization)
  - [Persistence with CrystalData](#persistence-with-crystaldata)
  - [Generic, derived, and external machines](#generic-derived-and-external-machines)
  - [Native AOT](#native-aot)
- [Cautions](#cautions)
- [Supported declarations](#supported-declarations)
- [Diagnostics](#diagnostics)
- [Generator options](#generator-options)
- [Other information](#other-information)



## Requirements

- **.NET 11 or later**: the package contains a `net11.0` library.
- **A Roslyn 5.12 or later compiler**: the .NET 11 SDK (11.0.100 or later) or Visual Studio 2026 (18.12 or later). An older compiler skips the source generator with warning CS9057, and the generated members are then missing.



## Installation

```
dotnet add package BigMachines
```

The package includes the source generator. The packages it depends on, such as Arc.Threading and Tinyhand, are installed automatically.



## Quick Start

An application consists of four elements.

1. **Machine**: a `partial` class with `[MachineObject]` that derives from `Machine` (one instance) or `Machine<TIdentifier>` (one instance per identifier). Its `[StateMethod]` methods are the states, and its `[CommandMethod]` methods are called from outside.
2. **Root**: a `public partial` class with `[BigMachineObject]`. It owns the timer and has one property per machine type.
3. **Control**: the value of such a property. It creates, finds, and enumerates the machines of one type.
4. **Handle**: what a control returns for a machine. Code outside the machine uses the handle, never the machine object.

```csharp
using System;
using System.Threading.Tasks;
using Arc.Threading; // ExecutionRoot
using BigMachines;

namespace QuickStart;

[BigMachineObject] // The root.
[AddMachine<CounterMachine>] // Adds the property 'CounterMachine'.
public partial class AppMachines;

[MachineObject] // A machine with an int identifier.
public partial class CounterMachine : Machine<int>
{
    private int count;

    public CounterMachine()
    {
        this.DefaultInterval = TimeSpan.FromSeconds(1); // Run about every second.
    }

    [StateMethod(0)] // State 0 is the initial state.
    protected StateResult Initial(StateParameter parameter)
    {
        Console.WriteLine($"{this.Identifier}: Initial");
        this.ChangeState(State.Counting); // The next run calls Counting.
        return StateResult.Continue;
    }

    [StateMethod(1)]
    protected StateResult Counting(StateParameter parameter)
    {
        this.count++;
        Console.WriteLine($"{this.Identifier}: {this.count}");
        return this.count < 3 ? StateResult.Continue : StateResult.Terminate; // Terminate removes the machine.
    }

    [CommandMethod] // Called with handle.Command.Add(value).
    protected CommandResult<int> Add(int value)
    {
        this.count += value;
        return new(this.count);
    }
}

public static class Program
{
    public static async Task Main()
    {
        var root = new ExecutionRoot(); // Controls the lifetime of the application.
        var machines = new AppMachines(root);
        machines.Start(); // Starts the timer.

        var counter = machines.CounterMachine.GetOrCreate(42); // Creates the machine 42, and returns its handle.
        var result = await counter.Command.Add(1);
        Console.WriteLine($"Add: {result.Status}, {result.Response}");

        while (!counter.IsTerminated)
        {
            await Task.Delay(100);
        }

        await machines.StopAsync(); // Stops the timer, and waits for running methods.
    }
}
```

```
Add: Success, 1
42: Initial
42: 2
42: 3
```

Runnable samples: [QuickStart](https://github.com/archi-Doc/BigMachines/tree/main/QuickStart) and [Advanced](https://github.com/archi-Doc/BigMachines/tree/main/Advanced) (persistence, dependency injection, queues, and generic, derived, and external machines).



## Cheat sheet

Namespaces: `BigMachines` (machines, handles, attributes), `Arc.Threading` (`ExecutionRoot`), `Tinyhand` (serialization), and `BigMachines.Control` (the control classes; needed only to name their types).

Inside a machine, use the members of `this`.

```csharp
[MachineObject]
public partial class SampleMachine : Machine<int>, IDisposable
{
    public SampleMachine()
    {// Runs for new and restored machines. The identifier and the root are not available yet.
        this.DefaultInterval = TimeSpan.FromSeconds(1); // Periodic runs. Only the constructor can set it.
        this.TimeUntilRun = TimeSpan.FromSeconds(5); // Delays the first run. Without it, the first run is due at once.
        this.Lifespan = TimeSpan.FromHours(1); // Terminates automatically after this time.
    }

    protected override void OnCreate(object? createParameter)
    {// New machines only. Receives the parameter of GetOrCreate(identifier, createParameter).
    }

    protected override void OnStart()
    {// New and restored machines, before any state method or command.
    }

    [StateMethod(0)]
    protected async Task<StateResult> Initial(StateParameter parameter)
    {
        await Task.Delay(10, this.CancellationToken); // Canceled when the root is stopped.
        this.TimeUntilRun = TimeSpan.FromSeconds(10); // The delay of the next run only.
        var machines = (AppMachines)this.BigMachine; // The root. Use it to reach other machines.
        this.ChangeState(State.Second); // Or ChangeState(State.Second, rerun: true) to call Second right after this method.
        return StateResult.Continue; // Or StateResult.Terminate.
    }

    [StateMethod(1)]
    protected StateResult Second(StateParameter parameter)
        => StateResult.Continue;

    [CommandMethod]
    protected CommandStatus Stop()
    {
        this.Lifespan = TimeSpan.Zero; // Terminates the machine from a command.
        return CommandStatus.Success;
    }

    [CommandMethod(WithLock = false)] // Does not wait for, and can overlap, other methods of this machine.
    protected async Task<CommandResult<string>> Echo(string text)
    {
        await Task.Delay(10);
        return new(text);
    }

    protected override void OnTerminate()
    {// Called once when the machine terminates.
    }

    public void Dispose()
    {// Called after OnTerminate.
    }
}
```

Outside a machine, use the control and the handle. The settings of the root are in the interface `IBigMachine`, which the root implements explicitly, so cast the root to use them.

```csharp
var root = new ExecutionRoot();
var machines = new AppMachines(root);
((IBigMachine)machines).Core.TimeIntervalInMilliseconds = 100; // The polling interval of the timer. The default is 500.
((IBigMachine)machines).SetExceptionHandler(x => Console.WriteLine(x)); // Receives the exceptions of the machines.
machines.Start();

// Control
var handle = machines.SampleMachine.GetOrCreate(1); // Gets the machine, or creates it.
handle = machines.SampleMachine.GetOrCreate(2, "parameter"); // OnCreate of a new machine receives the parameter.
handle = machines.SampleMachine.CreateOrReplace(2); // Terminates the existing machine, and creates a new one.
var exists = machines.SampleMachine.TryGet(1, out var existing); // Does not create a machine.
int count = machines.SampleMachine.Count;
int[] identifiers = machines.SampleMachine.GetIdentifiers(); // A snapshot.
SampleMachine.Handle[] handles = machines.SampleMachine.GetHandles(); // A snapshot.
var door = machines.DoorMachine.GetOrCreate(); // Without an identifier. Also TryGet(out var handle) and CreateOrReplace().

// Handle
CommandResult<string> result = await handle.Command.Echo("Hello"); // Calls a command.
await handle.RunAsync(); // Runs the current state now, and waits until the state method ends.
handle.ChangeState(SampleMachine.State.Second); // The next run calls Second.
handle.TryGetState(out var state); // false if the machine is terminated.
handle.SetTimeUntilRun(TimeSpan.FromSeconds(5)); // Runs after five seconds. TimeSpan.MaxValue cancels.
handle.SetNextRunTime(DateTime.UtcNow.AddHours(1)); // Runs once at this UTC time. The default value cancels.
handle.SetLifespan(TimeSpan.FromMinutes(10)); // Terminates after ten minutes.
handle.Pause(); // Stops runs, but not commands.
handle.Resume();
handle.Terminate();
var isTerminated = handle.IsTerminated; // Also IsRunning, IsActive, and GetOperationalState().

// Stop
bool stopped = await machines.StopAsync(TimeSpan.FromSeconds(10)); // Waits for running methods. false: not finished in time.
```



## Features

### Attributes

```csharp
[BigMachineObject]
[AddMachine<SensorMachine>] // machines.SensorMachine
[AddMachine<LogMachine>(Name = "Log")] // machines.Log
public partial class PlantMachines;
```

| Attribute | Property | Default | Description |
| --- | --- | --- | --- |
| `[BigMachineObject]` | `IncludeAllMachines` | `false` | Adds all machines of the project, except generic ones. `[AddMachine]` can be used in addition. |
| `[AddMachine<TMachine>]` | `Name` | Class name | The name of the control property. |
| | `NonPersistent` | `false` | Excludes the machines from saved data. |
| `[MachineObject]` | `Control` | `Default` | How instances are managed, see [Controls](#controls). |
| | `WorkerCount` | `0` | The number of dedicated workers of a sequential control. |
| | `CreateOnStart` | `false` | `Start()` creates the machine if it does not exist. Only for `Single` controls. |
| | `UseServiceProvider` | `false` | Enables constructor injection, see [Dependency injection](#dependency-injection). |
| | `ExcludeFromIncludeAllMachines` | `false` | `IncludeAllMachines` skips this machine. |
| `[StateMethod(stateId)]` | | Hash of the method name | The number of the state. 0 is the initial state. |
| `[CommandMethod]` | `WithLock` | `true` | Whether the command waits for, and never overlaps, other methods of the machine. |
| | `GenerateAllCommand` | `false` | Generates a method that calls the command on all machines of a control. |



### Generated members

The source generator adds these members. Do not declare them yourself.

| Member | Description |
| --- | --- |
| `{Machine}.State` | An enum with one member per state method, such as `State.Counting`. |
| `{Machine}.Handle` | The handle class, with `Command`, `Identifier`, `TryGetState(out State)`, and `ChangeState(State)`. |
| `handle.Command.{Command}(...)` | One method per command method. It returns `Task<CommandStatus>` or `Task<CommandResult<TResponse>>`. |
| `ChangeState(State state, bool rerun = false)`, `GetState()` | Protected methods of the machine. |
| `{Root}(ExecutionRoot root)` | The constructor of the root. |
| `{Root}.{Machine}` | One control per machine type. |
| `{Control}.All{Command}(...)` | An extension method for each command with `GenerateAllCommand = true`. Not for `Single` controls. |



### States

A state method takes a `StateParameter` and returns `StateResult` or `Task<StateResult>`. Each run of the machine calls the method of the current state.

```csharp
[MachineObject]
public partial class DoorMachine : Machine
{
    private bool isLocked;

    [StateMethod(0)]
    protected StateResult Closed(StateParameter parameter)
    {
        ChangeStateResult result = this.ChangeState(State.Open); // Success, UnableToExit, UnableToEnter, or Terminated.
        Console.WriteLine($"{result}: {this.GetState()}");
        return StateResult.Continue;
    }

    protected bool ClosedCanExit() // Optional: {State}CanExit. Returning false rejects leaving the state.
        => !this.isLocked;

    [StateMethod(1)]
    protected StateResult Open(StateParameter parameter)
        => StateResult.Continue;

    protected bool OpenCanEnter() // Optional: {State}CanEnter. Returning false rejects entering the state.
        => true;

    [CommandMethod]
    protected CommandStatus SetLock(bool isLocked)
    {
        this.isLocked = isLocked;
        return CommandStatus.Success;
    }
}
```

- `StateResult.Continue` keeps the machine, and `StateResult.Terminate` removes it. An exception also terminates the machine.
- `ChangeState` selects the method of the **next** run. It can be called in state methods and locked commands, or with the handle. Changing to the current state returns `Success` and does nothing.
- With `rerun: true`, a state method makes the new state run immediately after itself. In a command, `rerun` has no effect.
- `CanExit` of the current state is called first, and then `CanEnter` of the new state. `GetState()` still returns the current state in both.
- Give each state an explicit number. If it is omitted, a hash of the method name is used, which changes when the method is renamed.
- `parameter.RunType` is `Timer` (timer or dedicated worker) or `Manual` (`RunAsync`).
- State methods are optional. A machine without them only processes commands, and terminates if it is run.



### Schedules

| Inside the machine | With the handle | Effect |
| --- | --- | --- |
| `DefaultInterval` (constructor) | | Runs periodically. |
| `TimeUntilRun` | `SetTimeUntilRun(TimeSpan)` | Runs after the delay. `Zero`: at the next timer pass. `MaxValue`: no run, which also stops periodic runs. |
| `NextRunTime` | `SetNextRunTime(DateTime)`, `SetNextRunTimeFromNow(TimeSpan)` | Runs once at the UTC time, in addition to the above. The default value cancels it. |
| | `RunAsync()` | Runs now. The schedule does not change. |
| `Lifespan` | `SetLifespan(TimeSpan)` | Terminates the machine after the time. `MaxValue`: no limit. |
| `TerminationTime` | `SetTerminationTime(DateTime)`, `SetTerminationTimeFromNow(TimeSpan)` | Terminates the machine at the UTC time. `MaxValue`: no limit. |

- **Without a schedule, a machine never runs by itself.** It waits for `RunAsync()` and commands.
- The timer checks the machines every 500 ms, so all times are rounded up to this interval. Change it with `((IBigMachine)machines).Core.TimeIntervalInMilliseconds`.
- With `DefaultInterval`, the first run is due at the first timer pass. To delay it, set `TimeUntilRun` in the constructor or `OnCreate`.
- `DefaultInterval` is the pause **between** runs: it begins when a run ends. A slow state method never overlaps itself.
- To use another delay once, set `TimeUntilRun` in the state method. It replaces `DefaultInterval` until the next run.
- `TimeUntilRun` does not count down while the machine is running or paused. `Lifespan` always does.



### Commands

A command method returns `CommandStatus`, `CommandResult<TResponse>`, or a `Task<T>` of either.

```csharp
[MachineObject]
public partial class AccountMachine : Machine<int>
{
    private int balance;

    [CommandMethod(GenerateAllCommand = true)]
    protected CommandResult<int> Deposit(int amount)
    {
        this.balance += amount;
        return new(this.balance); // Success and the response.
    }

    [CommandMethod]
    protected async Task<CommandResult<int>> Withdraw(int amount)
    {
        await Task.Delay(10);
        if (amount > this.balance)
        {
            return new(CommandStatus.Failure, this.balance);
        }

        this.balance -= amount;
        return new(this.balance);
    }
}
```

```csharp
var account = machines.AccountMachine.GetOrCreate(1);
var result = await account.Command.Deposit(100);
if (result.Status == CommandStatus.Success)
{
    Console.WriteLine(result.Response); // 100
}

// GenerateAllCommand: one machine after another.
IdentifierAndCommandResult<int, int>[] results = await machines.AccountMachine.AllDeposit(10);
Console.WriteLine($"{results[0].Identifier}: {results[0].Result.Response}"); // 1: 110
```

- Use commands to read or change the data of a machine from outside. The handle does not expose the machine object. Inside the machine, call the method directly, such as `this.Deposit(1)`.
- Always check the status: `Success`, `Failure` (returned or thrown by the command), or `Terminated` (the machine is terminated, and the command was not called).
- Commands do not depend on the state or the schedule. They also work while the machine is paused, before the root is started, and after it is stopped.
- A command waits until the running state method or locked command ends. Use `WithLock = false` to avoid this, and protect shared data yourself, for example with `using (this.Semaphore.EnterScope())`.
- The generated method does not have the default parameter values, `params`, or tuple element names of the original method.



### Controls

| `MachineControlKind` | Machine type | Behavior | Methods |
| --- | --- | --- | --- |
| `Single` | `Machine` (default) | At most one machine. | `TryGet`, `GetOrCreate`, `CreateOrReplace` |
| `Unordered` | `Machine<TIdentifier>` (default) | One machine per identifier. They run in parallel. | `TryGet`, `GetOrCreate`, `CreateOrReplace`, `GetIdentifiers`, `RunAllAsync` |
| `Sequential` | `Machine<TIdentifier>` | One machine per identifier, processed in creation order. | `Find`, `TryCreate`, `GetOrCreate`, `PeekFirst`, `GetIdentifiers`, `RunAllAsync` |

All controls have `Count`, `GetHandles()`, and `ContainsActiveMachine()`. `GetOrCreate` ignores the create parameter if the machine already exists. `Find` and `TryCreate` return `null` if the machine does not exist, or already exists, respectively.

**Sequential** controls are queues. A machine leaves the queue when it terminates.

```csharp
[MachineObject(Control = MachineControlKind.Sequential, WorkerCount = 1)]
public partial class JobMachine : Machine<int>
{
    private string path = string.Empty;

    protected override void OnCreate(object? createParameter)
        => this.path = (string)createParameter!;

    [StateMethod(0)]
    protected async Task<StateResult> Execute(StateParameter parameter)
    {
        await Task.Delay(100, this.CancellationToken); // The work of this job.
        Console.WriteLine($"Job {this.Identifier}: {this.path}");
        return StateResult.Terminate; // The next job starts.
    }
}
```

```csharp
machines.JobMachine.TryCreate(1, "a.txt");
machines.JobMachine.TryCreate(2, "b.txt"); // Starts after job 1 has ended.
```

- `WorkerCount = 0`: the timer runs only the first machine, on its schedule. The machine needs a schedule such as `DefaultInterval`, and a paused first machine blocks the queue.
- `WorkerCount >= 1`: each worker takes the first machine that is neither running nor paused, and runs it immediately. Schedules are ignored, and a machine that returns `Continue` runs again at once. Several workers process several machines in parallel. After a stop, they do not start another run.

**Manual control**: `machines.ManualControl` manages one machine per machine type, without `[AddMachine]`. These machines are never saved, and their identifiers keep the default value.

```csharp
var door = (DoorMachine.Handle)machines.ManualControl.GetOrCreate<DoorMachine>();
await door.Command.SetLock(true);
```



### Handles

- The type is `{Machine}.Handle`. A handle can be stored and used from any thread.
- It refers to one machine instance. After that instance has terminated, `IsTerminated` is `true`, commands return `Terminated`, and the other methods do nothing. Get a new handle from the control to use a new machine with the same identifier.
- `Terminate`, `Pause`, `Resume`, `ChangeState`, and the `Set...` methods wait for the running state method or locked command, and block the calling thread meanwhile.
- `Pause()` stops state methods, but not commands. It does not cancel a running method.
- There is no method that waits until a machine terminates. Poll `IsTerminated`, or signal from `OnTerminate`.
- `IsActive` is `true` while the machine is running or has a schedule. `((IBigMachine)machines).HasPendingWork()` is `true` while any machine is active or an exception is queued, for example to exit when all work is done. A machine that monitors this passes its own type to exclude itself.



### Lifecycle

```
New machine:       constructor -> OnCreate(createParameter) -> OnStart() -> runs and commands -> OnTerminate() -> Dispose()
Restored machine:  constructor -> deserialization           -> OnStart() -> runs and commands -> OnTerminate() -> Dispose()
```

A machine terminates when

- a state method returns `StateResult.Terminate` or throws,
- `Lifespan` or `TerminationTime` expires, or
- `Terminate()` or `CreateOrReplace()` is called.

It is then removed from its control. `Dispose()` is called if the machine implements `IDisposable`.



### Exceptions

| Thrown by | Result | Exception handler |
| --- | --- | --- |
| State method | The machine terminates. `RunAsync()` does not throw. | Called |
| Command | The caller receives `CommandStatus.Failure`. The machine continues. | Called |
| `OnTerminate`, `Dispose` | The machine is removed anyway. | Called |
| Constructor, `OnCreate`, `OnStart` | The machine is not created. The caller of the control receives the exception. | Not called |

The default handler writes to the console. Set your own handler before `Start()`. This example also creates a failed machine again after one second.

```csharp
((IBigMachine)machines).SetExceptionHandler(x =>
{
    Console.WriteLine($"{x.Machine.GetType().Name}: {x.Exception.Message}");
    if (x.Machine.HandleInstance is SampleMachine.Handle handle)
    {// The handle has the identifier.
        _ = Restart(handle);
    }
});

async Task Restart(SampleMachine.Handle handle)
{
    await Task.Delay(1000);
    if (handle.IsTerminated)
    {// Not terminated if a command threw the exception.
        machines.SampleMachine.GetOrCreate(handle.Identifier);
    }
}
```

- To keep a machine after an error, catch the exception in its state method, and return `StateResult.Continue`.
- The timer calls the handler, so it must return quickly. Exceptions stay in a queue before `Start()`. During a [stop](#stopping), `StopAsync()` passes the remaining ones to the handler. Call `((IBigMachine)machines).ProcessExceptions()` if a command is called later and throws.



### Stopping

Call `StopAsync` before saving the root or leaving the process. It stops the root, and waits for everything that is still running.

```csharp
if (!await machines.StopAsync(TimeSpan.FromSeconds(10))) // Without an argument, there is no time limit.
{
    Console.WriteLine("A machine is still running.");
}
```

1. The `CancellationToken` of all machines is canceled, and no further run starts. A machine that is due stays due, also in the saved data.
2. The running state methods and locked commands end. If `OperationCanceledException` leaves a state method, its machine terminates and is not saved, see [Cautions](#cautions).
3. All machines are paused, so `RunAsync()` does nothing from then on. Commands still work.
4. Terminated machines are removed and disposed.
5. The remaining exceptions are passed to the exception handler.

The result is `false` if this takes too long. The stop then continues in the background, and another call waits for it again.

- Stopping does not terminate the machines, so `OnTerminate` and `Dispose` are not called. Call `Terminate()` on the handles if they must run.
- Commands with `WithLock = false` are not waited for.
- A stopped root cannot be started again.
- A machine or the exception handler must not await `StopAsync`, because it would wait for itself. Start the stop there with `_ = this.BigMachine.StopAsync();`.

This program runs until a machine or Ctrl+C stops the root.

```csharp
Console.CancelKeyPress += (sender, e) =>
{
    e.Cancel = true; // Let the program end normally.
    _ = machines.StopAsync();
};

await machines.ExecutionGroup.WaitForTerminationAsync(); // Waits until the stop is requested.
await machines.StopAsync(); // Waits for running methods.
```

`root.RequestTermination()` stops the root too, together with all other work of the `ExecutionRoot`, but does not wait.



### Dependency injection

Use `createParameter` and `OnCreate` for the data of one machine, and constructor injection for services. The attribute depends on whether the machine is [saved](#serialization).

| Machine | Attributes |
| --- | --- |
| Not saved | `[MachineObject(UseServiceProvider = true)]` |
| Saved | `[TinyhandObject(UseServiceProvider = true)]` and `[MachineObject]` |

```csharp
public class Clock
{
    public DateTime Now => DateTime.UtcNow;
}

[MachineObject(UseServiceProvider = true)]
public partial class ClockMachine : Machine<int>
{
    private readonly Clock clock;

    public ClockMachine(Clock clock)
        => this.clock = clock;

    [CommandMethod]
    protected CommandResult<DateTime> GetTime()
        => new(this.clock.Now);
}
```

```csharp
TinyhandSerializer.ServiceProvider = new ServiceCollection() // Set it before creating or deserializing machines.
    .AddSingleton(new ExecutionRoot())
    .AddSingleton<Clock>()
    .AddTransient<ClockMachine>() // Machines must be transient.
    .AddSingleton<AppMachines>() // Optional: the root.
    .BuildServiceProvider(); // Package: Microsoft.Extensions.DependencyInjection
```

If the application uses CrystalData, register the services in its builder instead, see [Persistence with CrystalData](#persistence-with-crystaldata).



### Serialization

Add `[TinyhandObject]` to a machine to include it in the serialized root.

```csharp
[TinyhandObject]
[MachineObject]
public partial class SavedMachine : Machine<int>
{
    [Key(10)] // Use keys from 10. Smaller keys are reserved.
    public int Count { get; set; }

    [StateMethod(0)]
    protected StateResult Initial(StateParameter parameter)
    {
        this.Count++;
        return StateResult.Continue;
    }
}
```

```csharp
var bytes = TinyhandSerializer.Serialize(machines);

// Deserializing creates a root, which needs an ExecutionRoot from the service provider.
var root2 = new ExecutionRoot();
TinyhandSerializer.ServiceProvider = new ServiceCollection()
    .AddSingleton(root2)
    .BuildServiceProvider(); // Package: Microsoft.Extensions.DependencyInjection
var machines2 = TinyhandSerializer.Deserialize<AppMachines>(bytes)!;
machines2.Start();
```

- **Saved**: the identifier, the state, `TimeUntilRun`, `LastRunTime`, `NextRunTime`, `Lifespan`, `TerminationTime`, and the fields and properties with `[Key]`, including private ones.
- **Not saved**: `DefaultInterval` (the constructor sets it again), the paused status, machines without `[TinyhandObject]`, controls with `NonPersistent = true`, `ManualControl`, and the settings of the root. Set the polling interval and the exception handler of a restored root again.
- Each public property with a setter needs `[Key]` or `[IgnoreMember]`.
- Machines may run while the root is serialized. With `[TinyhandObject(LockMemberName = nameof(Semaphore))]`, serialization waits for the running method of each machine, so the data of one machine is consistent. See [Cautions](#cautions) before using it.



### Persistence with CrystalData

[CrystalData](https://github.com/archi-Doc/CrystalData) loads the root from a file, and saves it. With a journal, changes made after the last save are also restored after a crash. This version of BigMachines is tested with CrystalData 0.51.0.

```
dotnet add package CrystalData
```

```csharp
[TinyhandObject(Structural = true)] // Writes changes to the journal.
[MachineObject]
public partial class JournalMachine : Machine<int>
{
    [Key(10)]
    public partial int Count { get; set; } // 'partial' is required to write each change to the journal.

    [StateMethod(0)]
    protected StateResult Initial(StateParameter parameter)
    {
        this.Count++;
        return StateResult.Continue;
    }
}
```

```csharp
using Arc.Unit;
using CrystalData;
using Microsoft.Extensions.DependencyInjection;
using Tinyhand;

var unit = new CrystalUnit.Builder()
    .Configure(context =>
    {// Only for constructor injection: the services, and the machines that use them.
        context.Services.AddSingleton<Clock>();
        context.Services.AddTransient<ClockMachine>();
    })
    .ConfigureCrystal(context =>
    {
        context.SetJournal(new SimpleJournalConfiguration(new LocalDirectoryConfiguration("Data/Journal")));
        context.AddCrystal<AppMachines>(new()
        {
            FileConfiguration = new LocalFileConfiguration("Data/AppMachines.tinyhand"),
            SaveFormat = SaveFormat.Utf8,
            NumberOfHistoryFiles = 3,
        });
    })
    .Build();

var provider = unit.Context.ServiceProvider; // Also provides the ExecutionRoot and AppMachines.
TinyhandSerializer.ServiceProvider = provider; // Set it before loading. It creates the root and the injected machines.
var crystalControl = provider.GetRequiredService<CrystalControl>();
await crystalControl.PrepareAndLoad(useQuery: false); // Does not ask the user if a file cannot be loaded.

var machines = provider.GetRequiredService<AppMachines>(); // The loaded root.
machines.Start();

// The application runs here.

await machines.StopAsync(); // Waits for running methods.
await crystalControl.StoreAndRip(); // Saves the root.
```

- The journal records creation, termination, states, schedules, and `partial` properties. It is written about once per second, so a crash can lose the changes of the last second.
- Other `[Key]` members are saved only with the whole root: every hour by default (`SaveInterval`, next to `SaveFormat`), and by `StoreAndRip()`.
- A saved machine with constructor injection needs `[TinyhandObject(Structural = true, UseServiceProvider = true)]`.
- After a crash, CrystalData logs that data has been restored from the journal. This is expected. A restore brings back data, not a method that was running.



### Generic, derived, and external machines

```csharp
public abstract class CacheBase<T> : Machine<int>
{// State and command methods of a base class belong to the derived machine too.
    private T? value;

    [CommandMethod]
    protected CommandStatus Set(T value)
    {
        this.value = value;
        return CommandStatus.Success;
    }

    [CommandMethod]
    protected CommandResult<T?> Get()
        => new(this.value);
}

[MachineObject] // Each concrete machine needs its own attribute.
public partial class CacheMachine<T> : CacheBase<T>;

[BigMachineObject]
[AddMachine<CacheMachine<string>>(Name = "StringCache")] // Add each constructed type with its own name.
[AddMachine<CacheMachine<int>>(Name = "IntCache")]
public partial class CacheMachines;
```

- A machine class of another assembly is added in the same way. `IncludeAllMachines` only covers the current project.
- To use a constructed generic type only with `ManualControl`, call its generated method first: `CacheMachine<long>.RegisterMachine()`.
- An override of a state method or command must not repeat the attribute.



### Native AOT

BigMachines supports trimming and Native AOT. The source generator registers all machine types, so no other setting is needed than `<PublishAot>true</PublishAot>` in the application project. [NativeAotTest](https://github.com/archi-Doc/BigMachines/tree/main/NativeAotTest) checks this, including serialization.



## Cautions

**Deadlocks**

- **Inside a machine, do not use the handle of the same machine.** State methods, locked commands, `CanExit`/`CanEnter`, and `OnTerminate` hold the lock of the machine, which is not reentrant. Waiting there for `RunAsync`, a locked command, `Terminate`, `Pause`, `Resume`, `ChangeState`, or a `Set...` method of its handle never ends. Use the members of `this`, as shown in the [cheat sheet](#cheat-sheet).
- **Do not let machines wait for each other.** If a locked method of A awaits a locked command of B, and B awaits A, both stop forever. This is not detected.
- **Do not await `StopAsync` in a state method, a locked command, or the exception handler.** It waits for them, so it never ends. See [Stopping](#stopping).
- **In `OnCreate` and `OnStart`, initialize only the machine itself.** The control is locked while they run, so using the control of the same machine causes a deadlock or endless recursion. A machine created in another control can be lost while a root is being deserialized. Do such work in the first state method.
- **Use `LockMemberName = nameof(Semaphore)` with care.** Do not combine it with `partial` properties (or `[Key(AddProperty = ...)]`): their setters acquire the same lock, so assigning one in a state method or a locked command never returns. Do not use the control of the same machine in these methods either, because serialization locks the control first, and then the machine.

**Behavior**

- **Catch cancellation to keep a machine.** If `OperationCanceledException` leaves a state method, the machine terminates like with any other exception, and is removed from the saved data. Catch it and return `StateResult.Continue`.
- **Errors do not throw.** Failures of state methods and commands are only visible in the status, `IsTerminated`, and the exception handler.
- **Use UTC** for `NextRunTime` and `TerminationTime`, for example `DateTime.UtcNow.AddHours(1)`.
- **Methods of the handle block.** Do not call `Pause`, `Terminate`, or the `Set...` methods on a UI thread while the machine may run a long method. Pass `this.CancellationToken` to long operations.

**Saved data**

- **Use `partial` properties for data that must survive a crash.** Other `[Key]` members return to their values of the last save of the whole root.
- **Renaming loses data.** The data of a control is identified by the full name of the machine class, the identifier type, and the control kind. If one of them changes, the old data is skipped. The name of the control property can be changed.
- **Keep state numbers and keys.** A restored machine whose state number no longer exists terminates when it runs.
- **Load into a new root**, and call `Start()` after loading. Do not deserialize into a running root.
- A serialized root is not a snapshot of one moment across machines. To save a consistent set of machines, [stop](#stopping) them first.
- `TinyhandSerializer.ServiceProvider` is shared by the whole process.



## Supported declarations

- **Root**: a `public partial` class at the top level, without type parameters. It cannot have another base class, a parameterless constructor, or its own `OnStart`. Additional constructors must call `: this(root)`.
- **Machine**: a `partial` class that is not abstract or private, with a public or internal parameterless constructor (unless [dependency injection](#dependency-injection) is used). It can be nested in `partial` types, generic, or `internal`. A `sealed` machine causes warning CS0628.
- **Identifier**: a type that compares by value, such as a number, a string, an enum, or a record. A class or struct declared in the project needs `[TinyhandObject]`:

  ```csharp
  [TinyhandObject]
  public readonly partial record struct DeviceId([property: Key(0)] int Site, [property: Key(1)] int Number);
  ```

- **State and command methods**: non-generic instance methods of any accessibility. In a base class, they must be accessible from the machine. `ValueTask` is not supported. Command parameters are passed by value, and cannot be ref structs or pointers. Commands can be overloaded.
- **Reserved names**: do not declare members named `State`, `Handle`, `Command`, `ChangeState`, `GetState`, `GetCurrentState`, `CreateHandle`, `InternalCommand`, or `RegisterMachine` in a machine. Names that begin with two underscores are for generated code.



## Diagnostics

| Id | Cause and solution |
| --- | --- |
| BMG001 | The class is not `partial`. |
| BMG002 | A type that contains the class is not `partial`. |
| BMG003 | The value of an attribute property has the wrong type. |
| BMG004 | The class declares a reserved name. |
| BMG005 | A class with `[MachineObject]` does not derive from `Machine` or `Machine<TIdentifier>`. |
| BMG006 | The signature of a state method is not supported. |
| BMG009 | Two state methods have the same number, or an override repeats `[StateMethod]`. |
| BMG010 | The machine has state methods, but none with the number 0. |
| BMG012 | The identifier type needs `[TinyhandObject]`. |
| BMG014 | The signature of a command method is not supported. |
| BMG015 | Warning: `Unordered` and `Sequential` need a machine with an identifier. `Single` is used instead. |
| BMG016 | Two control properties have the same name. Set `Name` of `[AddMachine]`. |
| BMG017 | The machine has no parameterless constructor. Add one, or use [dependency injection](#dependency-injection). |
| BMG018 | The machine is private. |
| BMG019 | The root is nested in another type. |
| BMG020 | The root declares a parameterless constructor. |

Other errors:

- **The root has no property for a machine** (CS1061): `[AddMachine]` must name a class that has `[MachineObject]` itself.
- **All generated members are missing**: the compiler is too old, see [Requirements](#requirements).
- **TG007** (Tinyhand): a public property with a setter needs `[Key]` or `[IgnoreMember]`.
- **TG012** (Tinyhand): the key is reserved. Use 10 or greater.



## Generator options

Apply `[BigMachinesGeneratorOption]` to one class of the project.

```csharp
[BigMachinesGeneratorOption(CustomNamespace = "MyApp.Generated")]
internal class GeneratorOptions;
```

- `CustomNamespace`: the namespace of the generated `All...` methods and the registration class. The default is `BigMachines`.
- `UseModuleInitializer` (default `true`): registers the machine types when the assembly is loaded. If `false`, call `BigMachinesModule_<AssemblyName>.Initialize()` first (`BigMachinesModule.Initialize()` with a custom namespace).
- `GenerateToFile`: writes the generated code to an existing `Generated` folder beside the source file instead of adding it to the compilation. To only look at the generated code, set the MSBuild property `EmitCompilerGeneratedFiles` to `true` instead.



## Other information

- **API reference**: every public member has a documentation comment. The package contains them as `lib/net11.0/BigMachines.xml`.
- **Upgrading** from a version with names such as `ManMachineInterface` or `CreateAlways`: see [BigMachines Name Changes](https://github.com/archi-Doc/BigMachines/blob/main/doc/BigMachines%20Name%20Changes.md). Saved data stays compatible.
- **Testing your machines**: commands and `RunAsync()` work without `Start()`, so a test can run a machine step by step. To test schedules, set `TimeIntervalInMilliseconds` to a small value such as 10.
- **Building this repository**: the .NET 11 SDK is required.

  ```
  dotnet build BigMachines.slnx -c Release
  dotnet test --solution BigMachines.slnx -c Release --no-build
  dotnet test --solution BigMachines.slnx -c Release --coverage --coverage-output-format cobertura
  dotnet publish NativeAotTest/NativeAotTest.csproj -c Release -r win-x64
  ```

- **License**: [MIT](https://github.com/archi-Doc/BigMachines/blob/main/LICENSE)

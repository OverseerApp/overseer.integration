# Machine Provider Development Guide

This guide describes how to create a machine provider plugin for Overseer. Machine providers are
responsible for managing the state and operations of machines in the system.

## Goals

- Keep machine provider code isolated in a class library.
- Your plugin should be in the Overseer namespace.
  - This is so your assemblies are prefixed with "Overseer", e.g., "Overseer.Your.Plugin.dll"
- Implement `IOverseerPlugin` as the entry point and create `IMachineProvider` instances on demand.
- Implement `IMachineConfigurationProvider` to enrich machines when they are added or updated.

See [development.md](development.md) for the entry point, `IPluginContext`, and the manifest.

---

## Creating a Machine Provider

### 1) Define the machine type

Create a derived machine class with properties that wrap the base `Properties` bag. Use the
`MachinePropertyAttribute` to control how these properties are displayed in the UI:

```csharp
// CustomMachine.cs
[MachineType("Custom")]
public record CustomMachine : Machine
{
  public CustomMachine() { }

  public CustomMachine(Machine machine) : base(machine) { }

  [MachineProperty(displayName: "API Key", isSensitive: true, isRequired: true)]
  public string ApiKey
  {
    get => GetProperty<string>(nameof(ApiKey), string.Empty);
    set => SetProperty(nameof(ApiKey), value);
  }

  /// This property is collected when adding the printer to Overseer, but is not shown on the machine edit screen.
  /// Available options are "Both", "SetupOnly", and "UpdateOnly"
  [MachineProperty(displayName: "Hostname", displayType: MachinePropertyDisplayType.SetupOnly)]
  public string Hostname
  {
    get => GetProperty<string>(nameof(Hostname), string.Empty);
    set => SetProperty(nameof(Hostname), value);
  }

  /// This property is persisted with the machine, but won't be displayed to the user
  public string PersistedProperty
  {
    get => GetProperty<string>(nameof(PersistedProperty));
    set => SetProperty<string>(nameof(PersistedProperty)); 
  }

  /// This is an example of how the metadata can be applied to properties available on the base
  /// Examples of why something like this may be wanted
  /// - The orientation can be gather from the machine during initial configuration, but you want to provide the user a way to change it later
  /// - Machines with built in webcams are less likely to need orientation support, so you could override it and set isIgnored to hide it from the user.
  [MachineProperty(displayType: MachinePropertyDisplayType.UpdateOnly)]
  public override MachineWebcamOrientation? WebcamOrientation
  {
    get => base.WebcamOrientation;
    set => base.WebcamOrientation = value;
  }
}
```

#### Working with the Properties Bag

The `Properties` bag on the base `Machine` class (`MachinePropertyBag`) is the persistent storage for
all custom machine data. It is a dictionary of `string` to `JsonElement`, which is what allows
machines to cross a process boundary without losing data. When creating a derived machine class:

1. **Always wrap the Properties bag** — Don't create standalone properties; they won't be persisted
2. **Use consistent keys** — The key should match your property name for clarity
3. **Use `GetProperty<T>` / `SetProperty<T>`** — They handle JSON conversion and missing keys
4. **Provide defaults** — Return sensible defaults when a property hasn't been set

> **Important:** Custom properties should wrap the `Properties` bag from the base `Machine` class.
> This ensures that property values are properly persisted, retrieved, and displayed by the Overseer
> system. It's perfectly acceptable to interact with the `Properties` bag directly as well.

### 2) Implement `IMachineConfigurationProvider`

Create a class that implements `IMachineConfigurationProvider`. This class serves two purposes:

1. **Type conversion** — Convert the base `Machine` instance to your strongly-typed machine.
2. **Configuration** — Query the real machine for its capabilities (tools, heaters, webcam) and
   return a fully populated machine.

Throw `OverseerException` to surface a validation message to the user.

```csharp
using Overseer.Server.Integration.Machines;

public class CustomMachineConfigurationProvider(Func<HttpClient> httpClientFactory) : IMachineConfigurationProvider
{
  public string MachineType => "Custom";

  public async Task<Machine> ConfigureAsync(Machine machine, CancellationToken cancellationToken = default)
  {
    var updatedMachine = new CustomMachine(machine);

    var client = httpClientFactory();
    var info = await GetMachineInfoAsync(client, updatedMachine);

    updatedMachine.Tools =
    [
      new MachineTool(MachineToolType.Heater, 0, "bed"),
      new MachineTool(MachineToolType.Extruder, 0),
    ];
    updatedMachine.WebcamUrl = info.WebcamUrl;

    return updatedMachine;
  }
}
```

### 3) Implement `IMachineProvider`

One provider instance is created per configured machine and is long-lived. Status updates flow
through the `IMachineStatusSink` handed to `StartAsync` — there is no event to subscribe to, which
is what allows statuses to be marshalled across a process boundary.

```csharp
// CustomMachineProvider.cs
using Overseer.Server.Integration.Machines;
using Timer = System.Timers.Timer;

public sealed class CustomMachineProvider(Func<HttpClient> httpClientFactory) : IMachineProvider
{
  Machine? _machine;
  IMachineStatusSink? _sink;
  Timer? _timer;
  bool _stopped = true;

  public string MachineType => "Custom";

  public ValueTask PauseJobAsync(CancellationToken cancellationToken = default) => SendJobCommand("pause");
  public ValueTask ResumeJobAsync(CancellationToken cancellationToken = default) => SendJobCommand("resume");
  public ValueTask CancelJobAsync(CancellationToken cancellationToken = default) => SendJobCommand("cancel");

  public ValueTask StartAsync(Machine machine, int intervalMs, IMachineStatusSink sink, CancellationToken cancellationToken = default)
  {
    _machine = machine;
    _sink = sink;

    _timer?.Dispose();
    _timer = new Timer(intervalMs) { AutoReset = true };
    _timer.Elapsed += (_, _) => _ = SafePollAsync();
    _timer.Start();

    _stopped = false;
    _ = SafePollAsync();
    return ValueTask.CompletedTask;
  }

  public ValueTask StopAsync(CancellationToken cancellationToken = default)
  {
    if (_stopped)
      return ValueTask.CompletedTask;

    _stopped = true;
    _timer?.Dispose();
    _timer = null;
    _sink = null;
    return ValueTask.CompletedTask;
  }

  public async ValueTask DisposeAsync() => await StopAsync();

  async Task SafePollAsync()
  {
    try
    {
      var sink = _sink;
      if (sink is null)
        return;

      await sink.PublishAsync(await PollAsync());
    }
    catch
    {
      // A timer callback is the one place an exception could still reach the host.
      // Swallow it and let the next tick retry.
    }
  }

  async Task<MachineStatus> PollAsync()
  {
    // `MachineStatus` is a record with init-only properties. Build it in one expression, or use
    // `status with { ... }` to derive an updated copy.
    return new MachineStatus
    {
      MachineId = _machine!.Id,
      State = MachineState.Operational,
      Progress = 42,
      Temperatures = { { 0, new MachineTemperatureStatus { HeaterIndex = 0, Actual = 200, Target = 210 } } },
    };
  }
}
```

Notes on the polling contract:

- `intervalMs` is the polling rate in **milliseconds**.
- If the provider supports real-time communication (WebSocket, MQTT, etc.), emit updates as they
  arrive and periodically refresh or re-emit while connected at `intervalMs`.
- When a machine cannot be reached or its connection drops, emit a `MachineStatus` with
  `State = MachineState.Offline` (do not keep re-emitting a stale online status while disconnected).
- `StopAsync` must be idempotent and must tear down every timer, socket, and background task.
- Never let an exception escape a timer callback or receive loop.

---

## Available Machine Features

Machines support the following optional features:

- **Webcam**: The `WebcamUrl` property can provide a live stream URL.
- **Webcam Orientation**: Use `WebcamOrientation` to rotate the webcam feed if needed.
- **Tools**: A machine can have multiple tools (e.g., extruders, spindles) defined using the `MachineTool` class.
- **Custom Properties**: The base `Machine` class provides a `Properties` bag for storing machine-specific data. Custom machine implementations should expose strongly-typed properties that wrap this bag using get/set accessors. Use `MachinePropertyAttribute` to control UI display.

---

## Best Practices & Tips

- Keep provider behavior focused: implement only the operations your machine type supports.
- Take a `Func<HttpClient>` (from `IPluginContext.CreateHttpClient`) rather than building handlers.
- Make your provider classes `public` so they can be instantiated by the host.
- Use the `Machine` base class to ensure compatibility with the Overseer system.
- The host will not load providers for disabled machines.
- Design each provider instance to serve exactly one machine.

---

## Quick Checklist Before Publishing a Machine Provider

- [ ] Project is a class library targeting a compatible framework
- [ ] Entry point implements `IOverseerPlugin` and returns providers from `CreateProvider`
- [ ] Provider class is `public` and implements `IMachineProvider`
- [ ] `MachineType` matches the `[MachineType]` attribute on the machine class
- [ ] `IMachineConfigurationProvider` implemented for the same machine type
- [ ] Statuses are published through the sink, never an event
- [ ] Timers and sockets are torn down in `StopAsync` / `DisposeAsync`
- [ ] Machine properties (if used) are properly documented

---

## Reference Implementations

For reference implementations, please view the Overseer plugins on the
[OverseerApp GitHub organization](https://github.com/OverseerApp).
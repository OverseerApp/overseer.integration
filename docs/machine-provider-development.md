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

Publish through `MachineStatusPublisher` rather than calling the sink directly. It owns the
deduplication cache and serializes delivery, which matters as soon as a provider publishes from more
than one place (a push handler, a heartbeat timer, a disconnect path): a publication suspended on the
sink otherwise resumes after a newer one and leaves the host showing a connected printer.

Give the publisher the provider's **session** token, not just a lazy sink selector. A provider's sink
field is shared by every session, so a callback dispatched before `StopAsync` can resume after
`StartAsync` installed a replacement sink; a lazily-resolved selector would then hand it the *new*
session's sink and a stale status would land in a live machine. The session token makes the publisher
permanently dead once its session is cancelled, whatever the provider's fields look like afterwards.

```csharp
// CustomMachineProvider.cs
using Overseer.Server.Integration.Machines;
using Timer = System.Timers.Timer;

public sealed class CustomMachineProvider(IPluginLogger log, Func<HttpClient> httpClientFactory) : IMachineProvider
{
  Machine? _machine;
  Timer? _timer;
  CancellationTokenSource? _lifetimeCts;
  bool _stopped = true;

  // Resolved per publication so a status racing teardown is dropped rather than delivered to a sink
  // from a previous session.
  MachineStatusPublisher? _publisher;

  // Cancelled by StopAsync. Hand this to every publication so a sink applying backpressure cannot
  // keep StopAsync waiting; a token cancelled only on disconnect would not help shutdown at all.
  CancellationToken LifetimeToken => _lifetimeCts?.Token ?? CancellationToken.None;

  public string MachineType => "Custom";

  public ValueTask PauseJobAsync(CancellationToken cancellationToken = default) => SendJobCommand("pause", cancellationToken);
  public ValueTask ResumeJobAsync(CancellationToken cancellationToken = default) => SendJobCommand("resume", cancellationToken);
  public ValueTask CancelJobAsync(CancellationToken cancellationToken = default) => SendJobCommand("cancel", cancellationToken);

  public ValueTask StartAsync(Machine machine, int intervalMs, IMachineStatusSink sink, CancellationToken cancellationToken = default)
  {
    _machine = machine;

    _lifetimeCts?.Cancel();
    _lifetimeCts?.Dispose();
    _lifetimeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

    // The session token is what stops a publication dispatched before StopAsync from reaching a
    // replacement session's sink. The lazy selector alone cannot do that: _stopped is cleared again
    // by StartAsync, and sink is overwritten by it too.
    var publisher = new MachineStatusPublisher(() => _stopped ? null : sink, LifetimeToken, machine.Id, log);
    _publisher = publisher;

    // Callbacks must carry *this* session's publisher rather than read `_publisher` when they run. A
    // disconnect or tick that is delayed until after a restart would otherwise act on the replacement
    // session — publishing Offline for a machine that has just reconnected. Checking IsSessionDead on the
    // captured publisher retires such a callback, because only its own session was cancelled.
    _timer?.Dispose();
    _timer = new Timer(intervalMs) { AutoReset = true };
    _timer.Elapsed += (_, _) => _ = SafePollAsync(publisher);
    _timer.Start();

    _stopped = false;
    _ = SafePollAsync(publisher);
    return ValueTask.CompletedTask;
  }

  public async ValueTask StopAsync(CancellationToken cancellationToken = default)
  {
    if (_stopped)
      return;

    _stopped = true;
    _timer?.Dispose();
    _timer = null;

    // Commit shutdown first so in-flight publications see the cancellation, then wait for them to
    // unwind. The wait is bounded so an unresponsive sink cannot stall a monitoring restart.
    _lifetimeCts?.Cancel();
    if (_publisher is not null)
    {
      using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
      try
      {
        await _publisher.DrainAsync(timeout.Token);
      }
      catch (OperationCanceledException)
      {
      }
    }

    _publisher = null;
    _lifetimeCts?.Dispose();
    _lifetimeCts = null;
  }

  public async ValueTask DisposeAsync() => await StopAsync();

  async Task SafePollAsync(MachineStatusPublisher publisher)
  {
    try
    {
      // A tick that lands after this session was retired must not touch whatever session replaced it.
      if (publisher.IsSessionDead)
        return;

      // Retry anything a previous attempt failed to deliver, even while disconnected: a failed Offline
      // status would otherwise never be re-emitted because no further status is produced.
      if (publisher.NeedsRetry)
      {
        await publisher.RepublishAsync(LifetimeToken);
        return;
      }

      await publisher.PublishAsync(await PollAsync(), LifetimeToken);
    }
    catch
    {
      // A timer callback is the one place an exception could still reach the host.
      // Swallow it and let the next tick retry.
    }
  }

  async Task MarkOfflineAsync(MachineStatusPublisher publisher)
  {
    // A disconnect callback delayed until after a restart belongs to a retired session; the machine has
    // already reconnected under a new publisher, so emitting Offline here would be wrong.
    if (publisher.IsSessionDead)
      return;

    // Drain first so a status captured before the disconnect cannot be delivered after Offline.
    await publisher.DrainAsync(LifetimeToken);
    await publisher.PublishOfflineAsync(LifetimeToken);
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
- Always pass a provider-lifetime token to the publisher, and cancel it in `StopAsync`. A publication
  that cannot be cancelled is a shutdown hang waiting to happen.
- Capture the session's `MachineStatusPublisher` in disconnect and timer callbacks instead of reading
  the provider's `_publisher` field when they run, and bail out when its `IsSessionDead` is set. A
  callback delayed until after a restart would otherwise act on the *replacement* session — for
  example, publishing `Offline` for a machine that has just reconnected.
- Check `NeedsRetry` from your timer and call `RepublishAsync`. A publication that fails while the
  machine is disconnected will never be superseded by a newer status, so without a retry the host keeps
  showing the machine as online for the whole outage.
- Pace a keep-alive from `TimeSinceLastDelivery`, never from the moment a status was observed. `PublishAsync`
  suppresses a status equal to the last one delivered, so a provider that resets its heartbeat clock on
  every inbound notification can postpone `RefreshAsync` forever when the machine sends frequent
  unchanged frames — the host then stops receiving updates for a connected, idle machine. `RefreshAsync`
  bypasses suppression, and the delivery clock only moves when the sink actually accepted something.
  Pace on the monotonic `TimeSinceLastDelivery` rather than the wall-clock `LastDeliveredAt`: a backward
  clock adjustment would otherwise make the elapsed time negative and stall the keep-alive.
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
- [ ] Statuses go through `MachineStatusPublisher`, constructed with a session token that `StopAsync` cancels
- [ ] Disconnect and timer callbacks capture their session's publisher and check `IsSessionDead`
- [ ] `NeedsRetry` is checked from the timer so a failed publication (especially `Offline`) is retried
- [ ] A keep-alive is paced from `TimeSinceLastDelivery`, so suppressed duplicates cannot postpone it
- [ ] Timers and sockets are torn down in `StopAsync` / `DisposeAsync`
- [ ] Machine properties (if used) are properly documented

---

## Reference Implementations

For reference implementations, please view the Overseer plugins on the
[OverseerApp GitHub organization](https://github.com/OverseerApp).
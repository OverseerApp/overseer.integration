# Development Guide

## Building Plugins for Overseer

This workspace contains the core integration interfaces for building Overseer plugins. The plugin
system is contract-based: a plugin ships a `plugin.json` manifest and a single entry point class
implementing `IOverseerPlugin`. There is no dependency injection container shared with the host —
everything a plugin needs from Overseer is available through `IPluginContext`.

### Plugin Architecture

All plugins follow a common pattern:

1. **Implement `IOverseerPlugin`** — The entry point. The host creates one instance per plugin load,
   calls `Initialize(IPluginContext)` to learn the plugin's identity and capabilities, then asks the
   plugin for providers on demand.
2. **Implement capability interfaces** — Machine providers (`IMachineProvider`), configuration
   providers (`IMachineConfigurationProvider`), and failure detection analyzers
   (`IFailureDetectionAnalyzer`).
3. **Ship a `plugin.json` manifest** — Declares the entry assembly, entry type, contract range, and
   capabilities. The host validates the manifest before loading any plugin code.
4. **Package as a class library** — Your plugin should be in the Overseer namespace so assemblies are
   prefixed with "Overseer".

### The Contract Package

Reference the `Overseer.Server.Integration` NuGet package. It contains only plain DTOs and
interfaces — it deliberately has no dependency on `Microsoft.Extensions.DependencyInjection` or any
other host package, and that is enforced by a public API snapshot test. Do not add DI registrations
to your plugin; nothing will consume them.

---

## The Entry Point

```csharp
using Overseer.Server.Integration;
using Overseer.Server.Integration.Machines;

public sealed class CustomPlugin : IOverseerPlugin
{
  IPluginContext _context = null!;

  public PluginDescriptor Initialize(IPluginContext context)
  {
    _context = context;
    return new PluginDescriptor(
      "custom-plugin",           // stable id, matches plugin.json
      "Custom",                  // display name
      "1.0.0",
      PluginCapabilities.MachineProvider
    );
  }

  public ValueTask StartAsync(CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
  public ValueTask StopAsync(CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

  public IReadOnlyList<MachineTypeDescriptor> GetMachineTypes() =>
    MachineTypeDescriptorBuilder.FromAssembly(GetType().Assembly);

  public IMachineProvider? CreateProvider(string machineType) =>
    machineType == "Custom" ? new CustomMachineProvider(() => _context.CreateHttpClient()) : null;

  public IMachineConfigurationProvider? CreateConfigurationProvider(string machineType) =>
    machineType == "Custom" ? new CustomMachineConfigurationProvider(() => _context.CreateHttpClient()) : null;

  public async ValueTask DisposeAsync() => await ValueTask.CompletedTask;
}
```

Key rules:

- `Initialize` must not perform I/O. Store the `IPluginContext` for later.
- `CreateProvider` / `CreateConfigurationProvider` return `null` for machine types the plugin does
  not serve. The host calls them whenever a machine of your type is configured.
- `StopAsync` and `DisposeAsync` must stop every provider the plugin handed out and must not throw.
  Recent hosts also stop the providers and analyzers they track, but do not rely on it — anything the
  host has no reference to is released only by your own teardown.

## `IPluginContext`

The context is the entire host surface available to a plugin:

| Member | Purpose |
| --- | --- |
| `Descriptor` | The descriptor returned from `Initialize`. |
| `CreateStatusSink(machineId)` | Creates the sink a provider publishes statuses to. |
| `CreateHttpClient(name)` | Outbound HTTP preconfigured to tolerate self-signed printer certificates. Do not build your own handlers. |
| `Logs` | Logging routed to the host log with the plugin identity attached. |
| `Settings` | Per-plugin persistent settings, namespaced by plugin id. |

## The Manifest (`plugin.json`)

Place `plugin.json` at the root of your release zip (the release workflow copies it in from the
repository root):

```json
{
  "id": "custom-plugin",
  "name": "Custom",
  "author": "You",
  "description": "Custom integration for Overseer.",
  "license": "AGPL-3.0",
  "githubRepository": "https://github.com/you/overseer.custom",
  "version": "1.0.0",
  "entry": "Overseer.Custom.dll",
  "entryType": "Overseer.Custom.CustomPlugin",
  "capabilities": "MachineProvider",
  "contract": { "min": "2.0.0", "max": "2" }
}
```

`contract.max` may be a partial version (`"2"` = any 2.x) or a full version (inclusive bound). The
host refuses to load plugins whose range does not include its contract version.

---

## Plugin Types

Overseer supports multiple plugin types. See the specific guides for detailed implementation
instructions:

### [Machine Providers](machine-provider-development.md)

Implement `IMachineProvider` to add support for new machine types (3D printers, CNC machines, etc.).

### [Failure Detection Analyzers](failure-detection-analyzer.md)

Implement `IFailureDetectionAnalyzer` to create plugins that monitor print jobs and detect failures
in real-time.

---

## Quick Checklist Before Publishing

- [ ] Class library targeting a compatible framework with a `PackageReference` to `Overseer.Server.Integration` 2.x
- [ ] Entry point class is `public sealed` and implements `IOverseerPlugin`
- [ ] `plugin.json` at the repo root matches the entry assembly and type
- [ ] Release zip contains the published output (`dotnet publish`) **and** `plugin.json` at the zip root
- [ ] GitHub release contains a single `.zip` asset (Overseer verifies its SHA-256 digest from GitHub's release metadata)
- [ ] No `IPluginConfiguration` / DI registrations remain

---

## Reference Implementations

For reference implementations, please view existing plugins on the
[OverseerApp GitHub organization](https://github.com/OverseerApp).
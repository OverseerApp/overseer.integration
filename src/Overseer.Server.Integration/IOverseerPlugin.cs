using Overseer.Server.Integration.Machines;

namespace Overseer.Server.Integration;

/// <summary>
/// The entry point a plugin implements. Exactly one non-abstract implementation must be named by the
/// plugin's <c>plugin.json</c> manifest.
///
/// The host calls <see cref="Initialize"/> once after loading the plugin, then
/// <see cref="StartAsync"/> when the plugin is enabled, and <see cref="StopAsync"/> when it is
/// disabled, updated, or uninstalled. After <see cref="StopAsync"/> completes the host releases every
/// reference it holds so the plugin's assemblies can be unloaded.
/// </summary>
public interface IOverseerPlugin : IAsyncDisposable
{
  /// <summary>
  /// Reports the plugin's identity and the capabilities it requires. Must not perform I/O.
  /// </summary>
  PluginDescriptor Initialize(IPluginContext context);

  /// <summary>
  /// Called after initialization. The plugin may create providers and configuration providers in
  /// <see cref="CreateProvider"/> / <see cref="CreateConfigurationProvider"/>; do any one-time setup here.
  /// </summary>
  ValueTask StartAsync(CancellationToken cancellationToken = default);

  /// <summary>
  /// Called when the plugin is disabled, updated, or uninstalled. Must stop every provider the plugin
  /// handed out and release all resources. Must be idempotent and must not throw.
  ///
  /// Recent hosts stop the providers and analyzers they currently track before calling this, but a
  /// plugin must not depend on that: anything the host does not hold a reference to, and anything on
  /// an older host, is released only here.
  /// </summary>
  ValueTask StopAsync(CancellationToken cancellationToken = default);

  /// <summary>
  /// The machine types this plugin contributes.
  /// </summary>
  IReadOnlyList<MachineTypeDescriptor> GetMachineTypes();

  /// <summary>
  /// Creates a provider for the given machine type. Return null if the plugin does not provide it.
  /// </summary>
  IMachineProvider? CreateProvider(string machineType);

  /// <summary>
  /// Creates a configuration provider for the given machine type. Return null if the plugin does not
  /// provide one.
  /// </summary>
  IMachineConfigurationProvider? CreateConfigurationProvider(string machineType);

  /// <summary>
  /// Creates a failure detection analyzer, for plugins declaring
  /// <see cref="PluginCapabilities.FailureDetectionAnalyzer"/>. Return null if unavailable.
  /// </summary>
  Overseer.Server.Integration.Automation.IFailureDetectionAnalyzer? CreateFailureDetectionAnalyzer() => null;
}

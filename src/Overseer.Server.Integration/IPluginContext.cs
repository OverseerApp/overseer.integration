using Overseer.Server.Integration.Machines;

namespace Overseer.Server.Integration;

/// <summary>
/// The complete set of host capabilities available to a plugin.
///
/// This type is the entire surface between a plugin and the host. It deliberately exposes no
/// dependency injection container, no host services, and no host types: anything a plugin needs must
/// be added here explicitly so the boundary stays small and versionable.
/// </summary>
public interface IPluginContext
{
  /// <summary>
  /// The descriptor the plugin returned from <see cref="IOverseerPlugin.InitializeAsync"/>.
  /// </summary>
  PluginDescriptor Descriptor { get; }

  /// <summary>
  /// Creates the status sink a provider should publish to. The host routes whatever is published
  /// to the machine the provider was started with.
  /// </summary>
  IMachineStatusSink CreateStatusSink(int machineId);

  /// <summary>
  /// Outbound HTTP for talking to machines. Clients returned here already tolerate the self-signed
  /// certificates common on 3D printers, so providers should not build their own handlers.
  /// </summary>
  HttpClient CreateHttpClient(string? name = null);

  /// <summary>
  /// Logging routed to the host log with the plugin's identity attached.
  /// </summary>
  IPluginLogger Logs { get; }

  /// <summary>
  /// Per-plugin persistent settings, namespaced by plugin id.
  /// </summary>
  IPluginSettingsStore Settings { get; }
}

namespace Overseer.Server.Integration;

/// <summary>
/// Identity and compatibility information a plugin reports to the host during initialization.
/// </summary>
/// <param name="Id">Stable, globally unique plugin id, e.g. "overseer.moonraker".</param>
/// <param name="Name">Human readable plugin name.</param>
/// <param name="Version">Plugin version.</param>
/// <param name="Capabilities">Host features the plugin uses.</param>
public record PluginDescriptor(string Id, string Name, string Version, PluginCapabilities Capabilities);

namespace Overseer.Server.Integration;

/// <summary>
/// Version information for the plugin contract. The host and a plugin must agree on the major
/// version for the plugin to be loaded.
/// </summary>
public static class PluginContract
{
  /// <summary>
  /// The full contract version implemented by this version of the assembly.
  /// </summary>
  public const string Version = "2.0.0";

  /// <summary>
  /// The major contract version implemented by this version of the assembly.
  /// </summary>
  public const int Major = 2;

  /// <summary>
  /// The schema version stamped onto <see cref="Overseer.Server.Integration.Machines.MachineStatus"/> instances.
  /// </summary>
  public const int StatusSchemaVersion = 2;
}

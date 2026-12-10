namespace Overseer.Server.Integration;

/// <summary>
/// Declares which host features a plugin uses. The host uses this to decide which
/// capabilities it needs to marshal and which UI surfaces to expose.
/// </summary>
[Flags]
public enum PluginCapabilities
{
  None = 0,

  /// <summary>
  /// The plugin provides <see cref="Overseer.Server.Integration.Machines.IMachineProvider"/> instances.
  /// </summary>
  MachineProvider = 1,

  /// <summary>
  /// The plugin provides <see cref="Overseer.Server.Integration.Automation.IFailureDetectionAnalyzer"/> instances.
  /// </summary>
  FailureDetectionAnalyzer = 2,
}

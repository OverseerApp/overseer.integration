namespace Overseer.Server.Integration.Machines;

/// <summary>
/// Configures a machine when it is added or updated through the UI.
///
/// Implementations are short-lived: one is created for a single <see cref="ConfigureAsync"/> call.
/// Use this to query the real machine for its capabilities (tools, heaters, webcams) and to return a
/// fully populated machine.
/// </summary>
public interface IMachineConfigurationProvider
{
  /// <summary>
  /// The machine type this configuration provider handles. Must match a
  /// <see cref="MachineTypeAttribute.Name"/> provided by the same plugin.
  /// </summary>
  string MachineType { get; }

  /// <summary>
  /// Configures the machine, returning the updated machine. Throw
  /// <see cref="Overseer.Server.Integration.Common.OverseerException"/> to surface a validation
  /// message to the user.
  /// </summary>
  Task<Machine> ConfigureAsync(Machine machine, CancellationToken cancellationToken = default);
}

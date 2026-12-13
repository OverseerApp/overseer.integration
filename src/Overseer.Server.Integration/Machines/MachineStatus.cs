using System.Text.Json.Serialization;

namespace Overseer.Server.Integration.Machines;

/// <summary>
/// A point in time snapshot of a machine's state, emitted by a provider.
///
/// Statuses are compared by value to suppress redundant updates, and they cross the plugin
/// process boundary, so this type must stay a plain serializable DTO.
/// </summary>
public record MachineStatus
{
  /// <summary>
  /// Schema version of this payload, for forward compatibility across the plugin boundary.
  /// </summary>
  public int SchemaVersion { get; init; } = PluginContract.StatusSchemaVersion;

  /// <summary>
  /// A unique identifier for this status update, used for tracking and correlation purposes.
  /// This is not the id of the machine, but rather a unique id for this specific status update.
  /// It can be used by clients to determine if a status update is new or if it has already been processed.
  /// </summary>
  public Guid Id { get; init; } = Guid.NewGuid();

  /// <summary>
  /// The id of the configured machine that this status is for
  /// </summary>
  public int MachineId { get; init; }

  /// <summary>
  /// The current state of the machine
  /// </summary>
  [JsonConverter(typeof(JsonStringEnumConverter))]
  public MachineState State { get; init; }

  /// <summary>
  /// The total amount of time the machine has been operational
  /// </summary>
  public int ElapsedJobTime { get; init; }

  /// <summary>
  /// The estimated time remaining for a job
  /// </summary>
  public int EstimatedTimeRemaining { get; init; }

  /// <summary>
  /// The percentage of completion
  /// </summary>
  public double Progress { get; init; }

  /// <summary>
  /// The current temperatures for each heater, the key is the heater index defined by the machine.
  /// </summary>
  public Dictionary<int, MachineTemperatureStatus> Temperatures { get; init; } = [];
}

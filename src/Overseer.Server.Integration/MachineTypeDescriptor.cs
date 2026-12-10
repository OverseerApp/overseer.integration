using Overseer.Server.Integration.Machines;

namespace Overseer.Server.Integration;

/// <summary>
/// Describes a machine type a plugin contributes, including the properties the client should render
/// when adding or editing a machine of that type.
///
/// Plugins derive this from their own <see cref="MachineTypeAttribute"/> and
/// <see cref="MachinePropertyAttribute"/> declarations; the host never reflects over plugin
/// assemblies to discover it.
/// </summary>
public record MachineTypeDescriptor
{
  /// <summary>
  /// The machine type name, matching <see cref="MachineTypeAttribute.Name"/> and
  /// <see cref="Machine.MachineType"/>.
  /// </summary>
  public required string Name { get; init; }

  /// <summary>
  /// The properties the client should display for this machine type.
  /// </summary>
  public IReadOnlyList<MachinePropertyDescriptor> Properties { get; init; } = [];
}

/// <summary>
/// UI metadata for a single entry in <see cref="Machine.Properties"/>.
/// </summary>
public record MachinePropertyDescriptor
{
  /// <summary>
  /// The key used in the machine's property bag.
  /// </summary>
  public required string PropertyName { get; init; }

  public string? DisplayName { get; init; }

  public MachinePropertyDisplayType DisplayType { get; init; } = MachinePropertyDisplayType.Both;

  public string? Description { get; init; }

  public bool IsRequired { get; init; }

  public bool IsSensitive { get; init; }

  public bool IsIgnored { get; init; }

  /// <summary>
  /// When provided, the client renders a selection control instead of a free text field.
  /// </summary>
  public string[]? Options { get; init; }
}

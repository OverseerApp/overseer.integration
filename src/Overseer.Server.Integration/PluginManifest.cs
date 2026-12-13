using System.Text.Json.Serialization;

namespace Overseer.Server.Integration;

/// <summary>
/// The <c>plugin.json</c> manifest shipped inside a plugin package and written at install time.
///
/// The manifest is the only thing the host reads before loading a plugin: it names the entry point
/// and declares the contract range, so the host never has to guess by globbing assemblies.
/// </summary>
public record PluginManifest
{
  /// <summary>
  /// Stable plugin id, also used as the install directory name.
  /// </summary>
  [JsonPropertyName("id")]
  public required string Id { get; init; }

  [JsonPropertyName("name")]
  public required string Name { get; init; }

  [JsonPropertyName("author")]
  public string? Author { get; init; }

  [JsonPropertyName("description")]
  public string? Description { get; init; }

  [JsonPropertyName("license")]
  public string? License { get; init; }

  [JsonPropertyName("githubRepository")]
  public string? GithubRepository { get; init; }

  [JsonPropertyName("version")]
  public required string Version { get; init; }

  /// <summary>
  /// The managed assembly containing the entry point, relative to the plugin directory.
  /// </summary>
  [JsonPropertyName("entry")]
  public required string Entry { get; init; }

  /// <summary>
  /// The fully qualified type name implementing <see cref="IOverseerPlugin"/>.
  /// </summary>
  [JsonPropertyName("entryType")]
  public required string EntryType { get; init; }

  /// <summary>
  /// Contract compatibility range. The host loads the plugin only when its own contract version
  /// satisfies both bounds.
  /// </summary>
  [JsonPropertyName("contract")]
  public PluginContractRange Contract { get; init; } = new();

  /// <summary>
  /// Lowercase hex SHA-256 of the published package. Verified before extraction.
  /// </summary>
  [JsonPropertyName("sha256")]
  public string? Sha256 { get; init; }

  /// <summary>
  /// Host features the plugin uses. Declared in the manifest so the host can advertise capabilities
  /// (and validate the plugin) before loading any of its code.
  /// </summary>
  [JsonPropertyName("capabilities")]
  [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<PluginCapabilities>))]
  public PluginCapabilities Capabilities { get; init; } = PluginCapabilities.MachineProvider;

  /// <summary>
  /// True when the plugin's contract range includes <paramref name="contractVersion"/>.
  /// </summary>
  public bool IsCompatibleWith(Version contractVersion) => Contract.IsSatisfiedBy(contractVersion);
}

/// <summary>
/// An inclusive version range for contract compatibility. <see cref="Max"/> may be a partial version
/// such as "2" or "2.1", meaning "any version with that prefix".
/// </summary>
public record PluginContractRange(
  [property: JsonPropertyName("min")] string Min = "2.0.0",
  [property: JsonPropertyName("max")] string? Max = null)
{
  public bool IsSatisfiedBy(Version version)
  {
    if (!Version.TryParse(Min, out var min))
      return false;

    if (version < min)
      return false;

    if (string.IsNullOrWhiteSpace(Max))
      return true;

    var max = Max.Trim();

    // A partial version ("2" or "2.1") is a prefix bound: any version with that prefix is allowed.
    // A full version ("2.0.5") is an inclusive numeric upper bound.
    if (max.Split('.').Length < 3)
    {
      var text = version.ToString();
      return text == max || text.StartsWith(max + ".", StringComparison.Ordinal);
    }

    // A malformed full bound is a manifest error, not an open-ended range: an unusable upper bound
    // must fail closed rather than silently admit every newer (possibly incompatible) host.
    return Version.TryParse(max, out var maxVersion) && version <= maxVersion;
  }
}

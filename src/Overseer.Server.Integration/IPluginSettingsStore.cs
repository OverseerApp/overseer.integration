namespace Overseer.Server.Integration;

/// <summary>
/// Persistent key/value storage scoped to a single plugin. Values are stored as JSON.
/// </summary>
public interface IPluginSettingsStore
{
  /// <summary>
  /// Reads a value, returning <paramref name="defaultValue"/> when the key is absent.
  /// </summary>
  Task<T?> GetAsync<T>(string key, T? defaultValue = default, CancellationToken cancellationToken = default);

  /// <summary>
  /// Writes a value. A null value removes the key.
  /// </summary>
  Task SetAsync<T>(string key, T? value, CancellationToken cancellationToken = default);

  /// <summary>
  /// Removes a key.
  /// </summary>
  Task RemoveAsync(string key, CancellationToken cancellationToken = default);
}

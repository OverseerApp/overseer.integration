using System.Text.Json;

namespace Overseer.Server.Integration.Machines;

/// <summary>
/// The persistent, wire-safe storage for machine specific data.
///
/// Values are stored as <see cref="JsonElement"/> so that a machine can cross a process
/// boundary without losing fidelity. Always read and write through
/// <see cref="Machine.GetProperty{T}"/> / <see cref="Machine.SetProperty{T}"/> rather than
/// touching the dictionary directly, unless you need to work with raw JSON.
/// </summary>
public class MachinePropertyBag : Dictionary<string, JsonElement>
{
  public MachinePropertyBag() { }

  public MachinePropertyBag(IDictionary<string, JsonElement> source)
    : base(source) { }

  /// <summary>
  /// Reads a value, converting from JSON when necessary. Returns <paramref name="defaultValue"/>
  /// when the key is absent or the value cannot be converted.
  /// </summary>
  public T? Get<T>(string key, T? defaultValue = default)
  {
    if (!TryGetValue(key, out var element))
      return defaultValue;

    if (element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
      return defaultValue;

    try
    {
      if (typeof(T) == typeof(string) && element.ValueKind != JsonValueKind.String)
        return defaultValue;

      var value = element.Deserialize<T>(MachineJson.Options);
      return value ?? defaultValue;
    }
    catch (JsonException)
    {
      return defaultValue;
    }
  }

  /// <summary>
  /// Writes a value, serializing it to JSON. A null value removes the key.
  /// </summary>
  public void Set<T>(string key, T? value)
  {
    if (value is null)
    {
      Remove(key);
      return;
    }

    this[key] = JsonSerializer.SerializeToElement(value, MachineJson.Options);
  }
}

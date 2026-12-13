using System.Text.Json;
using System.Text.Json.Serialization;

namespace Overseer.Server.Integration.Machines;

/// <summary>
/// Shared JSON options used when machine data crosses a boundary. Enum members are written as
/// strings so that wire payloads stay readable and stable across enum reordering.
/// </summary>
public static class MachineJson
{
  public static readonly JsonSerializerOptions Options = new()
  {
    PropertyNameCaseInsensitive = true,
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    Converters = { new JsonStringEnumConverter() },
  };
}

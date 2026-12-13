using System.Text.Json;
using Overseer.Server.Integration.Machines;

namespace Overseer.Server.Integration.Tests;

/// <summary>
/// Statuses are compared by value to suppress redundant updates, so equality must ignore the
/// per-update <see cref="MachineStatus.Id"/> and compare temperatures by content.
/// </summary>
public class MachineStatusEqualityTests
{
  static MachineStatus Snapshot(Guid? id = null) => new()
  {
    Id = id ?? Guid.NewGuid(),
    MachineId = 7,
    State = MachineState.Operational,
    ElapsedJobTime = 120,
    EstimatedTimeRemaining = 30,
    Progress = 42.5,
    Temperatures = new Dictionary<int, MachineTemperatureStatus>
    {
      [0] = new() { HeaterIndex = 0, Actual = 200.5, Target = 210 },
      [1] = new() { HeaterIndex = 1, Actual = 65.25, Target = 70 },
    },
  };

  [Fact]
  public void Identical_snapshots_with_different_update_ids_are_equal()
  {
    Assert.Equal(Snapshot(), Snapshot());
    Assert.True(Snapshot() == Snapshot());
  }

  [Fact]
  public void Identical_snapshots_with_different_update_ids_share_a_hash()
  {
    Assert.Equal(Snapshot().GetHashCode(), Snapshot().GetHashCode());
  }

  [Fact]
  public void Temperature_entries_are_compared_by_value_not_by_reference()
  {
    var first = Snapshot();
    var second = Snapshot();

    foreach (var key in second.Temperatures.Keys)
    {
      second.Temperatures[key] = new MachineTemperatureStatus
      {
        HeaterIndex = first.Temperatures[key].HeaterIndex,
        Actual = first.Temperatures[key].Actual,
        Target = first.Temperatures[key].Target,
      };
    }

    Assert.Equal(first, second);
  }

  [Fact]
  public void Insertion_order_does_not_affect_equality_or_hash()
  {
    var baseline = Snapshot();
    var reordered = new MachineStatus
    {
      MachineId = 7,
      State = MachineState.Operational,
      ElapsedJobTime = 120,
      EstimatedTimeRemaining = 30,
      Progress = 42.5,
      Temperatures = new Dictionary<int, MachineTemperatureStatus>
      {
        [1] = new() { HeaterIndex = 1, Actual = 65.25, Target = 70 },
        [0] = new() { HeaterIndex = 0, Actual = 200.5, Target = 210 },
      },
    };

    Assert.Equal(baseline, reordered);
    Assert.Equal(baseline.GetHashCode(), reordered.GetHashCode());
  }

  [Theory]
  [InlineData(1)]
  [InlineData(2)]
  [InlineData(4)]
  [InlineData(8)]
  [InlineData(16)]
  public void Dictionary_hashing_is_order_independent(int count)
  {
    MachineStatus Build(bool reverse) => new()
    {
      MachineId = 7,
      State = MachineState.Operational,
      ElapsedJobTime = 120,
      EstimatedTimeRemaining = 30,
      Progress = 42.5,
      Temperatures = (reverse
        ? Enumerable.Range(0, count).Reverse()
        : Enumerable.Range(0, count)).ToDictionary(i => i, i => new MachineTemperatureStatus { HeaterIndex = i, Actual = i + 0.5, Target = i + 1 }),
    };

    var ascending = Build(false);
    var descending = Build(true);

    Assert.Equal(ascending, descending);
    Assert.Equal(ascending.GetHashCode(), descending.GetHashCode());
  }

  [Fact]
  public void Differences_in_state_are_detected()
  {
    var baseline = Snapshot();

    Assert.NotEqual(baseline, baseline with { MachineId = 8 });
    Assert.NotEqual(baseline, baseline with { State = MachineState.Paused });
    Assert.NotEqual(baseline, baseline with { ElapsedJobTime = 121 });
    Assert.NotEqual(baseline, baseline with { EstimatedTimeRemaining = 31 });
    Assert.NotEqual(baseline, baseline with { Progress = 42.6 });
  }

  [Fact]
  public void Differences_in_temperatures_are_detected()
  {
    var baseline = Snapshot();

    var changed = Snapshot();
    changed.Temperatures[0].Actual = 999;
    Assert.NotEqual(baseline, changed);

    var removed = Snapshot();
    removed.Temperatures.Remove(1);
    Assert.NotEqual(baseline, removed);

    var added = Snapshot();
    added.Temperatures[2] = new MachineTemperatureStatus { HeaterIndex = 2 };
    Assert.NotEqual(baseline, added);
  }

  [Fact]
  public void Null_and_empty_statuses_behave()
  {
    Assert.False(Snapshot().Equals(null));
    Assert.Equal(new MachineStatus(), new MachineStatus());

    var withEmpty = new MachineStatus { MachineId = 1 };
    var withTemp = new MachineStatus { MachineId = 1 };
    withTemp.Temperatures[0] = new MachineTemperatureStatus { HeaterIndex = 0 };
    Assert.NotEqual(withEmpty, withTemp);
  }
}

/// <summary>
/// The manifest is deserialized from <c>plugin.json</c> as written by plugin authors, so every
/// property must bind from its documented JSON name without a special serializer policy.
/// </summary>
public class PluginManifestSerializationTests
{
  const string Documented = """
    {
      "id": "custom-plugin",
      "name": "Custom",
      "version": "1.0.0",
      "entry": "Overseer.Custom.dll",
      "entryType": "Overseer.Custom.CustomPlugin",
      "capabilities": "MachineProvider",
      "contract": { "min": "2.1.0", "max": "2" }
    }
    """;

  [Fact]
  public void Contract_range_binds_from_documented_names_with_default_options()
  {
    var manifest = JsonSerializer.Deserialize<PluginManifest>(Documented)!;

    Assert.Equal("2.1.0", manifest.Contract.Min);
    Assert.Equal("2", manifest.Contract.Max);
  }

  [Fact]
  public void Required_fields_bind_from_documented_names_with_default_options()
  {
    var manifest = JsonSerializer.Deserialize<PluginManifest>(Documented)!;

    Assert.Equal("custom-plugin", manifest.Id);
    Assert.Equal("Custom", manifest.Name);
    Assert.Equal("1.0.0", manifest.Version);
    Assert.Equal("Overseer.Custom.dll", manifest.Entry);
    Assert.Equal("Overseer.Custom.CustomPlugin", manifest.EntryType);
    Assert.Equal(PluginCapabilities.MachineProvider, manifest.Capabilities);
  }

  [Fact]
  public void Contract_range_survives_a_round_trip()
  {
    var manifest = new PluginManifest
    {
      Id = "custom-plugin",
      Name = "Custom",
      Version = "1.0.0",
      Entry = "Overseer.Custom.dll",
      EntryType = "Overseer.Custom.CustomPlugin",
      Contract = new PluginContractRange("2.1.0", "2"),
    };

    var roundTripped = JsonSerializer.Deserialize<PluginManifest>(JsonSerializer.Serialize(manifest))!;

    Assert.Equal(manifest.Contract.Min, roundTripped.Contract.Min);
    Assert.Equal(manifest.Contract.Max, roundTripped.Contract.Max);
  }

  [Fact]
  public void Manifest_without_required_fields_is_rejected()
  {
    const string Missing = """
      {
        "entry": "Overseer.MyAnalyzer.dll",
        "entryType": "Overseer.MyAnalyzer.MyAnalyzerPlugin"
      }
      """;

    Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<PluginManifest>(Missing));
  }
}

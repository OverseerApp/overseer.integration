using System.Text.Json;
using Overseer.Server.Integration.Machines;

namespace Overseer.Server.Integration.Tests;

public class MachinePropertyBagTests
{
  [Fact]
  public void Set_and_Get_roundtrip_primitives()
  {
    var machine = new Machine();
    machine.SetProperty("ApiKey", "secret");
    machine.SetProperty("Port", 7125);
    machine.SetProperty("Enabled", true);

    Assert.Equal("secret", machine.GetProperty<string>("ApiKey"));
    Assert.Equal(7125, machine.GetProperty<int>("Port"));
    Assert.True(machine.GetProperty<bool>("Enabled"));
  }

  [Fact]
  public void Get_returns_default_for_missing_key()
  {
    var machine = new Machine();
    Assert.Null(machine.GetProperty<string>("Missing"));
    Assert.Equal(42, machine.GetProperty("Missing", 42));
  }

  [Fact]
  public void SetProperty_null_removes_key()
  {
    var machine = new Machine();
    machine.SetProperty<string>("Temp", "value");
    Assert.True(machine.Properties.ContainsKey("Temp"));

    machine.SetProperty<string?>("Temp", null);
    Assert.False(machine.Properties.ContainsKey("Temp"));
  }

  [Fact]
  public void Roundtrips_complex_objects()
  {
    var machine = new Machine();
    machine.SetProperty("Cameras", new Dictionary<string, string> { ["front"] = "http://a/stream" });

    var cameras = machine.GetProperty<Dictionary<string, string>>("Cameras");
    Assert.NotNull(cameras);
    Assert.Equal("http://a/stream", cameras!["front"]);
  }

  [Fact]
  public void Survives_json_serialization()
  {
    // This is the property that makes the bag safe to send across a process boundary.
    var machine = new Machine { Name = "Printer", MachineType = "Moonraker" };
    machine.SetProperty("Port", 7125);
    machine.SetProperty("Tools", new[] { "bed", "hotend" });

    var json = JsonSerializer.Serialize(machine, MachineJson.Options);
    var restored = JsonSerializer.Deserialize<Machine>(json, MachineJson.Options);

    Assert.NotNull(restored);
    Assert.Equal("Printer", restored!.Name);
    Assert.Equal(7125, restored.GetProperty<int>("Port"));
    Assert.Equal(["bed", "hotend"], restored.GetProperty<string[]>("Tools")!);
  }

  [Fact]
  public void Tolerates_malformed_values()
  {
    var bag = new MachinePropertyBag { ["bad"] = JsonDocument.Parse("\"not-a-number\"").RootElement };
    Assert.Equal(0, bag.Get<int>("bad"));
    Assert.Equal(7, bag.Get("bad", 7));
  }
}

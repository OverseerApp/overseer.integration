using Overseer.Server.Integration;

namespace Overseer.Server.Integration.Tests;

public class PluginContractRangeTests
{
  [Theory]
  [InlineData("2.0.0", null, "2.0.0", true)]
  [InlineData("2.0.0", null, "2.5.1", true)]
  [InlineData("2.0.0", null, "1.9.9", false)]
  [InlineData("2.0.0", "2", "2.9.9", true)]
  [InlineData("2.0.0", "2", "3.0.0", false)]
  [InlineData("2.0.0", "2.1", "2.1.7", true)]
  [InlineData("2.0.0", "2.1", "2.2.0", false)]
  [InlineData("2.0.0", "2.0.5", "2.0.3", true)]
  [InlineData("2.0.0", "2.0.5", "2.0.6", false)]
  [InlineData("not-a-version", null, "2.0.0", false)]
  // A malformed full upper bound must fail closed instead of admitting every newer host.
  [InlineData("2.0.0", "2.0.x", "2.0.1", false)]
  [InlineData("2.0.0", "2.0.x", "99.0.0", false)]
  [InlineData("2.0.0", "2.0.5.5.5", "2.0.0", false)]
  [InlineData("2.0.0", "garbage", "3.0.0", false)]
  public void IsSatisfiedBy_matches_expected(string min, string? max, string version, bool expected)
  {
    var range = new PluginContractRange(min, max);
    Assert.Equal(expected, range.IsSatisfiedBy(Version.Parse(version)));
  }

  [Fact]
  public void Manifest_IsCompatibleWith_uses_contract_range()
  {
    var manifest = new PluginManifest
    {
      Id = "overseer.test",
      Name = "Test",
      Version = "1.0.0",
      Entry = "Overseer.Test.dll",
      EntryType = "Overseer.Test.TestPlugin",
      Contract = new PluginContractRange("2.0.0", "2"),
    };

    Assert.True(manifest.IsCompatibleWith(Version.Parse(PluginContract.Version)));
    Assert.False(manifest.IsCompatibleWith(Version.Parse("3.0.0")));
  }
}

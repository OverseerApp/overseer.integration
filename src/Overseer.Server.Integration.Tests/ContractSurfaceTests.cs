using System.Reflection;

namespace Overseer.Server.Integration.Tests;

/// <summary>
/// Guards the plugin boundary. The contract assembly is shipped as a NuGet package and loaded into
/// separate plugin processes, so accidental growth (host dependencies, extra public surface) is a
/// breaking change that should fail loudly here rather than in the field.
///
/// When a contract change is intentional, regenerate the snapshot with:
///   $env:OVERSEER_UPDATE_API_SNAPSHOT = "1"; dotnet test --filter Public_surface
/// and commit the resulting PublicApi.approved.txt.
/// </summary>
public class ContractSurfaceTests
{
  private static readonly Assembly ContractAssembly = typeof(IOverseerPlugin).Assembly;

  [Fact]
  public void Contract_does_not_reference_the_di_container()
  {
    var offenders = ContractAssembly
      .GetReferencedAssemblies()
      .Where(a => a.Name is "Microsoft.Extensions.DependencyInjection" or "Microsoft.Extensions.DependencyInjection.Abstractions")
      .Select(a => a.Name)
      .ToArray();

    Assert.Empty(offenders);
  }

  [Fact]
  public void Public_surface_matches_the_approved_snapshot()
  {
    var actual = PublicSurface();

    if (Environment.GetEnvironmentVariable("OVERSEER_UPDATE_API_SNAPSHOT") == "1")
    {
      File.WriteAllText(SnapshotPath(), actual);
      return;
    }

    Assert.True(File.Exists(SnapshotPath()), $"Public API snapshot missing at {SnapshotPath()}. Regenerate it as described in this class's remarks.");

    var approved = File.ReadAllText(SnapshotPath()).ReplaceLineEndings().Trim();
    Assert.Equal(approved, actual);
  }

  /// <summary>
  /// Walks up from the test output directory to the project directory so the snapshot can be read and
  /// rewritten in place during development.
  /// </summary>
  static string SnapshotPath()
  {
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Overseer.Server.Integration.Tests.csproj")))
    {
      dir = dir.Parent;
    }

    return Path.Combine(dir?.FullName ?? AppContext.BaseDirectory, "PublicApi.approved.txt");
  }

  static string PublicSurface()
  {
    var lines = ContractAssembly
      .GetExportedTypes()
      .OrderBy(t => t.FullName, StringComparer.Ordinal)
      .SelectMany(Describe);

    return string.Join(Environment.NewLine, lines);
  }

  static IEnumerable<string> Describe(Type type)
  {
    yield return $"{(type.IsInterface ? "interface" : type.IsEnum ? "enum" : type.IsValueType ? "struct" : "class")} {type.FullName}";

    foreach (var member in type
      .GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
      .OrderBy(m => m.Name, StringComparer.Ordinal))
    {
      yield return $"  {member.MemberType} {member.Name}";
    }
  }
}

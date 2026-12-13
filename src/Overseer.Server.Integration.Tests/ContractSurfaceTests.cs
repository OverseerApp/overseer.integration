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
    yield return $"{KindOf(type)} {Format(type)}{BaseList(type)}";

    foreach (var member in type
      .GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
      .OrderBy(m => m.Name, StringComparer.Ordinal)
      .ThenBy(m => SignatureOf(m), StringComparer.Ordinal))
    {
      yield return $"  {SignatureOf(member)}";
    }
  }

  static string KindOf(Type type)
    => type.IsInterface ? "interface"
      : type.IsEnum ? "enum"
      : type.IsValueType ? "struct"
      : "class";

  /// <summary>
  /// Interfaces a type declares, so replacing or dropping one is visible to the snapshot.
  /// </summary>
  static string BaseList(Type type)
  {
    var names = type.GetInterfaces().Select(Format).OrderBy(n => n, StringComparer.Ordinal).ToList();

    if (!type.IsInterface && type.BaseType is not null && type.BaseType != typeof(object))
    {
      names.Add(Format(type.BaseType));
    }

    return names.Count == 0 ? string.Empty : " : " + string.Join(", ", names);
  }

  /// <summary>
  /// A member rendered with everything a consumer binds against: parameter types, return type,
  /// property type, and constant values. Comparing only kind + name would let a breaking signature
  /// change (new parameter, changed return type) pass the snapshot untouched.
  /// </summary>
  static string SignatureOf(MemberInfo member)
  {
    switch (member)
    {
      case MethodInfo method:
      {
        var parameters = string.Join(", ", method.GetParameters().Select(DescribeParameter));
        var generics = method.IsGenericMethodDefinition ? $"<{string.Join(", ", method.GetGenericArguments().Select(Format))}>" : string.Empty;
        return $"Method {method.Name}{generics}({parameters}) : {Format(method.ReturnType)}";
      }
      case ConstructorInfo ctor:
      {
        var parameters = string.Join(", ", ctor.GetParameters().Select(DescribeParameter));
        return $"Constructor .ctor({parameters})";
      }
      case PropertyInfo property:
      {
        var accessors = (property.GetMethod is not null ? "get;" : string.Empty) + (property.SetMethod is not null ? "set;" : string.Empty);
        return $"Property {property.Name} : {Format(property.PropertyType)} {{{accessors}}}";
      }
      case FieldInfo field:
      {
        // Enum members and constants are the values consumers compile against.
        var value = field.IsLiteral ? $" = {field.GetRawConstantValue()}" : string.Empty;
        return $"Field {field.Name} : {Format(field.FieldType)}{value}";
      }
      case EventInfo eventInfo:
        return $"Event {eventInfo.Name} : {Format(eventInfo.EventHandlerType!)}";
      case Type nested:
        return $"NestedType {nested.Name}";
      default:
        return $"{member.MemberType} {member.Name}";
    }
  }

  static string DescribeParameter(ParameterInfo parameter)
    => $"{Format(parameter.ParameterType)} {parameter.Name}";

  static string Format(Type type)
  {
    if (!type.IsGenericType)
      return type.FullName ?? type.Name;

    var fullName = type.FullName ?? type.Name;
    var tick = fullName.IndexOf('`');
    var root = tick > 0 ? fullName[..tick] : fullName;
    var args = string.Join(", ", type.GetGenericArguments().Select(Format));

    return $"{root}{{{args}}}";
  }
}

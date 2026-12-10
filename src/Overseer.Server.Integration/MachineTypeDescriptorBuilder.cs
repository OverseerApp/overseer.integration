using System.Reflection;

namespace Overseer.Server.Integration;

/// <summary>
/// Builds <see cref="MachineTypeDescriptor"/> values from a plugin's own types.
///
/// Reflection happens inside the plugin, never in the host, so the host does not need to inspect
/// plugin assemblies.
/// </summary>
public static class MachineTypeDescriptorBuilder
{
  /// <summary>
  /// Scans <paramref name="assembly"/> for classes carrying <see cref="Machines.MachineTypeAttribute"/>
  /// and produces a descriptor for each.
  /// </summary>
  public static IReadOnlyList<MachineTypeDescriptor> FromAssembly(Assembly assembly)
  {
    Type[] types;
    try
    {
      types = assembly.GetTypes();
    }
    catch (ReflectionTypeLoadException ex)
    {
      types = [.. ex.Types.Where(t => t is not null).Cast<Type>()];
    }

    return [.. types.Where(t => t is { IsClass: true, IsAbstract: false } && t.GetCustomAttribute<Machines.MachineTypeAttribute>() is not null).Select(FromType)];
  }

  public static MachineTypeDescriptor FromType(Type machineType)
  {
    var typeAttr =
      machineType.GetCustomAttribute<Machines.MachineTypeAttribute>()
      ?? throw new ArgumentException($"{machineType.Name} does not declare a {nameof(Machines.MachineTypeAttribute)}.", nameof(machineType));

    var properties = machineType
      .GetProperties(BindingFlags.Public | BindingFlags.Instance)
      .Select(p => new { Property = p, Attribute = p.GetCustomAttribute<Machines.MachinePropertyAttribute>() })
      .Where(x => x.Attribute is not null)
      .Select(x => new MachinePropertyDescriptor
      {
        PropertyName = x.Property.Name,
        DisplayName = x.Attribute!.DisplayName,
        DisplayType = x.Attribute.DisplayType,
        Description = x.Attribute.Description,
        IsRequired = x.Attribute.IsRequired,
        IsSensitive = x.Attribute.IsSensitive,
        IsIgnored = x.Attribute.IsIgnored,
        Options = x.Attribute.Options,
      });

    return new MachineTypeDescriptor { Name = typeAttr.Name, Properties = [.. properties] };
  }
}

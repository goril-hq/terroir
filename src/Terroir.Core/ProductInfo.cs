using System.Reflection;

namespace Terroir.Core;

/// <summary>Identity of this build.</summary>
public static class ProductInfo
{
    public const string Name = "terroir";

    public static string Version { get; } =
        typeof(ProductInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            .Split('+')[0]
        ?? "0.0.0";
}

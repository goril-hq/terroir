namespace Terroir.Core.Platform;

/// <summary>
/// Where the system keeps its data (ADR 0004, 0008): outside every repository and every
/// <c>.agentic/</c> folder, never touched by a reinstall. Inside the container it is the
/// bind-mounted <c>/data</c>, passed through <c>TERROIR_DATA</c>.
/// </summary>
public static class DataRoot
{
    public const string OverrideVariable = "TERROIR_DATA";

    public static string Resolve(IHostEnvironment host)
    {
        var overridden = host.GetVariable(OverrideVariable);
        if (!string.IsNullOrWhiteSpace(overridden))
        {
            return overridden;
        }

        return host.Os switch
        {
            HostOs.Windows => Join(host.Os, Require(host, "LOCALAPPDATA"), "terroir", "data"),
            HostOs.MacOS => Join(host.Os, host.HomeDirectory, "Library", "Application Support", "terroir", "data"),
            _ => Join(host.Os, XdgDataHome(host), "terroir", "data"),
        };
    }

    private static string XdgDataHome(IHostEnvironment host)
    {
        var xdg = host.GetVariable("XDG_DATA_HOME");
        return string.IsNullOrWhiteSpace(xdg) ? Join(HostOs.Linux, host.HomeDirectory, ".local", "share") : xdg;
    }

    private static string Require(IHostEnvironment host, string name) =>
        host.GetVariable(name) is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"{name} is not set; set {OverrideVariable} to choose the data root.");

    // Joins with the separator of the target OS, not of the OS running the code, so tests of every
    // OS give the same result on any machine.
    internal static string Join(HostOs os, params string[] parts)
    {
        var separator = os == HostOs.Windows ? '\\' : '/';
        return string.Join(separator, parts.Select((p, i) => i == 0 ? p.TrimEnd('\\', '/') : p.Trim('\\', '/')));
    }
}

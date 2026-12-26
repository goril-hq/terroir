using Root = Terroir.Core.Platform.DataRoot;

namespace Terroir.Core.Platform;

/// <summary>
/// Where the installed service lives on each operating system: its account, binary, settings file,
/// data root and local socket. Paths use the separator of the target OS, so every layout can be
/// tested on any machine.
/// </summary>
public sealed record InstallLayout(string Account, string BinaryPath, string ConfigFile, string DataRoot, string SocketPath, string? ClientsGroup)
{
    /// <summary>
    /// The nonce door's folder (design, slice (c) 2): <c>nonce</c> beside service.json, in the
    /// configuration folder only administrators (root) can write. Install and upgrade create it.
    /// </summary>
    public string NonceDir => NonceDirOf(ConfigFile);

    /// <summary>The nonce folder beside a service config file: the one rule, for the layout and the door client.</summary>
    public static string NonceDirOf(string configFile)
    {
        var cut = configFile.LastIndexOfAny(['/', '\\']);
        return configFile[..(cut + 1)] + "nonce";
    }

    public static InstallLayout For(IHostEnvironment host)
    {
        var os = host.Os;
        switch (os)
        {
            case HostOs.Windows:
                var programFiles = Require(host, "ProgramFiles");
                var programData = Require(host, "ProgramData");
                return new InstallLayout(
                    @"NT SERVICE\terroir",
                    Root.Join(os, programFiles, "terroir", "terroir.exe"),
                    Root.Join(os, programData, "terroir", "config", "service.json"),
                    Root.Join(os, programData, "terroir", "data"),
                    Root.Join(os, programData, "terroir", "run", "terroir.sock"),
                    null);
            case HostOs.MacOS:
                const string support = "/Library/Application Support/terroir";
                return new InstallLayout(
                    "_terroir",
                    "/usr/local/libexec/terroir/terroir",
                    Root.Join(os, support, "config", "service.json"),
                    Root.Join(os, support, "data"),
                    "/var/run/terroir/terroir.sock",
                    "_terroir-clients");
            default:
                return new InstallLayout(
                    "terroir",
                    "/opt/terroir/terroir",
                    "/etc/terroir/service.json",
                    "/var/lib/terroir",
                    "/run/terroir/terroir.sock",
                    "terroir-clients");
        }
    }

    /// <summary>
    /// The layout's config file, socket and data root, which need only ProgramData on Windows (as
    /// the hook finds them), so a host without ProgramFiles still recognises its install. Null when
    /// ProgramData is not set.
    /// </summary>
    public static (string ConfigFile, string SocketPath, string DataRoot)? ServicePaths(IHostEnvironment host)
    {
        if (host.Os != HostOs.Windows)
        {
            var layout = For(host);
            return (layout.ConfigFile, layout.SocketPath, layout.DataRoot);
        }

        if (host.GetVariable("ProgramData") is not { Length: > 0 } programData)
        {
            return null;
        }

        return (
            Root.Join(HostOs.Windows, programData, "terroir", "config", "service.json"),
            Root.Join(HostOs.Windows, programData, "terroir", "run", "terroir.sock"),
            Root.Join(HostOs.Windows, programData, "terroir", "data"));
    }

    private static string Require(IHostEnvironment host, string name) =>
        host.GetVariable(name) is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"{name} is not set; the Windows install layout needs it.");
}

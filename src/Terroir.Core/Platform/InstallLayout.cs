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
                    @"NT SERVICE\apdlc",
                    Root.Join(os, programFiles, "apdlc", "apdlc.exe"),
                    Root.Join(os, programData, "apdlc", "config", "service.json"),
                    Root.Join(os, programData, "apdlc", "data"),
                    Root.Join(os, programData, "apdlc", "run", "apdlc.sock"),
                    null);
            case HostOs.MacOS:
                const string support = "/Library/Application Support/apdlc";
                return new InstallLayout(
                    "_apdlc",
                    "/usr/local/libexec/apdlc/apdlc",
                    Root.Join(os, support, "config", "service.json"),
                    Root.Join(os, support, "data"),
                    "/var/run/apdlc/apdlc.sock",
                    "_apdlc-clients");
            default:
                return new InstallLayout(
                    "apdlc",
                    "/opt/apdlc/apdlc",
                    "/etc/apdlc/service.json",
                    "/var/lib/apdlc",
                    "/run/apdlc/apdlc.sock",
                    "apdlc-clients");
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
            Root.Join(HostOs.Windows, programData, "apdlc", "config", "service.json"),
            Root.Join(HostOs.Windows, programData, "apdlc", "run", "apdlc.sock"),
            Root.Join(HostOs.Windows, programData, "apdlc", "data"));
    }

    private static string Require(IHostEnvironment host, string name) =>
        host.GetVariable(name) is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"{name} is not set; the Windows install layout needs it.");
}

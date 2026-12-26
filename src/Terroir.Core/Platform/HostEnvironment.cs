using System.Runtime.InteropServices;

namespace Terroir.Core.Platform;

/// <summary>The operating systems the system supports (UR-08).</summary>
public enum HostOs
{
    Windows,
    Linux,
    MacOS,
}

/// <summary>
/// What the system reads from the machine it runs on. Injected everywhere, so that the behaviour of
/// every operating system can be tested on any of them.
/// </summary>
public interface IHostEnvironment
{
    HostOs Os { get; }

    string HomeDirectory { get; }

    string? GetVariable(string name);

    /// <summary>The names of the variables that are set, an empty value included; never their values.</summary>
    IEnumerable<string> VariableNames { get; }
}

/// <summary>The real machine.</summary>
public sealed class SystemHostEnvironment : IHostEnvironment
{
    public HostOs Os { get; } =
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? HostOs.Windows
        : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? HostOs.MacOS
        : HostOs.Linux;

    public string HomeDirectory { get; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public string? GetVariable(string name) => Environment.GetEnvironmentVariable(name);

    public IEnumerable<string> VariableNames => Environment.GetEnvironmentVariables().Keys.Cast<string>();
}

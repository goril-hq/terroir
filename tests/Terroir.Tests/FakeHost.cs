using Terroir.Core.Platform;

namespace Terroir.Tests;

internal sealed class FakeHost(HostOs os, string home, Dictionary<string, string>? variables = null) : IHostEnvironment
{
    private readonly Dictionary<string, string> _variables = variables ?? [];

    public HostOs Os { get; } = os;

    public string HomeDirectory { get; } = home;

    public string? GetVariable(string name) => _variables.TryGetValue(name, out var value) ? value : null;

    public IEnumerable<string> VariableNames => _variables.Keys;
}

/// <summary>What a test's child process inherits from the machine that runs the suite.</summary>
internal static class ChildEnvironment
{
    /// <summary>
    /// Removes every <c>APDLC_*</c> variable: a machine that still has the old service sets some, and
    /// the program and the hook refuse to run with one (<see cref="LegacyNames"/>).
    /// </summary>
    public static void RemoveLegacyNames(System.Diagnostics.ProcessStartInfo start)
    {
        foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("APDLC_", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            start.Environment.Remove(name);
        }
    }
}

/// <summary>A temporary directory deleted after the test.</summary>
internal sealed class TempDir : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("terroir-test-").FullName;

    public string Write(string relative, string content)
    {
        var full = System.IO.Path.Combine(Path, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder is harmless; never fail a test on cleanup.
        }
    }
}

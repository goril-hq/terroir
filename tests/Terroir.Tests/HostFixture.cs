using Terroir.Core.Hooks;
using Terroir.Core.Platform;

namespace Terroir.Tests;

/// <summary>
/// A folder seen two ways, as the service sees a Project: <see cref="HostRoot"/> is the Windows host
/// path hook payloads carry, <see cref="Local"/> is where the files really are. On Windows they are
/// the same folder, read directly. Elsewhere (CI on Linux, the container) the host path is a Windows
/// path translated by a path map, exactly as ADR 0011 deploys it, so the same tests prove both.
/// </summary>
internal sealed class HostFixture : IDisposable
{
    public HostFixture(string prefix = "terroir-fixture-")
    {
        Local = Directory.CreateTempSubdirectory(prefix).FullName;
        if (OperatingSystem.IsWindows())
        {
            HostRoot = Local;
            Paths = new DefaultPathResolver(PathMap.Parse(null), HostOs.Windows);
        }
        else
        {
            HostRoot = @"D:\fixture\" + System.IO.Path.GetFileName(Local);
            Paths = new DefaultPathResolver(PathMap.Parse($"{HostRoot}={Local}"), HostOs.Linux);
        }
    }

    /// <summary>The folder on this machine's disk.</summary>
    public string Local { get; }

    /// <summary>The same folder as a Windows host writes it in hook payloads.</summary>
    public string HostRoot { get; }

    public IPathResolver Paths { get; }

    /// <summary>A host path under the root, Windows separators.</summary>
    public string Host(params string[] parts) =>
        string.Join(@"\", new[] { HostRoot.TrimEnd('\\', '/') }.Concat(parts.Select(p => p.Replace('/', '\\'))));

    /// <summary>Writes a file under the root (relative path with / or \) and returns its host path.</summary>
    public string Write(string relative, string content)
    {
        var local = System.IO.Path.Combine([Local, .. relative.Split('/', '\\')]);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(local)!);
        File.WriteAllText(local, content);
        return Host(relative);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Local, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

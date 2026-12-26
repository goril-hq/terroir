using Terroir.Core.Rules;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Terroir.Core.Platform;

/// <summary>
/// The installed service's settings file (<c>service.json</c>): JSON with comments and trailing
/// commas, camelCase, unknown fields refused. A set environment variable wins over the file.
/// </summary>
public sealed record ServiceSettings(int Port, string Mode, string[] Packs, string? Socket, string[] Projects)
{
    public const int DefaultPort = 27613;

    public static ServiceSettings Default { get; } = new(DefaultPort, "shadow", [], null, []);

    public static ServiceSettings Load(string path)
    {
        if (!File.Exists(path))
        {
            return Default;
        }

        ServiceSettingsFile? file;
        try
        {
            file = JsonSerializer.Deserialize(File.ReadAllText(path), ServiceSettingsJson.Default.ServiceSettingsFile);
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{path}: {e.Message}", e);
        }

        var settings = new ServiceSettings(file?.Port ?? DefaultPort, file?.Mode ?? "shadow", file?.Packs ?? [], file?.Socket, file?.Projects ?? []);
        return settings.Validated($"{path}: ");
    }

    /// <summary>
    /// The settings of an install from before the rename, for the migrate script: read as this
    /// program reads its own, without the socket when it is one of <paramref name="defaultSockets"/>
    /// (the old layout's; <c>DroppedSocket</c> then names it). A missing file is an error here, and
    /// so are settings this program does not know, all named: dropping one would change the guard
    /// without a word.
    /// </summary>
    public static (ServiceSettings Settings, string? DroppedSocket) Import(string path, IReadOnlyList<string> defaultSockets)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"{path} does not exist", path);
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                var unknown = doc.RootElement.EnumerateObject().Select(p => p.Name)
                    .Where(name => name is not ("port" or "mode" or "packs" or "socket" or "projects")).Distinct().ToList();
                if (unknown.Count > 0)
                {
                    throw new InvalidDataException($"{path}: terroir does not know these settings: {string.Join(", ", unknown)}");
                }
            }
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{path}: {e.Message}", e);
        }

        var settings = Load(path);
        if (settings.Projects.Any(p => p is null || p.Any(char.IsControl)))
        {
            throw new InvalidDataException($"{path}: a Project root is empty or holds a control character");
        }

        // The service refuses these at its start, which here would be after the old one stopped.
        try
        {
            RemoteWritePolicy.ForPacks(settings.Packs);
        }
        catch (ArgumentException e)
        {
            throw new InvalidDataException($"{path}: {e.Message}", e);
        }

        return settings.Socket is { } socket && defaultSockets.Any(d => SamePath(d.Replace('/', '\\'), socket.Replace('/', '\\'), d.Contains('\\')))
            ? (settings with { Socket = null }, socket)
            : (settings, null);
    }

    public ServiceSettings WithEnvironment(IHostEnvironment host)
    {
        var result = this;
        if (Value(host, "TERROIR_PORT") is { } port)
        {
            result = int.TryParse(port, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number)
                ? result with { Port = number }
                : throw new InvalidDataException($"TERROIR_PORT must be a port number, not '{port}'");
        }

        if (Value(host, "TERROIR_MODE") is { } mode)
        {
            result = result with { Mode = ServiceMode.Parse(mode).ToString().ToLowerInvariant() };
        }

        if (Value(host, "TERROIR_PACKS") is { } packs)
        {
            result = result with { Packs = packs.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) };
        }

        if (Value(host, "TERROIR_SOCKET") is { } socket)
        {
            result = result with { Socket = socket };
        }

        return result.Validated("");
    }

    public ServiceSettings WithProject(string path) =>
        Projects.Any(p => SamePath(p, path)) ? this : this with { Projects = [.. Projects, path] };

    public ServiceSettings WithoutProject(string path) =>
        this with { Projects = Projects.Where(p => !SamePath(p, path)).ToArray() };

    /// <summary>
    /// Validates, then writes atomically: a temp file in the same folder replaces the target, so a
    /// reader (the service) never sees a half-written file, and an invalid value writes nothing.
    /// </summary>
    public void Save(string path)
    {
        Validated($"{path}: ");
        var full = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(full)!;
        Directory.CreateDirectory(directory);

        var file = new ServiceSettingsFile { Port = Port, Mode = Mode, Packs = Packs, Socket = Socket, Projects = Projects };
        var temp = Path.Combine(directory, $".{Path.GetFileName(full)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(file, ServiceSettingsJson.Default.ServiceSettingsFile) + "\n");
            File.Move(temp, full, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private ServiceSettings Validated(string prefix)
    {
        if (Port is < 1 or > 65535)
        {
            throw new InvalidDataException($"{prefix}port must be between 1 and 65535, not {Port}");
        }

        if (Mode is null || Mode != Mode.Trim() || Mode.Length == 0)
        {
            throw new InvalidDataException($"{prefix}mode must be 'shadow' or 'enforce', not '{Mode}'");
        }

        try
        {
            ServiceMode.Parse(Mode);
        }
        catch (InvalidDataException)
        {
            throw new InvalidDataException($"{prefix}mode must be 'shadow' or 'enforce', not '{Mode}'");
        }

        return this;
    }

    private static string? Value(IHostEnvironment host, string name) =>
        host.GetVariable(name) is { } v && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;

    // A Windows path (drive letter or backslash) compares ignoring case; a Unix path does not.
    private static bool SamePath(string a, string b)
    {
        var windows = a.Contains('\\') || (a.Length > 1 && a[1] == ':');
        return SamePath(a, b, windows);
    }

    private static bool SamePath(string a, string b, bool windows) =>
        string.Equals(a, b, windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}

/// <summary>The file's shape; defaults fill the fields a file leaves out.</summary>
internal sealed class ServiceSettingsFile
{
    public int Port { get; set; } = ServiceSettings.DefaultPort;

    public string Mode { get; set; } = "shadow";

    public string[] Packs { get; set; } = [];

    public string? Socket { get; set; }

    public string[] Projects { get; set; } = [];
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    WriteIndented = true)]
[JsonSerializable(typeof(ServiceSettingsFile))]
internal sealed partial class ServiceSettingsJson : JsonSerializerContext;

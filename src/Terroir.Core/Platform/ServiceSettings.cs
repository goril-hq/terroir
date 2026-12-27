using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using Terroir.Core.Projects;
using Terroir.Core.Rules;

namespace Terroir.Core.Platform;

/// <summary>
/// The installed service's settings file (<c>service.json</c>): JSON with comments and trailing
/// commas, camelCase, unknown fields refused. A set environment variable wins over the file.
/// <c>ProjectModes</c> gives a registered root (the key, spelled as in <c>Projects</c>) a mode of its
/// own, which wins over <c>Mode</c> and <c>TERROIR_MODE</c>; null when no root has one.
/// </summary>
public sealed record ServiceSettings(int Port, string Mode, string[] Packs, string? Socket, string[] Projects, IReadOnlyDictionary<string, string>? ProjectModes = null)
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
            var text = File.ReadAllText(path);
            file = JsonSerializer.Deserialize(text, ServiceSettingsJson.Default.ServiceSettingsFile);

            // The reader keeps the last of two equal keys, in silence. Only for the modes is that
            // refused: the rest of the file loads as it always did.
            if (file is not null)
            {
                using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                if (doc.RootElement.EnumerateObject().Count(p => p.NameEquals("projectModes")) > 1)
                {
                    throw new InvalidDataException($"{path}: projectModes is written twice");
                }

                if (file.ProjectModes is { } read && doc.RootElement.GetProperty("projectModes").EnumerateObject().Count() != read.Count)
                {
                    throw new InvalidDataException($"{path}: projectModes gives two modes to one root");
                }
            }
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{path}: {e.Message}", e);
        }

        var settings = new ServiceSettings(file?.Port ?? DefaultPort, file?.Mode ?? "shadow", file?.Packs ?? [], file?.Socket, file?.Projects ?? []);
        foreach (var (root, mode) in file?.ProjectModes ?? [])
        {
            if (settings.ProjectModes?.Keys.Any(k => SamePath(k, root)) is true)
            {
                throw new InvalidDataException($"{path}: projectModes gives two modes to {root}");
            }

            try
            {
                // A null value is no mode here: only an absent entry means the global one.
                settings = settings.WithProjectMode(root, mode ?? "");
            }
            catch (InvalidDataException e)
            {
                throw new InvalidDataException($"{path}: {e.Message}", e);
            }
        }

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
                    .Where(name => name is not ("port" or "mode" or "packs" or "socket" or "projects" or "projectModes")).Distinct().ToList();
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

    /// <summary>
    /// The settings with <paramref name="mode"/> (shadow or enforce) as the own mode of the registered
    /// root <paramref name="path"/>, or without one (null: the root follows the global mode again).
    /// A root that is not registered is refused: its mode would act on nothing.
    /// </summary>
    public ServiceSettings WithProjectMode(string path, string? mode)
    {
        if (Projects.FirstOrDefault(p => p is not null && SamePath(p, path)) is not { } root)
        {
            throw new InvalidDataException($"{path} is not a registered Project root, so it takes no mode: write the root as projects lists it, or register it first");
        }

        if (mode is not (null or "shadow" or "enforce"))
        {
            throw new InvalidDataException($"the mode of {root} must be 'shadow' or 'enforce', not '{mode}'");
        }

        var modes = ModesWithout(root);
        if (mode is not null)
        {
            if (HostPath.Normalise(root, null) is null)
            {
                throw new InvalidDataException($"{root} is not a full path, so no call lies under it and its mode would act on nothing: register the Project by its full path");
            }

            modes[root] = mode;
        }

        return this with { ProjectModes = modes.Count == 0 ? null : modes };
    }

    public ServiceSettings WithoutProject(string path) =>
        this with
        {
            Projects = Projects.Where(p => !SamePath(p, path)).ToArray(),
            ProjectModes = ModesWithout(path) is { Count: > 0 } modes ? modes : null,
        };

    private Dictionary<string, string> ModesWithout(string path) =>
        (ProjectModes ?? new Dictionary<string, string>()).Where(m => !SamePath(m.Key, path)).ToDictionary(m => m.Key, m => m.Value);

    /// <summary>
    /// Validates, then writes atomically: a temp file in the same folder replaces the target, so a
    /// reader (the service) never sees a half-written file, and an invalid value writes nothing.
    /// The file keeps its owner and access list (Windows) or its mode bits (Linux, macOS): the new one
    /// takes them before it replaces it, and when it cannot, nothing is written.
    /// </summary>
    public void Save(string path) => Save(path, CopyAccess);

    internal void Save(string path, Action<string, string> carryAccess)
    {
        Validated($"{path}: ");
        var full = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(full)!;
        Directory.CreateDirectory(directory);

        var file = new ServiceSettingsFile { Port = Port, Mode = Mode, Packs = Packs, Socket = Socket, Projects = Projects, ProjectModes = ProjectModes is { Count: > 0 } modes ? new(modes) : null };
        var temp = Path.Combine(directory, $".{Path.GetFileName(full)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var created = new StreamWriter(new FileStream(temp, FileMode.CreateNew, FileAccess.Write)))
            {
                // Before the content, so the file never holds it under another access.
                if (File.Exists(full))
                {
                    KeepAccess(full, temp, carryAccess);
                }

                created.Write(JsonSerializer.Serialize(file, ServiceSettingsJson.Default.ServiceSettingsFile) + "\n");
            }

            File.Move(temp, full, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private static void KeepAccess(string from, string to, Action<string, string> carryAccess)
    {
        try
        {
            carryAccess(from, to);
        }
        // InvalidOperationException: on Windows, an owner this account may not give.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            throw new IOException($"{from}: its access (owner and access list on Windows, mode bits on Linux and macOS) cannot be kept, so nothing was written; run this as an administrator (root): {e.Message}", e);
        }
    }

    private static void CopyAccess(string from, string to)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(to, File.GetUnixFileMode(from));
            return;
        }

        var source = new FileInfo(from).GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
        var target = new FileInfo(to);
        // Giving a file the owner it has already takes a right the caller may lack: only a change is written.
        var sameOwner = Equals(
            source.GetOwner(typeof(SecurityIdentifier)),
            target.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)));
        // A copy: SetAccessControl writes only what was set on the object it is given.
        var copy = new FileSecurity();
        copy.SetSecurityDescriptorBinaryForm(source.GetSecurityDescriptorBinaryForm(),
            sameOwner ? AccessControlSections.Access : AccessControlSections.Owner | AccessControlSections.Access);
        target.SetAccessControl(copy);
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

    /// <summary>Written only when a root has a mode of its own: v0.4.0 refuses a file that names this field.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? ProjectModes { get; set; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    WriteIndented = true)]
[JsonSerializable(typeof(ServiceSettingsFile))]
internal sealed partial class ServiceSettingsJson : JsonSerializerContext;

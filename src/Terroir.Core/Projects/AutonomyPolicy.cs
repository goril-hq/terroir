using System.Text.Json;
using Terroir.Core.Hooks;
using Terroir.Core.Platform;

namespace Terroir.Core.Projects;

/// <summary>
/// The configured level of a row of a Project's autonomy matrix (`.agentic/autonomy-policy.json`,
/// spec 3.0 §6.2). Only what the guard reads before action IDs exist: a row's level, by its prefix
/// (`R8` finds `R8_merge`). No Project, no file, no row, an unreadable file or a level the row does
/// not allow gives the row's default for a new Project, so the guard fails closed (SEC-17). A file
/// that is not JSON also makes the Project's R11 list unreadable (<see cref="RestrictedActions"/>):
/// core.project-access then refuses every call that can change something, whatever the row's level.
/// </summary>
public static class AutonomyPolicy
{
    public const string RelativePath = ".agentic/autonomy-policy.json";

    public const string Forbidden = "FORBIDDEN";
    public const string Approval = "APPROVAL";
    public const string Notify = "NOTIFY";
    public const string Autonomous = "AUTONOMOUS";

    /// <summary>The levels, strictest first.</summary>
    private static readonly string[] Order = [Forbidden, Approval, Notify, Autonomous];

    private static readonly JsonDocumentOptions Options = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>The level of row <paramref name="row"/> (FORBIDDEN, APPROVAL, NOTIFY or AUTONOMOUS), or <paramref name="fallback"/>.</summary>
    public static string Level(HookContext context, string row, string fallback) => Level(context, row, fallback, null, Order);

    /// <summary>
    /// The level of row <paramref name="row"/>. A row split in an object (R7 by action, R3 by field)
    /// gives the value of its property whose name starts with <paramref name="part"/>; with no part,
    /// or no such property, the strictest value it holds, since the guard cannot tell which part a
    /// call touches. A level outside <paramref name="allowed"/> gives <paramref name="fallback"/>. A file
    /// that is there and cannot be read gives the strictest: a loose default is for a row nobody set.
    /// </summary>
    public static string Level(HookContext context, string row, string fallback, string? part, IReadOnlyCollection<string> allowed)
    {
        if (context.Project is not { } project ||
            context.Paths.Resolve(HostPath.Join(project.HostRoot, RelativePath), null) is not { } local ||
            !File.Exists(local))
        {
            return fallback;
        }

        try
        {
            using var doc = JsonDocument.Parse(PlainFile.ReadText(local), Options);
            if (doc.RootElement.TryGetProperty("matrix", out var matrix) && matrix.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in matrix.EnumerateObject())
                {
                    if (p.Name == row || p.Name.StartsWith(row + "_", StringComparison.Ordinal))
                    {
                        var level = Read(p.Value, part);
                        return level is not null && allowed.Contains(level) ? level : fallback;
                    }
                }
            }
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            // Not left to core.project-access alone: its own reading of this file may be an earlier one.
            return Stricter(fallback, Order.First(allowed.Contains));
        }

        return fallback;
    }

    /// <summary>The stricter of two levels.</summary>
    public static string Stricter(string a, string b) => Array.IndexOf(Order, a) <= Array.IndexOf(Order, b) ? a : b;

    private static string? Read(JsonElement value, string? part)
    {
        if (value.ValueKind == JsonValueKind.String)
        {
            var level = value.GetString()!.ToUpperInvariant();
            return Order.Contains(level) ? level : null;
        }

        if (value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (part is not null)
        {
            foreach (var p in value.EnumerateObject())
            {
                if (p.Name.StartsWith(part, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.String)
                {
                    return Read(p.Value, null);
                }
            }
        }

        // The strictest value of the object, nested objects included (R3's fields); one value that is
        // not a level makes the whole row unreadable.
        string? strictest = null;
        foreach (var p in value.EnumerateObject())
        {
            if (p.Value.ValueKind == JsonValueKind.Object && !p.Value.EnumerateObject().Any())
            {
                continue;
            }

            var level = Read(p.Value, null);
            if (level is null)
            {
                return null;
            }

            strictest = strictest is null ? level : Stricter(strictest, level);
        }

        return strictest;
    }
}

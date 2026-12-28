using System.Collections.Concurrent;
using System.Text.Json;
using Terroir.Core.Hooks;
using Terroir.Core.Platform;

namespace Terroir.Core.Projects;

/// <summary>
/// What a Project's R11 list holds (<see cref="RestrictedActions"/>): the rows held at APPROVAL at
/// most, the names the guard does not know, the declared names no call shows yet, and the files
/// whose list cannot be read. An unknown name or an unreadable list makes the policy unreadable:
/// core.project-access then refuses every call that can change something (D2).
/// </summary>
public sealed record RestrictedSet(
    IReadOnlySet<(string Row, string? Part)> Held,
    IReadOnlyList<string> Unknown,
    IReadOnlyList<string> NotEnforced,
    IReadOnlyList<string> Unreadable)
{
    public static RestrictedSet Empty { get; } = new(new HashSet<(string, string?)>(), [], [], []);

    /// <summary>False when a name is unknown or a list cannot be read: no row can then be judged.</summary>
    public bool Readable => Unknown.Count == 0 && Unreadable.Count == 0;

    /// <summary>True when the list holds the row, whole or by the given part (R7 push or local).</summary>
    public bool Holds(string row, string? part) => Held.Contains((row, null)) || (part is not null && Held.Contains((row, part)));
}

/// <summary>
/// R11's Project list (SPEC-01, decision D2): <c>restricted_actions</c> in the Project's
/// <c>autonomy-policy.json</c> and in its <c>client.json</c>. A name of <see cref="Extensions"/> holds
/// the matrix rows it names at APPROVAL at most; the list only adds, so no name can lower a level.
/// <see cref="Fixed"/> names are held by R11's own patterns whatever the list says;
/// <see cref="NotRecognisable"/> names are accepted, but no call shows them yet, so nothing holds
/// them (doctor warns). Any other name is unknown and makes the policy unreadable. Names are matched
/// ignoring case.
/// </summary>
public static class RestrictedActions
{
    public const string ClientRelativePath = ".agentic/client.json";

    public static IReadOnlyDictionary<string, (string Row, string? Part)[]> Extensions { get; } =
        new Dictionary<string, (string Row, string? Part)[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["push"] = [("R7", "push")],
            ["pull_request"] = [("R7", "push")],
            ["local_commit"] = [("R7", "local")],
            ["history_rewrite"] = [("R7", "push"), ("R7", "local")],
            ["board_write"] = [("R2", null), ("R3", null)],
            ["check_in"] = [("R8", null)],
            ["merge"] = [("R8", null)],
            ["deploy"] = [("R9", null), ("R10", null)],
        };

    public static IReadOnlySet<string> Fixed { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "destructive_data_migration", "irreversible_data_deletion", "security_policy_change",
    };

    public static IReadOnlySet<string> NotRecognisable { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "payment_or_pricing_rule_change", "material_contractual_change", "external_spending_outside_budget", "runtime_start",
        "third_party_code_edit", "message", "end_customer_contact", "decompiling", "new_connector_or_web_route",
        "closing_item_with_open_criteria",
    };

    private const string MemoKey = "restricted-actions";

    private static readonly JsonDocumentOptions Options = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    // Parsed once per version of the two files (path, length and write time of each), as the
    // Project locator and the secret store do: MatrixRows.Level runs several times per call.
    private static readonly ConcurrentDictionary<string, (string Stamp, RestrictedSet Set)> Cache = new(StringComparer.Ordinal);

    /// <summary>The union of the call's Project's two lists; <see cref="RestrictedSet.Empty"/> with no Project.</summary>
    public static RestrictedSet For(HookContext context)
    {
        if (context.Project is not { } project)
        {
            return RestrictedSet.Empty;
        }

        if (context.Memo.TryGetValue(MemoKey, out var memo) && memo is RestrictedSet known)
        {
            return known;
        }

        var autonomy = context.Paths.Resolve(HostPath.Join(project.HostRoot, AutonomyPolicy.RelativePath), null);
        var client = context.Paths.Resolve(HostPath.Join(project.HostRoot, ClientRelativePath), null);
        var key = autonomy + "|" + client;
        var stamp = Stamp(autonomy) + "|" + Stamp(client);
        RestrictedSet set;
        if (Cache.TryGetValue(key, out var hit) && hit.Stamp == stamp)
        {
            set = hit.Set;
        }
        else
        {
            set = Parse(Read(autonomy, out var autonomyFailed), Read(client, out var clientFailed));
            if (autonomyFailed || clientFailed)
            {
                // A file that exists but cannot be read now (locked, denied): unreadable, and not
                // cached, so the next call reads it again.
                var failed = new List<string>(set.Unreadable);
                if (autonomyFailed)
                {
                    failed.Add("autonomy-policy.json");
                }

                if (clientFailed)
                {
                    failed.Add("client.json");
                }

                set = set with { Unreadable = failed };
            }
            else
            {
                Cache[key] = (stamp, set);
            }
        }

        context.Memo[MemoKey] = set;
        return set;
    }

    /// <summary>
    /// The set the two files' text gives (null: no file). A file that is not JSON, or whose
    /// <c>restricted_actions</c> is not a list of strings, is named in <see cref="RestrictedSet.Unreadable"/>.
    /// </summary>
    public static RestrictedSet Parse(string? autonomyJson, string? clientJson)
    {
        var names = new List<string>();
        var unreadable = new List<string>();
        foreach (var (file, text) in new[] { ("autonomy-policy.json", autonomyJson), ("client.json", clientJson) })
        {
            if (text is null)
            {
                continue;
            }

            if (Names(text) is { } list)
            {
                names.AddRange(list);
            }
            else
            {
                unreadable.Add(file);
            }
        }

        var held = new HashSet<(string, string?)>();
        var unknown = new List<string>();
        var notEnforced = new List<string>();
        foreach (var name in names.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (Extensions.TryGetValue(name, out var rows))
            {
                held.UnionWith(rows);
            }
            else if (NotRecognisable.Contains(name))
            {
                notEnforced.Add(name);
            }
            else if (!Fixed.Contains(name))
            {
                unknown.Add(name);
            }
        }

        return new RestrictedSet(held, unknown, notEnforced, unreadable);
    }

    private static IReadOnlyList<string>? Names(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text, Options);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!doc.RootElement.TryGetProperty("restricted_actions", out var list) || list.ValueKind == JsonValueKind.Null)
            {
                return [];
            }

            return list.ValueKind == JsonValueKind.Array && list.EnumerateArray().All(e => e.ValueKind == JsonValueKind.String)
                ? list.EnumerateArray().Select(e => e.GetString()!).ToArray()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Stamp(string? local)
    {
        if (local is null)
        {
            return "-";
        }

        var info = new FileInfo(local);
        return info.Exists ? $"{info.Length}:{info.LastWriteTimeUtc.Ticks}" : "-";
    }

    // The file's text, or null when it does not exist; failed when it exists but cannot be read.
    private static string? Read(string? local, out bool failed)
    {
        failed = false;
        if (local is null || !File.Exists(local))
        {
            return null;
        }

        try
        {
            return PlainFile.ReadText(local);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            failed = true;
            return null;
        }
    }
}

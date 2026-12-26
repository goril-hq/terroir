using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Terroir.Core.Projects;

namespace Terroir.Core.Shadow;

/// <summary>One decision the dispatcher recorded (a line of the audit).</summary>
public sealed record AuditRecord(DateTimeOffset At, string Session, string Event, string Tool, string Cwd, string InputSha256, string Decision, IReadOnlyList<string> Rules, string KeySha256 = "");

/// <summary>One tool call in a Claude Code transcript, with what happened to it.</summary>
public sealed record TranscriptCall(string Session, string Id, string Tool, DateTimeOffset At, string InputJson, string? Outcome, string? BlockedBy);

/// <summary>How the old hooks and the dispatcher judged one call.</summary>
public enum Agreement
{
    BothAllowed,
    BothRefused,
    /// <summary>The dispatcher refuses what the old hooks let run: a false block to fix before enforcing.</summary>
    NewOnly,
    /// <summary>The old hooks refused what the dispatcher lets run: a gap in the port.</summary>
    OldOnly,
    /// <summary>The dispatcher would ask; the old hooks let it run (perhaps after their own ask).</summary>
    NewAsks,
    /// <summary>The user refused the call; nothing to compare.</summary>
    UserRejected,
}

public sealed record ComparedCall(AuditRecord Audit, TranscriptCall Call, Agreement Agreement, bool SameInput);

public sealed record ShadowReport(IReadOnlyList<ComparedCall> Compared, IReadOnlyList<AuditRecord> UnmatchedAudit, int TranscriptCalls);

/// <summary>
/// Compares shadow verdicts with what the old hooks really did (roadmap I1 exit: a week of shadow
/// verdicts agreeing with the old hooks). The old side comes from the transcripts: a call an old
/// PreToolUse hook refused has a result <c>PreToolUse:&lt;Tool&gt; hook error: [&lt;hook command&gt;]: ...</c>.
/// The new side is the audit. They are joined per session and tool, the call with the same input
/// first, then the nearest in time. Nothing is replayed and nothing leaves the PC.
/// </summary>
public static class ShadowComparison
{
    private static readonly Regex HookBlock = new(@"^PreToolUse:\S+ hook error: \[(?<cmd>[^\]]*)\]", RegexOptions.CultureInvariant);
    private static readonly Regex ScriptLeaf = new(@"[\w.-]+\.(ps1|sh|py|cmd|bat)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The hook commands that belong to the dispatcher itself (its curl shim), not to the old hooks.</summary>
    public const string ShimMarker = "/hook/PreToolUse";

    public static List<AuditRecord> ReadAudit(string directory, DateTimeOffset since) =>
        ParseAudit(AuditLines(directory, since), since);

    /// <summary>
    /// The raw lines of the audit files in <paramref name="directory"/> recorded at or after
    /// <paramref name="since"/>, in file order (what the service's <c>GET /audit</c> answers). Files
    /// of days before <paramref name="since"/> are not opened; unreadable lines are left out.
    /// </summary>
    public static IEnumerable<string> AuditLines(string directory, DateTimeOffset since)
    {
        if (!Directory.Exists(directory))
        {
            yield break;
        }

        var firstDay = since.UtcDateTime.Date;
        foreach (var file in Directory.GetFiles(directory, "audit-*.jsonl").Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileNameWithoutExtension(file)["audit-".Length..];
            if (DateTime.TryParseExact(name, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var day) && day < firstDay)
            {
                continue;
            }

            foreach (var line in SharedLines(file))
            {
                if (Record(line) is { } record && record.At >= since)
                {
                    yield return line;
                }
            }
        }
    }

    /// <summary>
    /// The lines of a file another process may be appending to (the service its audit, Claude Code
    /// its transcript): opened so that neither side locks the other out, which File.ReadLines does
    /// on Windows. A last line still being written is read as it stands and left out as unreadable.
    /// </summary>
    public static IEnumerable<string> SharedLines(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            yield return line;
        }
    }

    /// <summary>The audit records in <paramref name="lines"/> (JSON lines) at or after <paramref name="since"/>.</summary>
    public static List<AuditRecord> ParseAudit(IEnumerable<string> lines, DateTimeOffset since) =>
        lines.Select(Record).OfType<AuditRecord>().Where(r => r.At >= since).ToList();

    private static AuditRecord? Record(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(line);
            var r = doc.RootElement;
            var at = DateTimeOffset.Parse(S(r, "at"), CultureInfo.InvariantCulture);
            var rules = r.TryGetProperty("rules", out var rs) && rs.ValueKind == JsonValueKind.Array ? rs.EnumerateArray().Select(x => x.GetString() ?? "").ToArray() : [];
            return new AuditRecord(at, S(r, "session"), S(r, "event"), S(r, "tool"), S(r, "cwd"), S(r, "inputSha256"), S(r, "decision"), rules, S(r, "keySha256"));
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Every tool call in the transcripts under <paramref name="directory"/> (subagents included) since a time.</summary>
    public static List<TranscriptCall> ReadTranscripts(string directory, DateTimeOffset since)
    {
        var calls = new List<(string Session, string Id, string Tool, DateTimeOffset At, string Input)>();
        var results = new Dictionary<string, (bool Error, string Text)>(StringComparer.Ordinal);
        if (!Directory.Exists(directory))
        {
            return [];
        }

        foreach (var file in Directory.EnumerateFiles(directory, "*.jsonl", SearchOption.AllDirectories))
        {
            if (File.GetLastWriteTimeUtc(file) < since.UtcDateTime)
            {
                continue;
            }

            foreach (var line in SharedLines(file))
            {
                if (!line.Contains("\"tool_use\"", StringComparison.Ordinal) && !line.Contains("\"tool_result\"", StringComparison.Ordinal))
                {
                    continue;
                }

                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var r = doc.RootElement;
                    if (!r.TryGetProperty("message", out var m) || !m.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
                    {
                        continue;
                    }

                    var at = DateTimeOffset.TryParse(S(r, "timestamp"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) ? t : DateTimeOffset.MinValue;
                    foreach (var c in content.EnumerateArray())
                    {
                        var type = S(c, "type");
                        if (type == "tool_use" && at >= since)
                        {
                            calls.Add((S(r, "sessionId"), S(c, "id"), S(c, "name"), at, c.TryGetProperty("input", out var i) ? i.GetRawText() : "{}"));
                        }
                        else if (type == "tool_result")
                        {
                            var text = c.TryGetProperty("content", out var rc)
                                ? rc.ValueKind == JsonValueKind.String ? rc.GetString() ?? ""
                                : string.Concat(rc.EnumerateArray().Select(x => S(x, "text")))
                                : "";
                            results[S(c, "tool_use_id")] = (c.TryGetProperty("is_error", out var e) && e.ValueKind == JsonValueKind.True, text);
                        }
                    }
                }
                catch (JsonException)
                {
                }
            }
        }

        return calls.Select(c =>
        {
            if (!results.TryGetValue(c.Id, out var res))
            {
                return new TranscriptCall(c.Session, c.Id, c.Tool, c.At, c.Input, null, null);
            }

            var block = HookBlock.Match(res.Text);
            if (res.Error && block.Success && !block.Groups["cmd"].Value.Contains(ShimMarker, StringComparison.Ordinal))
            {
                var leaf = ScriptLeaf.Match(block.Groups["cmd"].Value);
                return new TranscriptCall(c.Session, c.Id, c.Tool, c.At, c.Input, "blocked", leaf.Success ? leaf.Value : block.Groups["cmd"].Value);
            }

            if (res.Error && (res.Text.Contains("doesn't want to proceed", StringComparison.OrdinalIgnoreCase) ||
                              res.Text.Contains("was rejected", StringComparison.OrdinalIgnoreCase)))
            {
                return new TranscriptCall(c.Session, c.Id, c.Tool, c.At, c.Input, "rejected", null);
            }

            return new TranscriptCall(c.Session, c.Id, c.Tool, c.At, c.Input, "ran", null);
        }).ToList();
    }

    /// <summary>Joins the PreToolUse audit with the transcript calls and classifies each pair.</summary>
    public static ShadowReport Compare(IReadOnlyList<AuditRecord> audit, IReadOnlyList<TranscriptCall> calls, string? projectRoot = null)
    {
        var pre = audit.Where(a => a.Event == "PreToolUse" && (projectRoot is null || HostPath.Relative(HostPath.Normalise(a.Cwd, null), projectRoot) is not null))
            .OrderBy(a => a.At).ToList();
        var pool = calls.GroupBy(c => (c.Session, c.Tool)).ToDictionary(g => g.Key, g => g.OrderBy(c => c.At).ToList());
        var compared = new List<ComparedCall>();
        var unmatched = new List<AuditRecord>();
        foreach (var a in pre)
        {
            // The hook runs after the call is written to the transcript: a call within two minutes
            // before, the one with the same input first, then the nearest. Calls sent together reach
            // the service out of order, so the nearest alone can pair a verdict with the wrong call.
            if (!pool.TryGetValue((a.Session, a.Tool), out var list) ||
                list.Where(c => c.At <= a.At.AddSeconds(5) && c.At >= a.At.AddMinutes(-2))
                    .OrderBy(c => SameInput(a, c) ? 0 : 1)
                    .ThenBy(c => Math.Abs((a.At - c.At).TotalMilliseconds))
                    .FirstOrDefault() is not { } call)
            {
                unmatched.Add(a);
                continue;
            }

            list.Remove(call);
            compared.Add(new ComparedCall(a, call, Classify(a, call), SameInput(a, call)));
        }

        return new ShadowReport(compared, unmatched, calls.Count);
    }

    private static bool SameInput(AuditRecord a, TranscriptCall c) =>
        a.KeySha256 != "" ? KeySha(c.InputJson) == a.KeySha256 : Sha(c.InputJson) == a.InputSha256;

    private static Agreement Classify(AuditRecord a, TranscriptCall c)
    {
        if (c.Outcome == "rejected")
        {
            return Agreement.UserRejected;
        }

        var oldBlocked = c.Outcome == "blocked";
        return a.Decision switch
        {
            "deny" => oldBlocked ? Agreement.BothRefused : Agreement.NewOnly,
            "ask" => oldBlocked ? Agreement.BothRefused : Agreement.NewAsks,
            _ => oldBlocked ? Agreement.OldOnly : Agreement.BothAllowed,
        };
    }

    public static string Sha(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>The hash of a call's key field, as the audit records it (<see cref="Hooks.AuditEvent.KeyFields"/>).</summary>
    public static string KeySha(string inputJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(inputJson);
            var key = Hooks.AuditEvent.KeyFields.Select(f => S(doc.RootElement, f)).FirstOrDefault(v => v != "");
            return key is null ? "" : Sha(key);
        }
        catch (JsonException)
        {
            return "";
        }
    }

    /// <summary>A short, safe label for a call's input: its file name, or the first words of a command when asked for.</summary>
    public static string Label(TranscriptCall call, bool showCommand)
    {
        try
        {
            using var doc = JsonDocument.Parse(call.InputJson);
            var r = doc.RootElement;
            if (S(r, "file_path") is { Length: > 0 } f)
            {
                return Path.GetFileName(f.Replace('\\', '/'));
            }

            if (showCommand && S(r, "command") is { Length: > 0 } cmd)
            {
                var one = Regex.Replace(cmd, @"\s+", " ").Trim();
                return one.Length > 100 ? one[..100] + "..." : one;
            }
        }
        catch (JsonException)
        {
        }

        return "sha " + Sha(call.InputJson)[..12];
    }

    private static string S(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}

using Terroir.Core.Hooks;
using Terroir.Core.Shadow;

namespace Terroir.Tests;

/// <summary>Shadow verdicts against what the old hooks did, read from a sample transcript and audit.</summary>
public sealed class ShadowComparisonTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private static string Use(string id, string tool, string command, DateTimeOffset at) =>
        $$$"""{"type":"assistant","sessionId":"s1","timestamp":"{{{at:o}}}","message":{"content":[{"type":"tool_use","id":"{{{id}}}","name":"{{{tool}}}","input":{"command":"{{{command}}}"}}]}}""";

    private static string Result(string id, bool error, string text) =>
        $$$"""{"type":"user","sessionId":"s1","message":{"content":[{"type":"tool_result","tool_use_id":"{{{id}}}","is_error":{{{(error ? "true" : "false")}}},"content":"{{{text}}}"}]}}""";

    private static AuditRecord Audit(string tool, string command, DateTimeOffset at, string decision, params string[] rules) =>
        new(at, "s1", "PreToolUse", tool, @"D:\work\p", "x", decision, rules, AuditEvent.Sha(command));

    [Fact]
    public void Each_kind_of_agreement_and_disagreement_is_found()
    {
        _dir.Write("p/s1.jsonl", string.Join("\n",
            Use("a", "Bash", "ls", T0), Result("a", false, "ok"),
            Use("b", "Bash", "git push", T0.AddSeconds(10)),
            Result("b", true, "PreToolUse:Bash hook error: [powershell -File D:/p/.claude/hooks/guard-remote-writes.ps1]: BLOCKED"),
            Use("c", "Bash", "rm x", T0.AddSeconds(20)), Result("c", false, "ok"),
            Use("d", "Bash", "tf checkin", T0.AddSeconds(30)),
            Result("d", true, "PreToolUse:Bash hook error: [powershell -File D:/p/.claude/hooks/guard-remote-writes.ps1]: BLOCKED"),
            Use("e", "Bash", "deploy", T0.AddSeconds(40)), Result("e", true, "The user doesn't want to proceed with this tool use."),
            Use("f", "Bash", "echo", T0.AddSeconds(50)),
            Result("f", true, "PreToolUse:Bash hook error: [curl -sSf -X POST -T - http://127.0.0.1:7600/hook/PreToolUse || exit 2]: refused")));

        var audit = new List<AuditRecord>
        {
            Audit("Bash", "ls", T0.AddSeconds(1), "none"),
            Audit("Bash", "git push", T0.AddSeconds(11), "deny", "core.remote-writes:deny"),
            Audit("Bash", "rm x", T0.AddSeconds(21), "deny", "core.claims:deny"),
            Audit("Bash", "tf checkin", T0.AddSeconds(31), "none"),
            Audit("Bash", "deploy", T0.AddSeconds(41), "none"),
            Audit("Bash", "echo", T0.AddSeconds(51), "deny", "core.kill-switch:deny"),
            new(T0.AddSeconds(60), "synthetic", "PreToolUse", "Bash", @"D:\work\p", "x", "none", []),
        };

        var report = ShadowComparison.Compare(audit, ShadowComparison.ReadTranscripts(_dir.Path, T0.AddMinutes(-1)), @"D:\work\p");
        var by = report.Compared.ToDictionary(c => c.Call.Id, c => c.Agreement);

        Assert.Equal(Agreement.BothAllowed, by["a"]);
        Assert.Equal(Agreement.BothRefused, by["b"]);
        Assert.Equal(Agreement.NewOnly, by["c"]);
        Assert.Equal(Agreement.OldOnly, by["d"]);
        Assert.Equal(Agreement.UserRejected, by["e"]);
        Assert.Equal(Agreement.NewOnly, by["f"]); // the shim's own refusal is not an old hook's
        Assert.All(report.Compared, c => Assert.True(c.SameInput));
        Assert.Equal("synthetic", Assert.Single(report.UnmatchedAudit).Session);
        Assert.Equal("guard-remote-writes.ps1", report.Compared.Single(c => c.Call.Id == "b").Call.BlockedBy);
    }

    [Fact]
    public void Parallel_calls_are_paired_by_their_input_not_by_the_nearest_time()
    {
        // Two calls sent together: the hook of the first reaches the service after the second is
        // written, so the nearest transcript call to the first audit line is the wrong one.
        _dir.Write("p/s1.jsonl", string.Join("\n",
            Use("a", "Bash", "ls docs", T0), Result("a", false, "ok"),
            Use("b", "Bash", "rm docs/x", T0.AddMilliseconds(2400)),
            Result("b", true, "PreToolUse:Bash hook error: [powershell -File D:/p/.claude/hooks/guard-parallel.ps1]: BLOCKED")));

        var audit = new List<AuditRecord>
        {
            Audit("Bash", "ls docs", T0.AddMilliseconds(2450), "none"),
            Audit("Bash", "rm docs/x", T0.AddMilliseconds(6900), "ask", "core.claims:ask"),
        };

        var report = ShadowComparison.Compare(audit, ShadowComparison.ReadTranscripts(_dir.Path, T0.AddMinutes(-1)), @"D:\work\p");
        var by = report.Compared.ToDictionary(c => c.Call.Id, c => c.Agreement);

        Assert.Equal(Agreement.BothAllowed, by["a"]);
        Assert.Equal(Agreement.BothRefused, by["b"]);
        Assert.All(report.Compared, c => Assert.True(c.SameInput));
    }

    [Fact]
    public void A_call_with_no_matching_input_still_pairs_with_the_nearest()
    {
        // An audit line written before the key hash existed, or an input the transcript re-encodes.
        _dir.Write("p/s1.jsonl", string.Join("\n", Use("a", "Bash", "ls", T0), Result("a", false, "ok")));
        var audit = new List<AuditRecord> { new(T0.AddSeconds(1), "s1", "PreToolUse", "Bash", @"D:\work\p", "x", "none", []) };

        var report = ShadowComparison.Compare(audit, ShadowComparison.ReadTranscripts(_dir.Path, T0.AddMinutes(-1)), @"D:\work\p");

        var only = Assert.Single(report.Compared);
        Assert.Equal("a", only.Call.Id);
        Assert.False(only.SameInput);
    }

    [Fact]
    public void Labels_never_show_a_command_unless_asked()
    {
        var call = new TranscriptCall("s", "i", "Bash", T0, """{"command":"curl -H 'Authorization: x' https://e"}""", "ran", null);

        Assert.StartsWith("sha ", ShadowComparison.Label(call, showCommand: false));
        Assert.StartsWith("curl", ShadowComparison.Label(call, showCommand: true));
    }
}

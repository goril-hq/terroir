using System.Text.Json;
using Terroir.Core.Hooks;
using Terroir.Core.Platform;
using Terroir.Core.Rules;

namespace Terroir.Tests;

/// <summary>
/// SEC-17 and AT-36 (spec 3.0): when a rule cannot reach a verdict, every call that can change
/// something is refused, whatever the rule itself declares; a read still passes.
/// </summary>
[Collection(nameof(GuardPerformanceTests))]
public class DispatcherFailClosedTests
{
    private sealed class BrokenRule : IRule
    {
        public string Id => "test.broken";

        public IReadOnlyCollection<string> Events { get; } = ["PreToolUse", "PostToolUse"];

        public bool FailClosed => false;

        public RuleVerdict Evaluate(HookContext context) => throw new InvalidOperationException("injected failure");
    }

    [Theory]
    [InlineData("Write", "file_path", @"C:\work\notes.md", "Deny")]
    [InlineData("Edit", "file_path", @"C:\work\notes.md", "Deny")]
    [InlineData("Bash", "command", "rm -f notes.md", "Deny")]
    [InlineData("Bash", "command", "git push origin HEAD", "Deny")]
    [InlineData("mcp__ado__wit_work_item", "action", "update", "Deny")]
    [InlineData("Bash", "command", "git status --short", "None")]
    [InlineData("PowerShell", "command", "Get-ChildItem", "None")]
    [InlineData("Read", "file_path", @"C:\work\notes.md", "None")]
    [InlineData("Grep", "pattern", "TODO", "None")]
    public void A_failing_rule_refuses_every_call_that_can_change_something(string tool, string field, string value, string expected)
    {
        var result = new Dispatcher([new BrokenRule()], new NullAuditSink()).Evaluate(Context(tool, field, value, "PreToolUse"));

        Assert.Equal(expected, result.Decision.ToString());
    }

    [Fact]
    public void A_failing_rule_after_the_call_refuses_nothing()
    {
        var result = new Dispatcher([new BrokenRule()], new NullAuditSink()).Evaluate(Context("Write", "file_path", @"C:\work\notes.md", "PostToolUse"));

        Assert.Equal(Decision.None, result.Decision);
    }

    private sealed class BrokenAudit : IAuditSink
    {
        public void Record(AuditEvent auditEvent) => throw new IOException("injected: the audit file is in use");
    }

    // Shadow mode never blocks: a failed audit write lets the call through (it was an HTTP 500, so
    // the hook exited 2 and refused even reads).
    [Theory]
    [InlineData("Write", "file_path", @"C:\work\notes.md")]
    [InlineData("Read", "file_path", @"C:\work\notes.md")]
    [InlineData("Bash", "command", "git status --short")]
    public void In_shadow_a_failed_audit_write_blocks_nothing(string tool, string field, string value)
    {
        var answer = new Dispatcher([], new BrokenAudit()).Answer(Context(tool, field, value, "PreToolUse"), DispatchMode.Shadow);

        Assert.Equal("{}", answer);
    }

    // Enforcing, a call that can change something is not run unaudited (SEC-14, SEC-17); a read passes.
    [Theory]
    [InlineData("Write", "file_path", @"C:\work\notes.md", true)]
    [InlineData("Bash", "command", "rm -f notes.md", true)]
    [InlineData("Read", "file_path", @"C:\work\notes.md", false)]
    [InlineData("Bash", "command", "git status --short", false)]
    public void Enforcing_a_failed_audit_write_refuses_what_can_change(string tool, string field, string value, bool refused)
    {
        var answer = new Dispatcher([], new BrokenAudit()).Answer(Context(tool, field, value, "PreToolUse"), DispatchMode.Enforce);

        if (refused)
        {
            Assert.Contains("\"permissionDecision\":\"deny\"", answer);
            Assert.Contains("audit", answer);
        }
        else
        {
            Assert.Equal("{}", answer);
        }
    }

    // terroir compare and GET /audit read the day's file while hooks append to it: neither side may
    // lock the other out (on Windows, File.ReadLines denies writers).
    [Fact]
    public void The_audit_is_written_while_a_reader_holds_the_file()
    {
        using var dir = new TempDir();
        var sink = new JsonLinesAuditSink(dir.Path);
        var context = Context("Read", "file_path", @"C:\work\notes.md", "PreToolUse");
        var result = new DispatchResult(Decision.None, []);
        sink.Record(AuditEvent.From(context.Payload, result, DispatchMode.Shadow));
        sink.Record(AuditEvent.From(context.Payload, result, DispatchMode.Shadow));

        using var lines = Terroir.Core.Shadow.ShadowComparison.AuditLines(dir.Path, DateTimeOffset.UtcNow.AddMinutes(-5)).GetEnumerator();
        Assert.True(lines.MoveNext());

        sink.Record(AuditEvent.From(context.Payload, result, DispatchMode.Shadow));

        Assert.True(lines.MoveNext());
        Assert.Equal(3, Terroir.Core.Shadow.ShadowComparison.AuditLines(dir.Path, DateTimeOffset.UtcNow.AddMinutes(-5)).Count());
    }

    // A rule that reads without end (task 5b): only the deadline stops it, at its next pattern match.
    internal sealed class EndlessRule(string id = "test.endless") : IRule
    {
        public int Runs;

        public string Id => id;

        public IReadOnlyCollection<string> Events { get; } = ["PreToolUse", "PostToolUse"];

        public bool FailClosed => false;

        public RuleVerdict Evaluate(HookContext context)
        {
            Interlocked.Increment(ref Runs);
            while (true)
            {
                Terroir.Core.Shell.Ps.Match("git status", @"\bgit\b");
            }
        }
    }

    private sealed class CountingRule(string id) : IRule
    {
        public int Runs;

        public bool Recorded;

        public string Id => id;

        public IReadOnlyCollection<string> Events { get; } = ["PreToolUse", "PostToolUse"];

        public bool FailClosed => false;

        public RuleVerdict Evaluate(HookContext context)
        {
            Runs++;
            return new RuleVerdict(Id, Decision.None, "") { Effects = [() => Recorded = true] };
        }
    }

    private static readonly TimeSpan ShortBudget = TimeSpan.FromMilliseconds(200);

    // Past the budget the work stops (the call returns: the evaluation runs on the caller's thread)
    // and a call that can change something is refused; a shell command not read to its end cannot be
    // called a read. A read tool still passes.
    [Theory]
    [InlineData("Bash", "command", "rm -f notes.md", "Deny")]
    [InlineData("Bash", "command", "git status --short", "Deny")]
    [InlineData("PowerShell", "command", "Get-ChildItem", "Deny")]
    [InlineData("Write", "file_path", @"C:\work\notes.md", "Deny")]
    [InlineData("Read", "file_path", @"C:\work\notes.md", "None")]
    [Trait("Category", "Timing")]
    public void A_rule_that_does_not_end_is_stopped_at_the_deadline(string tool, string field, string value, string expected)
    {
        var dispatcher = new Dispatcher([new EndlessRule()], new NullAuditSink()) { Budget = ShortBudget };

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = dispatcher.Evaluate(Context(tool, field, value, "PreToolUse"));
        watch.Stop();

        Assert.Equal(expected, result.Decision.ToString());
        var deadline = Assert.Single(result.Verdicts, v => v.RuleId == "core.deadline");
        Assert.Contains(tool is "Bash" or "PowerShell" ? "the command took too long to read: it cannot be read before it runs" : "the call took too long to judge", deadline.Reason);
        Assert.True(watch.Elapsed < ShortBudget + TimeSpan.FromSeconds(1), $"stopped after {watch.Elapsed}");
    }

    [Fact]
    public void After_the_deadline_the_other_rules_do_not_run_and_nothing_is_recorded()
    {
        var before = new CountingRule("test.before");
        var after = new CountingRule("test.after");
        var dispatcher = new Dispatcher([before, new EndlessRule(), after], new NullAuditSink()) { Budget = ShortBudget };

        var result = dispatcher.Evaluate(Context("Bash", "command", "echo hi", "PreToolUse"));

        Assert.Equal(Decision.Deny, result.Decision);
        Assert.Equal(1, before.Runs);
        Assert.Equal(0, after.Runs);
        Assert.False(before.Recorded);
    }

    // After the call, like a failed rule: a rule left out that fails closed would refuse, others do not.
    [Fact]
    public void A_deadline_after_the_call_refuses_nothing()
    {
        var result = new Dispatcher([new EndlessRule()], new NullAuditSink()) { Budget = ShortBudget }
            .Evaluate(Context("Write", "file_path", @"C:\work\notes.md", "PostToolUse"));

        Assert.Equal(Decision.None, result.Decision);
        Assert.Contains(result.Verdicts, v => v.RuleId == "core.deadline");
    }

    // The deadline is the thread's own: one evaluation's deadline does not leak into the next call,
    // and a reading outside an evaluation never stops.
    [Fact]
    public void The_deadline_ends_with_its_evaluation()
    {
        var dispatcher = new Dispatcher([new EndlessRule()], new NullAuditSink()) { Budget = ShortBudget };
        dispatcher.Evaluate(Context("Bash", "command", "echo hi", "PreToolUse"));

        Assert.False(Deadline.Expired);
        Thread.Sleep(ShortBudget * 2);
        Assert.False(Deadline.Expired);
        Assert.True(Terroir.Core.Shell.Ps.Match("git status", @"\bgit\b"));
        Assert.Equal(Decision.None, new Dispatcher([], new NullAuditSink()) { Budget = ShortBudget }.Evaluate(Context("Bash", "command", "echo hi", "PreToolUse")).Decision);
    }

    // The service answers before the hook shim gives up (curl --max-time in send.sh): an answer after
    // it is lost, and the work behind it wasted.
    [Fact]
    public void The_request_budget_is_below_the_hook_shim_timeout()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "terroir.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        var script = File.ReadAllText(Path.Combine(dir.FullName, "plugins", "terroir-core", "hooks", "send.sh"));
        var limits = System.Text.RegularExpressions.Regex.Matches(script, @"--max-time (\d+)").Select(m => int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)).ToList();
        Assert.NotEmpty(limits);
        Assert.Equal(TimeSpan.FromSeconds(4), Dispatcher.RequestBudget);
        Assert.True(Dispatcher.RequestBudget + Dispatcher.ShadowGrace < TimeSpan.FromSeconds(limits.Min()), $"budget {Dispatcher.RequestBudget}, shim {limits.Min()} s");
    }

    private static HookContext Context(string tool, string field, string value, string hookEvent)
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["session_id"] = "s",
            ["tool_name"] = tool,
            ["cwd"] = @"C:\work",
            ["tool_input"] = new Dictionary<string, string> { [field] = value },
        }, RwJson.Default.DictionaryStringObject);
        return new HookContext(HookPayload.Parse(json, hookEvent), new DefaultPathResolver(PathMap.Parse(null), HostOs.Windows),
            new FixedSecretSource(new Dictionary<string, string>()), new RuleOptions());
    }
}

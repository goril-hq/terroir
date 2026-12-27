using System.Text.Json;
using Terroir.Core.Hooks;
using Terroir.Core.Platform;
using Terroir.Core.Rules;

namespace Terroir.Tests;

/// <summary>
/// How the dispatcher combines the verdicts of several rules, and what it runs before it answers:
/// reservations (a claim must be held before the call goes ahead), then effects.
/// </summary>
public class DispatcherCombinationTests
{
    private sealed class StubRule(string id, Decision decision = Decision.None, string reason = "") : IRule
    {
        public string Id => id;

        public IReadOnlyCollection<string> Events { get; } = ["PreToolUse", "PostToolUse"];

        public bool FailClosed => false;

        public Func<string?>[] Reservations { get; init; } = [];

        public Action[] Effects { get; init; } = [];

        public RuleVerdict Evaluate(HookContext context) => new(id, decision, reason) { Reservations = Reservations, Effects = Effects };
    }

    private static readonly StubRule None = new("stub.none");
    private static readonly StubRule Ask = new("stub.ask", Decision.Ask, "sure?");
    private static readonly StubRule Deny = new("stub.deny", Decision.Deny, "no");

    [Fact]
    public void Deny_wins_over_ask_and_ask_over_none()
    {
        Assert.Equal(Decision.None, Judge(None).Decision);
        Assert.Equal(Decision.Ask, Judge(None, Ask).Decision);
        Assert.Equal(Decision.Ask, Judge(Ask, None).Decision);
        Assert.Equal(Decision.Deny, Judge(Deny, Ask, None).Decision);

        var both = Judge(Ask, None, Deny);
        Assert.Equal(Decision.Deny, both.Decision);
        Assert.Equal("[stub.ask] sure?\n\n[stub.deny] no", both.Reasons);
    }

    [Fact]
    public void Effects_run_only_when_nothing_refuses_or_asks()
    {
        var log = new List<string>();
        var records = new StubRule("stub.records") { Effects = [() => log.Add("effect")] };

        Judge(records, Ask);
        Judge(Deny, records);
        Assert.Empty(log);

        Judge(records, None);
        Assert.Equal(["effect"], log);
    }

    [Fact]
    public void An_effect_that_throws_changes_nothing()
    {
        var log = new List<string>();
        var records = new StubRule("stub.records") { Effects = [() => throw new IOException("injected"), () => log.Add("next")] };

        var result = Judge(records);

        Assert.Equal(Decision.None, result.Decision);
        Assert.Equal("", result.Reasons);
        Assert.Equal(["next"], log);
    }

    [Fact]
    public void PostToolUse_refusal_is_a_block_with_the_reasons()
    {
        const string block = """{"decision":"block","reason":"[stub.deny] no"}""";

        Assert.Equal(block, Dispatcher.HookOutput("PostToolUse", JudgeOn("PostToolUse", Deny, None)));
        Assert.Equal(block, new Dispatcher([Deny, None], new NullAuditSink()).Answer(Context("PostToolUse"), DispatchMode.Enforce));
    }

    [Fact]
    public void Reservations_run_in_rule_order_before_the_effects()
    {
        var log = new List<string>();
        var first = new StubRule("stub.first")
        {
            Reservations = [Take(log, "a"), Take(log, "b")],
            Effects = [() => log.Add("effect")],
        };
        var second = new StubRule("stub.second") { Reservations = [Take(log, "c")] };

        Assert.Equal(Decision.None, Judge(first, second).Decision);
        Assert.Equal(["a", "b", "c", "effect"], log);
    }

    [Fact]
    public void A_lost_reservation_turns_the_call_into_an_ask_and_skips_effects()
    {
        var log = new List<string>();
        var first = new StubRule("stub.first")
        {
            Reservations = [Take(log, "a"), Take(log, "b", "held by another"), Take(log, "c")],
            Effects = [() => log.Add("effect")],
        };
        var second = new StubRule("stub.second") { Reservations = [Take(log, "d", "never seen")], Effects = [() => log.Add("effect")] };

        var result = Judge(None, first, second);

        Assert.Equal(Decision.Ask, result.Decision);
        Assert.Equal(["a", "b"], log);
        Assert.Equal("[stub.first] held by another", result.Reasons);
        Assert.Equal(["stub.none", "stub.first", "stub.second"], result.Verdicts.Select(v => v.RuleId));
    }

    [Fact]
    public void A_reservation_that_throws_is_an_ask_that_does_not_quote_the_error()
    {
        var log = new List<string>();
        var first = new StubRule("stub.first")
        {
            Reservations = [() => throw new IOException("injected: /home/someone/claims.lock"), Take(log, "b")],
            Effects = [() => log.Add("effect")],
        };

        var result = Judge(first);

        Assert.Equal(Decision.Ask, result.Decision);
        Assert.Empty(log);
        Assert.Contains("[stub.first]", result.Reasons, StringComparison.Ordinal);
        Assert.Contains("could not be recorded", result.Reasons, StringComparison.Ordinal);
        Assert.DoesNotContain("injected", result.Reasons, StringComparison.Ordinal);
    }

    [Fact]
    public void A_reservation_runs_only_when_nothing_refuses()
    {
        var log = new List<string>();
        var takes = new StubRule("stub.takes") { Reservations = [Take(log, "a")] };

        Assert.Equal(Decision.Deny, Judge(takes, Deny).Decision);
        Assert.Equal(Decision.Ask, Judge(Ask, takes).Decision);
        Assert.Empty(log);

        Assert.Equal(Decision.None, Judge(takes, None).Decision);
        Assert.Equal(["a"], log);
    }

    private static Func<string?> Take(List<string> log, string name, string? lost = null) => () =>
    {
        log.Add(name);
        return lost;
    };

    private static DispatchResult Judge(params IRule[] rules) => JudgeOn("PreToolUse", rules);

    private static DispatchResult JudgeOn(string hookEvent, params IRule[] rules) =>
        new Dispatcher(rules, new NullAuditSink()).Evaluate(Context(hookEvent));

    private static HookContext Context(string hookEvent)
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["session_id"] = "one",
            ["tool_name"] = "Edit",
            ["cwd"] = "/home/someone/example",
            ["tool_input"] = new Dictionary<string, string> { ["file_path"] = "/home/someone/example/a.cs" },
        }, RwJson.Default.DictionaryStringObject);
        return new HookContext(HookPayload.Parse(json, hookEvent), new DefaultPathResolver(PathMap.Parse(null), HostOs.Windows),
            new FixedSecretSource(new Dictionary<string, string>()), new RuleOptions());
    }
}

using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Terroir.Core.Hooks;
using Terroir.Core.Platform;
using Terroir.Core.Rules;
using Terroir.Core.Shell;

namespace Terroir.Tests;

/// <summary>
/// A pattern that runs too long must end in a rule error, which refuses a call that can change
/// something, instead of hanging the service on a crafted command.
/// </summary>
public class RegexTimeoutTests
{
    private sealed class SlowRule : IRule
    {
        public string Id => "test.slow";

        public IReadOnlyCollection<string> Events { get; } = ["PreToolUse"];

        public bool FailClosed => true;

        public RuleVerdict Evaluate(HookContext context)
        {
            Ps.Match(new string('a', 26) + "!", "^(a+)+$");
            return RuleVerdict.None(Id);
        }
    }

    [Fact]
    public void Every_pattern_the_rules_build_carries_the_time_limit() =>
        Assert.Equal(RegexTimeout.Value, Ps.Rx("a", false).MatchTimeout);

    // The test host freezes Regex's default before this assembly loads, so the default a process
    // gets is read from a fresh one: the built CLI's doctor reports it (the Main hook is what set it).
    [Fact]
    public async Task A_fresh_cli_process_reports_the_200_ms_time_limit()
    {
        var dll = Path.Combine(AppContext.BaseDirectory, "terroir.dll");
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add(dll);
        start.ArgumentList.Add("doctor");
        ChildEnvironment.RemoveLegacyNames(start);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromSeconds(60)))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("terroir doctor did not finish in 60 s");
        }

        var line = (await stdout).Split('\n').FirstOrDefault(l => l.StartsWith("pattern", StringComparison.Ordinal));
        Assert.True(line is not null, "no pattern line; stderr: " + (await stderr));
        Assert.Contains("ok: time limit 200 ms", line);
    }

    // The dispatcher maps a rule that throws on a pattern timeout to a deny naming the rule; the
    // pattern is built through Ps.Rx, so its limit is the one the rules get.
    [Fact]
    public void A_rule_that_throws_on_a_pattern_timeout_is_refused()
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["session_id"] = "s",
            ["tool_name"] = "Bash",
            ["cwd"] = @"C:\work",
            ["tool_input"] = new Dictionary<string, string> { ["command"] = "git status --short" },
        }, RwJson.Default.DictionaryStringObject);
        var context = new HookContext(HookPayload.Parse(json, "PreToolUse"), new DefaultPathResolver(PathMap.Parse(null), HostOs.Windows),
            new FixedSecretSource(new Dictionary<string, string>()), new RuleOptions());

        var answer = new Dispatcher([new SlowRule()], new NullAuditSink()).Answer(context, DispatchMode.Enforce);

        Assert.Contains("\"permissionDecision\":\"deny\"", answer);
        Assert.Contains("test.slow", answer);
    }
}

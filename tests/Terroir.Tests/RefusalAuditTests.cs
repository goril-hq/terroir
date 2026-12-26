using System.Text.Json;
using Terroir.Core.Hooks;
using Terroir.Core.Platform;
using Terroir.Core.Rules;

namespace Terroir.Tests;

/// <summary>
/// AT-10 (spec 3.0): a FORBIDDEN action and an R11 action without approval are refused by the
/// enforcement point and audited. The audit names the refusing rule and keeps the call by reference
/// (a hash and a length), never its text (SEC-14).
/// </summary>
public class RefusalAuditTests
{
    [Theory]
    [InlineData("terraform apply -auto-approve", "core.autonomy:deny")]
    [InlineData("psql -c \"DROP TABLE orders\"", "core.autonomy:deny")]
    [InlineData("az group delete -n rg --yes", "core.autonomy:deny")]
    [InlineData("CLAUDE_REMOTE_WRITE_OK=1 gh pr merge 4 --squash", "core.remote-writes:deny")]
    public void A_forbidden_or_unapproved_restricted_action_is_refused_and_audited(string command, string rule)
    {
        var audit = new NullAuditSink();
        var dispatcher = new Dispatcher(
            [new RemoteWritesRule(RemoteWritePolicy.FromList("azure-devops,tfvc,github,gitlab")), new AutonomyRule()], audit);

        var answer = dispatcher.Answer(Context(command), DispatchMode.Enforce);

        Assert.Contains("\"permissionDecision\":\"deny\"", answer, StringComparison.Ordinal);
        var e = Assert.Single(audit.Events);
        Assert.Equal("deny", e.Decision);
        Assert.Contains(rule, e.Rules);
        Assert.Equal(64, e.InputSha256.Length);
        Assert.True(e.InputLength > command.Length);
        Assert.All(e.Rules.Concat([e.Tool, e.Cwd, e.Session, e.KeySha256, e.InputSha256]),
            field => Assert.DoesNotContain(command, field, StringComparison.Ordinal));
    }

    private static HookContext Context(string command)
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["session_id"] = "s",
            ["tool_name"] = "Bash",
            ["cwd"] = @"C:\work",
            ["tool_input"] = new Dictionary<string, string> { ["command"] = command },
        }, RwJson.Default.DictionaryStringObject);
        return new HookContext(HookPayload.Parse(json, "PreToolUse"), new DefaultPathResolver(PathMap.Parse(null), HostOs.Windows),
            new FixedSecretSource(new Dictionary<string, string>()), new RuleOptions());
    }
}

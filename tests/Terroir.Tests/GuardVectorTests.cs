using Terroir.Core.Rules;

namespace Terroir.Tests;

/// <summary>
/// Call-level vectors (kind <c>call</c>: a tool, its input, a working directory) for the rules that
/// answer allow, ask or deny on any tool: run through the dispatcher as the service runs them.
/// <c>{fixture-root}</c> is a Project folder holding the vector file's fixtures.
/// </summary>
public sealed class GuardVectorTests : IDisposable
{
    private readonly HostFixture _fixture = new("terroir-guard-");

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public void Self_protection_vectors() => Run("core/self-protection.json", new SelfProtectionRule());

    [Fact]
    public void Guard_file_vectors() => Run("core/guard-files.json", new SelfProtectionRule());

    [Fact]
    public void Guard_link_vectors() => Run("core/guard-links.json", new SelfProtectionRule());

    [Fact]
    public void Git_config_vectors() => Run("core/git-config.json", new SelfProtectionRule(), new RemoteWritesRule(RemoteWritePolicy.Core));

    [Fact]
    public void Indirect_program_vectors() => Run("core/indirect-programs.json", new SelfProtectionRule(), new RemoteWritesRule(RemoteWritePolicy.Core));

    [Fact]
    public void Spliced_program_vectors() => Run("core/spliced-programs.json", new SelfProtectionRule(), new RemoteWritesRule(RemoteWritePolicy.Core));

    [Fact]
    public void Self_protection_service_vectors() => Run("core/self-protection-service.json", new SelfProtectionRule());

    [Fact]
    public void Tools_vectors() => Run("core/tools.json", new ToolsRule(RemoteWritePolicy.Core), new RemoteWritesRule(RemoteWritePolicy.Core));

    [Fact]
    public void App_tool_vectors() => Run("core/app-tools.json", new ToolsRule(RemoteWritePolicy.Core), new RemoteWritesRule(RemoteWritePolicy.Core));

    [Fact]
    public void Azure_devops_mcp_vectors() => Run("packs/azure-devops/mcp.json", new RemoteWritesRule(RemoteWritePolicy.Core));

    [Fact]
    public void Forbidden_r8_vectors() => Run("core/forbidden-r8.json", new RemoteWritesRule(RemoteWritePolicy.FromList("azure-devops,tfvc,github,gitlab")));

    [Fact]
    public void R8_call_vectors() => Run("core/r8-calls.json", new RemoteWritesRule(RemoteWritePolicy.FromList("azure-devops,tfvc,github,gitlab")));

    [Fact]
    public void Hardening_vectors() => Run("core/hardening.json", new RemoteWritesRule(RemoteWritePolicy.Core));

    [Fact]
    public void Unreadable_script_vectors() => Run("core/unreadable-scripts.json", new RemoteWritesRule(RemoteWritePolicy.Core));

    [Fact]
    public void Gate_false_block_vectors() => Run("core/gate-false-blocks.json",
        new SelfProtectionRule(), new RemoteWritesRule(RemoteWritePolicy.Core), new AutonomyRule());

    [Fact]
    public void Azure_devops_cli_vectors() => Run("packs/azure-devops/cli.json", new RemoteWritesRule(RemoteWritePolicy.FromList("azure-devops")));

    [Fact]
    public void Github_pr_flow_vectors() => Run("packs/github/pr-flow.json", new RemoteWritesRule(RemoteWritePolicy.FromList("github")));

    [Fact]
    public void Tfvc_server_vectors() => Run("packs/tfvc/server.json", new RemoteWritesRule(RemoteWritePolicy.FromList("azure-devops,tfvc")));

    [Fact]
    public void Secret_write_vectors() => Run("core/secret-write.json", new SecretWriteRule());

    [Fact]
    public void Shell_write_vectors() => Run("core/shell-writes.json", new WriteOnceRule(), new EmDashRule());

    [Fact]
    public void Em_dash_text_vectors() => Run("core/em-dash-text.json", new EmDashRule());

    [Fact]
    public void Em_dash_document_vectors() => Run("core/em-dash-documents.json", new EmDashRule());

    [Fact]
    public void Commit_forbidden_vectors() => Run("core/commit-forbidden.json", new CommitForbiddenRule());

    [Fact]
    public void Destructive_local_vectors() => Run("core/destructive-local.json", new DestructiveLocalRule());

    [Fact]
    public void Egress_vectors() => Run("core/egress.json", new EgressRule());

    [Fact]
    public void Egress_local_socket_vectors() => Run("core/egress-local-socket.json", new EgressRule());

    [Fact]
    public void Approval_marker_vectors() => Run("core/approval-marker.json", new RemoteWritesRule(RemoteWritePolicy.Core));

    [Fact]
    public void Deploy_vectors() => Run("core/deploy.json", new AutonomyRule());

    [Fact]
    public void Restricted_vectors() => Run("core/restricted.json", new AutonomyRule());

    [Fact]
    public void Autonomy_level_vectors() => Run("core/autonomy-levels.json",
        new RemoteWritesRule(RemoteWritePolicy.FromList("azure-devops,tfvc,github,gitlab")), new AutonomyRule());

    [Fact]
    public void Restricted_extension_vectors() => Run("core/restricted-extensions.json",
        new RemoteWritesRule(RemoteWritePolicy.FromList("github")), new AutonomyRule(), new ProjectAccessRule([], _fixture.Paths));

    [Fact]
    public void Repository_scope_vectors() => Run("core/repository-scope.json",
        new RemoteWritesRule(RemoteWritePolicy.FromList("azure-devops,tfvc,github,gitlab")), new AutonomyRule());

    [Fact]
    public void Network_path_vectors() => Run("core/network-paths.json",
        new EmDashRule(), new CommitMessageRule(), new RemoteWritesRule(RemoteWritePolicy.FromList("azure-devops,tfvc,github,gitlab")), new AutonomyRule());

    [Fact]
    public void Here_string_vectors() => Run("core/here-strings.json",
        new SelfProtectionRule(), new RemoteWritesRule(RemoteWritePolicy.FromList("azure-devops,tfvc,github,gitlab")), new AutonomyRule(), new DestructiveLocalRule(), new EgressRule(),
        new EmDashRule(), new SecretWriteRule());

    [Fact]
    public void Project_scope_vectors() => Run("core/project-scope.json", new ProjectScopeRule(), new WriteOnceRule(), new CommitForbiddenRule());

    [Fact]
    public void Azure_devops_repository_scope_vectors() => Run("packs/azure-devops/repository-scope.json",
        new RemoteWritesRule(RemoteWritePolicy.FromList("azure-devops")), new AutonomyRule());

    private void Run(string relative, params IRule[] rules)
    {
        using var data = new TempDir();
        var calls = VectorCorpus.Calls(relative, _fixture);
        var service = VectorCorpus.Service(relative, _fixture, data.Path);
        var failures = new List<string>();
        var count = 0;
        foreach (var v in calls)
        {
            count++;
            var got = VectorCorpus.Verdict(rules, v.Json, service.Resolver, _fixture);
            if (got != v.Expect)
            {
                failures.Add($"{v.Id} got [{got}] expect [{v.Expect}] {v.Name}");
            }

            // The same call through every rule the service runs (the kill switch acts in shadow mode
            // too) gives the same verdict exactly, unless the vector's "service" states another.
            var whole = VectorCorpus.Verdict(service.Rules, v.Json, service.Resolver, _fixture, annotate: true);
            if (!VectorCorpus.ServiceGives(whole, v.Expect, v.Service))
            {
                failures.Add($"{v.Id} through the service's rules got [{whole}] expect [{v.Service ?? v.Expect}] {v.Name}");
            }
        }

        Assert.True(count > 0, "no vectors");
        Assert.True(failures.Count == 0, $"{failures.Count} of {count} vectors failed:\n" + string.Join("\n", failures));
    }

    // A stated service verdict is a prefix, so an empty or a cut word would match anything.
    [Theory]
    [InlineData("deny by core.tools", "deny", true)]
    [InlineData("deny by core.tools", "deny by core.tools", true)]
    [InlineData("deny by core.tools", "ask", false)]
    [InlineData("deny by core.tools", "", false)]
    [InlineData("deny by core.tools", "d", false)]
    [InlineData("exception: broken", "exception", false)]
    [InlineData("allow", "allow", true)]
    public void A_stated_service_verdict_starts_with_allow_ask_or_deny(string whole, string service, bool matches) =>
        Assert.Equal(matches, VectorCorpus.ServiceGives(whole, "allow", service));
}

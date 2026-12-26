using System.Text.Json;
using Terroir.Core.Control;
using Terroir.Core.Hooks;
using Terroir.Core.Projects;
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

    // The pack list each file"s remote-write vectors assume; every other file runs with the core only.
    private static readonly Dictionary<string, string> FilePacks = new(StringComparer.Ordinal)
    {
        ["core/forbidden-r8.json"] = "azure-devops,tfvc,github,gitlab",
        ["core/r8-calls.json"] = "azure-devops,tfvc,github,gitlab",
        ["packs/azure-devops/cli.json"] = "azure-devops",
        ["packs/azure-devops/repository-scope.json"] = "azure-devops",
        ["packs/github/pr-flow.json"] = "github",
        ["packs/tfvc/server.json"] = "azure-devops,tfvc",
        ["core/autonomy-levels.json"] = "azure-devops,tfvc,github,gitlab",
        ["core/restricted-extensions.json"] = "github",
        ["core/repository-scope.json"] = "azure-devops,tfvc,github,gitlab",
        ["core/network-paths.json"] = "azure-devops,tfvc,github,gitlab",
        ["core/here-strings.json"] = "azure-devops,tfvc,github,gitlab",
    };

    // The Project roots each file's vectors assume registered in service.json ({fixture-root} names
    // the fixture folder); every other file runs with none, as a service with no Project list.
    private static readonly Dictionary<string, string[]> FileRegistered = new(StringComparer.Ordinal)
    {
        ["core/project-scope.json"] = ["{fixture-root}/proj", "{fixture-root}/bare"],
    };

    private void Run(string relative, params IRule[] rules)
    {
        using var data = new TempDir();
        var control = new ControlStore(data.Path);
        var registered = FileRegistered.GetValueOrDefault(relative, []).Select(r => Subst(r)).ToArray();
        var access = new ProjectAccessRule(registered, _fixture.Paths);
        var service = ServiceRules.Build(control.Read, access,
            RemoteWritePolicy.FromList(FilePacks.GetValueOrDefault(relative, "")),
            _ => new FileClaimStore(Path.Combine(data.Path, "claims")));

        var doc = Load(relative);
        foreach (var f in doc.GetProperty("fixtures").EnumerateArray())
        {
            // {fixture-root} in a fixture's content names the folder, as in an input (a commondir).
            _fixture.Write(f.GetProperty("path").GetString()!, Subst(f.GetProperty("content").GetString()!));
        }

        var resolver = new ProjectResolver(new ProjectLocator(_fixture.Paths), registered, _fixture.Paths, access.UnreadableRoot);
        var failures = new List<string>();
        var count = 0;
        foreach (var v in doc.GetProperty("vectors").EnumerateArray())
        {
            count++;
            var input = v.GetProperty("input");
            var cwd = Subst(input.GetProperty("Cwd").GetString()!);
            var json = "{\"session_id\":\"vector\",\"tool_name\":\"" + JsonEncodedText.Encode(input.GetProperty("Tool").GetString()!) +
                "\",\"cwd\":\"" + JsonEncodedText.Encode(cwd) + "\",\"tool_input\":" + Subst(input.GetProperty("In").GetRawText(), json: true) + "}";
            var got = Verdict(rules, json, resolver);
            var expect = v.GetProperty("expect").GetString()!;
            if (got != expect)
            {
                failures.Add($"{v.GetProperty("id").GetString()} got [{got}] expect [{expect}] {v.GetProperty("name").GetString()}");
            }

            // The same call through every rule the service runs: what the file's rule passes must
            // not be refused or asked by another (the kill switch acts in shadow mode too), and
            // what it asks or refuses is never passed.
            var whole = Verdict(service, json, resolver, annotate: true);
            // A vector whose whole-service verdict differs from its own rule's says so in "service".
            if (v.TryGetProperty("service", out var service2) ? !whole.StartsWith(service2.GetString()!, StringComparison.Ordinal) :
                expect == "allow" ? whole != "allow" : !(whole.StartsWith("ask", StringComparison.Ordinal) || whole.StartsWith("deny", StringComparison.Ordinal)))
            {
                failures.Add($"{v.GetProperty("id").GetString()} through the service's rules got [{whole}] expect [{expect}] {v.GetProperty("name").GetString()}");
            }
        }

        Assert.True(count > 0, "no vectors");
        Assert.True(failures.Count == 0, $"{failures.Count} of {count} vectors failed:\n" + string.Join("\n", failures));
    }

    private string Verdict(IReadOnlyList<IRule> rules, string json, ProjectResolver resolver, bool annotate = false)
    {
        try
        {
            var payload = HookPayload.Parse(json, "PreToolUse");
            ProjectResolution resolution;
            try
            {
                resolution = resolver.Resolve(payload);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // A project.json the service cannot load (a bad mcp_servers value, for example): the
                // hook route answers HTTP 500 when enforcing and the shim exits 2, a refusal of every
                // call (Service.cs). Judged here as that enforcing answer.
                return annotate ? "deny by the project.json load (" + e.GetType().Name + ")" : "deny";
            }

            var context = new HookContext(payload, _fixture.Paths, new FixedSecretSource(new Dictionary<string, string>()), new RuleOptions(), resolution.Project, resolution.Problem);
            var result = new Dispatcher(rules, new NullAuditSink()).Evaluate(context);
            var got = result.Decision.ToString().ToLowerInvariant();
            return got == "none" ? "allow" : !annotate ? got : got + " by " + string.Join(",", result.Verdicts.Where(v => v.Decision != Decision.None).Select(v => v.RuleId));
        }
        catch (Exception e)
        {
            return "exception: " + e.GetType().Name + ": " + e.Message;
        }
    }

    private string Subst(string text, bool json = false) =>
        text.Replace("{fixture-root}", json ? JsonEncodedText.Encode(_fixture.HostRoot).ToString() : _fixture.HostRoot, StringComparison.Ordinal);

    private static JsonElement Load(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "terroir.slnx")))
        {
            dir = dir.Parent;
        }

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir!.FullName, "tests", "vectors", relative)));
        return doc.RootElement.Clone();
    }
}

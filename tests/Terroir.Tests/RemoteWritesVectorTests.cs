using System.Text;
using System.Text.Json;
using Terroir.Core.Hooks;
using Terroir.Core.Platform;
using Terroir.Core.Rules;

namespace Terroir.Tests;

/// <summary>
/// The remote-writes rule against its vectors (roadmap I1): core vectors with the core alone, pack
/// vectors with the core plus their pack. Fixtures are written under a folder that is the working
/// directory of every shell vector. Windows paths, as on the origin PC; these tests run on Windows.
/// </summary>
public sealed class RemoteWritesVectorTests : IDisposable
{
    private readonly HostFixture _fixture = new("terroir-rw-");

    private string Root => _fixture.HostRoot;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public void Core_vectors_pass_with_the_core_alone() => Run("core/remote-writes.json", RemoteWritePolicy.Core);

    [Fact]
    public void Azure_devops_vectors_pass_with_core_and_pack() => Run("packs/azure-devops/remote-writes.json", RemoteWritePolicy.With(AzureDevOpsPack.Pack));

    [Fact]
    public void Tfvc_vectors_pass_with_core_and_packs() =>
        Run("packs/tfvc/remote-writes.json", RemoteWritePolicy.With(AzureDevOpsPack.Pack, TfvcPack.Pack));

    [Fact]
    public void Github_vectors_pass_with_core_and_pack() => Run("packs/github/remote-writes.json", RemoteWritePolicy.With(GitHubPack.Pack));

    [Fact]
    public void Posix_shell_vectors_pass_with_the_core_alone() => Run("core/posix-shell.json", RemoteWritePolicy.Core);

    [Fact]
    public void Replay_regression_vectors_pass_with_the_core_alone() => Run("core/replay-regressions.json", RemoteWritePolicy.Core);

    [Fact]
    public void Guard_parity_vectors_pass_with_the_core_alone() => Run("core/guard-parity.json", RemoteWritePolicy.Core);

    [Fact]
    public void Azure_devops_guard_parity_vectors_pass_with_core_and_pack() =>
        Run("packs/azure-devops/guard-parity.json", RemoteWritePolicy.With(AzureDevOpsPack.Pack));

    [Fact]
    public void Gitlab_vectors_pass_with_core_and_pack() => Run("packs/gitlab/remote-writes.json", RemoteWritePolicy.FromList("gitlab"));

    [Fact]
    public void Gitlab_pack_is_known_by_name_and_its_writes_pass_without_it()
    {
        var gitlab = RemoteWritePolicy.FromList("gitlab");
        Assert.Equal("gitlab", gitlab.Packs.Single().Name);
        Assert.Null(RemoteWritePolicy.Core.McpCheck("mcp__gitlab__create_merge_request"));
        Assert.NotNull(gitlab.McpCheck("mcp__gitlab__create_merge_request"));
        Assert.Null(RemoteWritePolicy.Core.Check("glab mr create --fill", "bash"));
        Assert.Null(RemoteWritePolicy.FromList("github").Check("glab mr create --fill", "bash"));
        Assert.NotNull(gitlab.Check("glab mr create --fill", "bash"));
        Assert.Null(gitlab.Check("gh pr create --fill", "bash"));
    }

    [Fact]
    public void Github_pack_is_known_by_name_and_its_mcp_writes_pass_without_it()
    {
        Assert.Same(GitHubPack.Pack, RemoteWritePolicy.FromList("github").Packs.Single());
        Assert.Null(RemoteWritePolicy.Core.McpCheck("mcp__github__merge_pull_request"));
        Assert.NotNull(RemoteWritePolicy.FromList("azure-devops,github").McpCheck("mcp__github__merge_pull_request"));
        Assert.Null(RemoteWritePolicy.Core.Check("gh pr create --fill", "bash"));
        Assert.NotNull(RemoteWritePolicy.With(GitHubPack.Pack).Check("gh pr create --fill", "bash"));
    }

    [Fact]
    public void Tfvc_pack_needs_azure_devops() =>
        Assert.Throws<ArgumentException>(() => RemoteWritePolicy.With(TfvcPack.Pack));

    [Fact]
    public void Apply_blocks_are_taken_out_and_unbalanced_text_is_not_trusted()
    {
        var body = "param([switch] $Apply)\nif ($Apply) {\n  'a } b' # }\n  Invoke-RestMethod -Method Patch\n}\nelseif ($Apply) { x }\nWrite-Host 'done'";

        var rest = PowerShellText.WithoutApplyBlocks(body);

        Assert.NotNull(rest);
        Assert.DoesNotContain("Patch", rest);
        Assert.Contains("Write-Host 'done'", rest);
        Assert.Null(PowerShellText.WithoutApplyBlocks("if ($Apply) { Invoke-RestMethod -Method Patch"));
    }

    /// <summary>
    /// Extracted vectors whose verdict changed on purpose. Each is asserted to give the new verdict,
    /// so a deviation from the old guard never slips in unnoticed.
    /// </summary>
    private static readonly Dictionary<string, (string NewVerdict, string Why)> DeliberateDeviations = new()
    {
        ["rw-378"] = ("ask", "decision log 2026-11-28: the legacy marker is put to the user in Claude Code's prompt, never taken as a yes"),
        ["rw-381"] = ("ask", "same; a rule error on a marked command asks instead of passing"),
        ["rw-377"] = ("ask", "same, for a board script run with -Apply"),
        // Decision log 2026-12-09: a script a command runs must be read before it runs. These run a
        // script that is not among their file's fixtures, so the guard cannot read it.
        ["rw-105"] = ("block", "the dot-sourced guard script is not a fixture"),
        ["rw-335"] = ("block", "build.sh is not a fixture"),
        ["rw-106"] = ("block", "the TFVC tool script is not a fixture"),
    };

    // Deviations apply to the extracted files only (ids rw-*), not to the written ones.
    private static bool Ps(string relative) =>
        relative is "core/remote-writes.json" or "packs/azure-devops/remote-writes.json" or "packs/tfvc/remote-writes.json";

    private void Run(string relative, RemoteWritePolicy policy)
    {
        var doc = Load(relative);
        foreach (var f in doc.GetProperty("fixtures").EnumerateArray())
        {
            _fixture.Write(f.GetProperty("path").GetString()!, f.GetProperty("content").GetString()!);
        }

        var resolver = _fixture.Paths;
        var rule = new RemoteWritesRule(policy);
        var broken = new RemoteWritesRule(policy, (_, _) => throw new InvalidOperationException("injected failure"));
        var failures = new List<string>();
        var count = 0;
        foreach (var v in doc.GetProperty("vectors").EnumerateArray())
        {
            count++;
            var input = v.GetProperty("input");
            var kind = v.GetProperty("kind").GetString()!;
            var expect = DeliberateDeviations.TryGetValue(v.GetProperty("id").GetString()!, out var deviation) && Ps(relative)
                ? deviation.NewVerdict
                : v.GetProperty("expect").GetString()!;
            string got;
            try
            {
                if (kind == "mcp")
                {
                    // A tool call with no command: Tool is the tool name, In its input as sent.
                    got = ThroughTool(rule, input.GetProperty("Tool").GetString()!, input.GetProperty("In").GetRawText(), resolver);
                }
                else
                {
                    var cmd = input.GetProperty("Cmd").GetString()!;
                    var shell = input.GetProperty("Shell").GetString()!;
                    got = kind switch
                    {
                        "shell" => rule.Verdict(cmd, shell, p => resolver.Resolve(p, Root)) is null ? "allow" : "block",
                        "guard-failure" => Through(broken, cmd, shell, resolver),
                        _ => Through(rule, cmd, shell, resolver),
                    };
                }
            }
            catch (Exception e)
            {
                got = "exception: " + e.GetType().Name + ": " + e.Message;
            }

            if (got != expect)
            {
                failures.Add($"{v.GetProperty("id").GetString()} got [{got}] expect [{expect}] {v.GetProperty("name").GetString()}");
            }
        }

        Assert.True(count > 0, "no vectors");
        Assert.True(failures.Count == 0, $"{failures.Count} of {count} vectors failed:\n" + string.Join("\n", failures));
    }

    // As the hook answers: through the dispatcher, where a rule error fails closed.
    private string Through(RemoteWritesRule rule, string cmd, string shell, IPathResolver resolver)
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["session_id"] = "vector",
            ["tool_name"] = shell == "powershell" ? "PowerShell" : "Bash",
            ["cwd"] = Root,
            ["tool_input"] = new Dictionary<string, string> { ["command"] = cmd },
        }, RwJson.Default.DictionaryStringObject);
        return Dispatch(rule, json, resolver);
    }

    private string ThroughTool(RemoteWritesRule rule, string tool, string inputJson, IPathResolver resolver)
    {
        var json = "{\"session_id\":\"vector\",\"tool_name\":\"" + JsonEncodedText.Encode(tool) + "\",\"cwd\":\"" +
            JsonEncodedText.Encode(Root) + "\",\"tool_input\":" + inputJson + "}";
        return Dispatch(rule, json, resolver);
    }

    private static string Dispatch(RemoteWritesRule rule, string json, IPathResolver resolver)
    {
        var context = new HookContext(HookPayload.Parse(json, "PreToolUse"), resolver,
            new FixedSecretSource(new Dictionary<string, string>()), new RuleOptions());
        var result = new Dispatcher([rule], new NullAuditSink()).Evaluate(context);
        return result.Decision switch { Decision.Deny => "block", Decision.Ask => "ask", _ => "allow" };
    }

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

[System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string, object>))]
[System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class RwJson : System.Text.Json.Serialization.JsonSerializerContext;

using System.Text.Json;
using Terroir.Core.Hooks;
using Terroir.Core.Platform;
using Terroir.Core.Projects;
using Terroir.Core.Rules;

namespace Terroir.Tests;

/// <summary>
/// core.claims while the Project keeps a claims folder of its own (<c>legacy_claims_dir</c>), as its
/// older hooks do during the migration. A Project script can release a claim there by deleting the
/// file; the service never sees that call, so a claim it holds for a session whose legacy claim is
/// gone must lapse, or the next session's commit or start is refused for a claim released seconds
/// ago. A claim the legacy folder never held, and a folder the service cannot read, keep counting
/// (fail closed). Written before the rule changed: the release cases failed on master.
/// </summary>
public sealed class LegacyClaimsTests : IDisposable
{
    private const string Config = """
        {
          "project": { "id": "sample", "root": "" },
          "rules": {
            "claims": {
              "resources": [
                { "match": "^docs/(?<p>[^/]+)/STATUS\\.md$", "resource": "status-${p}", "ttl_minutes": 120, "single_writer_file": true },
              ],
              "shared_repositories": ["docs"],
              "launches": [ { "match": "\\bApp\\.exe\\b", "runtime_resource": "app-runtime", "ttl_minutes": 60, "reason": "starts the app", "deny_when_foreign": true } ],
              "legacy_claims_dir": ".claims",
            },
          },
        }
        """;

    private const string Commit = "git -C docs add -- a/STATUS.md && git -C docs commit -m x -- a/STATUS.md";
    private const string Start = @"Start-Process .\bin\App.exe";

    private readonly HostFixture _root = new();
    private readonly TempDir _data = new();
    private readonly ClaimsRule _rule;
    private readonly FileClaimStore _legacy;
    private readonly string _legacyDir;

    public LegacyClaimsTests()
    {
        _root.Write(".agentic/project.json", Config);
        _legacyDir = Path.Combine(_root.Local, ".claims");
        _legacy = new FileClaimStore(_legacyDir);
        var store = new FileClaimStore(Path.Combine(_data.Path, "claims"));
        _rule = new ClaimsRule(_ => store);
    }

    public void Dispose()
    {
        _root.Dispose();
        _data.Dispose();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_status_file_released_in_the_legacy_folder_is_free_for_the_next_session(bool legacyWrittenBeforeTheCall)
    {
        Hold("one", "status-a", Commit, legacyWrittenBeforeTheCall);

        // The Project's own script releases it: the file goes, the service is not told.
        Release("status-a");

        Assert.Equal(Decision.None, Run("two", "Bash", Commit).Decision);
        Assert.Equal(Decision.None, Edit("two").Decision);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_runtime_released_in_the_legacy_folder_can_be_started_by_the_next_session(bool legacyWrittenBeforeTheCall)
    {
        Hold("one", "app-runtime", Start, legacyWrittenBeforeTheCall, "PowerShell");

        Release("app-runtime");

        // Asked, as any start is, but not refused for another session's run.
        var next = Run("two", "PowerShell", Start);
        Assert.Equal(Decision.Ask, next.Decision);
        Assert.Contains("starts the app", next.Reason);
    }

    [Fact]
    public void A_claim_still_held_in_the_legacy_folder_stays_foreign()
    {
        Hold("one", "status-a", Commit);
        Hold("one", "app-runtime", Start, shell: "PowerShell");

        Assert.Equal(Decision.Deny, Run("two", "Bash", Commit).Decision);
        Assert.Equal(Decision.Ask, Edit("two").Decision);
        Assert.Equal(Decision.Deny, Run("two", "PowerShell", Start).Decision);
        Assert.Equal(Decision.None, Run("one", "Bash", Commit).Decision);
    }

    [Fact]
    public void A_release_frees_only_the_resource_it_names()
    {
        Hold("one", "status-a", Commit);
        Hold("one", "app-runtime", Start, shell: "PowerShell");

        Release("status-a");

        Assert.Equal(Decision.None, Run("two", "Bash", Commit).Decision);
        Assert.Equal(Decision.Deny, Run("two", "PowerShell", Start).Decision);
    }

    [Fact]
    public void A_claim_the_legacy_folder_never_held_counts_until_it_lapses()
    {
        // The Project's older hooks are gone, or never saw this write: only the service's claim exists,
        // and an empty legacy folder must not hide it.
        Directory.CreateDirectory(_legacyDir);
        Run("one", "Bash", Commit);
        Run("one", "Bash", Commit, "PostToolUse");
        Run("one", "PowerShell", Start, "PostToolUse");

        Assert.Equal(Decision.Deny, Run("two", "Bash", Commit).Decision);
        Assert.Equal(Decision.Deny, Run("two", "PowerShell", Start).Decision);
    }

    [Fact]
    public void A_claim_taken_over_in_the_legacy_folder_belongs_to_its_new_holder()
    {
        Hold("one", "status-a", Commit);
        Release("status-a");
        // Another session claims it through the Project's own hooks; the service has not seen that.
        _legacy.Write(new Claim("status-a", "three", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "old hook"));

        Assert.Equal(Decision.Deny, Run("two", "Bash", Commit).Decision);
        // and the new holder is not refused for the claim the service still keeps under the old one
        Assert.Equal(Decision.None, Run("three", "Bash", Commit).Decision);
    }

    [Fact]
    public void A_takeover_the_user_approved_is_not_released_with_the_claim_it_took_over()
    {
        // Another session holds the checkout in the legacy folder; the user approves this one's write
        // (the call ran), so the service records it. The legacy claim was never this session's.
        _legacy.Write(new Claim("status-a", "three", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "old hook"));
        Edit("one", "PostToolUse");

        Release("status-a");

        Assert.Equal(Decision.Deny, Run("two", "Bash", Commit).Decision);
    }

    [Fact]
    public void A_legacy_folder_the_service_cannot_tell_from_empty_keeps_the_claim()
    {
        Hold("one", "status-a", Commit);
        Hold("one", "app-runtime", Start, shell: "PowerShell");

        // A claim file cut short by a write in progress, or garbage, or naming no session: not a release.
        File.WriteAllText(Path.Combine(_legacyDir, "status-a.json"), "{ \"resource\": \"status-a\", \"ses");
        Assert.Equal(Decision.Deny, Run("two", "Bash", Commit).Decision);
        File.WriteAllText(Path.Combine(_legacyDir, "status-a.json"), "[]");
        Assert.Equal(Decision.Deny, Run("two", "Bash", Commit).Decision);
        File.WriteAllText(Path.Combine(_legacyDir, "status-a.json"), "{ \"resource\": \"status-a\" }");
        Assert.Equal(Decision.Deny, Run("two", "Bash", Commit).Decision);

        // The folder gone altogether (moved, a drive missing): nothing proves a release.
        Directory.Delete(_legacyDir, recursive: true);
        Assert.Equal(Decision.Deny, Run("two", "PowerShell", Start).Decision);
        Assert.Equal(Decision.Deny, Run("two", "Bash", Commit).Decision);
    }

    // The session claims the resource through the service. The Project's older hook claims it too, either
    // before the service's check or between the check and the end of the call.
    private void Hold(string session, string resource, string command, bool legacyFirst = true, string shell = "Bash")
    {
        void OldHook() => _legacy.Write(new Claim(resource, session, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "old hook"));
        if (legacyFirst)
        {
            OldHook();
        }

        Run(session, shell, command);
        if (!legacyFirst)
        {
            OldHook();
        }

        Run(session, shell, command, "PostToolUse");
    }

    private void Release(string resource) => File.Delete(Path.Combine(_legacyDir, resource + ".json"));

    private RuleVerdict Edit(string session, string hookEvent = "PreToolUse") =>
        Evaluate(session, "Edit", new() { ["file_path"] = _root.Host("docs", "a", "STATUS.md") }, hookEvent);

    private RuleVerdict Run(string session, string tool, string command, string hookEvent = "PreToolUse") =>
        Evaluate(session, tool, new() { ["command"] = command }, hookEvent);

    // Through the dispatcher, as the service runs rules: a rule's effects (claims) apply only there.
    private RuleVerdict Evaluate(string session, string tool, Dictionary<string, string> input, string hookEvent) =>
        new Dispatcher([_rule], new NullAuditSink()).Evaluate(Context(session, tool, input, hookEvent)).Verdicts.Single();

    private HookContext Context(string session, string tool, Dictionary<string, string> input, string hookEvent)
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["session_id"] = session,
            ["tool_name"] = tool,
            ["cwd"] = _root.HostRoot,
            ["tool_input"] = input,
        }, RwJson.Default.DictionaryStringObject);
        return new HookContext(HookPayload.Parse(json, hookEvent), _root.Paths, new FixedSecretSource(new Dictionary<string, string>()),
            new RuleOptions(), new ProjectLocator(_root.Paths).Find(_root.HostRoot));
    }
}

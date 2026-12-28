using System.Text.Json;
using Terroir.Core.Control;
using Terroir.Core.Hooks;
using Terroir.Core.Platform;
using Terroir.Core.Projects;
using Terroir.Core.Rules;

namespace Terroir.Tests;

/// <summary>
/// The files the rules read before a call: one that is there and gives no text (too big; on Linux and
/// macOS a pipe, or a link to a device that never ends) is answered at once, and never taken for a file
/// with nothing to refuse.
/// </summary>
public sealed class RuleFileReadsTests : IDisposable
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(20);

    private readonly HostFixture _root = new("terroir-rule-reads-");

    public RuleFileReadsTests() => _root.Write(".agentic/project.json", """
        { "project": { "id": "sample" }, "rules": { "commit_forbidden": [
          { "repositories": "^app$", "files": ["Settings.cs"], "pattern": "MOCK = true", "reason": "no mock" } ] } }
        """);

    public void Dispose() => _root.Dispose();

    private string Local(string relative) => Path.Combine([_root.Local, .. relative.Split('/')]);

    private void Plant(string kind, string relative)
    {
        var path = Local(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Delete(path);
        if (kind == "big")
        {
            // Text, as a program is told by its first bytes; lines, as a virus scanner takes seconds on one long blank.
            const string Line = "# a plain comment line of text\n";
            File.WriteAllText(path, string.Concat(Enumerable.Repeat(Line, PlainFile.MaxBytes / Line.Length + 1)));
        }
        else if (kind == "device")
        {
            File.CreateSymbolicLink(path, "/dev/zero");
        }
        else
        {
            using var make = System.Diagnostics.Process.Start("mkfifo", [path]);
            make.WaitForExit();
            Assert.Equal(0, make.ExitCode);
        }
    }

    private async Task<RuleVerdict> Judge(IRule rule, string tool, string command, string? cwd = null)
    {
        var json = "{\"session_id\":\"s\",\"tool_name\":\"" + tool + "\",\"cwd\":" + JsonSerializer.Serialize(cwd ?? _root.HostRoot) +
            ",\"tool_input\":{\"command\":" + JsonSerializer.Serialize(command) + "}}";
        var context = new HookContext(HookPayload.Parse(json, "PreToolUse"), _root.Paths, new FixedSecretSource(new Dictionary<string, string>()),
            new RuleOptions(), new ProjectLocator(_root.Paths).Find(_root.HostRoot));
        return await Task.Run(() => rule.Evaluate(context)).WaitAsync(Soon);
    }

    private static RemoteWritesRule Remote => new(RemoteWritePolicy.Core);

    private static KillSwitchRule Revoked()
    {
        var entry = new ControlEntry("user", DateTimeOffset.UnixEpoch, "test");
        var state = ControlState.Empty with
        {
            Revoked = new Dictionary<string, IReadOnlyDictionary<string, ControlEntry>>
            {
                ["sample"] = new Dictionary<string, ControlEntry> { ["azure-devops"] = entry },
            },
        };
        return new KillSwitchRule(() => state);
    }

    // ---- on every system: over the limit ----

    [Fact]
    public Task A_script_over_the_limit_is_refused() => Scripts("big");

    [Fact]
    public Task A_revoked_integration_may_be_used_by_a_script_over_the_limit() => Integration("big");

    [Fact]
    public Task A_commit_message_file_over_the_limit_is_refused() => Message("big");

    [Fact]
    public Task A_file_a_commit_must_not_carry_over_the_limit_is_refused() => Forbidden("big");

    // ---- where there are pipes and devices ----

    // A device gives NUL bytes: by its extension it stays a script, which has no end.
    [PosixTheory]
    [InlineData("pipe")]
    [InlineData("device")]
    public async Task A_file_that_never_ends_is_refused_and_not_waited_for(string kind)
    {
        await Scripts(kind);
        await Integration(kind);
        await Message(kind);
        await Forbidden(kind);
    }

    [PosixFact]
    public async Task Git_and_compose_files_that_are_pipes_are_not_waited_for()
    {
        Plant("pipe", "app/.git/config");
        Plant("pipe", "wt/.git");
        Plant("pipe", "stack/compose.yaml");

        await Judge(Remote, "Bash", "git push origin main", _root.Host("app"));
        await Judge(new SelfProtectionRule(), "Bash", "git status", _root.Host("app"));
        await Judge(new CommitMessageRule(), "Bash", "git commit -m x", _root.Host("wt"));
        var env = await Judge(new SelfProtectionRule(), "Bash", "rm stack/.env");

        Assert.Equal(Decision.Deny, env.Decision);
    }

    // ---- what must keep passing ----

    [Fact]
    public async Task A_program_over_the_limit_is_told_by_its_first_bytes()
    {
        var path = Local("tools/big.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var file = File.Create(path))
        {
            file.SetLength(PlainFile.MaxBytes + 1L);
        }

        Assert.Equal("", await Task.Run(() => RemoteWritesRule.ScriptText(path)).WaitAsync(Soon));
    }

    [Theory]
    [InlineData("short")]
    [InlineData("long")]
    public void A_script_reads_whole_past_its_first_bytes(string length)
    {
        var text = "echo é\n" + (length == "long" ? new string('x', 20_000) : "") + "\nend";
        foreach (var encoding in new System.Text.Encoding[] { new System.Text.UTF8Encoding(false), new System.Text.UTF8Encoding(true), System.Text.Encoding.Unicode })
        {
            File.WriteAllText(Local("script.ps1"), text, encoding);
            Assert.Equal(text, RemoteWritesRule.ScriptText(Local("script.ps1")));
        }
    }

    [Fact]
    public async Task Plain_files_still_pass()
    {
        _root.Write("tools/run.ps1", "Get-Date");
        _root.Write("tools/run.sh", "date");
        _root.Write("message.txt", "fix: a plain message");
        _root.Write("app/Settings.cs", "MOCK = false");
        _root.Write("app/.git/HEAD", "ref: refs/heads/main");

        Assert.Equal(Decision.None, (await Judge(Remote, "PowerShell", "pwsh -File tools/run.ps1")).Decision);
        Assert.Equal(Decision.None, (await Judge(Remote, "Bash", "bash tools/run.sh")).Decision);
        Assert.Equal(Decision.None, (await Judge(Revoked(), "PowerShell", "pwsh -File tools/run.ps1")).Decision);
        Assert.Equal(Decision.None, (await Judge(new CommitMessageRule(), "Bash", "git commit -F message.txt")).Decision);
        Assert.Equal(Decision.None, (await Judge(new CommitMessageRule(), "Bash", "git commit -F absent.txt")).Decision);
        Assert.Equal(Decision.None, (await Judge(new CommitForbiddenRule(), "Bash", "git commit -m x", _root.Host("app"))).Decision);
    }

    private async Task Scripts(string kind)
    {
        Plant(kind, "tools/run.ps1");
        Plant(kind, "tools/run.sh");

        foreach (var (tool, command) in new[] { ("PowerShell", "pwsh -File tools/run.ps1"), ("PowerShell", ". ./tools/run.ps1"), ("Bash", "bash tools/run.sh"), ("Bash", "source tools/run.sh") })
        {
            var verdict = await Judge(Remote, tool, command);
            Assert.True(verdict.Decision == Decision.Deny, command);
            Assert.Contains("cannot read before it runs", verdict.Reason);
        }
    }

    private async Task Integration(string kind)
    {
        Plant(kind, "tools/run.ps1");

        var verdict = await Judge(Revoked(), "PowerShell", "pwsh -File tools/run.ps1");

        Assert.Equal(Decision.Deny, verdict.Decision);
        Assert.Contains("azure-devops is revoked", verdict.Reason);
    }

    private async Task Message(string kind)
    {
        Plant(kind, "message.txt");

        var verdict = await Judge(new CommitMessageRule(), "Bash", "git commit -F message.txt");

        Assert.Equal(Decision.Deny, verdict.Decision);
        Assert.Contains("message.txt, which is there and cannot be read", verdict.Reason);
    }

    private async Task Forbidden(string kind)
    {
        _root.Write("app/.git/HEAD", "ref: refs/heads/main");
        Plant(kind, "app/Settings.cs");

        var verdict = await Judge(new CommitForbiddenRule(), "Bash", "git commit -m x", _root.Host("app"));

        Assert.Equal(Decision.Deny, verdict.Decision);
        Assert.Contains("Settings.cs is there and cannot be read", verdict.Reason);
    }
}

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
        else if (kind == "huge")
        {
            // Past the most a rule reads of a file it must check: text first, or it is a program.
            File.WriteAllText(path, string.Concat(Enumerable.Repeat("# a plain comment line of text\n", 400)));
            using var file = File.OpenWrite(path);
            file.SetLength(PlainFile.MaxCheckedBytes + 1L);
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

    private async Task<RuleVerdict> Judge(IRule rule, string tool, string command, string? cwd = null, IPathResolver? paths = null)
    {
        var json = "{\"session_id\":\"s\",\"tool_name\":\"" + tool + "\",\"cwd\":" + JsonSerializer.Serialize(cwd ?? _root.HostRoot) +
            ",\"tool_input\":{\"command\":" + JsonSerializer.Serialize(command) + "}}";
        var context = new HookContext(HookPayload.Parse(json, "PreToolUse"), paths ?? _root.Paths, new FixedSecretSource(new Dictionary<string, string>()),
            new RuleOptions(), new ProjectLocator(_root.Paths).Find(_root.HostRoot));
        // As the service does: a rule that fails gives a verdict too.
        var result = await Task.Run(() => new Dispatcher([rule], new NullAuditSink()).Evaluate(context)).WaitAsync(Soon);
        return result.Verdicts.Single(v => v.RuleId == rule.Id);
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
    public Task A_script_over_the_limit_is_refused() => Scripts("huge");

    [Fact]
    public Task A_revoked_integration_may_be_used_by_a_script_over_the_limit() => Integration("huge");

    [Fact]
    public Task A_commit_message_file_over_the_limit_is_refused() => Message("huge");

    [Fact]
    public Task A_file_a_commit_must_not_carry_over_the_limit_is_refused() => Forbidden("huge");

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

    // What only adds detail: each verdict below is the one of a file that was opened and gave nothing.
    [Fact]
    public Task Git_and_compose_files_over_the_limit_are_unknown() => Unknown("big");

    [PosixFact]
    public Task Git_and_compose_files_that_are_pipes_are_not_waited_for() => Unknown("pipe");

    // /dev/shm holds ordinary files: only the call's own streams are left out.
    [PosixFact]
    public async Task A_message_file_under_dev_is_not_a_standard_stream()
    {
        if (!Directory.Exists("/dev/shm"))
        {
            return; // macOS has none
        }

        // As a native install: the fixture's path map, a container's, does not show /dev at all.
        var native = new DefaultPathResolver(PathMap.Parse(null), HostOs.Linux);
        var name = "/dev/shm/terroir-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(name, new string('x', 10_000));
            using (var file = File.OpenWrite(name))
            {
                file.SetLength(PlainFile.MaxCheckedBytes + 1L);
            }

            Assert.Equal(Decision.Deny, (await Judge(new CommitMessageRule(), "Bash", "git commit -F " + name, "/tmp", native)).Decision);
        }
        finally
        {
            File.Delete(name);
        }

        Assert.Equal(Decision.None, (await Judge(new CommitMessageRule(), "Bash", "git commit -F /dev/stdin", "/tmp", native)).Decision);
    }

    [PosixFact]
    public async Task A_script_with_no_right_to_read_it_is_refused_inside_a_text_too()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            return; // root reads everything
        }

        _root.Write("tools/closed.sh", "date");
        File.SetUnixFileMode(Local("tools/closed.sh"), UnixFileMode.None);
        Assert.Equal(Decision.Deny, (await Judge(Remote, "Bash", "bash tools/closed.sh")).Decision);
        Assert.Equal(Decision.Deny, (await Judge(Remote, "Bash", "bash -c 'bash tools/closed.sh'")).Decision);
    }

    // ---- what must keep passing ----

    [Fact]
    public async Task A_program_over_the_limit_is_told_by_its_first_bytes()
    {
        var path = Local("tools/big.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var file = File.Create(path))
        {
            file.SetLength(PlainFile.MaxCheckedBytes + 1L);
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

    // A log its writer holds is data, not a script, and no commit message.
    [Fact]
    public async Task A_data_file_that_is_held_still_passes()
    {
        _root.Write("server.log", "started\n");
        _root.Write("err.txt", "");
        using var writer = new FileStream(Local("server.log"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        Assert.Equal(Decision.None, (await Judge(Remote, "Bash", "grep ERROR server.log > err.txt; gzip err.txt")).Decision);
        Assert.Equal(Decision.None, (await Judge(Revoked(), "Bash", "grep ERROR server.log > err.txt; gzip err.txt")).Decision);
        Assert.Equal(Decision.None, (await Judge(new CommitMessageRule(), "Bash", "git commit -m 'fix: x' && tail -F server.log")).Decision);
    }

    // A held script is no log: it may use the revoked integration.
    [Fact]
    public async Task A_script_that_is_held_may_use_a_revoked_integration()
    {
        _root.Write("tools/run.ps1", "Get-Date");
        using var writer = new FileStream(Local("tools/run.ps1"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        Assert.Equal(Decision.Deny, (await Judge(Revoked(), "PowerShell", "pwsh -File tools/run.ps1")).Decision);
    }

    [Fact]
    public async Task A_data_file_over_the_limit_whose_content_is_used_is_refused()
    {
        _root.Write("err.txt", "");
        Plant("huge", "server.log");

        var verdict = await Judge(Remote, "Bash", "grep ERROR server.log > err.txt; gzip err.txt");

        Assert.Equal(Decision.Deny, verdict.Decision);
        Assert.Contains("this command uses server.log", verdict.Reason);
    }

    [Theory]
    [InlineData("git commit -m 'fix: x' && tail -F big.log")]
    [InlineData("tail -F big.log; git commit -m 'fix: x'")]
    [InlineData("git commit -m 'fix: a; b' | tee --file big.log")]
    public async Task A_big_file_of_another_command_is_no_commit_message(string command)
    {
        Plant("huge", "big.log");

        Assert.Equal(Decision.None, (await Judge(new CommitMessageRule(), "Bash", command)).Decision);
    }

    [Theory]
    [InlineData("git commit -a -F big.log")]
    [InlineData("git commit -m 'a; b' -F big.log && tail -F big.log")]
    [InlineData("git commit \\\n  --file=big.log")]
    [InlineData("bash -c 'git commit -F big.log'")]
    [InlineData("tail -F other.log; git -C . commit -F \"big.log\"")]
    public async Task The_message_file_is_found_in_its_own_command(string command)
    {
        Plant("huge", "big.log");

        Assert.Equal(Decision.Deny, (await Judge(new CommitMessageRule(), "Bash", command)).Decision);
    }

    // Over 16 MB is an ordinary log or installer: read to its end, never told unreadable. The verdict without
    // the hidden line is not asserted: each regex has 200 ms, which such a text can take on a busy machine.
    [Fact]
    public async Task A_big_file_is_read_to_its_end()
    {
        _root.Write("err.txt", "");
        _root.Write("app/.git/HEAD", "ref: refs/heads/main");
        foreach (var file in new[] { "server.log", "run.sh", "run.ps1", "message.txt", "app/Settings.cs" })
        {
            Plant("big", file);
        }

        (IRule Rule, string Tool, string Command, string File, string Hidden, string Cwd)[] cases =
        [
            (Remote, "Bash", "bash run.sh", "run.sh", "git push origin main", ""),
            (Remote, "PowerShell", "pwsh -File run.ps1", "run.ps1", "git push origin main", ""),
            (Revoked(), "PowerShell", "pwsh -File run.ps1", "run.ps1", "https://x.visualstudio.com/p", ""),
            (new CommitMessageRule(), "Bash", "git commit -F message.txt", "message.txt", "Co-Authored-By: x", ""),
            (new CommitForbiddenRule(), "Bash", "git commit -m x", "app/Settings.cs", "MOCK = true", "app"),
        ];
        foreach (var c in cases)
        {
            var cwd = c.Cwd == "" ? _root.HostRoot : _root.Host(c.Cwd);
            Plant("big", c.File);
            Assert.DoesNotMatch("cannot (be )?read", (await Judge(c.Rule, c.Tool, c.Command, cwd)).Reason ?? "");
            File.AppendAllText(Local(c.File), "\n" + c.Hidden + "\n");
            Assert.True((await Judge(c.Rule, c.Tool, c.Command, cwd)).Decision == Decision.Deny, c.Command + " with " + c.Hidden);
            Assert.EndsWith(c.Hidden + "\n", PlainFile.ReadChecked(Local(c.File)));
        }

        Assert.EndsWith("git push origin main\n", RemoteWritesRule.ScriptText(Local("run.sh")));

        Assert.DoesNotMatch("cannot (be )?read", (await Judge(Remote, "Bash", "grep ERROR server.log > err.txt; gzip err.txt")).Reason ?? "");
    }

    // A program is no script: over the limit too, it says nothing of a revoked integration.
    [Fact]
    public async Task A_program_over_the_limit_uses_no_revoked_integration()
    {
        _root.Write("list.txt", "");
        using (var file = File.Create(Local("data.bin")))
        {
            file.SetLength(PlainFile.MaxCheckedBytes + 1L);
        }

        Assert.Equal(Decision.None, (await Judge(Revoked(), "Bash", "strings data.bin > list.txt; gzip list.txt")).Decision);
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

    private async Task Unknown(string kind)
    {
        _root.Write(".agentic/project.json", """
            { "project": { "id": "sample" }, "repositories": ["https://github.com/someone/example"], "rules": { "card_reference_repositories": ["^wt$"] } }
            """);
        Plant(kind, "app/.git/config");
        Plant(kind, "wt/.git");
        Plant(kind, "stack/compose.yaml");

        // The remote is unknown: outside the Project's repositories.
        Assert.Equal(Decision.Deny, (await Judge(Remote, "Bash", "git push origin main", _root.Host("app"))).Decision);
        // The files it includes are unknown: an ordinary write passes.
        Assert.Equal(Decision.None, (await Judge(new SelfProtectionRule(), "Bash", "echo x > notes.txt", _root.Host("app"))).Decision);
        await Judge(new CommitMessageRule(), "Bash", "git commit -m 'fix: #4605 x'", _root.Host("wt"));
        // It may run the terroir service.
        Assert.Equal(Decision.Ask, (await Judge(new SelfProtectionRule(), "Bash", "docker compose down", _root.Host("stack"))).Decision);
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

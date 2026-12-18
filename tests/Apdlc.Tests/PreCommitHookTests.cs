using System.Diagnostics;
using System.Text.Json;

namespace Apdlc.Tests;

/// <summary>
/// The repository's own pre-commit hook (.claude/hooks/pre-commit-check.sh): which calls it checks
/// (the trigger, SEC-A09) and that it refuses when no Project is registered.
/// </summary>
public class PreCommitHookTests
{
    private const string Script = ".claude/hooks/pre-commit-check.sh";

    private static (int Exit, string Output) Hook(string tool, string command, bool dryRun, string? serviceJson = null)
    {
        var root = CiScripts.RepoRoot();
        var payload = JsonSerializer.Serialize(new
        {
            tool_name = tool,
            cwd = root,
            tool_input = new { command },
        });
        var info = new ProcessStartInfo(BashFactAttribute.Bash!)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = root,
        };
        info.ArgumentList.Add(Path.Combine(root, Script).Replace('\\', '/'));
        info.Environment["APDLC_PRECOMMIT_DRY_RUN"] = dryRun ? "1" : "";
        info.Environment["APDLC_PRECOMMIT_NO_PROJECT_OK"] = "";
        info.Environment["APDLC_PRECOMMIT_SERVICE_JSON"] = serviceJson?.Replace('\\', '/') ?? "";
        info.Environment["CLAUDE_PROJECT_DIR"] = root;

        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.StandardInput.Write(payload);
        process.StandardInput.Close();
        process.WaitForExit();
        return (process.ExitCode, stdout.Result + stderr.Result);
    }

    [BashFact]
    public void A_git_commit_spelling_runs_the_checks()
    {
        (string Tool, string Command)[] calls =
        [
            ("PowerShell", "git commit -m x"),
            ("Bash", "git --no-pager commit -m x"),
            ("Bash", "git -C repo commit -m x"),
            ("Bash", "git -c user.name=x commit"),
            ("Bash", "\"/opt/tools/git.exe\" commit -m x"),
            ("PowerShell", "& 'C:\\Program Files\\Git\\cmd\\git.exe' commit -m x"),
            ("Bash", "cd repo && git commit"),
            ("Bash", "git log --grep commit"), // over-trigger, pinned: harmless
            ("Bash", "cd repo\ngit commit -m x"),
            ("PowerShell", "echo hi\r\ngit commit -m x"),
            ("Bash", "git add . && git\tcommit -m x"),
            ("Bash", "Git commit -m x"),
            ("PowerShell", "GIT.EXE commit -m x"),
        ];
        foreach (var (tool, command) in calls)
        {
            var (exit, output) = Hook(tool, command, dryRun: true);
            Assert.True(exit == 0 && output.Trim() == "check", $"{tool}: {command} -> {exit} {output}");
        }
    }

    [BashFact]
    public void Anything_else_passes()
    {
        (string Tool, string Command)[] calls =
        [
            ("Bash", "git status"),
            ("Bash", "echo commit"),
            ("PowerShell", "Write-Output commit"),
            ("Read", "git commit"),
        ];
        foreach (var (tool, command) in calls)
        {
            var (exit, output) = Hook(tool, command, dryRun: true);
            Assert.True(exit == 0 && output.Trim() == "pass", $"{tool}: {command} -> {exit} {output}");
        }
    }

    [BashFact]
    public void With_no_registered_Project_the_commit_is_refused()
    {
        using var dir = new TempDir();
        var json = dir.Write("service.json", "{ \"projects\": [] }");
        var (exit, output) = Hook("PowerShell", "git commit -m x", dryRun: false, json);
        Assert.Equal(2, exit);
        Assert.Contains("no registered Project", output);
    }
}

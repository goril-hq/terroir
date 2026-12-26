using System.Diagnostics;
using System.Text.Json;

namespace Terroir.Tests;

/// <summary>
/// The repository's own pre-commit hook (.claude/hooks/pre-commit-check.sh): which calls it checks
/// (the trigger, SEC-A09) and that it refuses when no Project is registered.
/// </summary>
public class PreCommitHookTests
{
    private const string Script = ".claude/hooks/pre-commit-check.sh";

    private static (int Exit, string Output) Hook(string tool, string command, bool dryRun, string? serviceJson = null, string? cwd = null, bool printTrees = false, Dictionary<string, string>? env = null)
    {
        var root = CiScripts.RepoRoot();
        var payload = JsonSerializer.Serialize(new
        {
            tool_name = tool,
            cwd = cwd ?? root,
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
        info.Environment["TERROIR_PRECOMMIT_DRY_RUN"] = dryRun ? "1" : "";
        info.Environment["TERROIR_PRECOMMIT_NO_PROJECT_OK"] = "";
        info.Environment["TERROIR_PRECOMMIT_SERVICE_JSON"] = serviceJson?.Replace('\\', '/') ?? "";
        info.Environment["TERROIR_PRECOMMIT_PRINT_TREES"] = printTrees ? "1" : "";
        info.Environment["CLAUDE_PROJECT_DIR"] = root;
        foreach (var (k, v) in env ?? [])
        {
            info.Environment[k] = v;
        }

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
    public void A_commit_in_a_linked_worktree_checks_that_worktree()
    {
        using var repos = new GitRepos();
        var main = repos.Main;
        var wt = repos.Worktree;
        (string Tool, string Command, string Cwd, string[] Trees)[] calls =
        [
            ("Bash", "git commit -m x", main, [main]),
            ("Bash", "git commit -m x", wt, [wt]),
            ("Bash", $"cd \"{wt}\" && git commit -m x", main, [main, wt]),
            ("Bash", $"cd '{wt}'\ngit commit -m x", main, [main, wt]),
            ("Bash", $"git -C {wt.Replace('\\', '/')} commit -m x", main, [main, wt]),
            ("Bash", "cd ../wt && git commit", main, [main, wt]),
            ("PowerShell", $"Set-Location -LiteralPath '{wt}'\r\ngit commit -m x", main, [main, wt]),
            ("Bash", $"cd \"{repos.Other}\" && git commit", main, [main]), // another repository: its own business
            ("Bash", "cd /no/such/folder && git commit", main, [main]),   // the cd fails, the commit stays
            ("Bash", "git commit -m \"fix: cd $x is text\"", main, [main]),
        ];
        foreach (var (tool, command, cwd, trees) in calls)
        {
            var (exit, output) = Hook(tool, command, dryRun: false, cwd: cwd, printTrees: true);
            var printed = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(GitRepos.Normalize);
            Assert.True(exit == 0, $"{command} -> {exit} {output}");
            Assert.Equal(trees.Select(t => GitRepos.Normalize(GitRepos.Top(t))), printed);
        }
    }

    [BashFact]
    public void A_tree_the_shell_expands_is_refused()
    {
        using var repos = new GitRepos();
        foreach (var command in new[] { "cd \"$W\" && git commit -m x", "cd $W && git commit", "git -C `pwd` commit -m x" })
        {
            var (exit, output) = Hook("Bash", command, dryRun: false, cwd: repos.Main, printTrees: true);
            Assert.True(exit == 2, $"{command} -> {exit} {output}");
            Assert.Contains("cannot tell which tree", output);
        }

        // Single quotes keep it literal: a folder named $W that does not exist is no tree.
        var (code, _) = Hook("Bash", "cd '$W' && git commit", dryRun: false, cwd: repos.Main, printTrees: true);
        Assert.Equal(0, code);
    }

    /// <summary>A repository with a linked worktree beside it, and an unrelated repository.</summary>
    private sealed class GitRepos : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("terroir-git-").FullName;

        public GitRepos()
        {
            Main = Path.Combine(_root, "main");
            Worktree = Path.Combine(_root, "wt");
            Other = Path.Combine(_root, "other");
            Directory.CreateDirectory(Main);
            Directory.CreateDirectory(Other);
            Git(Main, "init", "-q");
            Git(Main, "-c", "user.name=someone", "-c", "user.email=someone@example.com", "commit", "-q", "--allow-empty", "-m", "init");
            Git(Main, "worktree", "add", "-q", "-b", "wt", Worktree);
            Git(Other, "init", "-q");
        }

        public string Main { get; }

        public string Worktree { get; }

        public string Other { get; }

        // Git Bash prints C:/x or /c/x; Windows gives C:\x: compare one form, case aside.
        public static string Normalize(string path)
        {
            var p = path.Replace('\\', '/').TrimEnd('/');
            if (p.Length > 2 && p[0] == '/' && p[2] == '/' && char.IsLetter(p[1]))
            {
                p = $"{p[1]}:{p[2..]}";
            }

            return p.ToUpperInvariant();
        }

        public void Dispose()
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                }

                Directory.Delete(_root, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A leftover temp folder is harmless; never fail a test on cleanup.
            }
        }

        // The tree as Git spells it (long names, symlinks resolved), the form the hook prints.
        public static string Top(string dir) => Git(dir, "rev-parse", "--show-toplevel").Trim();

        private static string Git(string dir, params string[] args)
        {
            var info = new ProcessStartInfo("git") { WorkingDirectory = dir, UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (var a in args)
            {
                info.ArgumentList.Add(a);
            }

            using var p = Process.Start(info)!;
            var err = p.StandardError.ReadToEndAsync();
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            Assert.True(p.ExitCode == 0, $"git {string.Join(' ', args)}: {err.Result}");
            return output;
        }
    }

    // Which install checks the names: terroir's, else the one of the name before (until the user's
    // machine is migrated), else a container (here a docker that always fails). A binary is used only
    // with the Projects of its own service.json.
    [WindowsBashFact]
    public void The_installed_binary_runs_with_its_own_projects()
    {
        (string Installs, string? Used)[] cases =
        [
            ("terroir+config", "terroir"),
            ("apdlc+config", "apdlc"),
            ("terroir+config apdlc+config", "terroir"),
            ("terroir apdlc+config", "apdlc"),
            ("config:terroir apdlc+config", "apdlc"),
            ("config:terroir apdlc", null),
            ("terroir config:apdlc", null),
            ("", null),
        ];
        foreach (var (installs, used) in cases)
        {
            var (exit, output) = HookWithInstalls(installs, checkNamesExit: 0, out var calls);

            Assert.True(exit == (used is null ? 2 : 0), $"[{installs}] exit {exit}: {output}");
            if (used is null)
            {
                Assert.Empty(calls);
                Assert.Contains("the private-name check failed or could not run", output);
                continue;
            }

            var call = Assert.Single(calls);
            Assert.StartsWith($"{used} check-names --repo ", call);
            Assert.Contains($"--project C:\\projects of {used} --files-from -", call);
        }
    }

    [WindowsBashFact]
    public void A_name_found_by_the_installed_binary_refuses_the_commit()
    {
        foreach (var installs in new[] { "terroir+config", "terroir+config apdlc+config", "apdlc+config" })
        {
            var (exit, output) = HookWithInstalls(installs, checkNamesExit: 1, out var calls);

            Assert.True(exit == 2, $"[{installs}] exit {exit}: {output}");
            Assert.Single(calls); // the other install is no second opinion
            Assert.Contains("the private-name check failed", output);
        }
    }

    // <name>+config: a whole install; <name>: its binary alone; config:<name>: its service.json alone.
    private static (int Exit, string Output) HookWithInstalls(string installs, int checkNamesExit, out string[] calls)
    {
        using var repos = new GitRepos();
        using var dir = new TempDir();
        Directory.CreateDirectory(Path.Combine(repos.Main, ".github", "scripts"));
        File.WriteAllText(Path.Combine(repos.Main, ".github", "scripts", "hygiene.sh"), "exit 0\n");
        var log = Path.Combine(dir.Path, "calls.txt");
        foreach (var install in installs.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var name = install.Replace("+config", "").Replace("config:", "");
            if (!install.StartsWith("config:", StringComparison.Ordinal))
            {
                dir.Write($"pf/{name}/{name}.exe", $"#!/bin/sh\nprintf '%s\\n' \"{name} $*\" >> '{log.Replace('\\', '/')}'\nexit {checkNamesExit}\n");
            }

            if (install.Contains("config", StringComparison.Ordinal))
            {
                dir.Write($"pd/{name}/config/service.json", $"{{ \"projects\": [\"C:\\\\projects of {name}\"] }}");
            }
        }

        dir.Write("bin/docker", "#!/bin/sh\nexit 1\n");
        Directory.CreateDirectory(Path.Combine(dir.Path, "pf"));
        Directory.CreateDirectory(Path.Combine(dir.Path, "pd"));
        // Windows sets ProgramFiles again in every new process: bash takes the test's from a start file.
        var start = dir.Write("start.sh", $"ProgramFiles='{Path.Combine(dir.Path, "pf")}'\n");
        var result = Hook("Bash", "git commit -m x", dryRun: false, cwd: repos.Main, env: new()
        {
            ["BASH_ENV"] = start.Replace('\\', '/'),
            ["ProgramData"] = Path.Combine(dir.Path, "pd"),
            ["PATH"] = Path.Combine(dir.Path, "bin") + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"),
        });
        calls = File.Exists(log) ? File.ReadAllLines(log) : [];
        return result;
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

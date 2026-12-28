using System.Diagnostics;

namespace Terroir.Tests;

/// <summary>Runs a script of the repository with bash; stdout and stderr merged.</summary>
internal static class CiScripts
{
    public static (int Exit, string Output) Run(string script, IReadOnlyDictionary<string, string>? env, params string[] args)
    {
        var info = new ProcessStartInfo(BashFactAttribute.Bash!)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = RepoRoot(),
        };
        info.ArgumentList.Add(script.Replace('\\', '/'));
        foreach (var arg in args)
        {
            info.ArgumentList.Add(arg.Replace('\\', '/'));
        }

        if (env is not null)
        {
            foreach (var (key, value) in env)
            {
                info.Environment[key] = value;
            }
        }

        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return (process.ExitCode, stdout.Result + stderr.Result);
    }

    public static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "terroir.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException("terroir.slnx not found above the test output");
    }
}

public class CiScriptTests
{
    private const string MdTables = ".github/scripts/md-tables.sh";

    private const string Seven = "| a | b | c | d | e | f | g |\n|---|---|---|---|---|---|---|\n";

    [ScriptFact]
    public void Rows_with_the_header_column_count_pass()
    {
        using var dir = new TempDir();
        var file = dir.Write("ok.md", "# T\n\n| a | b |\n|---|---|\n| 1 | 2 |\n| 3 | 4 |\n\ntext\n");

        var (exit, output) = CiScripts.Run(MdTables, null, file);

        Assert.Equal(0, exit);
        Assert.Contains("md-tables: 1 tables, every row as wide as its header", output);
    }

    [ScriptFact]
    public void An_unescaped_pipe_in_a_code_span_fails()
    {
        using var dir = new TempDir();
        var file = dir.Write("bad.md", Seven + "| 1 | 2 | `x || exit 2` | 4 | 5 | 6 | 7 |\n");

        var (exit, output) = CiScripts.Run(MdTables, null, file);

        Assert.Equal(1, exit);
        Assert.Contains("9 cells, header has 7", output);
        Assert.Contains("bad.md:3", output);
    }

    [ScriptFact]
    public void An_escaped_pipe_passes()
    {
        using var dir = new TempDir();
        var file = dir.Write("esc.md", Seven + "| 1 | 2 | `x \\|\\| exit 2` | 4 | 5 | 6 | 7 |\n");

        var (exit, output) = CiScripts.Run(MdTables, null, file);

        Assert.Equal(0, exit);
        Assert.Contains("every row as wide as its header", output);
    }

    [ScriptFact]
    public void Crlf_tables_pass_like_lf()
    {
        using var dir = new TempDir();
        var good = dir.Write("good.md", "| a | b |\r\n|---|---|\r\n| 1 | 2 |\r\n");
        var bad = dir.Write("bad.md", "| a | b |\r\n|---|---|\r\n| 1 | 2 | 3 |\r\n");

        var (goodExit, goodOutput) = CiScripts.Run(MdTables, null, good);
        var (badExit, badOutput) = CiScripts.Run(MdTables, null, bad);

        Assert.Equal(0, goodExit);
        Assert.Contains("1 tables", goodOutput);
        Assert.Equal(1, badExit);
        Assert.Contains("3 cells, header has 2", badOutput);
    }

    [ScriptFact]
    public void Dates_out_of_order_fail_with_dates_flag()
    {
        using var dir = new TempDir();
        var file = dir.Write("log.md", "| Date | What |\n|---|---|\n| 2026-12-09 | a |\n| 2026-11-29 | b |\n");

        var (plainExit, _) = CiScripts.Run(MdTables, null, file);
        var (exit, output) = CiScripts.Run(MdTables, null, "--dates", file);

        Assert.Equal(0, plainExit);
        Assert.Equal(1, exit);
        Assert.Contains("log.md:4: 2026-11-29 after 2026-12-09", output);
    }

    [ScriptFact]
    public void A_row_outside_a_table_fails()
    {
        using var dir = new TempDir();
        var file = dir.Write("stray.md", "| a | b |\n|---|---|\n| 1 | 2 |\n\n- a list item\n\n| 3 | 4 |\n");

        var (exit, output) = CiScripts.Run(MdTables, null, file);

        Assert.Equal(1, exit);
        Assert.Contains("stray.md:7: a table row outside a table", output);
    }

    [ScriptFact]
    public void A_fence_of_the_other_kind_does_not_close_the_block()
    {
        using var dir = new TempDir();
        var file = dir.Write("fence.md", "```\n~~~\n| x |\n```\n\ntext\n");

        var (exit, output) = CiScripts.Run(MdTables, null, file);

        Assert.Equal(0, exit);
        Assert.Contains("md-tables: 0 tables", output);
    }

    private const string ExpectedSkips = ".github/scripts/expected-skips.sh";

    private static string Trx(params (string Name, string Outcome)[] results) =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<TestRun><Results>\n"
        + string.Join("\n", results.Select(r => $"<UnitTestResult testName=\"{r.Name}\" outcome=\"{r.Outcome}\" />"))
        + "\n</Results></TestRun>\n";

    [ScriptFact]
    public void Same_skips_pass()
    {
        using var dir = new TempDir();
        var trx = dir.Write("r.trx", Trx(("A", "Passed"), ("B", "NotExecuted"), ("C", "NotExecuted")));
        var expected = dir.Write("e.txt", "# a reason\nB\n\n# another\nC\n");

        var (exit, output) = CiScripts.Run(ExpectedSkips, null, trx, expected);

        Assert.Equal(0, exit);
        Assert.Contains("expected-skips: 2 skipped, as expected", output);
    }

    [ScriptFact]
    public void A_new_skip_fails()
    {
        using var dir = new TempDir();
        var trx = dir.Write("r.trx", Trx(("A", "Passed"), ("B", "NotExecuted")));
        var expected = dir.Write("e.txt", "# none\n");

        var (exit, output) = CiScripts.Run(ExpectedSkips, null, trx, expected);

        Assert.Equal(1, exit);
        Assert.Contains("skipped now, not expected: B", output);
    }

    [ScriptFact]
    public void An_expected_skip_that_ran_fails()
    {
        using var dir = new TempDir();
        var trx = dir.Write("r.trx", Trx(("A", "Passed"), ("C", "Passed")));
        var expected = dir.Write("e.txt", "C\n");

        var (exit, output) = CiScripts.Run(ExpectedSkips, null, trx, expected);

        Assert.Equal(1, exit);
        Assert.Contains("expected to skip, ran: C", output);
    }

    [ScriptFact]
    public void Escaped_names_are_decoded()
    {
        using var dir = new TempDir();
        var trx = dir.Write("r.trx", Trx(("T(&quot;x&quot;)", "NotExecuted"), ("U(&lt;a&gt; &amp; &apos;b&apos;)", "NotExecuted")));
        var expected = dir.Write("e.txt", "T(\"x\")\nU(<a> & 'b')\n");

        var (exit, output) = CiScripts.Run(ExpectedSkips, null, trx, expected);

        Assert.Equal(0, exit);
        Assert.Contains("2 skipped, as expected", output);
    }

    private const string RequireGreen = ".github/scripts/require-green-ci.sh";

    private const string Sha = "0123456789abcdef0123456789abcdef01234567";

    private static (int Exit, string Output) RunGate(TempDir dir, string tsv)
    {
        var runs = dir.Write("runs.tsv", tsv);
        var env = new Dictionary<string, string>
        {
            ["GH_RUNS_TSV"] = runs.Replace('\\', '/'),
            ["REQUIRE_GREEN_POLL"] = "0",
            ["REQUIRE_GREEN_TIMEOUT"] = "0",
            ["REQUIRE_GREEN_NONE_TIMEOUT"] = "0",
        };
        return CiScripts.Run(RequireGreen, env, Sha);
    }

    [ScriptFact]
    public void Green_ci_passes()
    {
        using var dir = new TempDir();

        var (exit, output) = RunGate(dir, "completed\tsuccess\tpush\n");

        Assert.Equal(0, exit);
        Assert.Contains("ci green on " + Sha, output);
    }

    [ScriptFact]
    public void Cancelled_then_green_passes()
    {
        using var dir = new TempDir();

        var (exit, output) = RunGate(dir, "completed\tcancelled\tpush\r\ncompleted\tsuccess\tworkflow_dispatch\r\n");

        Assert.Equal(0, exit);
        Assert.Contains("ci green on " + Sha, output);
    }

    [ScriptFact]
    public void Only_failed_runs_fail()
    {
        using var dir = new TempDir();

        var (exit, output) = RunGate(dir, "completed\tfailure\tpush\ncompleted\tcancelled\tpush\n");

        Assert.Equal(1, exit);
        Assert.Contains("ci did not pass on " + Sha, output);
    }

    [ScriptFact]
    public void No_run_fails_with_guidance()
    {
        using var dir = new TempDir();

        var (exit, output) = RunGate(dir, "");

        Assert.Equal(1, exit);
        Assert.Contains("no ci run for " + Sha, output);
        Assert.Contains("gh workflow run ci.yml", output);
    }

    [ScriptFact]
    public void A_run_in_progress_times_out()
    {
        using var dir = new TempDir();

        var (exit, output) = RunGate(dir, "in_progress\tnone\tpush\n");

        Assert.Equal(1, exit);
        Assert.Contains("ci still running on " + Sha, output);
    }

    [ScriptFact]
    public void Pull_request_runs_do_not_count()
    {
        using var dir = new TempDir();

        var (exit, output) = RunGate(dir, "completed\tsuccess\tpull_request\n");

        Assert.Equal(1, exit);
        Assert.Contains("no ci run for " + Sha, output);
    }

    [ScriptFact]
    public void A_failed_listing_times_out_with_its_error()
    {
        using var dir = new TempDir();
        var env = new Dictionary<string, string>
        {
            ["GH_RUNS_TSV"] = Path.Combine(dir.Path, "missing.tsv").Replace('\\', '/'),
            ["REQUIRE_GREEN_POLL"] = "0",
            ["REQUIRE_GREEN_TIMEOUT"] = "0",
            ["REQUIRE_GREEN_NONE_TIMEOUT"] = "0",
            ["REQUIRE_GREEN_ERROR_TIMEOUT"] = "0",
        };

        var (exit, output) = CiScripts.Run(RequireGreen, env, Sha);

        Assert.Equal(1, exit);
        Assert.Contains("cannot list the ci runs of " + Sha, output);
        Assert.Contains("missing.tsv", output);
    }

    [ScriptFact]
    public void The_guidance_names_the_tag()
    {
        using var dir = new TempDir();
        var runs = dir.Write("runs.tsv", "");
        var env = new Dictionary<string, string>
        {
            ["GH_RUNS_TSV"] = runs.Replace('\\', '/'),
            ["GITHUB_REF_NAME"] = "v1.2.3",
            ["REQUIRE_GREEN_POLL"] = "0",
            ["REQUIRE_GREEN_TIMEOUT"] = "0",
            ["REQUIRE_GREEN_NONE_TIMEOUT"] = "0",
        };

        var (exit, output) = CiScripts.Run(RequireGreen, env, Sha);

        Assert.Equal(1, exit);
        Assert.Contains("gh workflow run ci.yml --ref v1.2.3", output);
    }

    private const string CodeChanged = ".github/scripts/code-changed.sh";

    private static (int Exit, string Output) RunCodeChanged(params string[] paths)
    {
        using var dir = new TempDir();
        var file = dir.Write("paths.txt", string.Join("\n", paths) + "\n");
        return CiScripts.Run(CodeChanged, null, file);
    }

    [ScriptTheory]
    [InlineData("README.md")]
    [InlineData("CHANGELOG.md")]
    [InlineData("docs/development.md")]
    [InlineData("docs/architecture-decisions/0001-x.md")]
    [InlineData("docs/assets/diagram.svg")]
    [InlineData("templates/.agentic/README.md")]
    [InlineData(".github/dependabot.yml")]
    [InlineData(".github/release.yml")]
    [InlineData(".github/rulesets/main.json")]
    [InlineData(".claude/settings.json")]
    [InlineData(".mcp.json")]
    public void A_document_or_setting_alone_skips_the_steps(string path)
    {
        var (exit, output) = RunCodeChanged(path);

        Assert.Equal(0, exit);
        Assert.Contains("code=false", output);
        Assert.Contains("all 1 changed paths are documents or settings", output);
    }

    [ScriptTheory]
    [InlineData("src/Terroir.Core/Rules/CoreRules.cs")]
    [InlineData("src/Terroir.Cli/README.md")]
    [InlineData("tests/vectors/core/deploy.json")]
    [InlineData("templates/.agentic/project.json")]
    [InlineData(".github/workflows/ci.yml")]
    [InlineData(".github/scripts/code-changed.sh")]
    [InlineData("Dockerfile")]
    [InlineData("global.json")]
    [InlineData("LICENSE")]
    public void Anything_else_runs_ci(string path)
    {
        var (exit, output) = RunCodeChanged(path);

        Assert.Equal(0, exit);
        Assert.Contains("code=true", output);
    }

    [ScriptFact]
    public void One_code_path_among_documents_runs_ci()
    {
        var (exit, output) = RunCodeChanged("README.md", "docs/a.md", "src/x.cs");

        Assert.Equal(0, exit);
        Assert.Contains("code=true", output);
        Assert.Contains("1 of 3 changed paths need ci", output);
    }

    [ScriptFact]
    public void No_path_runs_ci()
    {
        using var dir = new TempDir();
        var file = dir.Write("empty.txt", "");

        var (exit, output) = CiScripts.Run(CodeChanged, null, file);

        Assert.Equal(0, exit);
        Assert.Contains("code=true", output);
        Assert.Contains("no changed path read", output);
    }

    [ScriptFact]
    public void Crlf_paths_read_like_lf()
    {
        using var dir = new TempDir();
        var file = dir.Write("crlf.txt", "docs/a.md\r\nREADME.md\r\n");

        var (exit, output) = CiScripts.Run(CodeChanged, null, file);

        Assert.Equal(0, exit);
        Assert.Contains("code=false", output);
    }

    // A pull request into main needs these checks, and GitHub does not count a dispatched run for it. On a
    // private repository they would spend the Actions minutes, so there every job skips instead.
    [Fact]
    public void Checks_run_on_a_pull_request_of_a_public_repository_only()
    {
        const string publicOnly = "    if: github.event_name != 'pull_request' || !github.event.repository.private\n";
        var dir = Path.Combine(CiScripts.RepoRoot(), ".github", "workflows");
        foreach (var name in new[] { "ci", "hygiene", "release" })
        {
            var text = File.ReadAllText(Path.Combine(dir, name + ".yml")).ReplaceLineEndings("\n");
            var triggers = text.Split("\non:\n")[1].Split("\npermissions:")[0];
            Assert.Contains("  workflow_dispatch:", triggers);
            Assert.DoesNotContain("pull_request_target", triggers);
            Assert.DoesNotContain("schedule:", triggers);
            if (name == "release")
            {
                Assert.DoesNotContain("pull_request", triggers);
                Assert.Contains("tags: [\"v*.*.*\"]", triggers);
                Assert.DoesNotContain("branches:", triggers);
                Assert.Contains("require-green-ci.sh", text);
            }
            else
            {
                Assert.Contains("  pull_request:\n", triggers);
                Assert.DoesNotContain("push:", triggers);
                var jobs = System.Text.RegularExpressions.Regex.Split(text.Split("\njobs:\n")[1], @"(?m)^(?=  [a-z][a-z0-9-]*:$)").Where(j => j.Contains("runs-on:", StringComparison.Ordinal)).ToList();
                Assert.NotEmpty(jobs);
                Assert.All(jobs, j => Assert.True(j.Contains(publicOnly, StringComparison.Ordinal) || j.StartsWith("  image-arm64:", StringComparison.Ordinal), j[..60]));
            }
        }
    }

    // A line above the shebang makes the kernel, and a reader, take the script for something else.
    [Fact]
    public void Every_script_starts_with_its_shebang()
    {
        var scripts = Directory.GetFiles(Path.Combine(CiScripts.RepoRoot(), ".github", "scripts"), "*.sh");

        Assert.NotEmpty(scripts);
        Assert.All(scripts, s => Assert.True(File.ReadAllText(s).StartsWith("#!/usr/bin/env bash", StringComparison.Ordinal), Path.GetFileName(s)));
    }

    // Nothing is published before the image's binaries passed their checks.
    [Fact]
    public void The_release_pushes_the_image_after_its_checks()
    {
        var text = File.ReadAllText(Path.Combine(CiScripts.RepoRoot(), ".github", "workflows", "release.yml"));
        string[] steps = ["- name: Build the image and extract its Linux binaries", "- name: Smoke test of both binaries", "- name: End-to-end verdicts through the arm64 binary (emulated)", "- uses: docker/login-action@", "id: push"];
        var positions = steps.Select(s => text.IndexOf(s, StringComparison.Ordinal)).ToList();

        Assert.DoesNotContain(-1, positions);
        Assert.Equal(positions.Order(), positions);
    }

    private const string AttachMacos = ".github/scripts/attach-macos.sh";

    private static (int Exit, string Output, string Sums) RunAttachMacos(TempDir dir, string? sums, params string[] built)
    {
        var release = Directory.CreateDirectory(Path.Combine(dir.Path, "release")).FullName;
        var dist = Directory.CreateDirectory(Path.Combine(dir.Path, "dist")).FullName;
        if (sums is not null)
        {
            File.WriteAllText(Path.Combine(release, "SHA256SUMS"), sums);
        }

        foreach (var name in built)
        {
            File.WriteAllText(Path.Combine(dist, name), "new " + name);
        }

        var env = new Dictionary<string, string> { ["RELEASE_DIR"] = release.Replace('\\', '/') };
        var (exit, output) = CiScripts.Run(AttachMacos, env, "1.2.3", dist);
        var file = Path.Combine(release, "SHA256SUMS");
        return (exit, output, File.Exists(file) ? File.ReadAllText(file) : "");
    }

    private static string SumLine(string name) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("new " + name))) + "  " + name + "\n";

    private const string Published = "aa  terroir-1.2.3-linux-x64\nbb  terroir-1.2.3-win-x64.exe\n";
    private const string OsxArm = "terroir-1.2.3-osx-arm64";
    private const string OsxIntel = "terroir-1.2.3-osx-x64-experimental";

    [ScriptFact]
    public void One_macos_binary_is_attached_without_the_other()
    {
        using var dir = new TempDir();

        var (exit, output, sums) = RunAttachMacos(dir, Published, OsxArm);

        Assert.True(exit == 0, output);
        Assert.Equal(Published + SumLine(OsxArm), sums);
        Assert.True(File.Exists(Path.Combine(dir.Path, "release", OsxArm)));
        Assert.False(File.Exists(Path.Combine(dir.Path, "release", OsxIntel)));
    }

    // Re-running the failed jobs attaches again what the first run did.
    [ScriptFact]
    public void A_second_run_adds_the_missing_macos_binary_and_repeats_no_sum()
    {
        using var dir = new TempDir();

        var (exit, output, sums) = RunAttachMacos(dir, Published + "cc  " + OsxArm + "\n", OsxArm, OsxIntel);

        Assert.True(exit == 0, output);
        Assert.Equal(Published + SumLine(OsxArm) + SumLine(OsxIntel), sums);
    }

    // The first build's artifact expires after a week: its published line stays.
    [ScriptFact]
    public void A_macos_binary_attached_before_keeps_its_sum()
    {
        using var dir = new TempDir();

        var (exit, output, sums) = RunAttachMacos(dir, Published + SumLine(OsxArm), OsxIntel);

        Assert.True(exit == 0, output);
        Assert.Equal(Published + SumLine(OsxArm) + SumLine(OsxIntel), sums);
    }

    [ScriptFact]
    public void No_macos_binary_leaves_the_release_as_it_is()
    {
        using var dir = new TempDir();

        var (exit, output, sums) = RunAttachMacos(dir, Published);

        Assert.True(exit == 0, output);
        Assert.Contains("no macOS binary was built", output);
        Assert.Equal(Published, sums);
    }

    [ScriptFact]
    public void Nothing_is_attached_when_the_published_sums_cannot_be_read()
    {
        using var dir = new TempDir();

        var (exit, _, _) = RunAttachMacos(dir, null, OsxArm);

        Assert.Equal(1, exit);
        Assert.False(File.Exists(Path.Combine(dir.Path, "release", OsxArm)));
    }

    // The attach job runs although a macOS build was cancelled, and never without a published release.
    [Fact]
    public void The_macos_binaries_wait_for_the_release_and_not_for_each_other()
    {
        var text = File.ReadAllText(Path.Combine(CiScripts.RepoRoot(), ".github", "workflows", "release.yml")).ReplaceLineEndings("\n");
        var job = text[text.IndexOf("\n  release-macos:\n", StringComparison.Ordinal)..];

        Assert.Contains("    if: ${{ !cancelled() && needs.version.result == 'success' && needs.release.result == 'success' }}\n", job);
        Assert.DoesNotContain("needs.native-macos.result", job);
        Assert.Contains("run: bash " + AttachMacos + " ", job);
    }

    // The one scheduled workflow (macOS, weekly): apart from ci, so that a runner that never comes
    // cannot hold the run a release waits for. Its end-to-end steps are those of ci's test job.
    [Fact]
    public void The_macos_workflow_runs_weekly_or_on_request_with_the_steps_of_ci()
    {
        var dir = Path.Combine(CiScripts.RepoRoot(), ".github", "workflows");
        var macos = File.ReadAllText(Path.Combine(dir, "e2e-macos.yml")).ReplaceLineEndings("\n");
        var triggers = macos.Split("\non:\n")[1].Split("\npermissions:")[0];

        Assert.Equal("  schedule:\n    - cron: \"0 5 * * 1\"\n  workflow_dispatch:\n", triggers);
        Assert.Contains("    if: github.event_name != 'schedule' || github.event.repository.visibility == 'public'\n", macos);
        var ci = File.ReadAllText(Path.Combine(dir, "ci.yml")).ReplaceLineEndings("\n");
        Assert.Equal(EndToEndSteps(ci), EndToEndSteps(macos));

        static string EndToEndSteps(string text)
        {
            var from = text.IndexOf("      - name: End-to-end verdicts through the native binary\n", StringComparison.Ordinal);
            var stop = text.IndexOf("e2e-serve.log\"\n          fi\n", from, StringComparison.Ordinal);
            Assert.True(from >= 0 && stop > from);
            return text[from..stop];
        }
    }
}

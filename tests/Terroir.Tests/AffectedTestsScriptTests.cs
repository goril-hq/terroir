namespace Terroir.Tests;

/// <summary>
/// <c>.github/scripts/affected-tests.sh</c>: the changed files in, a <c>dotnet test --filter</c> (or the word
/// <c>full</c>) out. Reads <c>hygiene.yml</c> for the doc-tests filter, so it runs in that job too.
/// </summary>
public class AffectedTestsScriptTests
{
    private const string Script = ".github/scripts/affected-tests.sh";

    private const string Always = "FullyQualifiedName~GuardVectorTests|FullyQualifiedName~RemoteWritesVectorTests|FullyQualifiedName~VectorFileTests|FullyQualifiedName~EndToEndExpectationTests";

    private static (int Exit, string Stdout) Run(params string[] paths)
    {
        using var dir = new TempDir();
        var list = dir.Write("changed.txt", string.Join("\n", paths) + "\n");
        var (exit, output) = CiScripts.Run(Script, null, "--files", list);
        // stdout is the first line, the reason follows on stderr
        return (exit, output.Split('\n')[0].Trim());
    }

    [ScriptFact]
    public void A_rule_file_adds_its_test_classes_to_the_vectors_and_leaves_timing_out()
    {
        var (exit, filter) = Run("src/Terroir.Core/Rules/RemoteWritesRule.cs");

        Assert.Equal(0, exit);
        Assert.StartsWith("(" + Always + "|", filter);
        Assert.Contains("FullyQualifiedName~RemoteWritesVectorTests", filter);
        Assert.EndsWith(")&Category!=Timing", filter);
    }

    [ScriptFact]
    public void A_powershell_file_adds_the_ps_tests()
    {
        var (_, filter) = Run("src/Terroir.Core/Shell/PsIndirection.cs");

        Assert.Contains("FullyQualifiedName~PsIndirectionTests", filter);
        Assert.Contains(Always, filter);
    }

    [ScriptTheory]
    [InlineData("Platform/FileLock.cs", "SecretStoreTests", "ProjectRulesTests", "BackupTests")]
    [InlineData("Platform/Deadline.cs", "DispatcherFailClosedTests", "ProjectRulesTests")]
    [InlineData("Shell/GitCallAnalysis.cs", "JoinContinuationsTests", "ConcurrencyTests")]
    [InlineData("Shell/ShellWrites.cs", "JoinContinuationsTests", "ConcurrencyTests")]
    [InlineData("Shell/PsIndirection.cs", "PsIndirectionTests", "ConcurrencyTests")]
    public void A_shared_file_adds_the_tests_of_what_uses_it(string file, params string[] classes)
    {
        var (_, filter) = Run("src/Terroir.Core/" + file);

        Assert.All(classes, name => Assert.Contains("FullyQualifiedName~" + name, filter));
    }

    [ScriptFact]
    public void Two_files_add_both_sets_once_each()
    {
        var (_, filter) = Run("src/Terroir.Core/Rules/RemoteWritesRule.cs", "src/Terroir.Core/Shell/PsHereStrings.cs");

        Assert.Contains("FullyQualifiedName~RefusalAuditTests", filter);
        Assert.Contains("FullyQualifiedName~RegexTimeoutTests", filter);
        Assert.Equal(1, filter.Split("FullyQualifiedName~HereStringWriteTests").Length - 1);
    }

    [ScriptTheory]
    [InlineData("src/Terroir.Core/Hooks/Dispatcher.cs")]
    [InlineData("src/Terroir.Core/Rules/ServiceRules.cs")]
    [InlineData("src/Terroir.Cli/Service.cs")]
    [InlineData("src/Terroir.Core/Projects/ClaimStore.cs")]
    [InlineData("src/Terroir.Core/Platform/DataRoot.cs")]
    [InlineData("src/Terroir.Core/Rules/NoSuchRuleYet.cs")]
    [InlineData("Directory.Build.props")]
    [InlineData("global.json")]
    [InlineData("tests/Terroir.Tests/Terroir.Tests.csproj")]
    [InlineData("tests/Terroir.Tests/HostFixture.cs")]
    [InlineData("tests/Terroir.Tests/VectorCorpus.cs")]
    [InlineData("Dockerfile")]
    public void A_change_without_a_narrow_set_prints_full(string path)
    {
        var (exit, filter) = Run("src/Terroir.Core/Rules/KillSwitchRule.cs", path);

        Assert.Equal(0, exit);
        Assert.Equal("full", filter);
    }

    [ScriptFact]
    public void Documents_only_print_the_filter_of_the_doc_tests_job()
    {
        var (_, filter) = Run("docs/development.md", ".claude/skills/rule-slice/SKILL.md", "README.md");

        var workflow = File.ReadAllText(Path.Combine(CiScripts.RepoRoot(), ".github", "workflows", "hygiene.yml"));
        Assert.Contains($"--filter \"{filter}\"", workflow);
        Assert.Contains("FullyQualifiedName~UsageDocTests", filter);
    }

    [ScriptFact]
    public void Documents_beside_code_add_the_doc_test_classes()
    {
        var (_, filter) = Run("src/Terroir.Core/Rules/KillSwitchRule.cs", "docs/development.md");

        Assert.Contains("FullyQualifiedName~KillSwitchTests", filter);
        Assert.Contains("FullyQualifiedName~UsageDocTests", filter);
        Assert.EndsWith("&Category!=Timing", filter);
    }

    [ScriptFact]
    public void A_changed_test_class_runs_itself()
    {
        var (_, filter) = Run("tests/Terroir.Tests/WildcardTests.cs", "tests/vectors/core.json");

        Assert.Contains("FullyQualifiedName~WildcardTests", filter);
        Assert.Contains(Always, filter);
    }

    [ScriptFact]
    public void A_script_or_workflow_change_runs_the_ci_script_tests()
    {
        var (_, filter) = Run(".github/scripts/affected-tests.sh");

        Assert.Contains("FullyQualifiedName~CiScriptTests", filter);
    }

    [ScriptTheory]
    [InlineData("tests/e2e/ssh.enforce.json")]
    [InlineData(".github/scripts/e2e-verdicts.sh")]
    public void An_end_to_end_file_runs_its_own_tests(string path)
    {
        var (_, filter) = Run(path);

        Assert.StartsWith("(" + Always, filter);
    }

    [ScriptFact]
    public void Nothing_changed_prints_full()
    {
        using var dir = new TempDir();
        var list = dir.Write("empty.txt", "");

        var (exit, output) = CiScripts.Run(Script, null, "--files", list);

        Assert.Equal(0, exit);
        Assert.Equal("full", output.Split('\n')[0].Trim());
    }

    [ScriptFact]
    public void A_git_base_reads_the_diff_of_the_checkout()
    {
        var (exit, output) = CiScripts.Run(Script, null, "HEAD");

        Assert.Equal(0, exit);
        Assert.False(string.IsNullOrWhiteSpace(output.Split('\n')[0]));
    }

    [ScriptFact]
    public void No_argument_is_a_usage_error()
    {
        var (exit, _) = CiScripts.Run(Script, null);

        Assert.Equal(2, exit);
    }
}

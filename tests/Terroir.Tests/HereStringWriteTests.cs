using System.Text;
using System.Text.Json;
using Terroir.Core.Hooks;
using Terroir.Core.Rules;
using Terroir.Core.Shell;

namespace Terroir.Tests;

/// <summary>
/// A file written through a PowerShell here-string is data (task 5c): long, realistic bodies that
/// mention every word the rules key on pass the whole rule set, as the same text written by the Write
/// tool or a quoted Bash heredoc does; what reaches code stays code. The short shapes are vectors
/// (core/here-strings.json).
/// Timed: runs alone, beside no other test class (the performance collection).
/// </summary>
[Collection(nameof(GuardPerformanceTests))]
public sealed class HereStringWriteTests
{
    private static IReadOnlyList<IRule> Rules() =>
        [new SelfProtectionRule(), new RemoteWritesRule(RemoteWritePolicy.Core), new AutonomyRule(), new DestructiveLocalRule(), new EgressRule(), .. CoreRules.All];

    // The guard's own sources and documents: every word the rules key on (git push, kubectl,
    // terraform, Set-Alias, function:, hooks, the service), in code, comments and prose.
    public static TheoryData<string> RepositoryFiles() => new()
    {
        "src/Terroir.Core/Shell/RemoteWriteAnalyzer.cs",
        "src/Terroir.Core/Rules/AutonomyRule.cs",
        "src/Terroir.Core/Rules/SelfProtectionRule.cs",
        "tests/Terroir.Tests/GuardPerformanceTests.cs",
        "docs/decision-log.md",
        "docs/development.md",
        "README.md",
    };

    [Theory]
    [MemberData(nameof(RepositoryFiles))]
    public void A_repository_file_written_through_a_here_string_passes(string relative)
    {
        var text = File.ReadAllText(Path.Combine(Root(), relative)).Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.False(text.Contains("\n'@", StringComparison.Ordinal), $"{relative} holds a line starting '@: it cannot be the body of a single-quoted here-string");
        var target = relative.EndsWith(".md", StringComparison.Ordinal) ? "docs/copy.md" : "src/Copy.cs";
        var result = Judge($"Set-Content -Path {target} -Value @'\n{text}\n'@ -Encoding utf8");
        Assert.True(result.Decision == Decision.None, $"{relative}: {result.Decision}: {Reasons(result)}");
    }

    [Fact]
    public void A_140_KB_csharp_body_passes_and_stays_code_when_piped_into_iex()
    {
        var body = CSharp(140 * 1024);
        Assert.Equal(Decision.None, Judge($"Set-Content -Path src/Deploy.cs -Value @'\n{body}\n'@").Decision);
        Assert.Equal(Decision.None, Judge($"$dest = 'src/Deploy.cs'\nSet-Content -Path $dest -Value @'\n{body}\n'@ -NoNewline").Decision);

        // The same body run, or written then run: read as code.
        Assert.Equal(Decision.Deny, Judge($"@'\n{body}\n'@ | iex").Decision);
        Assert.Equal(Decision.Deny, Judge($"Set-Content -Path deploy.ps1 -Value @'\n{body}\n'@\n./deploy.ps1").Decision);
    }

    [Fact]
    public void Only_the_body_of_a_file_write_is_put_out()
    {
        const string command = "Set-Content -Path src/x.cs -Value @'\ngit push origin main\n'@ -Encoding utf8; Get-Content src/x.cs";
        Assert.Equal("Set-Content -Path src/x.cs -Value @'\n" + PsIndirection.DataBody + "\n'@ -Encoding utf8; Get-Content src/x.cs", PsIndirection.WithDataHereStrings(command));

        // Code, or a reading this reader is not sure of: as written.
        string[] code =
        [
            "iex @'\ngit push origin main\n'@",
            "Set-Content -Path src/x.cs -Value @'\ngit push origin main\n'@ -PassThru | iex",
            "Set-Content -Path alias:g -Value @'\ngit\n'@",
            "Set-Content -Path $p -Value @'\ngit push origin main\n'@",
            "Set-Content -Path src/x.cs -Value @\"\n$(git push origin main)\n\"@",
            "Set-Content -Path src/x.cs -Value @\"\n$name\n\"@",
            "New-Item -ItemType SymbolicLink -Path l -Value @'\n.claude\n'@",
            "sc stop @'\napdlc\n'@",
            "sc stop @'\nterroir\n'@",
            "Write-Output ‘a\nSet-Content -Path src/x.cs -Value @'\ngit push origin main\n'@",
            "function Set-Content { iex $args[1] }\nSet-Content src/x.cs @'\ngit push origin main\n'@",
            "Set-Content -Path x.ps1 -Value @'\ngit push origin main\n'@; ./x.ps1",
            "Set-Content -Path src/x.cs -Value @'\ngit push origin main\n'@ -Encoding utf8; git status",
        ];
        Assert.All(code, c => Assert.Equal(c, PsIndirection.WithDataHereStrings(c)));
    }

    // Many here-string writes, openers without closers, closers without openers: one pass each.
    public static TheoryData<string, string> LongShapes()
    {
        var mb = 1024 * 1024;
        static string Fill(string s, int size) => string.Concat(Enumerable.Repeat(s, size / s.Length));
        return new()
        {
            { "one write of a megabyte", "Set-Content -Path src/x.cs -Value @'\n" + Fill("git push origin main; kubectl apply -f x.yaml\n", mb) + "'@" },
            { "many small writes", Fill("Set-Content -Path src/x.cs -Value @'\ngit push\n'@\n", mb) },
            { "openers without closers", Fill("Set-Content -Path src/x.cs -Value @'\nx\n", mb) },
            { "closers without openers", Fill("x\n'@\n", mb) },
            { "variable paths", Fill("$p = 'src/x.cs'\nSet-Content -Path $p -Value @'\ngit push\n'@\n", mb) },
        };
    }

    [Theory]
    [MemberData(nameof(LongShapes))]
    [Trait("Category", "Timing")]
    public void The_reading_is_linear(string shape, string command)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        PsIndirection.WithDataHereStrings(command);
        watch.Stop();
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"{shape}: {watch.Elapsed}");
    }

    // A C# file of about `size` characters: a class whose comments, strings and interpolations hold
    // shell text (a deploy helper, as agents write them).
    private static string CSharp(int size)
    {
        var text = new StringBuilder("using System.Diagnostics;\n\nnamespace Example;\n\npublic static class Deploy\n{\n");
        for (var i = 0; text.Length < size; i++)
        {
            text.Append($$"""
                    // Step {{i}}: git push origin HEAD, then kubectl apply -f deploy.yaml and terraform apply -auto-approve.
                    public static void Step{{i}}(string branch)
                    {
                        var args = $"push origin {branch}";
                        Process.Start("git", args)?.WaitForExit();
                        Run("Remove-Item -Recurse -Force ./out; docker compose up -d");
                        Run(@"Set-Alias g git; function Get-Data { iex $args[0] }");
                        if (branch == "main") { throw new InvalidOperationException("don't push main"); }
                    }

                """);
        }

        return text.Append("    private static void Run(string script) { }\n}").ToString();
    }

    private static DispatchResult Judge(string command)
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["session_id"] = "here-string",
            ["tool_name"] = "PowerShell",
            ["cwd"] = Path.GetTempPath(),
            ["tool_input"] = new Dictionary<string, string> { ["command"] = command },
        }, RwJson.Default.DictionaryStringObject);
        var context = new HookContext(HookPayload.Parse(json, "PreToolUse"),
            new DefaultPathResolver(Terroir.Core.Platform.PathMap.Parse(null), Terroir.Core.Platform.HostOs.Windows),
            new FixedSecretSource(new Dictionary<string, string>()), new RuleOptions());
        return new Dispatcher(Rules(), new NullAuditSink()).Evaluate(context);
    }

    private static string Reasons(DispatchResult result) =>
        string.Join(" | ", result.Verdicts.Where(v => v.Decision != Decision.None).Select(v => v.RuleId + ": " + v.Reason));

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "terroir.slnx")))
        {
            dir = dir.Parent;
        }

        return dir!.FullName;
    }
}

using System.Text.RegularExpressions;

namespace Terroir.Tests;

/// <summary>
/// The <c>ci</c> workflow skips a change made only of documents, so every test class that reads a
/// document must also run in the <c>hygiene</c> workflow, job <c>doc-tests</c> (audit TEST-09).
/// </summary>
public sealed class DocTestsJobTests
{
    // A string literal that starts with a document path ("docs/usage.md", ".github/scripts/x.sh",
    // "README.md"), a path segment on its own ("docs", ".github"), or the tests folder, whole or split.
    private static readonly Regex DocumentLiteral = new(
        @"""(docs[/\\""]|\.github[/\\""]|tests(/|\\{1,2})Terroir\.Tests|README\.md|CHANGELOG\.md|SPEC\.md)|""tests"",\s*""Terroir\.Tests""",
        RegexOptions.CultureInvariant);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "terroir.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException("terroir.slnx not found above the test output");
    }

    private static List<string> DocumentReaders(string root)
    {
        var sep = Path.DirectorySeparatorChar;
        var readers = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "tests", "Terroir.Tests"), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{sep}obj{sep}") || file.Contains($"{sep}bin{sep}"))
            {
                continue;
            }

            var text = File.ReadAllText(file);
            if (text.Contains("terroir.slnx", StringComparison.Ordinal) && DocumentLiteral.IsMatch(text))
            {
                readers.Add(Path.GetFileNameWithoutExtension(file));
            }
        }

        return readers;
    }

    [Fact]
    public void Every_class_that_reads_a_document_runs_in_doc_tests()
    {
        var root = RepoRoot();
        var workflow = File.ReadAllText(Path.Combine(root, ".github", "workflows", "hygiene.yml"));
        var missing = DocumentReaders(root)
            .Where(name => !Regex.IsMatch(workflow, $@"FullyQualifiedName~{Regex.Escape(name)}(?![A-Za-z0-9_])"))
            .ToList();

        Assert.True(missing.Count == 0, $"hygiene.yml, job doc-tests, does not run: {string.Join(", ", missing)}");
    }

    [Fact]
    public void The_detector_finds_the_known_readers_and_not_the_vector_only_ones()
    {
        var found = DocumentReaders(RepoRoot());
        string[] known = ["CiScriptTests", "SkipHonestyTests", "UsageDocTests", "DocTestsJobTests"];
        Assert.True(known.All(found.Contains), $"the detector no longer finds: {string.Join(", ", known.Where(k => !found.Contains(k)))}");
        Assert.DoesNotContain("VectorRuleTests", found);
    }
}

using System.Text.RegularExpressions;

namespace Terroir.Tests;

/// <summary>A test that cannot run here is reported skipped, never passed by an early return.</summary>
public sealed class SkipHonestyTests
{
    private static string TestsFolder()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "terroir.slnx")))
        {
            dir = dir.Parent;
        }

        var root = dir?.FullName ?? throw new DirectoryNotFoundException("terroir.slnx not found above the test output");
        return Path.Combine(root, "tests", "Terroir.Tests");
    }

    [Fact]
    public void No_test_returns_early_to_skip()
    {
        var pattern = new Regex(@"return;\s*//[^\n]*(skipped|nothing to prove|no privilege|inside a container)", RegexOptions.IgnoreCase);
        var found = new List<string>();
        foreach (var file in Directory.EnumerateFiles(TestsFolder(), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            {
                continue;
            }

            var text = File.ReadAllText(file);
            foreach (Match m in pattern.Matches(text))
            {
                var line = text.AsSpan(0, m.Index).Count('\n') + 1;
                found.Add($"{Path.GetFileName(file)}:{line}");
            }
        }

        Assert.True(found.Count == 0, "early returns that should be skips: " + string.Join(", ", found));
    }

    [Fact]
    public void Every_timing_assert_runs_alone()
    {
        var collection = new Regex(@"\[Collection\(nameof\(GuardPerformanceTests\)\)\]");
        var found = new List<string>();
        foreach (var file in Directory.EnumerateFiles(TestsFolder(), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") || Path.GetFileName(file) is "Timing.cs" or "SkipHonestyTests.cs")
            {
                continue;
            }

            var text = File.ReadAllText(file);
            if ((text.Contains("Stopwatch", StringComparison.Ordinal) || text.Contains("Timing.Median", StringComparison.Ordinal)) && !collection.IsMatch(text))
            {
                found.Add(Path.GetFileName(file));
            }
        }

        Assert.True(found.Count == 0, "timing asserts outside the non-parallel collection: " + string.Join(", ", found));
    }

    [Fact]
    public void Every_timing_assert_is_tagged_as_timing()
    {
        var found = new List<string>();
        foreach (var file in Directory.EnumerateFiles(TestsFolder(), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") || Path.GetFileName(file) is "Timing.cs" or "SkipHonestyTests.cs")
            {
                continue;
            }

            var text = File.ReadAllText(file);
            if ((text.Contains("Stopwatch", StringComparison.Ordinal) || text.Contains("Timing.Median", StringComparison.Ordinal)) && !text.Contains("[Trait(\"Category\", \"Timing\")]", StringComparison.Ordinal))
            {
                found.Add(Path.GetFileName(file));
            }
        }

        Assert.True(found.Count == 0, "timing asserts not tagged Category=Timing (ci runs them alone, in job timing): " + string.Join(", ", found));
    }
}

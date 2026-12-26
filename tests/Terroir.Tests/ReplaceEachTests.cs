using Terroir.Core.Shell;

namespace Terroir.Tests;

/// <summary>
/// The rule text replaces many stages at once on a long command (one pass instead of one per stage,
/// which was quadratic): with no text inside another, the result is the one-by-one result.
/// </summary>
public class ReplaceEachTests
{
    public static TheoryData<int> Counts() => [3, 63, 64, 500];

    [Theory]
    [MemberData(nameof(Counts))]
    public void Many_pairs_give_the_one_by_one_result(int count)
    {
        var finds = Enumerable.Range(0, count).Select(i => $"git status f{i}.txt").ToList();
        var text = string.Join("; ", finds.Concat(finds.Take(5))) + "; git push origin HEAD; echo 'git status f1.txt'";
        var pairs = finds.Select((f, i) => (f, i % 2 == 0 ? "read-only-stage" : $"x{i}")).ToList();

        var expected = text;
        foreach (var (find, with) in pairs)
        {
            expected = expected.Replace(find, with, StringComparison.Ordinal);
        }

        Assert.Equal(expected, RemoteWriteAnalyzer.ReplaceEach(text, pairs));
    }

    [Fact]
    public void A_text_given_twice_takes_its_first_replacement()
    {
        var pairs = Enumerable.Range(0, 100).Select(i => ($"stage {i:D3};", "a")).Append(("stage 007;", "b")).ToList();

        Assert.Equal("a a", RemoteWriteAnalyzer.ReplaceEach("stage 007; stage 008;", pairs));
    }

    [Fact]
    public void Nothing_found_leaves_the_text()
    {
        var pairs = Enumerable.Range(0, 100).Select(i => ($"absent {i}", "x")).ToList();

        Assert.Equal("git push origin HEAD", RemoteWriteAnalyzer.ReplaceEach("git push origin HEAD", pairs));
    }
}

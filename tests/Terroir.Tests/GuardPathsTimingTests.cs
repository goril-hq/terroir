using System.Diagnostics;
using Terroir.Core.Rules;

namespace Terroir.Tests;

/// <summary>
/// The time budgets of the link walk (see <see cref="GuardPathsTests"/> for what each case proves
/// functionally): a cycle of links, a link target that is a cycle, and a path of many components.
/// They run alone and are judged on the median of five runs.
/// </summary>
[Collection(nameof(GuardPerformanceTests))]
[Trait("Category", "Timing")]
public sealed class GuardPathsTimingTests : IDisposable
{
    private readonly HostFixture _fixture = new("terroir-linktime-");
    private readonly List<string> _links = [];

    public void Dispose()
    {
        // The links first, never through them: a recursive delete must not reach their targets.
        foreach (var link in _links.AsEnumerable().Reverse())
        {
            try
            {
                Directory.Delete(link);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A leftover link under the temp folder: the fixture's own delete removes links without following them.
            }
        }

        _fixture.Dispose();
    }

    private string Local(string relative) => Path.Combine([_fixture.Local, .. relative.Split('/')]);

    private string Folder(string relative) => Directory.CreateDirectory(Local(relative)).FullName;

    // A folder link: a junction on Windows (no privilege needed), a symbolic link elsewhere.
    private void DirLink(string relative, string target)
    {
        var link = Local(relative);
        if (OperatingSystem.IsWindows())
        {
            using var p = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target]) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!;
            p.WaitForExit();
            Assert.True(p.ExitCode == 0, $"mklink /J failed: {p.StandardError.ReadToEnd()}");
        }
        else
        {
            Directory.CreateSymbolicLink(link, target);
        }

        _links.Add(link);
    }

    [Fact]
    public void A_link_cycle_ends_the_walk_within_a_second()
    {
        var c1 = Local("c1");
        var c2 = Local("c2");
        DirLink("c1", c2);
        DirLink("c2", c1);
        var path = Path.Combine(c1, "settings.json");

        var median = Timing.Median(() => Assert.NotEmpty(GuardPaths.Walk(path).Unsure));

        Assert.True(median < TimeSpan.FromSeconds(1), $"a link cycle: median of {Timing.Runs} runs took {median}");
    }

    [Fact]
    public void A_link_cycle_as_a_link_target_is_judged_within_100_ms()
    {
        DirLink("c1", Local("c2"));
        DirLink("c2", Local("c1"));
        var cycle = Local("c1");

        // Timing.Median runs the action once untimed first: the warm-up the plain path used to get.
        var median = Timing.Median(() => Assert.True(GuardPaths.IsGuardOrAbove(cycle)));

        Assert.True(median < TimeSpan.FromMilliseconds(100), $"a link cycle as a link target: median of {Timing.Runs} runs took {median}");
    }

    [Fact]
    public void A_path_of_many_components_is_resolved_within_100_ms()
    {
        var deep = Folder(string.Join('/', Enumerable.Repeat("d", 60)));
        var path = Path.Combine([deep, .. Enumerable.Repeat("missing", 2000)]);

        var median = Timing.Median(() => Assert.Equal(path, GuardPaths.Resolve(path)));

        Assert.True(median < TimeSpan.FromMilliseconds(100), $"a path of many components: median of {Timing.Runs} runs took {median}");
    }
}

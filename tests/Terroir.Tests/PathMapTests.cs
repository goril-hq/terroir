using Terroir.Core.Platform;

namespace Terroir.Tests;

public class PathMapTests
{
    private static readonly PathMap Map = PathMap.Parse(
        @"D:\work=/work/d/work; D:\work\project-a\repos=/repos; C:\Users\someone\.claude\projects=/claude-transcripts");

    [Theory]
    [InlineData(@"D:\work\project-a\docs\x.md", "/work/d/work/project-a/docs/x.md")]
    [InlineData("D:/work/project-a/docs/x.md", "/work/d/work/project-a/docs/x.md")]
    [InlineData("/d/work/project-a/docs/x.md", "/work/d/work/project-a/docs/x.md")]
    [InlineData(@"d:\WORK\project-a", "/work/d/work/project-a")]
    [InlineData(@"D:\work", "/work/d/work")]
    [InlineData(@"D:\work\", "/work/d/work")]
    public void Maps_every_host_spelling(string host, string expected)
    {
        Assert.Equal(expected, Map.ToContainer(host));
    }

    [Fact]
    public void The_longest_prefix_wins()
    {
        Assert.Equal("/repos/app/src/a.cs", Map.ToContainer(@"D:\work\project-a\repos\app\src\a.cs"));
    }

    [Fact]
    public void A_prefix_only_matches_a_whole_folder()
    {
        Assert.Null(Map.ToContainer(@"D:\workshop\x.md"));
    }

    [Fact]
    public void An_unmounted_path_maps_to_nothing()
    {
        Assert.Null(Map.ToContainer(@"E:\elsewhere\x.md"));
    }

    [Fact]
    public void Transcripts_map_to_their_read_only_mount()
    {
        Assert.Equal("/claude-transcripts/p/s.jsonl", Map.ToContainer(@"C:\Users\someone\.claude\projects\p\s.jsonl"));
    }

    [Fact]
    public void An_empty_map_has_no_rules()
    {
        Assert.Equal(0, PathMap.Parse(null).Count);
        Assert.Null(PathMap.Parse("").ToContainer(@"D:\work"));
    }

    [Fact]
    public void A_malformed_rule_is_refused()
    {
        Assert.Throws<FormatException>(() => PathMap.Parse(@"D:\work"));
    }
}

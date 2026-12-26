using System.Diagnostics;
using Terroir.Core.Rules;

namespace Terroir.Tests;

/// <summary>
/// The wildcard matcher that replaced the patterns built from command text in the link and glob checks
/// (final review fix wave): * and ? only, whole text, case ignored, every other character literal.
/// </summary>
[Collection(nameof(GuardPerformanceTests))]
public sealed class WildcardTests
{
    [Theory]
    [InlineData("*", "anything", true)]
    [InlineData("*", "", true)]
    [InlineData("", "", true)]
    [InlineData("", "x", false)]
    [InlineData("a?c", "ABC", true)]
    [InlineData("a?c", "ac", false)]
    [InlineData("*.json", "settings.json", true)]
    [InlineData("*.json", "settings.json.bak", false)]
    [InlineData("s*t*s.j*n", "settings.json", true)]
    [InlineData("hook*", "hooks", true)]
    [InlineData("[ab]*", "a-file", false)]
    [InlineData("[ab]*", "[ab]x", true)]
    [InlineData(".*", ".env", true)]
    [InlineData("a.c", "abc", false)]
    [InlineData("(x)+", "(x)+", true)]
    public void A_wildcard_matches_the_whole_text(string pattern, string text, bool expected) =>
        Assert.Equal(expected, GuardShellTargets.Wildcard(pattern, text));

    [Theory]
    [InlineData("j", true)]
    [InlineData("Junc", true)]
    [InlineData("J*", true)]
    [InlineData("SymbolicLink", true)]
    [InlineData("h?rd", true)]
    [InlineData("*Link", true)]
    [InlineData("Directory", false)]
    [InlineData("dir", false)]
    [InlineData("File", false)]
    [InlineData("f", false)]
    [InlineData("Container", false)]
    // A literal word naming no item type is refused by the file system, so no link (gate of 2026-12-18);
    // a wildcard that names none of the plain types stays one (fail closed).
    [InlineData("Unknown", false)]
    [InlineData("Text", false)]
    [InlineData("D(", false)]
    [InlineData("x*", true)]
    [InlineData("[xy]", true)]
    [InlineData(".*", true)]
    public void An_item_type_is_a_link_unless_it_names_a_plain_type_only(string type, bool expected) =>
        Assert.Equal(expected, GuardShellTargets.IsLinkType(type));

    [Fact]
    [Trait("Category", "Timing")]
    public void A_long_pattern_of_stars_stays_fast()
    {
        var pattern = string.Concat(Enumerable.Repeat("*a", 2000)) + "b";
        var text = new string('a', 4000);
        var watch = Stopwatch.StartNew();
        Assert.False(GuardShellTargets.Wildcard(pattern, text));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"took {watch.Elapsed}");
    }
}

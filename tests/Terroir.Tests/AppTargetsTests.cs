using System.Text.Json;
using Terroir.Core.Rules;

namespace Terroir.Tests;

/// <summary>The targets of a browser call and which are local (the call verdicts are in core/app-tools.json).</summary>
public sealed class AppTargetsTests
{
    private static string[] Urls(string tool, string input)
    {
        using var doc = JsonDocument.Parse(input);
        return AppTargets.Urls(tool, doc.RootElement.Clone()).ToArray();
    }

    [Theory]
    [InlineData("navigate", "{}", new[] { "" })]
    [InlineData("navigate", """{ "url": 5 }""", new[] { "" })]
    [InlineData("navigate", """{ "url": "back" }""", new[] { "back" })]
    [InlineData("preview_start", """{ "name": "web" }""", new string[0])]
    [InlineData("preview_start", """{ "url": null }""", new[] { "" })]
    [InlineData("tabs_create", "{}", new string[0])]
    [InlineData("read_page", """{ "url": "https://example.com/" }""", new string[0])]
    [InlineData("browser_batch", """{ "actions": [ { "name": "navigate", "input": { "url": "https://example.com/" } } ] }""", new string[0])]
    public void Each_navigation_yields_its_url_or_an_unread_one(string tool, string input, string[] expected) =>
        Assert.Equal(expected, Urls(tool, input));

    [Theory]
    [InlineData("http://LOCALHOST:5173/", true)]
    [InlineData("http://localhost./", true)]
    [InlineData("http://[::1]:8080/", true)]
    [InlineData("http://127.1/", true)]
    [InlineData("http://[::ffff:127.0.0.1]/", true)]
    [InlineData("http://foo.localhost/", true)]
    [InlineData("https://app.test/", true)]
    [InlineData("http://someone@localhost/", false)]
    [InlineData("http://@localhost/", false)]
    [InlineData("file:///C:/x", false)]
    [InlineData("https://example.com/", false)]
    [InlineData("http://localhost.evil.example/", false)]
    [InlineData("http://example.test.evil.com/", false)]
    [InlineData("http://xlocalhost/", false)]
    [InlineData("http://test/", false)]
    [InlineData("not a url", false)]
    [InlineData("", false)]
    [InlineData("http://0.0.0.0/", false)]
    [InlineData("http://[::]/", false)]
    [InlineData("http://2130706433/", true)]
    [InlineData("http:/\\someone@localhost/", false)]
    [InlineData("http://local\thost/", false)]
    [InlineData("http://localhost\t/", false)]
    [InlineData("http://localhost/a b", false)]
    [InlineData("http://localhost\\@example.com/", false)]
    [InlineData("http://.test/", false)]
    [InlineData("http://[::1]/", true)]
    public void Local_is_localhost_a_local_suffix_or_loopback_over_http(string url, bool local) =>
        Assert.Equal(local, AppTargets.IsLocal(url));

    [Fact]
    public void A_shown_target_is_cut_at_the_limit_with_an_ellipsis()
    {
        var shortOne = new string('a', AppTargets.MaxShown);
        Assert.Equal(shortOne, AppTargets.Shown(shortOne));
        var longOne = "https://example.com/" + new string('x', 500);
        var shown = AppTargets.Shown(longOne);
        Assert.Equal(AppTargets.MaxShown + 3, shown.Length);
        Assert.StartsWith(longOne[..AppTargets.MaxShown], shown, StringComparison.Ordinal);
        Assert.EndsWith("...", shown, StringComparison.Ordinal);
    }
}

using System.Text.Json;

namespace Terroir.Tests;

/// <summary>
/// The core plugin (ADR 0002) registers the hook shim of ADR 0011 for each event, in a form that
/// fails closed: Git Bash runs <c>send.sh</c>, which exits 2 on any failure, and a hook timeout
/// longer than curl's own limit.
/// </summary>
public class PluginTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "terroir.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException("terroir.slnx not found above the test output");
    }

    private static JsonElement Load(string relative)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), relative)));
        return doc.RootElement.Clone();
    }

    [Theory]
    [InlineData("PreToolUse")]
    [InlineData("PostToolUse")]
    [InlineData("SessionEnd")]
    public void Each_event_posts_to_the_service_and_fails_closed(string hookEvent)
    {
        var groups = Load("plugins/terroir-core/hooks/hooks.json").GetProperty("hooks").GetProperty(hookEvent).EnumerateArray().ToList();
        var hook = Assert.Single(Assert.Single(groups).GetProperty("hooks").EnumerateArray().ToList());

        Assert.False(Assert.Single(groups).TryGetProperty("matcher", out _), "a matcher would leave some tools unchecked");
        Assert.Equal("command", hook.GetProperty("type").GetString());
        // PowerShell turns "|| exit 2" into exit 1, which does not block (ADR 0011).
        Assert.Equal("bash", hook.GetProperty("shell").GetString());
        // send.sh picks the socket or TCP and exits 2 on any failure (design, section 2a). The quotes
        // keep a plugin root with a space in one argument.
        Assert.Equal(
            $"bash \"${{CLAUDE_PLUGIN_ROOT}}/hooks/send.sh\" {hookEvent}",
            hook.GetProperty("command").GetString());
        Assert.True(hook.GetProperty("timeout").GetInt32() > 5, "the hook must outlive curl's --max-time");
    }

    [Fact]
    public void Marketplace_lists_the_core_plugin_from_its_folder()
    {
        var marketplace = Load(".claude-plugin/marketplace.json");
        Assert.Equal("terroir", marketplace.GetProperty("name").GetString());
        var plugin = Assert.Single(marketplace.GetProperty("plugins").EnumerateArray().ToList());
        Assert.Equal("terroir-core", plugin.GetProperty("name").GetString());
        var source = plugin.GetProperty("source").GetString()!;
        Assert.Equal("./plugins/terroir-core", source);
        Assert.Equal("terroir-core", Load(Path.Combine(source, ".claude-plugin", "plugin.json")).GetProperty("name").GetString());
    }
}

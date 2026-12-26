using Terroir.Cli;
using Terroir.Core.Platform;

namespace Terroir.Tests;

/// <summary>
/// The user guides keep up with the program (design of the native service install, section 9 and
/// 10): a command <c>terroir help</c> lists, or a script action, cannot ship undocumented.
/// </summary>
public class UsageDocTests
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

    private static string Doc(string name)
    {
        var path = Path.Combine(RepoRoot(), "docs", name);
        Assert.True(File.Exists(path), $"docs/{name} is missing");
        return File.ReadAllText(path);
    }

    /// <summary>The commands of <c>terroir help</c>: the first word after "terroir" on each usage line; "a|b" names two.</summary>
    private static List<string> HelpCommands()
    {
        var output = new StringWriter();
        Program.Run(["help"], output, new StringWriter(), new FakeHost(HostOs.Linux, "/home/someone"));
        return output.ToString()
            .Split('\n')
            .Select(l => l.TrimEnd('\r'))
            .Where(l => l.StartsWith("  terroir ", StringComparison.Ordinal))
            .SelectMany(l => l["  terroir ".Length..].Split(' ')[0].Split('|'))
            .Distinct()
            .ToList();
    }

    [Fact]
    public void Every_command_in_help_is_in_the_usage_guide()
    {
        var commands = HelpCommands();
        Assert.True(commands.Count >= 10, $"help lists only {commands.Count} commands: the parsing is wrong");

        var usage = Doc("usage.md");
        var missing = commands.Where(c => !usage.Contains($"`terroir {c}", StringComparison.Ordinal)).ToList();
        Assert.True(missing.Count == 0, $"docs/usage.md does not show: {string.Join(", ", missing)}");
    }

    [Fact]
    public void Installation_guide_covers_each_script_action()
    {
        var installation = Doc("installation.md");
        var missing = ServiceScripts.Actions
            .Where(a => !installation.Contains($"service script {a}", StringComparison.Ordinal))
            .ToList();
        Assert.True(missing.Count == 0, $"docs/installation.md does not show the script of: {string.Join(", ", missing)}");
    }
}

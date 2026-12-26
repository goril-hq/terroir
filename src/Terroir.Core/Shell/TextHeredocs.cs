namespace Terroir.Core.Shell;

/// <summary>
/// Heredoc bodies that are text: kept only where a shell reads them (the line that opens the heredoc
/// runs one, <c>bash &lt;&lt;EOF</c>); any other body (<c>cat &gt; notes.md &lt;&lt;EOF</c>) is dropped, so a
/// rule does not take words written in notes for commands. Shared by the self-protection rule and
/// the git configuration checks of both guard rules.
/// </summary>
internal static class TextHeredocs
{
    // A heredoc fed to a shell runs; any other heredoc (cat > notes.md) is text.
    private const string ShellReader = @"(?i)(^|[\s;&|(])(sh|bash|zsh|dash|ksh|pwsh|powershell|cmd|sudo|doas|eval)(\.exe)?(\s|$)";

    /// <summary>The command with the body of every heredoc no shell reads taken out (its opening line kept).</summary>
    public static string Without(string command) =>
        Ps.Rx(ShellWrites.HeredocBody, false).Replace(command, m =>
        {
            var lineStart = command.LastIndexOf('\n', Math.Max(0, m.Index - 1)) + 1;
            return Ps.Match(command[lineStart..m.Index], ShellReader) ? m.Value : m.Groups[1].Value;
        });

    /// <summary>
    /// The texts a rule reads as commands: the command without the bodies no shell reads and, when an
    /// opener may not open a heredoc (ruling R16e: quoted, after a comment, <c>&lt;&lt;&lt;</c>, escaped), the
    /// command as written too (R16d: a mask only adds a reading, never replaces one).
    /// </summary>
    public static IReadOnlyList<string> Readings(string command)
    {
        var masked = Without(command);
        return masked != command && ShellWrites.MayNotBeHeredoc(command) ? [masked, command] : [masked];
    }
}

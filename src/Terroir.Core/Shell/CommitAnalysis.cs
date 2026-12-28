using System.Text.RegularExpressions;

namespace Terroir.Core.Shell;

/// <summary>
/// Reads a shell command for its git commits and their messages. Ported by parity from the first
/// Project's commit guard (2026-11-28); the patterns are the guard's own (.NET regex in both), with
/// their case flags kept explicit.
/// </summary>
public static class CommitAnalysis
{
    private const string CommandBody = @"(?:-Command|-c|eval|iex|Invoke-Expression)\s+";

    private static readonly Regex HereString = new(@"(?s)@(['""])\r?\n.*?\r?\n\1@", RegexOptions.CultureInvariant);

    private static readonly Regex QuotedOutsideBody =
        new($@"(?i)(?<!{CommandBody})(""(?:[^""\\]|\\.)*""|'[^']*')", RegexOptions.CultureInvariant);

    private static readonly Regex MentionsGit = new(@"(?i)\bgit\s", RegexOptions.CultureInvariant);

    private static readonly Regex CommitStage =
        new($@"(?i)(?:^|[;&|({{\r\n]|{CommandBody}[""'])\s*git\s+(?:-C\s+(""[^""]+""|'[^']+'|\S+)\s+)?commit\b", RegexOptions.CultureInvariant);

    private static readonly Regex MessageOption =
        new(@"(?:^|\s)(?:-m|--message)(?:\s+|=)(""(?:[^""\\]|\\.)*""|'[^']*'|[^\s;&|]+)", RegexOptions.CultureInvariant);

    private static readonly Regex HereStringWithBody = new(@"(?s)@(['""])\r?\n(.*?)\r?\n\1@", RegexOptions.CultureInvariant);

    private static readonly Regex GitCommitOnLine = new(@"(?i)\bgit\b.*\bcommit\b", RegexOptions.CultureInvariant);

    private static readonly Regex FileOption =
        new(@"(?:^|\s)(?:-F|--file)(?:\s+|=)(""[^""]+""|'[^']+'|[^\s;&|]+)", RegexOptions.CultureInvariant);

    // What follows a commit, to the end of its own command: quoted text and escaped characters are passed over.
    private static readonly Regex RestOfCommand =
        new(@"\G(?:""(?:[^""\\]|\\.)*""|'[^']*'|[\\`]\r?\n|\\.|[^;&|\r\n""'\\])*", RegexOptions.CultureInvariant);

    private static readonly Regex LeadingCd =
        new(@"(?i)(?:^|[;&|]\s*)(?:cd|Set-Location|pushd)\s+(?:/d\s+)?(""[^""]+""|'[^']+'|[^\s;&|]+)", RegexOptions.CultureInvariant);

    /// <summary>
    /// The command with what it only carries taken out: heredoc bodies, here-strings, and quoted
    /// strings holding a git command unless they are a command body (-Command, bash -c, eval, iex).
    /// </summary>
    public static string Skeleton(string command)
    {
        var s = CarriedHeredocs.Without(command);
        s = HereString.Replace(s, "''");
        return QuotedOutsideBody.Replace(s, q => MentionsGit.IsMatch(q.Value) ? "''" : q.Value);
    }

    /// <summary>The git commit stages really run by the command: the -C directory of each, or "".</summary>
    public static IReadOnlyList<string> CommitStages(string command) =>
        CommitStage.Matches(Skeleton(command))
            .Select(m => m.Groups[1].Success ? m.Groups[1].Value.Trim('"', '\'') : "")
            .ToArray();

    /// <summary>
    /// Every piece of message text the command carries for its commit: -m values, a heredoc opened on
    /// the commit's line, here-strings, and the file of -F (read through <paramref name="readFile"/>).
    /// </summary>
    public static IReadOnlyList<string> MessageText(string command, Func<string, string?> readFile)
    {
        var parts = new List<string>();
        parts.AddRange(MessageOption.Matches(command).Select(m => m.Groups[1].Value.Trim('"', '\'')));

        foreach (var h in CarriedHeredocs.Of(command))
        {
            var lineStart = command.LastIndexOf('\n', Math.Max(0, h.Start - 1)) + 1;
            if (GitCommitOnLine.IsMatch(command[lineStart..h.Start]))
            {
                parts.Add(command[h.BodyStart..h.BodyEnd]);
            }
        }

        parts.AddRange(HereStringWithBody.Matches(command).Select(h => h.Groups[2].Value));

        foreach (Match f in FileOption.Matches(command))
        {
            var path = f.Groups[1].Value.Trim('"', '\'');
            if (path != "-" && readFile(path) is { } text)
            {
                parts.Add(text);
            }
        }

        return parts.Where(p => p.Length > 0).ToArray();
    }

    /// <summary>
    /// Whether <paramref name="path"/> is the -F of another command only (<c>tail -F log</c>): found outside
    /// every git commit and inside none. In doubt it is the commit's.
    /// </summary>
    public static bool IsOtherCommandsFile(string command, string path)
    {
        var text = Skeleton(command);
        var commits = CommitStage.Matches(text).Select(m => (From: m.Index, To: m.Index + m.Length + RestOfCommand.Match(text, m.Index + m.Length).Length)).ToArray();
        var named = FileOption.Matches(text).Where(f => f.Groups[1].Value.Trim('"', '\'') == path).Select(f => f.Groups[1].Index).ToArray();
        return named.Length > 0 && !named.Any(at => commits.Any(c => at >= c.From && at < c.To));
    }

    /// <summary>The directory a commit runs in: its -C, else a leading cd, else the working directory.</summary>
    public static string CommitDirectory(string command, string cwd)
    {
        var stages = CommitStages(command);
        if (stages.Count > 0 && stages[0].Length > 0)
        {
            return stages[0];
        }

        var cd = LeadingCd.Match(command);
        return cd.Success ? cd.Groups[1].Value.Trim('"', '\'') : cwd;
    }
}

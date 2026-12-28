using System.Text;
using System.Text.RegularExpressions;

namespace Terroir.Core.Shell;

/// <summary>
/// The heredocs of a command as the rules that leave carried text out read them (core.commit-message,
/// core.commit-forbidden, core.claims), 2026-12-28. Each had a pattern of its own, which took a bit
/// shift, a here-string or a quoted <c>&lt;&lt;EOF</c> for an opener, and only the first name of a
/// delimiter: the commits after it were read as text.
/// </summary>
internal static class CarriedHeredocs
{
    private static readonly Regex Opener = new("(?<!<)<<", RegexOptions.CultureInvariant);

    /// <summary>
    /// A heredoc: where its <c>&lt;&lt;</c> stands, its delimiter without quotes and where that ends,
    /// its body, and where it ends (after its closing line's text, or at the command's end when no
    /// line closes it).
    /// </summary>
    internal readonly record struct Heredoc(int Start, string Word, int WordEnd, int BodyStart, int BodyEnd, int End);

    public static List<Heredoc> Of(string command)
    {
        var found = new List<Heredoc>();
        (HashSet<int> Shifts, int[] Quote)? read = null;
        var from = 0;
        var line = -1;
        while (Opener.Match(command, from) is { Success: true } m)
        {
            var at = m.Index;
            from = at + 2;
            line = line > at ? line : command.IndexOf('\n', at);
            if (line < 0)
            {
                break;
            }

            if (ShellParser.HeredocDelimiter(command, at) is not { } delimiter)
            {
                continue;
            }

            read ??= ShellParser.ShiftsAndQuotes(command);
            var (shifts, quote) = read.Value;
            // Named in a string, and the line ends outside every string: the body would be outside it. A
            // line that ends inside one goes on there (bash -c 'cat > f <<'EOF', two strings).
            if (shifts.Contains(at) || (quote[at] >= 0 && quote[line] < 0))
            {
                continue;
            }

            (var bodyEnd, from) = Close(command, line + 1, delimiter.Word);
            found.Add(new Heredoc(at, delimiter.Word, delimiter.End, line + 1, bodyEnd, from));
        }

        return found;
    }

    /// <summary>
    /// The command with each heredoc's body and closing line taken out. Its opening line stays, the
    /// delimiter without its quotes: the callers pair the quotes left (<c>"$(cat &lt;&lt;"EOF"</c>).
    /// </summary>
    public static string Without(string command)
    {
        var heredocs = Of(command);
        if (heredocs.Count == 0)
        {
            return command;
        }

        var kept = new StringBuilder(command.Length);
        var from = 0;
        foreach (var h in heredocs)
        {
            kept.Append(command, from, h.Start - from).Append("<<").Append(h.Word).Append(command, h.WordEnd, h.BodyStart - 1 - h.WordEnd);
            from = h.End;
        }

        return kept.Append(command, from, command.Length - from).ToString();
    }

    // Where the body starting at start ends, and where its closing line's text does: the delimiter
    // alone, blanks around it (more than bash takes: a body that ends early leaves lines to judge).
    private static (int BodyEnd, int End) Close(string s, int start, string word)
    {
        for (var at = start; at < s.Length;)
        {
            var end = s.IndexOf('\n', at);
            end = end < 0 ? s.Length : end;
            if (s.AsSpan(at, end - at).Trim(" \t\r").SequenceEqual(word))
            {
                return (at, end);
            }

            at = end + 1;
        }

        return (s.Length, s.Length);
    }
}

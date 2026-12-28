using System.Text.RegularExpressions;

namespace Terroir.Core.Shell;

/// <summary>
/// The stages of a POSIX command that only assign, arrays included (2026-12-27): <c>a[i]=v</c>,
/// <c>a+=v</c>, <c>a=(v w)</c> run no program, so a variable in them is a value, not a program's name.
/// Such a stage still changes what later words mean: element 0 is the variable itself, an append
/// changes its value, and bash evaluates an index.
/// </summary>
public sealed partial class RemoteWriteAnalyzer
{
    // The parts of a bash word the reader can close: plain characters, an escaped one, a quoted string
    // with no quote or substitution nested in it. A backtick, $'...' and a separator are left out, so a
    // word holding one is no assignment here and is judged as before (fail closed).
    private const string QuotedPart = @"'[^']*'|""(?:[^""\\`$]|\\.|\$\{[^}""'`]*\}|\$(?![{(]))*""";
    private const string WordPart = @"[^\s'""`\\;&|<>()$]|\$(?!['""])|\\.|" + QuotedPart;

    // An array element's index, blanks and one nested [...] (${#a[@]}) included.
    private const string IndexPart = @"(?<index>\[(?:[^\[\]\n'""`\\;&|<>()$]|\$(?!['""])|" + QuotedPart + @"|\[[^\[\]\s'""`\\;&|<>()]*\])+\])";

    // An element of a list that opens on an index (a=([k]=v)): its [ is unquoted, at the head of a word.
    // A plain bracket pattern with no = after it ([0-9]*.log) is a glob.
    private const string ItemIndex = @"(?<=[\s(])(?<item>\[)(?![^\s\[\]'""$]*\](?!\+?=))";

    // The assignments an array takes: a[i]=v, a[i]+=v, a+=v, and a list, a=(v w) or a+=(v w). What
    // follows must be another assignment or a comment: a+=("$x")$p is not one.
    // BASH_CMDS and BASH_ALIASES are left out: their elements are what a later word runs.
    private const string ArrayAssignment =
        @"(?>(?!BASH_(?:CMDS|ALIASES)\b)(?<name>[A-Za-z_]\w*)(?:(?:" + IndexPart + @"\+?=|\+=)(?:\((?:\s|" + ItemIndex + "|" + WordPart + @")*\)|(?:" + WordPart + @")*)|=\((?:\s|" + ItemIndex + "|" + WordPart + @")*\))(?<array>))";

    // A stage of assignments only: NAME=value, the value quoted or a run of non-blank characters, or an
    // array's assignment; a comment may follow. It runs no program of its own (a substitution in it is a
    // stage of its own).
    private const string AssignmentsOnly =
        @"^(?:(?:" + ArrayAssignment + @"|(?<name>[A-Za-z_]\w*)=(?:""(?:[^""\\]|\\.)*""|'[^']*'|[^\s'""]*))\s*)+(?:(?<=\s)#[^\n]*)?$";

    private const string IndexReason =
        "an array index that is not a number, in a command that also holds a quoted substitution: bash evaluates an index, so that text may run. Write the index as a number, or that text in a call of its own.";

    // Bash evaluates an index as arithmetic, and a value it names with it: after x='b[$(git push)]',
    // a[$x]=1, a[x]=$y and a=([$x]=1) run the push. The value may come by any road (read, $1, $_), so
    // none is followed: any index that is not a number counts, once the command holds such a text. An
    // assignment with no expansion is left as it was (docs/known-gaps.md).
    private static bool MayEvaluateIndex(string stage, Match assignments) =>
        Dynamic(stage) &&
        (assignments.Groups["item"].Success || assignments.Groups["index"].Captures.Any(i => !Ps.CMatch(i.Value, @"^\[\d+\]$")));

    // A << that shifts bits in ((...)): the quote map would read it as a heredoc, and the lines after it
    // as that heredoc's body.
    private const string BitShift = @"(?<=\(\([^\n)]*)<<";

    // Read once for the whole call: an inner text (eval, bash -c, trap) shares it.
    private bool? _sourceHoldsLiteral;

    // The text an index runs may stand outside the inner text that holds the index
    // (x='b[$(...)]'; eval 'a[$x]=1'), so the whole call is read.
    private bool SourceHoldsLiteral(string command) =>
        _sourceHoldsLiteral ??= HoldsLiteralSubstitution(_mentionSource ?? command);

    private static bool HoldsLiteralSubstitution(string command)
    {
        if (ReadsLiteralSubstitution(command))
        {
            return true;
        }

        var unshifted = command.Contains("<<", StringComparison.Ordinal) ? Ps.RxReplace(command, BitShift, "  ") : command;
        return unshifted != command && ReadsLiteralSubstitution(unshifted);
    }

    // Whether the command holds a substitution kept as text: in single quotes, behind a backslash, with
    // its $, ( or backtick spelled as an escape ($'...', printf), or in a heredoc whose delimiter is
    // quoted. A text put together from pieces is not seen (docs/known-gaps.md).
    private static bool ReadsLiteralSubstitution(string command)
    {
        if (Ps.RxMatch(command, @"<<-?[ \t]*['""\\]") is { Success: true } heredoc &&
            command.AsSpan(heredoc.Index).IndexOfAny("`(") >= 0)
        {
            return true;
        }

        int[]? open = null;
        foreach (Match m in Ps.RxMatches(command, @"\$\\?\(|\$\{[\s|]|`|\\(?:x(?:24|28|60)|0?44|0?50|140|[uU]0*(?:24|28|60))"))
        {
            open ??= ShellParser.NestedQuoteMap(command).Open;
            var quote = open[m.Index];
            if (quote >= 0 && (command[quote] == '\'' || m.Value[0] == '\\'))
            {
                return true;
            }

            var slashes = 0;
            while (m.Index - slashes > 0 && command[m.Index - slashes - 1] == '\\')
            {
                slashes++;
            }

            if (slashes % 2 == 1 || m.Value.StartsWith("$\\", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}

namespace Terroir.Core.Shell;

/// <summary>
/// Which <c>&lt;&lt;</c> of a bash text shift bits, and so open no heredoc (2026-12-28): those in
/// <c>((...))</c>, <c>$((...))</c>, <c>$[...]</c>, <c>${...}</c> and an array's index
/// (<c>b[1&lt;&lt;k]=1</c>). Read as openers, they made the lines after them a body no rule judged.
/// A reader calls <see cref="Open"/> at each character outside quotes that may open one of these,
/// and at a <c>$(</c> or <c>${</c> in double quotes, then <see cref="Holds"/> at a <c>&lt;&lt;</c>. A heredoc in a <c>$(...)</c> nested in them stays a heredoc.
/// </summary>
internal sealed class BitShifts(string s)
{
    // Characters read, all openers together: a text of openers that never close would cost its square.
    private const int MaxSteps = 2_000_000;

    private readonly HashSet<int>? _shifts = s.Contains("<<", StringComparison.Ordinal) ? [] : null;
    private readonly List<int> _found = [];
    private int _steps;
    private int _expansionEnd;

    /// <summary>
    /// True when the <c>&lt;&lt;</c> at <paramref name="i"/> is a shift. Past the reading limit every one
    /// is: the lines after it are then read as commands (fail closed).
    /// </summary>
    public bool Holds(int i) => _shifts is not null && (_steps > MaxSteps || _shifts.Contains(i));

    /// <summary>Reads the arithmetic or the expansion that opens at <paramref name="i"/>, if one does.</summary>
    public void Open(int i)
    {
        // A [ in ${...} is a pattern (${line%%[*}) or an index read with it.
        if (_shifts is null || _steps > MaxSteps || s[i] is not ('(' or '$' or '[') || (s[i] == '[' && i < _expansionEnd))
        {
            return;
        }

        _found.Clear();
        var end = s[i] == '[' ? IndexEnd(i) : ArithmeticEnd(i);
        if (end < 0)
        {
            return;
        }

        _shifts.UnionWith(_found);
        if (At(i + 1) == '{')
        {
            _expansionEnd = end;
        }
    }

    private char At(int i) => i < s.Length ? s[i] : '\0';

    // The end of ((...)), $((...)), $[...] or ${...} opening at i, else -1.
    private int ArithmeticEnd(int i)
    {
        if (s[i] == '$' && At(i + 1) is '[' or '{')
        {
            return s[i + 1] == '[' ? End(i + 2, '[', ']', true, 0) : End(i + 2, '\0', '}', true, 0);
        }

        var at = s[i] == '$' ? i + 1 : i;
        if (At(at) != '(' || At(at + 1) != '(')
        {
            return -1;
        }

        // As bash: (( is arithmetic only when its inner parenthesis closes right before the outer one;
        // ((cat <<EOF ...) | sort) is two subshells.
        var inner = End(at + 2, '(', ')', true, 0);
        return inner >= 0 && At(inner) == ')' ? inner + 1 : -1;
    }

    // The end of an array's index opening at i, else -1: what an = or += follows (b[i]=1, a=([i]=1)),
    // or name[...] at the head of a command. Any other [ is a test or a glob.
    private int IndexEnd(int i)
    {
        var end = End(i + 1, '[', ']', true, 0);
        if (end < 0 || At(end) == '=' || (At(end) == '+' && At(end + 1) == '='))
        {
            return end;
        }

        var head = i;
        while (head > 0 && (char.IsAsciiLetterOrDigit(s[head - 1]) || s[head - 1] == '_'))
        {
            head--;
        }

        if (head == i)
        {
            return -1;
        }

        while (head > 0 && s[head - 1] is ' ' or '\t')
        {
            head--;
        }

        return head == 0 || s[head - 1] is '\n' or ';' or '&' or '|' or '(' or '`' ? end : -1;
    }

    // Past the character that closes what opened before i, its quotes and nested contexts skipped; -1
    // when none does. With shifts, the << read at this level are kept.
    private int End(int i, char open, char close, bool shifts, int level)
    {
        if (level > ShellParser.MaxNesting)
        {
            _steps = MaxSteps + 1; // not followed: as past the reading limit
            return -1;
        }

        var depth = 0;
        while (i < s.Length && _steps <= MaxSteps)
        {
            var c = s[i];
            var from = i;
            if (c == close && depth-- == 0)
            {
                return i + 1;
            }

            if (c == '\'' && close != '"')
            {
                i = s.IndexOf('\'', i + 1);
                if (i < 0)
                {
                    _steps += s.Length - from;
                    return -1;
                }

                i++;
            }
            else if (c == '"')
            {
                i = End(i + 1, '\0', '"', false, level + 1);
            }
            else if (c == '$' && At(i + 1) is '(' or '{')
            {
                // Skipped whole: the reader calls Open at what it holds when it gets there.
                i = s[i + 1] == '(' ? End(i + 2, '(', ')', false, level + 1) : End(i + 2, '\0', '}', false, level + 1);
            }
            else if (shifts && c == '<' && At(i + 1) == '<')
            {
                _found.Add(i);
                i += 2;
            }
            else
            {
                depth += c == open ? 1 : 0;
                i += c == '\\' ? 2 : 1;
            }

            if (i < 0)
            {
                return -1;
            }

            _steps += i - from;
        }

        return -1;
    }
}

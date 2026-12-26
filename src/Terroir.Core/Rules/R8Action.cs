using System.Text;
using System.Text.RegularExpressions;
using Terroir.Core.Shell;

namespace Terroir.Core.Rules;

/// <summary>
/// Row R8 (spec 3.0 §6.2) as a command shows it: a merge, a pull request completion or a check-in.
/// The clients' calls (<c>gh</c>, <c>glab</c>, <c>az</c>, <c>tf</c>) are read word by word, as
/// <see cref="ForgeCli"/> reads them: the verb decides, never a word in the text of another call (a
/// title, a body, a description). A verb or status that cannot be read before it runs (held in a
/// variable, built by a substitution) counts as a merge, so row R8 at FORBIDDEN fails closed.
/// The REST forms have no verb to read (a PUT on <c>/pulls/4/merge</c>, a PATCH of a pull request
/// to <c>completed</c>); they are matched as text in what is left once the text of the client calls
/// that could be read is taken out.
/// </summary>
internal static class R8Action
{
    private enum Client
    {
        Gh,
        Glab,
        Az,
        Tf,
    }

    // The program however it is written: by path, with .exe, quoted, or with quotes or a backslash
    // spliced between its letters (`g""h`), as ForgeCli reads it.
    private static readonly (Client Client, string Program)[] Programs =
    [
        (Client.Gh, GitHubPack.GhCall),
        (Client.Glab, GitLabPack.GlabCall),
        (Client.Az, @"(?i)(?<![\w.$-])[""'\\]?a[""'\\]*z(\.cmd|\.exe)?[""']?(?=\s)"),
        (Client.Tf, @"(?i)(?<![\w.$-])[""'\\]?t[""'\\]*f(\.exe)?[""']?(?=\s)"),
    ];

    // The groups whose arguments are free text (a title, a body, a comment): a call of one of them
    // that holds no substitution runs nothing, whatever its text says. Any other group (api, alias,
    // extension, devops invoke, rest) is not taken out: its arguments may be a request or code.
    private static readonly string[] GhText = ["pr", "issue", "release", "label", "gist", "repo", "project"];
    private static readonly string[] GlabText = ["mr", "issue", "incident", "release", "label", "snippet", "repo", "milestone"];
    private static readonly string[] AzText = ["repos", "boards", "pipelines", "artifacts"];

    // What has no verb to read: the TFVC REST check-in, a check-in script, the merge endpoints of
    // GitHub and GitLab, a pull request patched to completed, the quoted word completed.
    private const string Text =
        @"(?i)_apis/tfvc/changesets|tfvc-checkin|/pulls/\d+/merge\b|/merge_requests/\d+/merge\b|pullrequests[^;\r\n]*completed|[""']completed[""']";

    /// <summary>True when <paramref name="command"/> holds a call that is, or may be, a row R8 action.</summary>
    public static bool Holds(string command, string shell)
    {
        var bash = shell != "powershell";
        var found = new List<(Match M, Client Client)>();
        foreach (var (client, program) in Programs)
        {
            foreach (Match m in Ps.RxMatches(command, program))
            {
                found.Add((m, client));
            }
        }

        found.Sort((a, b) => a.M.Index.CompareTo(b.M.Index));

        List<(int From, int To)>? taken = null;
        bool[]? inside = null;
        var covered = 0;
        foreach (var (m, client) in found)
        {
            // Inside the text of a call already read: not a call.
            if (m.Index < covered)
            {
                continue;
            }

            var from = m.Index + m.Length;
            var to = HttpCallAnalysis.StatementEnd(command, from, bash);
            var words = HttpCallAnalysis.SplitCallWords(command[from..to], bash).Select(w => Join(w, bash)).ToList();
            var (merge, text) = client switch
            {
                Client.Gh => Forge(words, "pr", ["merge"], GhText, bash),
                Client.Glab => Forge(words, "mr", ["merge", "accept"], GlabText, bash),
                Client.Az => Az(words, bash),
                _ => Tf(words),
            };
            if (merge)
            {
                return true;
            }

            // A call read from outside any string, with no substitution, runs only its own verb: its
            // text is data. One read from inside a string (`bash -c "gh pr create ..."`) may have
            // been cut short by the quote, so what follows it is still read.
            if (!text)
            {
                continue;
            }

            inside ??= InQuotes(command, bash);
            if (inside[from] || Runs(command, from, to, bash))
            {
                continue;
            }

            (taken ??= []).Add((m.Index, to));
            covered = to;
        }

        return Ps.Match(taken is null ? command : Without(command, taken), Text);
    }

    // gh pr / glab mr: the group, then the verb, after the options before them (-R takes a value).
    private static (bool Merge, bool Text) Forge(List<string> words, string group, string[] verbs, string[] textGroups, bool bash)
    {
        var g = NextWord(words, 0);
        if (g >= words.Count)
        {
            return (false, false);
        }

        if (Unreadable(words[g], bash))
        {
            return (true, false);
        }

        if (!Ps.Eq(words[g], group))
        {
            return (false, Ps.In(words[g], textGroups));
        }

        var v = NextWord(words, g + 1);
        return v >= words.Count ? (false, true) : (Unreadable(words[v], bash) || Ps.In(words[v], verbs), true);
    }

    // az repos pr update with --status completed (or a status that cannot be read).
    private static (bool Merge, bool Text) Az(List<string> words, bool bash)
    {
        var k = 0;
        while (k < words.Count && words[k].StartsWith('-'))
        {
            k++;
        }

        if (k >= words.Count)
        {
            return (false, false);
        }

        if (!(k + 2 < words.Count && Ps.Eq(words[k], "repos") && Ps.Eq(words[k + 1], "pr") && Ps.Eq(words[k + 2], "update")))
        {
            return (false, Ps.In(words[k], AzText));
        }

        for (var i = k + 3; i < words.Count; i++)
        {
            var value = Ps.Eq(words[i], "--status") ? (i + 1 < words.Count ? words[i + 1] : "")
                : words[i].StartsWith("--status=", StringComparison.OrdinalIgnoreCase) ? words[i][9..]
                : null;
            if (value is not null && (Unreadable(value, bash) || Ps.Eq(value, "completed")))
            {
                return (true, false);
            }
        }

        return (false, true);
    }

    // tf checkin, with or without vc.
    private static (bool Merge, bool Text) Tf(List<string> words)
    {
        var k = words.Count > 0 && Ps.Eq(words[0], "vc") ? 1 : 0;
        return (k < words.Count && Ps.Eq(words[k], "checkin"), false);
    }

    // The next word that is not an option, from k; -R and --repo take a value.
    private static int NextWord(List<string> words, int k)
    {
        while (k < words.Count && words[k].StartsWith('-'))
        {
            k += words[k] is "-R" or "--repo" ? 2 : 1;
        }

        return k;
    }

    // A word as the shell passes it on: quotes joined (`'merge'`, `"mer"ge`) and escapes taken out.
    private static string Join(string word, bool bash)
    {
        var w = bash ? Regex.Replace(word, @"\\(.)", "$1") : Regex.Replace(word, "`(.)", "$1");
        return w.Replace("'", "", StringComparison.Ordinal).Replace("\"", "", StringComparison.Ordinal);
    }

    // A word the shell expands before the program sees it: its value cannot be read from the text.
    private static bool Unreadable(string word, bool bash) =>
        word.IndexOfAny(['$', '(', '{', '*', '?']) >= 0 || (bash && word.Contains('`'));

    // For each position, whether the text before it leaves a string open.
    private static bool[] InQuotes(string s, bool bash)
    {
        var inside = new bool[s.Length + 1];
        var q = '\0';
        for (var i = 0; i < s.Length; i++)
        {
            inside[i] = q != '\0';
            var c = s[i];
            if (q == '\'')
            {
                q = c == '\'' ? '\0' : q;
            }
            else if (bash ? c == '\\' : c == '`')
            {
                if (i + 1 < s.Length)
                {
                    inside[++i] = q != '\0';
                }
            }
            else if (q == '"')
            {
                q = c == '"' ? '\0' : q;
            }
            else if (c is '"' or '\'')
            {
                q = c;
            }
        }

        inside[s.Length] = q != '\0';
        return inside;
    }

    // True when the call may run something besides its own verb: a substitution ($( ) or a backtick
    // in bash), or any parenthesis outside a string (PowerShell groups run, bash has none in a call).
    // Single quotes keep everything literal.
    private static bool Runs(string s, int from, int to, bool bash)
    {
        var q = '\0';
        for (var i = from; i < to; i++)
        {
            var c = s[i];
            if (q == '\'')
            {
                q = c == '\'' ? '\0' : q;
            }
            else if (bash ? c == '\\' : c == '`')
            {
                i++;
            }
            else if ((c == '$' && i + 1 < to && s[i + 1] == '(') || (bash && c == '`'))
            {
                return true;
            }
            else if (q == '"')
            {
                q = c == '"' ? '\0' : q;
            }
            else if (c is '"' or '\'')
            {
                q = c;
            }
            else if (c == '(')
            {
                return true;
            }
        }

        return false;
    }

    private static string Without(string s, List<(int From, int To)> taken)
    {
        var sb = new StringBuilder(s.Length);
        var at = 0;
        foreach (var (from, to) in taken)
        {
            sb.Append(s, at, from - at).Append(' ');
            at = to;
        }

        return sb.Append(s, at, s.Length - at).ToString();
    }
}

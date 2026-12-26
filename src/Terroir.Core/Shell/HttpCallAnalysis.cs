using System.Text;
using System.Text.RegularExpressions;

namespace Terroir.Core.Shell;

/// <summary>
/// Decides whether some POST in a text may reach a write endpoint, judged per HTTP call from that
/// call's own method and URL, variables followed to their assignments (the first Project's
/// guard-remote-writes.ps1, rule B, ported by parity 2026-11-28). What cannot be attributed is
/// taken as a write.
/// </summary>
public static class HttpCallAnalysis
{
    private const string HttpCall = @"(?i)(?<![\w.$-])(Invoke-RestMethod|Invoke-WebRequest|irm|iwr|curl(?:\.exe)?|wget(?:\.exe)?)(?![\w-])";
    // PowerShell accepts any unique prefix of a parameter: -Me, -Met, -Meth, -Metho, -Method.
    public const string Post = @"(?i)(-Me(?:t(?:h(?:o(?:d)?)?)?)?[:\s]\s*['""]?Post\b|-X\s*'?POST\b)";

    private static readonly string[] PsValueOptions =
    [
        "-method", "-body", "-headers", "-contenttype", "-infile", "-outfile", "-credential", "-websession",
        "-sessionvariable", "-timeoutsec", "-useragent", "-proxy", "-proxycredential", "-maximumredirection",
        "-maximumretrycount", "-retryintervalsec", "-transferencoding", "-authentication", "-token", "-form",
        "-certificate", "-certificatethumbprint", "-custommethod", "-httpversion", "-erroraction",
        "-errorvariable", "-outvariable", "-warningaction", "-informationaction", "-responseheadersvariable",
        "-statuscodevariable",
    ];

    private static readonly string[] CurlValueOptions =
    [
        "-X", "-H", "-d", "-F", "-u", "-o", "-A", "-e", "-b", "-c", "-w", "-T", "-m", "-K", "-x", "-D", "-E",
        "-C", "-r", "-y", "-Y", "-z", "--request", "--header", "--data", "--data-raw", "--data-binary",
        "--data-urlencode", "--data-ascii", "--json", "--form", "--form-string", "--user", "--output",
        "--user-agent", "--referer", "--cookie", "--cookie-jar", "--write-out", "--upload-file", "--max-time",
        "--config", "--proxy", "--connect-timeout", "--retry", "--retry-delay", "--cacert", "--cert", "--key",
        "--oauth2-bearer", "--resolve",
    ];

    private static readonly string[] WgetValueOptions =
    [
        "-O", "-o", "-a", "-e", "-t", "-T", "-U", "--header", "--post-data", "--post-file", "--body-data",
        "--body-file", "--method", "--user", "--password", "--http-user", "--http-password",
        "--output-document", "--output-file", "--user-agent", "--tries", "--timeout",
    ];

    private static readonly string[] AutomaticVars = ["true", "false", "null", "_", "psitem", "args", "input", "this", "psscriptroot", "pwd", "home", "env"];

    // Any method that changes something, written outside an HTTP call (a splat, a variable).
    private const string AnyWrite = @"(?i)(-Me(?:t(?:h(?:o(?:d)?)?)?)?[:\s]\s*['""]?(Post|Put|Patch|Delete)\b|-X\s*'?(POST|PUT|PATCH|DELETE)\b|--(request|method)[=\s]\s*['""]?(POST|PUT|PATCH|DELETE)\b)";

    /// <summary>True when some POST in <paramref name="text"/> may go to an endpoint matching <paramref name="writeTarget"/>.</summary>
    public static bool PostToWriteEndpoint(string text, string shell, string writeTarget) =>
        WriteCall(text, shell, writeTarget, m => m is "POST" or "?", Post);

    /// <summary>
    /// True when some call in <paramref name="text"/> other than a GET or HEAD (a POST, PUT, PATCH,
    /// DELETE, or a method it cannot read) may go to a host matching <paramref name="writeTarget"/>:
    /// for an API where every such method writes (GitHub). Same per-call analysis as the POST test.
    /// </summary>
    public static bool WriteToEndpoint(string text, string shell, string writeTarget) =>
        WriteCall(text, shell, writeTarget, m => m is not ("GET" or "HEAD" or "OPTIONS"), AnyWrite);

    private static bool WriteCall(string text, string shell, string writeTarget, Func<string, bool> writes, string unattributed)
    {
        var bash = shell != "powershell";
        var found = Ps.RxMatches(text, HttpCall).ToList();
        var calls = new List<(int Start, int End, string Name, string Seg)>();
        for (var i = 0; i < found.Count; i++)
        {
            var start = found[i].Index;
            var limit = i + 1 < found.Count ? found[i + 1].Index : text.Length;
            var end = Math.Min(StatementEnd(text, start + found[i].Length, bash), limit);
            calls.Add((start, end, found[i].Groups[1].Value, text[start..end]));
        }

        foreach (Match pm in Ps.Rx(unattributed, true).Matches(text))
        {
            if (!calls.Any(c => pm.Index >= c.Start && pm.Index < c.End))
            {
                return true;
            }
        }

        foreach (var c in calls)
        {
            var words = SplitCallWords(c.Seg, bash);
            var kind = Ps.Match(c.Name, "(?i)^(Invoke-|irm$|iwr$)") ? "ps"
                : words.Any(w => Ps.Match(w, "(?i)^-(method|uri|body|headers|contenttype)$")) ? "ps"
                : Ps.Match(c.Name, "(?i)^wget") ? "wget"
                : "curl";
            var method = CallMethod(c.Seg, kind, text);
            if (!writes(method))
            {
                continue;
            }

            if (CallTargetKind(words, kind, text, writeTarget) != "read")
            {
                return true;
            }
        }

        return false;
    }

    internal static int StatementEnd(string s, int i, bool bash)
    {
        var n = s.Length;
        var depth = 0;
        while (i < n)
        {
            var c = s[i];
            if (c == '\'')
            {
                var j = s.IndexOf('\'', i + 1);
                if (j < 0)
                {
                    return n;
                }

                i = j + 1;
                continue;
            }

            if (!bash && c == '@' && i + 1 < n && (s[i + 1] == '\'' || s[i + 1] == '"'))
            {
                var m = Ps.RxMatch(s[i..], @"^@(['""])[ \t]*\r?\n[\s\S]*?\r?\n\1@");
                if (m.Success)
                {
                    i += m.Length;
                    continue;
                }
            }

            if (c == '"')
            {
                i++;
                while (i < n && s[i] != '"')
                {
                    if ((bash && s[i] == '\\') || (!bash && s[i] == '`'))
                    {
                        i++;
                    }

                    i++;
                }

                i++;
                continue;
            }

            if ((bash && c == '\\') || (!bash && c == '`'))
            {
                i += 2;
                continue;
            }

            if ("({[".Contains(c))
            {
                depth++;
                i++;
                continue;
            }

            if (")}]".Contains(c))
            {
                if (depth == 0)
                {
                    return i;
                }

                depth--;
                i++;
                continue;
            }

            if (depth == 0)
            {
                if (c is ';' or '|' or '\n')
                {
                    return i;
                }

                if (c == '&' && !(i > 0 && (s[i - 1] == '>' || s[i - 1] == '<')))
                {
                    return i;
                }
            }

            i++;
        }

        return n;
    }

    internal static List<string> SplitCallWords(string seg, bool bash)
    {
        var words = new List<string>();
        var w = new StringBuilder();
        var depth = 0;
        var i = 0;
        var n = seg.Length;
        while (i < n)
        {
            var c = seg[i];
            if (depth == 0 && char.IsWhiteSpace(c))
            {
                if (w.Length > 0)
                {
                    words.Add(w.ToString());
                    w.Clear();
                }

                i++;
                continue;
            }

            if (c == '\'')
            {
                var j = seg.IndexOf('\'', i + 1);
                if (j < 0)
                {
                    j = n - 1;
                }

                w.Append(seg, i, j - i + 1);
                i = j + 1;
                continue;
            }

            if (c == '"')
            {
                var j = i + 1;
                while (j < n && seg[j] != '"')
                {
                    if ((bash && seg[j] == '\\') || (!bash && seg[j] == '`'))
                    {
                        j++;
                    }

                    j++;
                }

                j = Math.Min(j, n - 1);
                w.Append(seg, i, j - i + 1);
                i = j + 1;
                continue;
            }

            if ((bash && c == '\\') || (!bash && c == '`'))
            {
                if (i + 1 < n && char.IsWhiteSpace(seg[i + 1]))
                {
                    i += 2;
                    continue;
                }

                w.Append(seg, i, Math.Min(2, n - i));
                i += 2;
                continue;
            }

            if ("({[".Contains(c))
            {
                depth++;
            }
            else if (")}]".Contains(c) && depth > 0)
            {
                depth--;
            }

            w.Append(c);
            i++;
        }

        if (w.Length > 0)
        {
            words.Add(w.ToString());
        }

        return words;
    }

    private static List<string> Assignments(string name, string text)
    {
        var p = @"(?im)(?<![\w$:.-])\$?(?:(?:script|global|local|private):)?\{?" + Regex.Escape(name) + @"\}?\s*\+?=(?![=~])[ \t]*(?<rhs>[^\r\n;]*)";
        return Ps.RxMatches(text, p).Select(m => m.Groups["rhs"].Value).ToList();
    }

    private static List<string> VarNames(string text) =>
        Ps.RxMatches(text, @"\$\{?(?:(?:script|global|local|private):)?([A-Za-z_]\w*)")
            .Select(m => m.Groups[1].Value)
            .Where(v => !Ps.In(v.ToLowerInvariant(), AutomaticVars))
            .Distinct(StringComparer.Ordinal)
            .ToList();

    private static string TargetKind(string text, string full, string writeTarget, int depth = 0)
    {
        if (Ps.Match(text, writeTarget))
        {
            return "write";
        }

        if (depth >= 4)
        {
            return "unknown";
        }

        var kinds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in VarNames(text))
        {
            var rhs = Assignments(v, full);
            string k;
            if (rhs.Count == 0)
            {
                k = "unknown";
            }
            else
            {
                var ks = rhs.Select(r => TargetKind(r, full, writeTarget, depth + 1)).ToList();
                k = ks.Contains("write") ? "write" : ks.Contains("unknown") ? "unknown" : ks.Contains("read") ? "read" : "none";
            }

            kinds[v] = k;
        }

        if (kinds.Values.Contains("write"))
        {
            return "write";
        }

        if (!Ps.Match(text, "_apis/"))
        {
            var expanded = text;
            foreach (var v in VarNames(text))
            {
                var rhs = Assignments(v, full);
                if (rhs.Count != 1)
                {
                    continue;
                }

                var lit = Ps.RxMatch(rhs[0].Trim(), @"^(['""])([^'""$`]*)\1$");
                if (!lit.Success)
                {
                    continue;
                }

                expanded = Ps.RxReplace(expanded, @"\$\{?" + Regex.Escape(v) + @"\}?(?!\w)", lit.Groups[2].Value.Replace("$", "$$"));
            }

            if (expanded != text)
            {
                return TargetKind(expanded, full, writeTarget, depth + 1);
            }
        }

        var m = Ps.RxMatch(text, @"_apis/[^?""'\s]*");
        if (m.Success)
        {
            if (Ps.Match(m.Value, "[`{]"))
            {
                return "unknown";
            }

            foreach (var v in VarNames(m.Value))
            {
                var kv = kinds.GetValueOrDefault(v);
                if (kv != "none" && kv != "read")
                {
                    return "unknown";
                }
            }

            var rest = Ps.Replace(text[(m.Index + m.Length)..], @"^\?[^""'\s]*", "");
            return Ps.Match(rest, @"^['""]?\s*$") ? "read" : "unknown";
        }

        if (kinds.Values.Contains("unknown"))
        {
            return "unknown";
        }

        return kinds.Values.Contains("read") ? "read" : "none";
    }

    private static string CallMethod(string seg, string kind, string full)
    {
        var m = Ps.RxMatch(seg, @"(?i)(?:-Me(?:t(?:h(?:o(?:d)?)?)?)?[:\s]\s*|(?-i:-X)\s*|--request[=\s]\s*|--method[=\s]\s*)['""]?(\$?\w+)");
        if (m.Success)
        {
            var v = m.Groups[1].Value;
            if (!v.StartsWith('$'))
            {
                return v.ToUpperInvariant();
            }

            var rhs = Assignments(v[1..], full);
            if (rhs.Count == 0)
            {
                return "?";
            }

            return Ps.Match(string.Join(" ", rhs), @"(?i)\bpost\b") ? "POST" : "OTHER";
        }

        if (kind != "ps" && Ps.CMatch(seg, @"(^|\s)(-d|-F|--data[\w-]*|--json|--form[\w-]*|--post-data|--post-file|--body-data|--body-file)(?=[\s=@'""]|$)"))
        {
            return "POST";
        }

        // An upload (curl -T) is a PUT unless a method says otherwise.
        if (kind == "curl" && Ps.CMatch(seg, @"(^|\s)(-T|--upload-file)(?=[\s=@'""]|$)"))
        {
            return "PUT";
        }

        if (kind == "ps" && Ps.Match(seg, @"(?<![\w@`])@[A-Za-z_]\w*"))
        {
            if (Ps.Match(full, @"(?i)\bMethod\s*=\s*['""]?Post\b"))
            {
                return "POST";
            }

            var other = Ps.Matches(full, @"(?i)\bMethod\s*=\s*['""]?(Put|Patch|Delete)\b");
            if (other.Success)
            {
                return other.Groups[1].Value.ToUpperInvariant();
            }

            if (Ps.Match(full, @"(?i)\bMethod\s*=\s*\$"))
            {
                return "?";
            }
        }

        return "GET";
    }

    private static string CallTargetKind(List<string> words, string kind, string full, string writeTarget)
    {
        var cands = new List<string>();
        var k = 1;
        while (k < words.Count)
        {
            var w = words[k];
            if (Ps.Match(w, "(?i)^(-Uri|--url)$"))
            {
                if (k + 1 < words.Count)
                {
                    cands.Add(words[k + 1]);
                }

                k += 2;
                continue;
            }

            if (w.Length > 1 && w.StartsWith('-'))
            {
                var takes = kind == "ps" ? Ps.In(w.ToLowerInvariant(), PsValueOptions)
                    : kind == "wget" ? WgetValueOptions.Contains(w, StringComparer.Ordinal)
                    : CurlValueOptions.Contains(w, StringComparer.Ordinal);
                k += takes && !Ps.Match(w, "=") ? 2 : 1;
                continue;
            }

            cands.Add(w);
            k++;
        }

        var kinds = cands.Select(c => TargetKind(c, full, writeTarget)).ToList();
        if (kinds.Contains("write"))
        {
            return "write";
        }

        if (kinds.Contains("unknown"))
        {
            return "unknown";
        }

        return kinds.Contains("read") ? "read" : "unknown";
    }
}

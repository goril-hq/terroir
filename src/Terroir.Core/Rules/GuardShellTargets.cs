using System.Text.RegularExpressions;
using Terroir.Core.Projects;
using Terroir.Core.Shell;

namespace Terroir.Core.Rules;

/// <summary>
/// Two things a shell command does to a write target that <see cref="ShellWrites"/> (shared with the
/// other rules) does not say, for the guard-file checks of <see cref="SelfProtectionRule"/>: any word of
/// a copy, move, link or install may be what it writes, and a <c>cd</c> before the write moves what a
/// relative target means.
/// </summary>
internal static class GuardShellTargets
{
    // A word as each shell joins it, escapes included (ShellWrites): the command is read both ways and
    // every target either reading finds is judged, so an escaped quote cannot swallow a later stage.
    private static readonly string[] Words = [ShellWrites.WordBash, ShellWrites.WordPowerShell];

    // Each reading's word pattern with the text it reads: the command as written and each masked form
    // (comments, PowerShell here-string bodies) as one more reading, never instead of one (R16d).
    private static IEnumerable<(string Word, string Text)> WordsOf(string command) =>
        ShellWrites.ReadingsOf(command, heredocs: false).Select(r => (r.Word, r.Text));
    private const string CopyVerbs = "cp|copy|Copy-Item|cpi|mv|move|Move-Item|mi|install|ln|xcopy|robocopy";

    // The words each verb-first pattern below starts with: the text is searched for them and the
    // pattern tried only there (Ps.MatchesFrom).
    private static readonly System.Buffers.SearchValues<string> CopyStarts = Ps.Words(CopyVerbs.Split('|'));
    private static readonly System.Buffers.SearchValues<string> WriteStarts = Ps.Words(WriteVerbs.Split('|'));
    private static readonly System.Buffers.SearchValues<string> LinkStarts = Ps.Words(LinkVerbs.Split('|'));
    private static readonly System.Buffers.SearchValues<string> CdStarts = Ps.Words(CdVerbs.Split('|'));
    private static readonly string[] FolderLeaves = ["hooks", "agents", "skills", "commands", "launch.json"];
    private static readonly string[] RootLeaves = [".mcp.json", ".claude.json", "plugin.json", "marketplace.json", "known_marketplaces.json", "installed_plugins.json"];
    private static readonly string[] PowerShellVerbs = ["copy", "copy-item", "cpi", "move", "move-item", "mi"];

    // Where a program starts: the line, a separator, a group, a keyword, find's -exec, or the text a
    // shell or eval runs (bash -c 'cp ...'). A copy verb anywhere else is an argument (pip install .)
    // or text (a commit message that says copy).
    private const string StageStart =
        @"(?:^|[;&|({`]|(?<![\w-])(?:then|do|else|if|elif|while|until|coproc|!|-exec|-execdir|-ok|-okdir)(?=\s)|" +
        @"(?<![\w-])(?:-c|-Command|eval|(?:sh|bash|zsh|dash|ksh)(?:\.exe)?\s+-[A-Za-z]*c|cmd(?:\.exe)?(?:\s+//?[A-Za-z](?::\S*)?)*?\s+//?[cCkK])\s+[""']?)";

    // Programs that run the next words as a command, with their flags and numbers (sudo -u x, xargs
    // -I {}, timeout 5), and assignments before a command (X=1 cp). Each word has one reading: a
    // number is never a flag value, a one-letter flag alone may take a value, a longer flag never
    // does, and a value is never a wrapper or an assignment, so a long run of flags cannot backtrack.
    private const string WrapperNames = "sudo|doas|command|builtin|exec|xargs|env|time|nohup|nice|ionice|timeout|stdbuf|setsid|unbuffer|chrt|taskset|parallel";
    private const string Wrappers =
        @"(?:\s*(?:(?:" + WrapperNames + @")" +
        @"(?:\s+(?:-[A-Za-z](?=\s)(?:\s+(?!(?:" + WrapperNames + @")(?=\s)|[A-Za-z_]\w*=)[^\s;&|\d-]\S*)?|-(?![A-Za-z](?:\s|$))\S+|\d\S*))*|[A-Za-z_]\w*=(?:""[^""]*""|'[^']*'|\S*))(?=\s))*\s*";

    // A copy verb at command position: bare, escaped (\cp), quoted or by its path (/bin/cp,
    // "C:\...\robocopy.exe"), then its words.
    // The verb first, then a lookbehind for what stands before it (the stage start, wrappers, a path):
    // the scan looks for the verb words only, so a long command without one is read in one fast pass
    // (task 3b: this pattern ran past its time limit on 1 MB of allowed PowerShell).
    private static string CopyStage(string word) =>
        @"(?im)(?<verb>" + CopyVerbs + @")(?<=" + StageStart + Wrappers + @"[""']?(?:[^\s""';&|]*[\\/])?(?:" + CopyVerbs + @"))(?:\.exe)?[""']?(?<args>(?:[ \t]+(?:" + word + @"))+)";

    /// <summary>
    /// Every word of a copy, move, link or install stage after the verb, as a possible destination
    /// (flag values and attached values included: <c>-t.claude/hooks</c> is <c>.claude/hooks</c>,
    /// <c>--target-dir=X</c> is <c>X</c>), so no table of flag spellings decides which word is the
    /// destination. Copying from a guard folder is asked too: the accepted cost. When a source cannot
    /// be read (a wildcard, brace, bracket, variable, <c>.</c>, <c>..</c>) or the verb is recursive,
    /// a word that is <c>.claude</c>, the profile, the working directory or a cd folder also counts as
    /// every guard name under it; a bash glob (not PowerShell: its <c>*</c> matches dot names) counts
    /// only as the names it can match, unless the copy is recursive, the command sets dotglob or
    /// GLOBIGNORE, or the glob starts with a dot.
    /// </summary>
    public static IEnumerable<string> CopyWords(string command, string? cwd, IReadOnlyList<string> bases, bool powershellTool)
    {
        var dotNames = Ps.Match(command, @"\b(dotglob|GLOBIGNORE)\b");
        foreach (var (word, read) in WordsOf(command))
        foreach (var m in Ps.MatchesFrom(read, CopyStage(word), CopyStarts))
        {
            var verb = m.Groups["verb"].Value;
            var ps = powershellTool || PowerShellVerbs.Contains(verb.ToLowerInvariant());
            var words = Regex.Matches(m.Groups["args"].Value, word).Select(w => w.Value.Trim('"', '\'')).ToList();
            var recursive = verb.Equals("robocopy", StringComparison.OrdinalIgnoreCase) || words.Any(w => IsRecursiveFlag(w, ps));
            var candidates = words.SelectMany(Candidates).Where(c => c != "").Distinct(StringComparer.Ordinal).ToList();
            foreach (var c in candidates)
            {
                yield return c;
            }

            // The last plain word is the destination (or the only source): it does not make the sources unreadable.
            var plain = words.Where(w => !w.StartsWith('-') && !(ps && w.StartsWith('/') && Regex.IsMatch(w, @"^/[A-Za-z]+(:.*)?$"))).ToList();
            var sources = plain.Count > 1 ? plain.Take(plain.Count - 1).ToList() : plain;
            var unreadable = sources.Select(NameOf).Where(n => (n is "." or ".." or "") || n.IndexOfAny(OpaqueChars) >= 0 || n.IndexOfAny(['*', '?']) >= 0).ToList();
            if (unreadable.Count == 0 && !recursive)
            {
                continue;
            }

            var narrow = !recursive && !ps && !dotNames && unreadable.Count > 0 &&
                unreadable.All(n => n is not ("." or ".." or "") && n.IndexOfAny(OpaqueChars) < 0 && !n.StartsWith('.'));
            foreach (var c in candidates.Where(c => DestinationKind(c, cwd, bases) != Kind.Plain))
            {
                foreach (var leaf in Leaves(DestinationKind(c, cwd, bases)).Where(l => !narrow || unreadable.Any(n => GlobMatches(n, l.Split('/')[^1]))))
                {
                    yield return c.TrimEnd('\\', '/') + "/" + leaf;
                }
            }
        }
    }

    // PowerShell's write cmdlets and their aliases. ShellWrites reads their first word (or -Path) as the
    // target, for every rule; the guard reads every word.
    private const string WriteVerbs = "Set-Content|sc|Add-Content|ac|Out-File|New-Item|ni|Tee-Object";

    // A write cmdlet at command position (or after =, as in $null = New-Item ...), then its words.
    // The verb first, as in CopyStage.
    private static string WriteStage(string word) =>
        @"(?im)(?<verb>" + WriteVerbs + @")(?<=(?:" + StageStart + @"|=)" + Wrappers + @"[""']?(?:[^\s""';&|]*[\\/])?(?:" + WriteVerbs + @"))(?:\.exe)?[""']?(?=[ \t;&|)]|$)(?<args>(?:[ \t]+(?:" + word + @"))*)";

    /// <summary>
    /// Every word of a PowerShell write (<c>Set-Content</c>, <c>Add-Content</c>, <c>Out-File</c>,
    /// <c>New-Item</c>, <c>Tee-Object</c> and their aliases) as a possible target, as R14c reads a copy:
    /// parameters before the path (<c>-Encoding UTF8</c>, <c>-Value x</c>), prefixes (<c>-Pa</c>),
    /// aliases (<c>-PSPath</c>) and attached values (<c>-Path:x</c>) need no table. A comma list is
    /// each of its items; New-Item's <c>-Name</c> is also joined to every other word (its folder).
    /// The accepted cost: a value that names a guard path is asked.
    /// </summary>
    public static IEnumerable<string> WriteWords(string command)
    {
        foreach (var (word, read) in WordsOf(command))
        foreach (var m in Ps.MatchesFrom(read, WriteStage(word), WriteStarts))
        {
            var words = Regex.Matches(m.Groups["args"].Value, word).Select(w => w.Value.Trim('"', '\'')).Where(w => w != "").ToList();
            var found = words.SelectMany(Candidates).SelectMany(w => w.Split(',').Prepend(w)).Select(w => w.Trim().Trim('"', '\''))
                .Where(w => w != "").Distinct(StringComparer.Ordinal).ToList();
            foreach (var w in found)
            {
                yield return w;
            }

            var verb = m.Groups["verb"].Value;
            if (!(verb.Equals("New-Item", StringComparison.OrdinalIgnoreCase) || verb.Equals("ni", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            for (var i = 0; i < words.Count; i++)
            {
                var name = Regex.Match(words[i], @"(?i)^-n(?:a(?:m(?:e)?)?)?(?::(?<v>.+))?$");
                var value = !name.Success ? null : name.Groups["v"].Success ? name.Groups["v"].Value : i + 1 < words.Count ? words[i + 1] : null;
                if (value is null)
                {
                    continue;
                }

                foreach (var folder in found.Where(w => w != value && !w.StartsWith('-')))
                {
                    yield return folder.TrimEnd('\\', '/') + "/" + value;
                }
            }
        }
    }

    private static readonly char[] OpaqueChars = ['{', '}', '[', '$', '%', '`'];

    private static string NameOf(string path)
    {
        var name = path.TrimEnd('\\', '/');
        return name[(name.LastIndexOfAny(['\\', '/']) + 1)..];
    }

    private static bool IsRecursiveFlag(string w, bool ps)
    {
        var lower = w.ToLowerInvariant();
        return ps ? lower.StartsWith("-recurse", StringComparison.Ordinal) || (lower is "/e" or "/s" or "/mir")
            : (lower is "--recursive" or "--archive" or "/e" or "/s" or "/mir") || (Regex.IsMatch(w, @"^-[A-Za-z]{1,4}$") && w.IndexOfAny(['r', 'R', 'a']) >= 0);
    }

    // A word as a path, and the path a flag carries: -t.claude/hooks, -thooks, -rthooks, --target-dir=X,
    // -Destination:X, /EXCLUDE:X.
    private static IEnumerable<string> Candidates(string word)
    {
        var attached = Regex.Match(word, @"^(?:--?[A-Za-z][\w-]*[=:]|/[A-Za-z]+:)(.+)$");

        // An attached value that is a rooted path (-Out:C:\x\a.txt, -Out:'C:\x'): the whole word names no
        // file (a drive cannot follow a colon inside a name), so only the value is read; read whole, a
        // short name in the value counted as one after a missing folder (gate of 2026-12-18).
        var value = attached.Success ? attached.Groups[1].Value.Trim('"', '\'') : null;
        if (value is not null && Regex.IsMatch(value, @"^[A-Za-z]:[\\/]"))
        {
            yield return value;
            yield break;
        }

        yield return word;
        if (value is not null)
        {
            yield return value;
        }

        // A short flag cluster: the value starts after the first letter that takes one, and every
        // letter before it is a flag without a value, so the value follows the first occurrence of
        // some letter. Each such suffix counts (at most one per distinct letter).
        var cluster = Regex.Match(word, @"^-([A-Za-z]+)");
        if (!cluster.Success)
        {
            yield break;
        }

        var letters = cluster.Groups[1].Value;
        for (var i = 0; i < letters.Length; i++)
        {
            if (letters.IndexOf(letters[i], StringComparison.Ordinal) == i && 2 + i < word.Length)
            {
                yield return word[(2 + i)..];
            }
        }
    }

    private enum Kind { Plain, ClaudeDir, Root }

    private static IEnumerable<string> Leaves(Kind kind) => kind == Kind.ClaudeDir ? FolderLeaves :
        RootLeaves.Concat(FolderLeaves.Select(l => ".claude/" + l)).Append(".agentic/project.json").Append(".git/hooks/x");

    private static Kind DestinationKind(string dest, string? cwd, IReadOnlyList<string> bases)
    {
        // "~/" and ".\\" name the same folder as "~" and "."; a lone "/" stays the root.
        var d = (dest.Length > 1 ? dest.TrimEnd('\\', '/') : dest).Replace('\\', '/');
        if ((d is "" or "." or "~" or "$HOME" or "${HOME}") || d.Equals("%USERPROFILE%", StringComparison.OrdinalIgnoreCase) ||
            d.Equals("$env:USERPROFILE", StringComparison.OrdinalIgnoreCase) || d.Equals("%HOMEDRIVE%%HOMEPATH%", StringComparison.OrdinalIgnoreCase))
        {
            return Kind.Root;
        }

        var spelled = GuardPaths.Spell(dest, cwd).Replace('/', '\\');
        if (spelled.EndsWith("\\.claude", StringComparison.OrdinalIgnoreCase) || spelled.Equals(".claude", StringComparison.OrdinalIgnoreCase))
        {
            return Kind.ClaudeDir;
        }

        return new[] { cwd }.Concat(bases).Any(b => b is not null && string.Equals(GuardPaths.Spell(b, cwd).Replace('/', '\\'), spelled, StringComparison.OrdinalIgnoreCase))
            ? Kind.Root : Kind.Plain;
    }

    // A bash glob against a name: * and ? never match a leading dot.
    private static bool GlobMatches(string glob, string leaf) =>
        !(leaf.StartsWith('.') && !glob.StartsWith('.')) && Wildcard(glob, leaf);

    /// <summary>
    /// Whether <paramref name="text"/> matches <paramref name="pattern"/> whole, ignoring case, where *
    /// stands for any run of characters and ? for one; every other character stands for itself. No
    /// pattern is built from the command (final review fix wave): one pass that goes back only to the
    /// last *, so the cost stays within the product of the two lengths, both short words here.
    /// </summary>
    internal static bool Wildcard(string pattern, string text)
    {
        int p = 0, t = 0, star = -1, resume = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && (pattern[p] == '?' || pattern[p] != '*' && char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(text[t])))
            {
                p++;
                t++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                resume = t;
            }
            else if (star >= 0)
            {
                p = star + 1;
                t = ++resume;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*')
        {
            p++;
        }

        return p == pattern.Length;
    }

    // Links, and what maps a folder under another name: subst and New-PSDrive (ndr, mount) give a
    // drive onto a folder, a write through which changes that folder's files.
    private const string LinkVerbs = "ln|link|New-Item|ni|mklink|fsutil|subst|New-PSDrive|ndr|mount";

    // A link verb at command position, as a copy verb is found, then its words (none for a New-Item fed by a pipe).
    // The verb first, as in CopyStage.
    private static string LinkStage(string word) =>
        @"(?im)(?<verb>" + LinkVerbs + @")(?<=" + StageStart + Wrappers + @"[""']?(?:[^\s""';&|]*[\\/])?(?:" + LinkVerbs + @"))(?:\.exe)?[""']?(?=[ \t;&|)]|$)(?<args>(?:[ \t]+(?:" + word + @"))*)";

    // .NET's own link methods, with their arguments.
    private const string LinkMethod = @"(?i)::Create(?:Symbolic|Hard)Link\s*\((?<args>[^)]*)\)?";

    /// <summary>
    /// The targets of the links the command creates: <c>ln</c> (its operands but the last, or all of
    /// them with <c>-t</c>), <c>New-Item</c> or <c>ni</c> with a link item type (every word but the
    /// type's: the target, the path, positional words), <c>mklink</c> (its last operand), <c>fsutil
    /// hardlink create</c> (its last word), <c>link</c> (both operands: the file and the new name),
    /// <c>subst</c> (its folder), <c>New-PSDrive</c>, <c>ndr</c> or <c>mount</c> (its <c>-Root</c>, else
    /// every word that is not a parameter or its value) and <c>CreateSymbolicLink</c> (every argument). A target the
    /// guard cannot read (a New-Item link fed by a pipe or splatted, a type in a variable) is <c>$</c>,
    /// which the caller asks about.
    /// </summary>
    public static IEnumerable<string> LinkTargets(string command)
    {
        foreach (var (word, read) in WordsOf(command))
        foreach (var m in Ps.MatchesFrom(read, LinkStage(word), LinkStarts))
        {
            var verb = m.Groups["verb"].Value.ToLowerInvariant();
            var words = Regex.Matches(m.Groups["args"].Value, word).Select(w => w.Value.Trim('"', '\'')).Where(w => w != "").ToList();
            var targets = verb switch
            {
                "ln" => LnTargets(words),
                "new-item" or "ni" => NewItemTargets(words),
                "mklink" => words.Where(w => !Regex.IsMatch(w, "^//?[A-Za-z]$")).TakeLast(1),
                "link" => words,
                "subst" => words.Where(w => !Regex.IsMatch(w, "^(/[A-Za-z]|[A-Za-z]:)$")),
                "new-psdrive" or "ndr" or "mount" => DriveRoots(words),
                _ => words.Count > 2 && words[0].Equals("hardlink", StringComparison.OrdinalIgnoreCase) && words[1].Equals("create", StringComparison.OrdinalIgnoreCase)
                    ? words.TakeLast(1) : words.Count > 0 && words[0].Contains('$') ? ["$"] : [],
            };
            foreach (var t in targets)
            {
                yield return t;
            }
        }

        foreach (Match m in Ps.RxMatches(command, LinkMethod))
        {
            foreach (var a in m.Groups["args"].Value.Split(','))
            {
                yield return a.Trim().Trim('"', '\'');
            }
        }
    }

    // ln: the operands but the last (the link), all of them with -t or --target-directory; the link
    // alone when there is one operand. -S and --suffix take a value.
    private static List<string> LnTargets(List<string> words)
    {
        var operands = new List<string>();
        var toFolder = false;
        var options = true;
        for (var i = 0; i < words.Count; i++)
        {
            var w = words[i];
            if (options && w == "--")
            {
                options = false;
                continue;
            }

            if (options && w.StartsWith("--", StringComparison.Ordinal))
            {
                var name = w.Split('=', 2)[0];
                // The shortest unique prefixes: --t for --target-directory, --su for --suffix.
                var folder = name.Length >= 3 && "--target-directory".StartsWith(name, StringComparison.Ordinal);
                toFolder |= folder;
                if ((folder || (name.Length >= 4 && "--suffix".StartsWith(name, StringComparison.Ordinal))) && !w.Contains('='))
                {
                    i++;
                }

                continue;
            }

            if (options && w.Length > 1 && w[0] == '-')
            {
                // A cluster: the value of t or S is the rest of the word, or the next word.
                var k = w.IndexOfAny(['t', 'S'], 1);
                toFolder |= k > 0 && w[k] == 't';
                if (k == w.Length - 1)
                {
                    i++;
                }

                continue;
            }

            operands.Add(w);
        }

        return toFolder || operands.Count <= 1 ? operands : operands[..^1];
    }

    // New-PSDrive: the value of -Root (any prefix, attached with a colon too); without one, every word
    // that is not a parameter or a parameter's value (the root is the third positional word).
    private static List<string> DriveRoots(List<string> words)
    {
        var roots = new List<string>();
        var positional = new List<string>();
        for (var i = 0; i < words.Count; i++)
        {
            var w = words[i];
            if (w.Length > 1 && w[0] == '-' && char.IsLetter(w[1]))
            {
                var colon = w.IndexOf(':');
                var name = (colon > 0 ? w[1..colon] : w[1..]).ToLowerInvariant();
                // A switch takes no value; any other parameter takes the next word (or its attached value).
                if (name is "persist" or "whatif" or "confirm" or "verbose" or "debug" || name.StartsWith("pe", StringComparison.Ordinal) || name.StartsWith("wh", StringComparison.Ordinal))
                {
                    continue;
                }

                var value = colon > 0 ? w[(colon + 1)..] : i + 1 < words.Count ? words[++i] : "";
                if ("root".StartsWith(name, StringComparison.Ordinal))
                {
                    roots.Add(value);
                }

                continue;
            }

            positional.Add(w);
        }

        return roots.Count > 0 ? roots : positional;
    }

    // New-Item: a link only with a link item type (-ItemType, -Type or a prefix, or a type in a variable).
    private static List<string> NewItemTargets(List<string> words)
    {
        string? type = null;
        var value = false;
        var splat = false;
        var judged = new List<string>();
        for (var i = 0; i < words.Count; i++)
        {
            var w = words[i];
            splat |= PsIndirection.IsSplat(w);
            if (w.Length > 1 && w[0] == '-' && char.IsLetter(w[1]))
            {
                var colon = w.IndexOf(':');
                var name = (colon > 0 ? w[1..colon] : w[1..]).ToLowerInvariant();
                var attached = colon > 0 ? w[(colon + 1)..] : null;
                string? Next() => attached ?? (i + 1 < words.Count ? words[++i] : null);
                if (Prefix(name, "itemtype") || Prefix(name, "type"))
                {
                    type = Next() ?? "";
                }
                else if (Prefix(name, "value") || Prefix(name, "target"))
                {
                    value = true;
                    judged.Add(Readable(Next()));
                }
                else if (Prefix(name, "path") || Prefix(name, "name"))
                {
                    judged.Add(Next() is { } path ? Readable(path) : "");
                }

                continue;
            }

            judged.Add(Readable(w));
        }

        if (type is null || !(Regex.IsMatch(type, @"\$|`") || IsLinkType(type.Trim('"', '\''))))
        {
            return [];
        }

        // A link whose target the guard cannot read: from a pipe, or splatted.
        return !value || splat ? [.. judged, "$"] : judged;

        // A word written with @ (a here-string, an array, a hash table) is not read as a path (task 5c).
        static string Readable(string? word) => word is null || word.StartsWith('@') ? "$" : word;
    }

    // PowerShell reads an item type as a prefix or a wildcard (j, Junc, J*): a link when it names a
    // link type, or when a wildcard in it names none of the plain ones (fail closed). A literal word
    // that names no item type (-Type 'Text', an argument of a script's own parameter read at the call
    // site) is no link: the file system refuses it (gate of 2026-12-18).
    // The type is matched as a prefix: the pattern with a * after it, as the regex this replaces did.
    internal static bool IsLinkType(string type)
    {
        var prefix = type + "*";
        return new[] { "SymbolicLink", "Junction", "HardLink" }.Any(t => Wildcard(prefix, t)) ||
            type.IndexOfAny(['*', '?', '[']) >= 0 && !new[] { "Directory", "File", "Container" }.Any(t => Wildcard(prefix, t));
    }

    // A PowerShell parameter written as a prefix of its name, two letters at least (-it, -Ta, -Va).
    private static bool Prefix(string written, string name) => written.Length >= 2 && name.StartsWith(written, StringComparison.Ordinal);

    private const string CdVerbs = "cd|chdir|pushd|popd|Push-Location|Pop-Location|Set-Location|sl";
    // The verb first, then a lookbehind for the stage start (task 3b: a fast scan on a long command).
    private static string CdPosition(string word) => @"(?im)(?<verb>" + CdVerbs + @")(?<=(?:^|[;&|({]\s*|\b(?:then|do|else)\s+)(?:(?:builtin|command)\s+)?(?:" + CdVerbs + @"))(?=[\s;&|)(]|$)[ \t]*(?<open>\()?(?<args>(?:[ \t]*(?:" + word + @"))*)(?<close>[ \t]*\))?";

    /// <summary>
    /// The folders a cd, pushd or Set-Location in the command moves to, each resolved after the one
    /// before it. A popd or Pop-Location returns to the folder its pushd or Push-Location left, and a
    /// <c>cd -</c> to the folder before the last move, when that move is in the command and placed.
    /// Unplaced when a folder is held in a variable or missing, when popd, Pop-Location or
    /// <c>cd -</c> goes back past the command's own moves, or when a cd word appears where the rule
    /// does not read it (outside quoted text).
    /// </summary>
    public static List<string> CdBases(string command, string? cwd, out bool unplaced, bool powershellTool = false)
    {
        // Read as the tool's shell does (PowerShell's "src\" is a folder, bash's is an open string),
        // and the other way too when the command starts the other shell: when the two readings
        // disagree, the folder is not placed (fail closed).
        var own = CdBases(command, cwd, powershellTool, out unplaced);
        // A named location stack (-StackName, any prefix): the folder it holds is not followed.
        unplaced |= Ps.Match(command, StackName);
        // The other shell as a program: at a command position, bare or by its path (not build.sh or test:sh).
        var other = @"(?i)(?:^|[;&|({]\s*|\s)[""']?(?:[^\s""';&|]*[\\/])?(?:" + (powershellTool ? "bash|sh|zsh|dash|ksh|wsl" : "powershell|pwsh") + @")(?:\.exe)?[""']?(?=\s|$|[;&|)])";
        if (ShellWrites.ReadsAlike(command) || !Ps.Match(command, other))
        {
            return own;
        }

        var second = CdBases(command, cwd, !powershellTool, out var secondUnplaced);
        unplaced |= secondUnplaced || !own.SequenceEqual(second, StringComparer.Ordinal);
        return own.Concat(second).Distinct(StringComparer.Ordinal).ToList();
    }

    // A cd verb with a -StackName parameter (any prefix: -s, -st, -Stack...).
    private const string StackName = @"(?i)(?<![\w-])(?:cd|chdir|pushd|popd|Push-Location|Pop-Location|Set-Location|sl|Get-Location|gl)(?=\s)[^;&|\r\n]*?\s-s(?:t\w*)?(?=[\s:]|$)";

    // What cd - and popd go back to, rewritten by the command: OLDPWD or DIRSTACK named (set,
    // exported, read into, unset, $env:OLDPWD), or the stack cleared (dirs -c).
    private const string BackRewritten = @"(?i)(?<![\w$])(?:OLDPWD|DIRSTACK)\b|env:OLDPWD|(?<![\w-])dirs(?=\s)[^;&|\r\n]*\s-\w*c";

    // One shell's cd folders: the union over its texts (as written, and each masked form, R16d),
    // unplaced when any text leaves one unplaced.
    private static List<string> CdBases(string command, string? cwd, bool powershell, out bool unplaced)
    {
        unplaced = false;
        var bases = new List<string>();
        var rewritten = Ps.Match(command, BackRewritten);
        foreach (var text in ShellWrites.TextsOf(command, powershell))
        {
            bases.AddRange(CdBases(text, cwd, Words[powershell ? 1 : 0], rewritten, out var textUnplaced));
            unplaced |= textUnplaced;
        }

        return bases.Distinct(StringComparer.Ordinal).ToList();
    }

    private static List<string> CdBases(string command, string? cwd, string word, bool rewritten, out bool unplaced)
    {
        unplaced = false;
        var bases = new List<string>();
        var current = cwd;
        // The folders pushd and Push-Location left, and the folder before the last move (cd -):
        // known only when this command made the move.
        var stack = new Stack<string?>();
        string? previous = null;
        var moved = false;
        foreach (var m in Ps.MatchesFrom(command, CdPosition(word), CdStarts))
        {
            var raw = Regex.Matches(m.Groups["args"].Value, word).Select(w => w.Value).ToList();
            var verb = m.Groups["verb"].Value.ToLowerInvariant();
            if (verb is "popd" or "pop-location")
            {
                // popd +N, -n, Pop-Location -StackName: another entry of the stack, or none.
                if (rewritten || stack.Count == 0 || raw.Any(w => !w.Equals("-PassThru", StringComparison.OrdinalIgnoreCase)))
                {
                    unplaced = true;
                    continue;
                }

                (previous, current, moved) = (current, stack.Pop(), true);
                if (current is not null)
                {
                    bases.Add(current);
                }

                continue;
            }

            // In parentheses only one quoted folder is a folder: anything else there (Join-Path ...,
            // Get-Location, [IO.Path]::Combine(...)) is a command whose result the guard cannot read.
            var paren = m.Groups["open"].Success;
            var arg = paren && !(raw.Count == 1 && raw[0].Length > 1 && (raw[0][0] is '"' or '\'') && m.Groups["close"].Success) ? null
                : CdArgument(raw.Select(w => w.Trim('"', '\'')).ToList());
            if (arg == "-" && moved && !rewritten && verb is not ("pushd" or "push-location"))
            {
                // cd - (Set-Location -): back to the folder before the last move.
                (previous, current) = (current, previous);
                if (current is not null)
                {
                    bases.Add(current);
                }

                continue;
            }

            var next = arg is null || arg.IndexOfAny(['$', '%', '`']) >= 0 && !arg.StartsWith('~') || arg == "-" ? null : HostPath.Normalise(arg, current);
            if (next is null)
            {
                unplaced = true;
                continue;
            }

            if (verb is "pushd" or "push-location")
            {
                stack.Push(current);
            }

            (previous, current, moved) = (current, next, true);
            bases.Add(next);
        }

        // A cd word the position pattern did not take (after a keyword, in a subshell...): quoted text aside, it moved somewhere unknown.
        var text = Regex.Replace(command, @"""[^""]*""|'[^']*'", "\"Q\"");
        var words = Regex.Matches(text, @"(?<![\w.\\/$:""'-])(?:cd|chdir|pushd|popd|Push-Location|Pop-Location|Set-Location|sl)(?=[\s;&|)(""']|$)", RegexOptions.IgnoreCase).Count;
        if (words > Ps.MatchesFrom(text, CdPosition(word), CdStarts).Count())
        {
            unplaced = true;
        }

        return bases;
    }

    // The first word that is not a flag of cd or Set-Location; -Path and -LiteralPath take the next word.
    private static string? CdArgument(List<string> words)
    {
        for (var i = 0; i < words.Count; i++)
        {
            var w = words[i];
            var lower = w.ToLowerInvariant();
            if (lower is "-path" or "-literalpath")
            {
                return i + 1 < words.Count ? words[i + 1] : null;
            }

            // -StackName takes a value (a stack's name, not the folder).
            if (lower.Length >= 2 && "-stackname".StartsWith(lower, StringComparison.Ordinal))
            {
                i++;
                continue;
            }

            // -P, -L, -e, -@, --, /d and any other flag: not the folder.
            if (lower == "/d" || w.Length > 1 && w[0] == '-')
            {
                continue;
            }

            return w;
        }

        return null;
    }
}

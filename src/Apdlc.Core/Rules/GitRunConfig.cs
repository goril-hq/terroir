using System.Text.Json;
using System.Text.RegularExpressions;
using Apdlc.Core.Hooks;
using Apdlc.Core.Projects;
using Apdlc.Core.Shell;

namespace Apdlc.Core.Rules;

/// <summary>
/// Git configuration that runs a program on a later, harmless-looking git call (guard hardening,
/// slice b): the keys that name a program, the variables that set them or point git at another
/// configuration, and the files that hold them, including any file the repository's configuration
/// includes. Section and key names are case-insensitive (git's rule); a variable name is matched
/// case-insensitively too (Windows ignores its case; fail closed on POSIX). An empty value passes,
/// and so do <c>cat</c>, <c>true</c> and <c>:</c> for an editor or a pager (ruling R7). An alias is
/// left to <c>core.remote-writes</c>, which refuses it however it is set.
/// </summary>
internal static class GitRunConfig
{
    /// <summary>
    /// Keys that run a program: the spec's list, ruling R6's, and others that do the same on a later
    /// git call (a URL's credential helper, textconv, the ext transport allowed, the pack-objects hook,
    /// alternate refs, the interactive diff filter, ssh signing's key command, trailer commands, merge
    /// and diff tool paths, browser and man viewers, the send-email server, a submodule's !command).
    /// </summary>
    internal static readonly string[] GitRunKeys =
    [
        "core.sshCommand", "core.fsmonitor", "core.editor", "core.pager", "include.path", "includeIf.*", "filter.*",
        "diff.*.command", "merge.*.driver", "credential.helper", "sequence.editor",
        "diff.external", "core.askPass", "core.gitProxy", "gpg.program", "gpg.*.program", "remote.*.uploadpack",
        "remote.*.receivepack", "mergetool.*.cmd", "difftool.*.cmd", "pager.*", "init.templateDir",
        "credential.*.helper", "diff.*.textconv", "protocol.allow", "protocol.ext.allow", "uploadpack.packObjectsHook",
        "core.alternateRefsCommand", "interactive.diffFilter", "gpg.ssh.defaultKeyCommand", "trailer.*.command", "trailer.*.cmd",
        "mergetool.*.path", "difftool.*.path", "browser.*.cmd", "browser.*.path", "man.*.cmd", "man.*.path", "sendemail.smtpServer",
        "submodule.*.update", "sendemail.*cmd", "guitool.*.cmd", "lfs.customtransfer.*.path",
    ];

    /// <summary>Variables that set such a key, point git at another configuration or name a program.</summary>
    internal static readonly string[] GitRunVariables =
    [
        "GIT_CONFIG_COUNT", "GIT_CONFIG_KEY_*", "GIT_CONFIG_PARAMETERS", "GIT_CONFIG_GLOBAL", "GIT_CONFIG_SYSTEM",
        "GIT_SSH_COMMAND", "GIT_SSH", "GIT_EXTERNAL_DIFF", "GIT_ASKPASS", "GIT_EDITOR", "GIT_PAGER",
        "GIT_PROXY_COMMAND", "GIT_SEQUENCE_EDITOR", "GIT_EXEC_PATH", "GIT_TEMPLATE_DIR", "GIT_CONFIG",
        "GIT_ALLOW_PROTOCOL", "XDG_CONFIG_HOME", "HOME", "HOMEDRIVE", "HOMEPATH", "USERPROFILE",
    ];

    /// <summary>The git configuration files, as <see cref="ConfigFile"/> matches them on a spelled path.</summary>
    internal static readonly string[] GitConfigFiles =
    [
        ".git/config", ".git/config.worktree", ".git/worktrees/*/config.worktree", ".git/modules/*/config", "~/.gitconfig",
        "$XDG_CONFIG_HOME/git/config", "~/.config/git/config", "/etc/gitconfig",
    ];

    private static readonly string[] NoOpKeys = ["core.editor", "core.pager", "sequence.editor", "pager.*"];
    private static readonly string[] NoOpVariables = ["GIT_EDITOR", "GIT_PAGER", "GIT_SEQUENCE_EDITOR"];
    private static readonly string[] NoOpValues = ["cat", "true", ":"];

    private static readonly string RunKey = KeyPattern(GitRunKeys);
    private static readonly string NoOpKey = KeyPattern(NoOpKeys);

    // A key list as one pattern: * stands for a subsection or a name, the rest is literal.
    private static string KeyPattern(string[] keys) =>
        "^(?:" + string.Join("|", keys.Select(k => Regex.Escape(k).Replace(@"\*", ".+", StringComparison.Ordinal))) + ")$";

    // On a spelled path: the repository's, a worktree's and a submodule's configuration (nested
    // submodules included), .gitconfig wherever it sits, git/config under any folder (XDG_CONFIG_HOME
    // can name any folder) and the system one.
    private const string ConfigFile =
        @"(?i)(^|[\\/])\.git[\\/](config(\.worktree)?|worktrees[\\/][^\\/]+[\\/]config\.worktree|modules[\\/](?:[^\\/]+[\\/])+config)$|" +
        @"(^|[\\/])\.gitconfig$|(^|[\\/])git[\\/]config$|" +
        @"(^|[\\/])etc[\\/]gitconfig$|(^|[\\/])ProgramData[\\/]Git[\\/]config$";

    // The variables, as a name in an assignment.
    private const string Names =
        @"(?<name>GIT_CONFIG(?:_COUNT|_PARAMETERS|_GLOBAL|_SYSTEM|_KEY_\w+)?|GIT_SSH(?:_COMMAND)?|GIT_EXTERNAL_DIFF|GIT_ASKPASS|GIT_(?:SEQUENCE_)?EDITOR|GIT_PAGER|GIT_PROXY_COMMAND|GIT_EXEC_PATH|GIT_TEMPLATE_DIR|GIT_ALLOW_PROTOCOL|XDG_CONFIG_HOME|HOME(?:DRIVE|PATH)?|USERPROFILE)";
    private const string NameOnly = "(?i)^" + Names + "$";
    private const string Value = @"(?<value>'[^']*'|""[^""]*""|[^\s;&|)'""]*)";

    // Each way a command sets one: NAME=v (a prefix, export, declare, env, cmd's set), $env:NAME = v,
    // SetEnvironmentVariable('NAME', v), setx NAME v, Set-Item env:NAME (its value unread), and a
    // process start's Environment['NAME'] = v.
    private static readonly string[] Assignments =
    [
        @"(?i)(?<![\w$:.{-])" + Names + "=" + Value,
        @"(?i)\$\{?env:" + Names + @"\}?\s*=(?!=)\s*" + Value,
        @"(?i)SetEnvironmentVariable\s*\(\s*[""']" + Names + @"[""']\s*,\s*" + Value,
        @"(?i)(?<![\w-])setx(?:\.exe)?\s+(?:/[A-Za-z]\s+)?[""']?" + Names + @"[""']?\s+" + Value,
        @"(?i)(?<![\w-])" + EnvCmdlets + @"(?=\s)[^;|\r\n]{0,256}?(?<![$\w{])env:[\\/]?" + Names + @"(?!\w)",
        @"(?i)(?:Environment(?:Variables)?|environ)\s*\[\s*[""']" + Names + @"[""']\s*\]\s*=(?!=)\s*" + Value,
        @"(?i)\$\{" + Names + ":?=",
        @"(?i)(?<![\w$])env\." + Names + @"\s*=(?!=)\s*" + Value,
        @"(?i)putenv\s*\(\s*[""']" + Names + "[\"']",
        @"(?i)(?<![\w-])printf\s+-v\s*[""']?" + Names + @"(?!\w)",
        // bash's read: the builtin and its variable names are case-sensitive, and a name is a bare word
        // outside quotes (not home in /home/someone or in a -p prompt).
        @"(?<![\w-])read(?=\s)(?:[^;&|\r\n""']|""[^""\r\n]*""|'[^'\r\n]*'){0,256}?(?<=\s)" + Names + @"(?=[\s;&|)<>]|$)",
    ];

    // PowerShell cmdlets that write an item of the env: drive (Set-Item env:NAME, New-Item -Path Env:\NAME).
    private const string EnvCmdlets = "(?:Set-Item|si|New-Item|ni|Set-Content|sc|Add-Content|ac|Copy-Item|cpi|Move-Item|mi|Rename-Item|rni)";

    // A variable set under a name the guard cannot read: for the session's own git calls, and
    // for good (SetEnvironmentVariable, setx), for every later one.
    private const string OpaqueName =
        @"(?i)\$\{?env:[$(]|(?<![\w-])(?:export|declare|typeset|readonly|env)(?:\s+-\w+)*\s+[""']?[$`]|" +
        @"(?<![\w-])" + EnvCmdlets + @"(?=\s)[^;|\r\n]{0,256}?(?<![$\w{])env:[\\/]?[""']?[$(]|(?<![\w-])set\s+[""']?%\w+%=|Environment(?:Variables)?\s*\[\s*[$(]";
    private const string OpaquePersistentName = @"(?i)SetEnvironmentVariable\s*\((?>\s*)(?!(?:'[^']*'|""[^""$\x60]*"")\s*,)|(?<![\w-])setx(?:\.exe)?\s+(?:/[A-Za-z]\s+)?[""']?[$%]";

    // A git call is read when the text names git, or holds a quote, backslash or backtick a shell
    // joins (git cl''one, g''it, con\fig): a literal verb or option word cannot hold against splicing.
    private static readonly System.Buffers.SearchValues<string> GitWords = Ps.Words("git");
    private static readonly char[] SpliceChars = ['\'', '"', '\\', '`'];
    private static readonly System.Buffers.SearchValues<string> VariableWords = Ps.Words("GIT_", "XDG_CONFIG_HOME", "HOME", "USERPROFILE");
    private static readonly System.Buffers.SearchValues<string> SplicedWords = Ps.Words("GIT", "XDG", "HOME", "USERPROFILE");

    // The builtins that take NAME=value words, where the shell joins quotes and escapes first
    // (export GIT""_SSH_COMMAND=x, export 'GIT_PAGER'=less, typeset -x GIT\_PAGER=less).
    private const string ExportBuiltins = @"(?i)(?<![\w$-])(?:export|declare|typeset|readonly|local|env)(?=[ \t])";
    private static readonly System.Buffers.SearchValues<string> OpaqueWords = Ps.Words("env", "export", "declare", "typeset", "readonly", "local", "set");

    /// <summary>True for a key that runs a program; the subsection keeps its case but only a wildcard meets it.</summary>
    internal static bool IsRunKey(string key) => Ps.Match(key.Trim(), RunKey);

    private static bool Opaque(string s) => s.IndexOfAny(['$', '`']) >= 0 || Ps.Match(s, @"%\w+%");

    // An empty value unsets or disables; cat, true and : make an editor or a pager do nothing.
    private static bool Harmless(string value, bool noOp)
    {
        var v = value.Trim().Trim('"', '\'').Trim();
        return !Opaque(v) && (v == "" || (noOp && NoOpValues.Contains(v, StringComparer.OrdinalIgnoreCase)));
    }

    // A key set to a value (null: the boolean form of -c, true).
    private static string? JudgeSetting(string key, string? value)
    {
        if (Opaque(key))
        {
            return $"a git configuration key the guard cannot read ({key}): it could make a later git call run a program";
        }

        // A submodule's update mode runs a program only as !command.
        var submoduleMode = Ps.Match(key.Trim(), @"^submodule\..+\.update$") && value is not null && !Opaque(value) && !value.TrimStart().StartsWith('!');
        return !IsRunKey(key) || submoduleMode || Harmless(value ?? "true", Ps.Match(key.Trim(), NoOpKey)) ? null
            : $"git configuration that sets {key.Trim()}: it makes a later git call run a program";
    }

    /// <summary>
    /// What a shell command does to git's configuration that runs a program: the reason to ask, or
    /// null. <paramref name="files"/> gets the files a <c>git config -f</c> writes, for the caller to
    /// judge as write targets.
    /// </summary>
    internal static string? ShellReason(string command, string shell, out List<string> files)
    {
        files = [];
        IReadOnlyList<GitCallAnalysis.GitCall>? calls = null;
        IReadOnlyList<GitCallAnalysis.GitCall> Calls() => calls ??= GitCallAnalysis.Calls(command, shell);
        if (Ps.HoldsAny(command, GitWords) || command.IndexOfAny(SpliceChars) >= 0)
        {
            foreach (var call in Calls())
            {
                foreach (var s in call.Settings)
                {
                    var eq = s.IndexOf('=');
                    if (JudgeSetting(eq < 0 ? s : s[..eq], eq < 0 ? null : s[(eq + 1)..]) is { } why)
                    {
                        return why + " (git -c)";
                    }
                }

                if (call.Verb == "config" && JudgeConfig(call.Args, files) is { } config)
                {
                    return config;
                }

                if (call.Verb is "clone" or "init" && JudgeNewRepository(call.Verb, call.Args) is { } created)
                {
                    return created;
                }
            }
        }

        // Each text the command may run (a fake heredoc opener leaves its "body" as commands too).
        foreach (var text in TextHeredocs.Readings(command))
        {
            if (VariableReason(text, shell, () => Calls().Count > 0) is { } why)
            {
                return why;
            }
        }

        return null;
    }

    // What the variables one text sets make git run: the reason to ask, or null.
    private static string? VariableReason(string text, string shell, Func<bool> hasGit)
    {
        if (Ps.HoldsAny(text, VariableWords))
        {
            var data = GitCallAnalysis.QuotedData(text, shell);
            // At most MaxEchoed words are read as echoed text: past that, each counts (bounded work).
            var echoed = 0;
            foreach (var m in Assigned(text).Where(m => !data(m.Index) && !(m.Groups["name"].Index == m.Index && EchoedText(text, m.Index) && ++echoed <= MaxEchoed)))
            {
                var name = m.Groups["name"].Value;
                var value = m.Groups["value"];
                if (!value.Success || !HarmlessVariable(name, value.Value, m.Value, hasGit))
                {
                    return $"a command that sets {name}: git then runs a program, or reads a configuration, the guard did not see";
                }
            }
        }

        if (Ps.HoldsAny(text, SplicedWords) && Ps.HoldsAny(text, OpaqueWords) && SplicedExport(text, shell, hasGit) is { } spliced)
        {
            return spliced;
        }

        if (Ps.HoldsAny(text, OpaqueWords))
        {
            var data = GitCallAnalysis.QuotedData(text, shell);
            if (Ps.RxMatches(text, OpaquePersistentName).Any(m => !data(m.Index)))
            {
                return "a command that sets, for good, an environment variable whose name the guard cannot read: it could make a later git call run a program";
            }

            if (Ps.RxMatches(text, OpaqueName).Any(m => !data(m.Index)) && hasGit())
            {
                return "a command that sets an environment variable whose name the guard cannot read, with git: it could make git run a program";
            }
        }

        return null;
    }

    // An empty value; cat, true or : for an editor or a pager; GIT_ALLOW_PROTOCOL without ext; and
    // XDG_CONFIG_HOME or the profile (HOME, HOMEDRIVE, HOMEPATH, USERPROFILE: where git finds .gitconfig)
    // when no git call follows and it does not persist (setx, SetEnvironmentVariable).
    private static bool HarmlessVariable(string name, string value, string assignment, Func<bool> hasGit)
    {
        if (Ps.Match(name, "^(XDG_CONFIG_HOME|HOME|HOMEDRIVE|HOMEPATH|USERPROFILE)$") && !Ps.Match(assignment, @"^(?:setx|SetEnvironmentVariable)") && !hasGit())
        {
            return true;
        }

        if (Ps.Eq(name, "GIT_ALLOW_PROTOCOL"))
        {
            var v = value.Trim().Trim('"', '\'');
            return !Opaque(v) && !Ps.Match(v, @"(^|:)ext(:|$)");
        }

        return Harmless(value, NoOpVariables.Contains(name, StringComparer.OrdinalIgnoreCase));
    }

    // The NAME=value words of export, declare, typeset, readonly, local and env, read as the shell
    // passes them on: quotes and escapes joined.
    private static string? SplicedExport(string text, string shell, Func<bool> hasGit)
    {
        var bash = shell != "powershell";
        Func<int, bool>? data = null;
        foreach (Match m in Ps.RxMatches(text, ExportBuiltins))
        {
            data ??= GitCallAnalysis.QuotedData(text, shell);
            if (data(m.Index))
            {
                continue;
            }

            var start = m.Index + m.Length;
            var end = HttpCallAnalysis.StatementEnd(text, start, bash);
            foreach (var w in HttpCallAnalysis.SplitCallWords(text[start..end], bash))
            {
                var plain = w.Replace("'", "", StringComparison.Ordinal).Replace("\"", "", StringComparison.Ordinal).Replace("\\", "", StringComparison.Ordinal);
                var eq = plain.IndexOf('=');
                if (eq <= 0)
                {
                    continue;
                }

                var name = plain[..eq];
                if (Opaque(name) && hasGit())
                {
                    return "a command that sets an environment variable whose name the guard cannot read, with git: it could make git run a program";
                }

                if (Ps.Match(name, NameOnly) && !HarmlessVariable(name, plain[(eq + 1)..], m.Value, hasGit))
                {
                    return $"a command that sets {name} (written with quotes or escapes): git then runs a program, or reads a configuration, the guard did not see";
                }
            }
        }

        return null;
    }

    // A bare NAME=value word that is an argument of echo, printf, Write-Host or Write-Output (echo
    // home=1) is text, not an assignment: unless a word before it holds an expansion or a
    // substitution, or the statement pipes it into a shell or writes it into a file (a script that
    // may run). A lone carriage return ends a statement for PowerShell. Never $env:, setx or
    // SetEnvironmentVariable: those set the variable wherever they stand.
    private const int MaxEchoed = 64;
    private const int MaxEchoStatement = 4096;

    private static bool EchoedText(string text, int at)
    {
        if (at == 0)
        {
            return false;
        }

        var span = Math.Min(at, MaxEchoStatement);
        var cut = text.LastIndexOfAny([';', '&', '|', '\n', '\r', '(', '{', '`'], at - 1, span);
        if (cut < 0 && span < at || !Ps.Match(text[(cut + 1)..at], @"^\s*(?:echo|printf|Write-Host|Write-Output)\s[^$`()]*$"))
        {
            return false;
        }

        var end = text.IndexOfAny([';', '&', '\n', '\r'], at, Math.Min(text.Length - at, MaxEchoStatement));
        if (end < 0 && text.Length - at > MaxEchoStatement)
        {
            return false;
        }

        var rest = end < 0 ? text[at..] : text[at..end];
        return !rest.Contains('>') && !Ps.Match(rest, @"\|\s*(?:\S*[\\/])?(?:sh|bash|zsh|dash|ksh|pwsh|powershell|cmd|iex|Invoke-Expression|source|eval|\.)(?:\.exe)?(?:\s|$)");
    }

    private static IEnumerable<Match> Assigned(string text) => Assignments.SelectMany(p => Ps.RxMatches(text, p));

    /// <summary>
    /// An alias set through the environment (<c>GIT_CONFIG_PARAMETERS</c>, <c>GIT_CONFIG_KEY_&lt;n&gt;</c>):
    /// the reason to refuse, or null. What a later git call runs through it cannot be read.
    /// </summary>
    internal static string? AliasInEnvironment(string text, string shell)
    {
        if (!Ps.HoldsAny(text, VariableWords))
        {
            return null;
        }

        // Each text the command may run: a fake heredoc opener leaves its "body" as commands too.
        foreach (var body in TextHeredocs.Readings(text))
        {
            var data = GitCallAnalysis.QuotedData(body, shell);
            foreach (var m in Assigned(body).Where(m => !data(m.Index)))
            {
                var name = m.Groups["name"].Value;
                var value = m.Groups["value"].Value.Trim().Trim('"', '\'').Replace("\\", "", StringComparison.Ordinal);
                if ((name.StartsWith("GIT_CONFIG_KEY_", StringComparison.OrdinalIgnoreCase) && Ps.Match(value, @"^\s*alias\.")) ||
                    (Ps.Eq(name, "GIT_CONFIG_PARAMETERS") && Ps.Match(value, @"(^|['""\s])alias\.")))
                {
                    return $"a git alias set through {name}: what a later git call runs through it cannot be read before it runs.";
                }
            }
        }

        return null;
    }

    // git clone and git init: a template folder (its hooks are copied in), and a clone's -c/--config
    // written into the new repository's configuration.
    private static string? JudgeNewRepository(string verb, IReadOnlyList<string> args)
    {
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if (a == "--")
            {
                break;
            }

            // git accepts any unambiguous prefix of a long option, and a value attached to -c.
            // The shortest unambiguous prefix: init has no other --t option, clone has --tags.
            var name = Long(a.Split('=', 2)[0], ("--template", verb == "init" ? 3 : 4), ("--config", 3));
            if (name == "--template")
            {
                return "a git clone or init from a template folder: its hooks and configuration are copied into the repository";
            }

            var cluster = Regex.Match(a, "^-[A-Za-z]*?c(.*)$");
            var setting = name == "--config" ? (a.Contains('=') ? a[(a.IndexOf('=') + 1)..] : i + 1 < args.Count ? args[++i] : "")
                : !a.StartsWith("--", StringComparison.Ordinal) && cluster.Success ? (cluster.Groups[1].Value != "" ? cluster.Groups[1].Value : i + 1 < args.Count ? args[++i] : "")
                : null;
            if (setting is null)
            {
                continue;
            }

            if (Ps.Match(setting, @"^\s*alias\."))
            {
                return "a git clone that writes an alias into the new repository's configuration: what it runs cannot be read before it runs";
            }

            var eq = setting.IndexOf('=');
            if (JudgeSetting(eq < 0 ? setting : setting[..eq], eq < 0 ? null : setting[(eq + 1)..]) is { } why)
            {
                return why + " (git clone --config)";
            }
        }

        return null;
    }

    // A long option as git reads it: the full name, or a prefix of it at least minLength long.
    private static string Long(string written, params (string Full, int MinLength)[] options)
    {
        foreach (var (full, min) in options)
        {
            if (written == full || (written.Length >= min && full.StartsWith(written, StringComparison.Ordinal)))
            {
                return full;
            }
        }

        return written;
    }

    // git config, in its old form (options, key, value) and its newer one (set, get, unset...).
    private static string? JudgeConfig(IReadOnlyList<string> args, List<string> files)
    {
        var positional = new List<string>();
        var written = new List<string>();
        bool read = false, unset = false, edit = false, rename = false, unknown = false;
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if (a == "--")
            {
                positional.AddRange(args.Skip(i + 1));
                break;
            }

            if (a.Length < 2 || a[0] != '-')
            {
                positional.Add(a);
                continue;
            }

            var written0 = a.Split('=', 2)[0];
            var attached = a.Contains('=') ? a[(written0.Length + 1)..] : null;
            // An unambiguous prefix of a long option is that option (git config --fil, --ed, --ty).
            var name = Long(written0.ToLowerInvariant(), ("--file", 5), ("--edit", 4), ("--rename-section", 5), ("--blob", 4), ("--type", 3),
                ("--default", 4), ("--comment", 3), ("--value", 4), ("--url", 4));
            switch (name)
            {
                case "-t":
                    i += 1;
                    break;
                case "-f" or "--file":
                    var f = attached ?? (i + 1 < args.Count ? args[++i] : null);
                    if (f is not null && f != "-")
                    {
                        written.Add(f);
                    }

                    break;
                case "--blob" or "--type" or "--default" or "--comment" or "--value" or "--url":
                    i += attached is null ? 1 : 0;
                    break;
                case "--get" or "--get-all" or "--get-regexp" or "--get-urlmatch" or "--get-color" or "--get-colorbool" or "-l" or "--list":
                    read = true;
                    break;
                case "--unset" or "--unset-all" or "--remove-section":
                    unset = true;
                    break;
                case "-e" or "--edit":
                    edit = true;
                    break;
                case "--rename-section":
                    rename = true;
                    break;
                default:
                    // A short cluster (-zt path, -zf FILE, -fFILE): flags without a value, then -t or -f
                    // taking the rest of the word or the next one. An unknown letter is not guessed.
                    if (!a.StartsWith("--", StringComparison.Ordinal) && char.IsAsciiLetter(a[1]))
                    {
                        for (var k = 1; k < a.Length; k++)
                        {
                            var letter = a[k];
                            if (letter is 't' or 'f')
                            {
                                var value = k + 1 < a.Length ? a[(k + 1)..] : i + 1 < args.Count ? args[++i] : null;
                                if (letter == 'f' && value is not null && value != "-")
                                {
                                    written.Add(value);
                                }

                                break;
                            }

                            switch (letter)
                            {
                                case 'l':
                                    read = true;
                                    break;
                                case 'e':
                                    edit = true;
                                    break;
                                case 'z':
                                    break;
                                default:
                                    unknown = true;
                                    break;
                            }
                        }
                    }

                    break;
            }
        }

        // The newer form names what it does first.
        switch (positional.Count > 0 ? positional[0].ToLowerInvariant() : "")
        {
            case "get" or "list":
                read = true;
                break;
            case "unset" or "remove-section":
                unset = true;
                break;
            case "edit":
                edit = true;
                break;
            case "rename-section":
                rename = true;
                break;
            case "set":
                positional.RemoveAt(0);
                break;
        }

        if (read || unset)
        {
            return null;
        }

        files.AddRange(written);
        if (edit)
        {
            return "git config --edit: the editor writes a git configuration the guard cannot read first";
        }

        if (unknown)
        {
            return "git config with a short option cluster the guard does not know: what it sets cannot be read first";
        }

        if (rename)
        {
            return "git config --rename-section: a renamed section can become one whose keys run a program";
        }

        // A key with no value reads it.
        return positional.Count < 2 ? null : JudgeSetting(positional[0], positional[1]);
    }

    /// <summary>True for a .git file (a worktree's gitdir pointer): writing one points git at a configuration the guard did not read.</summary>
    internal static bool IsGitDirPointer(string? spelled) => Ps.Match(spelled, @"(?i)(^|[\\/])\.git$");

    /// <summary>True for a git configuration file, on a path spelled by <see cref="GuardPaths.Spell"/>.</summary>
    internal static bool IsConfigFile(string? spelled) => Ps.Match(spelled, ConfigFile);

    /// <summary>
    /// The files the repository's configuration at <paramref name="repoConfigPath"/> (a host path)
    /// includes, through <c>include.path</c> and <c>includeIf.*.path</c>, and the files those
    /// include, a few levels deep. A path relative to the including file is made absolute; one under
    /// <c>~/</c> stays a profile spelling. A file the resolver cannot place (ruling R1) or that cannot
    /// be read is not read.
    /// </summary>
    internal static List<string> IncludedFiles(string repoConfigPath, Func<string, string?> resolve)
    {
        var found = new List<string>();
        Follow(repoConfigPath, resolve, found, 0);
        return found;
    }

    private const int MaxIncludeDepth = 3;

    private static void Follow(string hostPath, Func<string, string?> resolve, List<string> found, int depth)
    {
        if (depth > MaxIncludeDepth || ReadText(hostPath, resolve) is not { } content)
        {
            return;
        }

        var dir = HostPath.Parent(hostPath);
        var section = "";
        foreach (var raw in content.Split('\n'))
        {
            var line = raw.Trim().TrimStart('\uFEFF');
            var header = Regex.Match(line, @"^\[\s*([^\]\s""]+)[^\]]*\](.*)$");
            if (header.Success)
            {
                section = header.Groups[1].Value;
                line = header.Groups[2].Value.Trim();
            }

            var entry = Regex.Match(line, @"^path\s*=\s*(.*)$", RegexOptions.IgnoreCase);
            if (!entry.Success || !(Ps.Eq(section, "include") || Ps.Match(section, "^includeIf$")))
            {
                continue;
            }

            var value = Regex.Replace(entry.Groups[1].Value, @"\s+[#;].*$", "").Trim().Trim('"');
            if (value == "")
            {
                continue;
            }

            if (value.StartsWith("~/", StringComparison.Ordinal) || value.StartsWith(@"~\", StringComparison.Ordinal))
            {
                found.Add(value.Replace('\\', '/'));
                continue;
            }

            if (HostPath.Normalise(value, dir) is { } included && !found.Contains(included, StringComparer.OrdinalIgnoreCase))
            {
                found.Add(included);
                Follow(included, resolve, found, depth + 1);
            }
        }
    }

    // A small text file through the resolver; null when it cannot be placed or read.
    private static string? ReadText(string hostPath, Func<string, string?> resolve)
    {
        try
        {
            var local = resolve(hostPath);
            if (local is null || !File.Exists(local) || new FileInfo(local).Length > 1024 * 1024)
            {
                return null;
            }

            return File.ReadAllText(local);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// The files the configuration of the repository holding <paramref name="cwd"/> includes: its
    /// <c>.git</c> folder found upward, or a worktree's <c>.git</c> file followed to the common folder.
    /// </summary>
    internal static List<string> IncludedFor(HookContext context, string? cwd)
    {
        // Read once per call: the edit tools judge up to hundreds of readings of one path (short
        // names), each of which would read the repository's configuration again.
        var key = "GitRunConfig.IncludedFor:" + cwd;
        if (context.Memo.TryGetValue(key, out var known) && known is List<string> list)
        {
            return list;
        }

        var found = ReadIncludedFor(context, cwd);
        context.Memo[key] = found;
        return found;
    }

    private static List<string> ReadIncludedFor(HookContext context, string? cwd)
    {
        try
        {
            string? Resolve(string p) => context.Paths.Resolve(p, null);
            var dir = HostPath.Normalise(cwd, null);
            for (var level = 0; dir is not null && level < 32; level++, dir = HostPath.Parent(dir))
            {
                var dotGit = HostPath.Join(dir, ".git");
                var local = Resolve(dotGit);
                if (local is null)
                {
                    return [];
                }

                if (Directory.Exists(local))
                {
                    return IncludedFiles(HostPath.Join(dotGit, "config"), Resolve);
                }

                if (File.Exists(local))
                {
                    var gitdir = Regex.Match(ReadText(dotGit, Resolve) ?? "", @"^gitdir:\s*(.+?)\s*$", RegexOptions.Multiline);
                    if (!gitdir.Success || HostPath.Normalise(gitdir.Groups[1].Value, dir) is not { } gd)
                    {
                        return [];
                    }

                    var common = ReadText(HostPath.Join(gd, "commondir"), Resolve)?.Trim() is { Length: > 0 } c ? HostPath.Normalise(c, gd) ?? gd : gd;
                    return IncludedFiles(HostPath.Join(common, "config"), Resolve);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Not read.
        }

        return [];
    }

    // A profile folder, written or by its usual host location.
    private const string Profile = @"(?i)((^|/)(~|\$HOME|\$\{HOME\}|%USERPROFILE%|\$env:USERPROFILE|%HOMEDRIVE%%HOMEPATH%)|^([A-Za-z]:/Users/[^/]+|/home/[^/]+|/Users/[^/]+|/root))$";

    /// <summary>True when the spelled path is one of <paramref name="included"/>; a <c>~/</c> one matches under any profile spelling.</summary>
    internal static bool IsIncluded(string? spelled, IReadOnlyList<string> included)
    {
        if (string.IsNullOrEmpty(spelled) || included.Count == 0)
        {
            return false;
        }

        var target = spelled.Replace('\\', '/');
        foreach (var inc in included)
        {
            if (inc.StartsWith("~/", StringComparison.Ordinal))
            {
                var rest = GuardPaths.Spell(inc[2..], "/").TrimStart('/').Replace('\\', '/');
                if (target.EndsWith("/" + rest, StringComparison.OrdinalIgnoreCase) && Ps.Match(target[..^(rest.Length + 1)], Profile))
                {
                    return true;
                }
            }
            else if (string.Equals(GuardPaths.Spell(inc, null).Replace('\\', '/'), target, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    // An [alias] section or an alias. key in a configuration file's text.
    // A byte order mark before the first section is read through, as git does.
    private const string AliasText = @"(?im)^[\s\uFEFF]*\[\s*alias\b|(^|[\s'""\uFEFF])alias\.";
    private const string AliasSection = @"(?im)^[\s\uFEFF]*\[\s*alias\b";

    /// <summary>
    /// An Edit, Write or MultiEdit that puts an alias into a git configuration file (or a file the
    /// repository's configuration includes): new text with an <c>[alias]</c> section or an
    /// <c>alias.</c> key, or an edit inside the file's existing <c>[alias]</c> section. The reason to
    /// refuse, or null.
    /// </summary>
    internal static string? AliasWrite(HookContext context)
    {
        var payload = context.Payload;
        if (payload.ToolName is not ("Write" or "Edit" or "MultiEdit"))
        {
            return null;
        }

        var full = GuardPaths.Spell(payload.Input("file_path"), payload.Cwd);
        if (full == "")
        {
            return null;
        }

        var edits = new List<(string Old, string New, bool All)>();
        if (payload.ToolName == "Write")
        {
            edits.Add(("", payload.Input("content"), false));
        }
        else if (payload.ToolName == "Edit")
        {
            edits.Add((payload.Input("old_string"), payload.Input("new_string"), payload.ToolInput.ValueKind == JsonValueKind.Object && payload.ToolInput.TryGetProperty("replace_all", out var all) && all.ValueKind == JsonValueKind.True));
        }
        else if (payload.ToolInput.ValueKind == JsonValueKind.Object && payload.ToolInput.TryGetProperty("edits", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var e in list.EnumerateArray())
            {
                string Field(string n) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
                edits.Add((Field("old_string"), Field("new_string"), e.ValueKind == JsonValueKind.Object && e.TryGetProperty("replace_all", out var all) && all.ValueKind == JsonValueKind.True));
            }
        }

        // New text with an alias, or (read only then) an edit of a file that holds an [alias] section;
        // and only then whether the file is a git configuration, which may read the repository's.
        const string Why = "a git alias written into a git configuration file: what a later git call runs through it cannot be read before it runs.";
        var aliasText = edits.Any(e => Ps.Match(e.New, AliasText));
        var current = aliasText || !edits.Any(e => e.Old != "") ? null : ReadText(full, p => context.Paths.Resolve(p, null));
        if (!aliasText && (current is null || !Ps.Match(current, AliasSection)))
        {
            return null;
        }

        if (!(IsConfigFile(full) || IsIncluded(full, IncludedFor(context, payload.Cwd))))
        {
            return null;
        }

        if (aliasText || current is null)
        {
            return aliasText ? Why : null;
        }

        // An edit whose old text sits in the file's [alias] section changes an alias (with replace_all, any occurrence).
        // The section headers in order, searched by position: one pass over the file, then a binary search per occurrence.
        var headers = Regex.Matches(current, @"(?m)^[\s\uFEFF]*\[\s*([^\]\s""]+)");
        var starts = headers.Select(h => h.Index).ToArray();
        var aliases = headers.Select(h => Ps.Match(h.Groups[1].Value, @"^alias\b")).ToArray();
        bool InAlias(int at)
        {
            var k = Array.BinarySearch(starts, at);
            k = k >= 0 ? k : ~k - 1;
            return k >= 0 && aliases[k];
        }
        foreach (var (old, _, replaceAll) in edits.Where(e => e.Old != ""))
        {
            for (var at = current.IndexOf(old, StringComparison.Ordinal); at >= 0; at = replaceAll ? current.IndexOf(old, at + 1, StringComparison.Ordinal) : -1)
            {
                if (InAlias(at))
                {
                    return Why;
                }
            }
        }

        return null;
    }
}

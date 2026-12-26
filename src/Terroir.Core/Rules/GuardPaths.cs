using Terroir.Core.Platform;
using Terroir.Core.Projects;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Terroir.Core.Shell;

namespace Terroir.Core.Rules;

/// <summary>
/// How a path is spelled before a guard pattern reads it. The guard's patterns are suffix-based
/// (<c>.claude/hooks/</c>, <c>.mcp.json</c>), so whatever precedes them (a profile written as
/// <c>~</c>, <c>$HOME</c>, <c>${HOME}</c>, <c>%USERPROFILE%</c>, <c>$env:USERPROFILE</c> or
/// <c>%HOMEDRIVE%%HOMEPATH%</c>, or the working directory) never breaks a match. What would break one
/// is spelling: Windows drops trailing dots and spaces from every path component (so
/// <c>.claude.\settings.json</c> and <c>.claude \settings.json</c> are <c>.claude\settings.json</c>),
/// an NTFS stream or index suffix (<c>:$DATA</c>, <c>::$INDEX_ALLOCATION</c>) names the same entry,
/// and separators, <c>.</c>, <c>..</c> and the Git Bash drive form differ. Matching is case-insensitive.
/// </summary>
public static partial class GuardPaths
{
    /// <summary>The path as the guard patterns read it: normalised against <paramref name="cwd"/>, every component without trailing dots and spaces.</summary>
    public static string Spell(string? path, string? cwd)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return path ?? "";
        }

        var full = HostPath.Normalise(path, cwd) ?? path.Trim().Trim('"', '\'');
        var sep = full.Contains('\\') ? '\\' : '/';
        var parts = new List<string>();
        var first = true;
        foreach (var part in full.Split('\\', '/'))
        {
            // A drive ("C:") keeps its colon; anywhere else a colon starts an NTFS stream or index
            // (".mcp.json::$DATA", ".claude::$INDEX_ALLOCATION", "skills:$I30:$INDEX_ALLOCATION"), which names the same entry.
            var drive = first && part.Length == 2 && part[1] == ':';
            first = false;
            var colon = drive ? -1 : part.IndexOf(':');
            var trimmed = (colon >= 0 ? part[..colon] : part).TrimEnd('.', ' ');
            if (part.Length > 0 && trimmed.Length == 0)
            {
                // "..." and " " are nothing on Windows; a lone drive or empty part stays out.
                continue;
            }

            parts.Add(trimmed);
        }

        // A rooted POSIX path keeps its leading separator: its first part is empty.
        return string.Join(sep, parts);
    }

    /// <summary>
    /// A path as the file system reaches it: its root, its components after every link and short
    /// name was followed, and the components the walk could not read where one might hide a guard
    /// folder (an 8.3 short name it could not expand, a link cycle or a chain too long to follow).
    /// </summary>
    internal sealed record Resolution(string Path, string Root, IReadOnlyList<string> Parts, IReadOnlyList<int> Unsure, bool Changed)
    {
        /// <summary>The path with component <paramref name="index"/> read as <paramref name="name"/>.</summary>
        public string With(int index, string name) =>
            Root + string.Join(Root.Contains('\\') ? '\\' : '/', Parts.Select((p, j) => j == index ? name : p));
    }

    // Links followed in one walk before it gives up: a cycle, or a chain longer than any real one.
    private const int MaxHops = 16;

    // Components read in one walk (each a file-system call); past them the rest is left as written.
    private const int MaxSteps = 256;

    /// <summary>
    /// The local path <paramref name="localPath"/> as the file system reaches it, walked from its root:
    /// each existing component that is a link (a symbolic link or a junction) is replaced by its
    /// target and the walk goes on from there, and an 8.3 short name is expanded to its long name. A
    /// component that does not exist or cannot be read ends the walk: the rest is appended as written.
    /// A network or device path, as given or as a link's target, is never opened.
    /// </summary>
    public static string Resolve(string localPath) => Walk(localPath).Path;

    /// <summary>
    /// <see cref="Resolve"/>, with the components the walk could not read. <paramref name="longName"/>
    /// gives the long form of an existing path whose last component has the short-name shape, or null
    /// when it cannot (by default GetLongPathNameW on Windows; elsewhere the name is its own long name).
    /// </summary>
    internal static Resolution Walk(string localPath, Func<string, string?>? longName = null)
    {
        longName ??= LongName;
        if (string.IsNullOrWhiteSpace(localPath) || NetworkPath.Is(localPath) || !System.IO.Path.IsPathFullyQualified(localPath))
        {
            return new Resolution(localPath ?? "", "", [], [], false);
        }

        var root = System.IO.Path.GetPathRoot(localPath)!;
        var parts = Components(localPath[root.Length..]);
        var unsure = new List<int>();
        var changed = false;
        var hops = 0;
        var steps = 0;
        var current = root;
        var i = 0;
        // Where the walk stopped, and whether for a component it could not read (not one that is missing).
        var stop = -1;
        var unreadable = false;
        while (i < parts.Count)
        {
            if (++steps > MaxSteps)
            {
                stop = i;
                unreadable = true;
                break;
            }

            var candidate = System.IO.Path.Join(current, parts[i]);
            if (!Exists(candidate, out var readable, out var attributes))
            {
                // A short name the walk cannot place could be .claude: unreadable here (the pass after
                // the walk marks it), or missing when its first letters start a guard name (a shell
                // command may create .claude, then write through CLAUDE~1 before the guard sees the
                // folder), or, where a short name is never visible (off Windows, a Windows host's
                // folder through a mapping), when an entry of the folder could own it.
                stop = i;
                unreadable = !readable;
                if (readable && IsShortName(parts[i]) && (GuardLike(parts[i]) || !OperatingSystem.IsWindows() && MightOwn(current, parts[i])))
                {
                    unsure.Add(i);
                }

                break;
            }

            if (IsShortName(parts[i]))
            {
                // Windows resolves a short name in any call; only its long name says what it is. A
                // stream suffix or trailing dots and spaces name the same entry but stop the expansion
                // (GetLongPathNameW gives MCP~1.JSO::$DATA back as it is): the bare name is expanded,
                // and the walk goes on with the long name, the suffix dropped, as Spell drops it.
                var bare = ShortStem(parts[i]);
                var expanded = longName(System.IO.Path.Join(current, bare));
                if (expanded is null)
                {
                    unsure.Add(i);
                    stop = i + 1;
                    break;
                }

                var name = System.IO.Path.GetFileName(expanded.TrimEnd('\\', '/'));
                if (!string.Equals(name, parts[i], StringComparison.Ordinal))
                {
                    parts[i] = name;
                    candidate = System.IO.Path.Join(current, name);
                    changed = true;
                }
            }

            // Only a reparse point can be a link: its target is read, nothing else is.
            if ((attributes & FileAttributes.ReparsePoint) == 0)
            {
                current = candidate;
                i++;
                continue;
            }

            string? target;
            try
            {
                target = new FileInfo(candidate).LinkTarget;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
            {
                stop = i;
                unreadable = true;
                break;
            }

            if (target is null)
            {
                current = candidate;
                i++;
                continue;
            }

            if (++hops > MaxHops)
            {
                unsure.Add(i);
                stop = i + 1;
                break;
            }

            // A junction may be stored with the NT prefix before its drive: the same local folder.
            target = Ps.Replace(target, @"^(?:\\\?\?\\|\\\\\?\\)(?=[A-Za-z]:\\)", "");
            var rest = parts.Skip(i + 1).ToList();
            changed = true;
            if (NetworkPath.Is(target))
            {
                // Never followed onto the network or a device: the rest as written after it.
                return new Resolution(System.IO.Path.Join([target, .. rest]), "", [target, .. rest], [], true);
            }

            string full;
            try
            {
                full = System.IO.Path.GetFullPath(System.IO.Path.IsPathFullyQualified(target) ? target : System.IO.Path.Combine(current, target));
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException)
            {
                stop = i;
                unreadable = true;
                break;
            }

            if (NetworkPath.Is(full))
            {
                return new Resolution(System.IO.Path.Join([full, .. rest]), "", [full, .. rest], [], true);
            }

            // The target's own folders may be links too: the walk starts again from its root.
            root = System.IO.Path.GetPathRoot(full)!;
            parts = [.. Components(full[root.Length..]), .. rest];
            current = root;
            i = 0;
        }

        // A short name after the walk stopped was not expanded: it might be .claude, .git or .agentic.
        // The component the walk stopped at is one only when the walk could not read it (unreadable,
        // not expanded, a hop or step limit): a missing short name in a readable folder names nothing
        // (above); one after a missing folder stays unsure (a false ask accepted, the same on every platform).
        if (stop >= 0)
        {
            for (var k = unreadable || unsure.Count > 0 ? stop : stop + 1; k < parts.Count; k++)
            {
                if (IsShortName(parts[k]) && !unsure.Contains(k))
                {
                    unsure.Add(k);
                }
            }
        }

        var path = changed ? root + string.Join(root.Contains('\\') ? '\\' : '/', parts) : localPath;
        return new Resolution(path, root, parts, unsure, changed);
    }

    // The long form of an existing path: GetLongPathNameW on Windows (null when it fails), the path itself elsewhere.
    private static string? LongName(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return path;
        }

        // A first call sized for most paths; a longer one returns the size it needs (with its NUL).
        var buffer = new char[path.Length + 260];
        var length = GetLongPathName(path, buffer, (uint)buffer.Length);
        if (length >= buffer.Length && length <= 32768)
        {
            buffer = new char[length];
            length = GetLongPathName(path, buffer, (uint)buffer.Length);
        }

        return length == 0 || length >= buffer.Length ? null : new string(buffer, 0, (int)length);
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetLongPathNameW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial uint GetLongPathName(string shortPath, [Out] char[] longPath, uint length);

    /// <summary>
    /// What a short name the guard cannot expand might be: a guard folder, a guard file, or a folder
    /// on the way to one (the names the guard's patterns hold whose long form needs a short name).
    /// </summary>
    internal static readonly string[] UnsureNames =
    [
        ".claude", ".git", ".agentic", ".claude.json", ".mcp.json", ".gitconfig",
        "settings.json", "settings.local.json", "launch.json", "config", "hooks", "agents", "skills", "commands",
        "plugins", "plugin.json", "marketplace.json", "known_marketplaces.json", "installed_plugins.json",
        "project.json", "autonomy-policy.json", "apdlc-core", "terroir-core", "ProgramData", "Program Files", "Application Support",
    ];

    // Short-shaped components read together; past them every one is read as .claude (always a guard path).
    private const int MaxReadComponents = 2;

    /// <summary>
    /// A path the guard cannot read, with its components of the short-name shape read as each of
    /// <see cref="UnsureNames"/> (each alone and together): the paths it might be.
    /// </summary>
    internal static IEnumerable<string> ShortNameReadings(string spelled)
    {
        var sep = spelled.Contains('\\') ? "\\" : "/";
        var parts = spelled.Split('\\', '/');
        return Readings(parts, Enumerable.Range(0, parts.Length).Where(k => IsShortName(parts[k])).ToList(), sep);
    }

    /// <summary>The walk's path with its unsure components read as <see cref="UnsureNames"/>.</summary>
    internal static IEnumerable<string> UnsureReadings(Resolution walk)
    {
        var sep = walk.Root.Contains('\\') ? "\\" : "/";
        return Readings(walk.Parts.ToArray(), walk.Unsure, sep).Select(p => walk.Root + p);
    }

    private static IEnumerable<string> Readings(string[] parts, IReadOnlyList<int> shorts, string sep)
    {
        if (shorts.Count > MaxReadComponents)
        {
            yield return string.Join(sep, parts.Select((p, j) => shorts.Contains(j) ? ".claude" : p));
            yield break;
        }

        // Every assignment of a name (or the component as written) to each short component.
        var choices = shorts.Select(k => UnsureNames.Prepend(parts[k]).ToArray()).ToList();
        var index = new int[shorts.Count];
        while (true)
        {
            var read = (string[])parts.Clone();
            for (var c = 0; c < shorts.Count; c++)
            {
                read[shorts[c]] = choices[c][index[c]];
            }

            if (index.Any(x => x > 0))
            {
                yield return string.Join(sep, read);
            }

            var d = 0;
            while (d < index.Length && ++index[d] == choices[d].Length)
            {
                index[d++] = 0;
            }

            if (d == index.Length)
            {
                yield break;
            }
        }
    }

    // Whether a short name could stand for a guard name: its first two letters start one (dots and
    // spaces left out, as Windows forms a short name; a hashed short name keeps the first two).
    private static bool GuardLike(string shortName) =>
        GuardPrefixes.Contains(StemPrefix(shortName));

    private static readonly HashSet<string> GuardPrefixes = UnsureNames.Select(n => StemPrefix(n.Replace(".", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal))).ToHashSet(StringComparer.Ordinal);

    private static string StemPrefix(string name)
    {
        var stem = name.Split('~')[0].ToUpperInvariant();
        return stem[..Math.Min(2, stem.Length)];
    }

    // Off Windows: whether an entry of a readable folder could own the short name (its first two
    // letters, dots and spaces left out, start the entry's name the same way). Unreadable: it could.
    private static bool MightOwn(string folder, string shortName)
    {
        var stem = shortName.Split('~')[0].ToUpperInvariant();
        var prefix = stem[..Math.Min(2, stem.Length)];
        try
        {
            var seen = 0;
            foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
            {
                if (++seen > 4096)
                {
                    return true;
                }

                var name = System.IO.Path.GetFileName(entry).Replace(".", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant();
                if (name.StartsWith(prefix, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return true;
        }
    }

    /// <summary>
    /// A word as <paramref name="shell"/> (bash, powershell or cmd) joins it: quotes taken out
    /// (.cl''aude, .cl"au"de) and escapes read (bash .cl\aude, PowerShell .cl`aude, cmd .cl^aude).
    /// The caller judges both the word and this spelling.
    /// </summary>
    internal static string Joined(string word, string shell)
    {
        if (word.IndexOfAny(['\'', '"', '\\', '`', '^']) < 0)
        {
            return word;
        }

        if (shell == "cmd")
        {
            // cmd: quotes group, a caret escapes the next character.
            return Regex.Replace(word.Replace("\"", "", StringComparison.Ordinal), @"\^(.)", "$1");
        }

        var bash = shell != "powershell";
        var escape = bash ? '\\' : '`';
        var joined = new System.Text.StringBuilder(word.Length);
        var quote = '\0';
        for (var i = 0; i < word.Length; i++)
        {
            var c = word[i];
            if (quote == '\'')
            {
                if (c != '\'')
                {
                    joined.Append(c);
                }
                else if (!bash && i + 1 < word.Length && word[i + 1] == '\'')
                {
                    // PowerShell doubles a quote inside single quotes.
                    joined.Append('\'');
                    i++;
                }
                else
                {
                    quote = '\0';
                }
            }
            else if (c == escape && i + 1 < word.Length)
            {
                var next = word[i + 1];
                // Bash in double quotes keeps a backslash before an ordinary character; PowerShell keeps an
                // escape letter (`t is a tab) as written.
                if (bash ? quote == '"' && next is not ('"' or '\\' or '$' or '`') : next is '0' or 'a' or 'b' or 'e' or 'f' or 'n' or 'r' or 't' or 'v' or 'u')
                {
                    joined.Append(c);
                }

                joined.Append(next);
                i++;
            }
            else if (c is '\'' or '"' && (quote == '\0' || quote == c))
            {
                quote = quote == '\0' ? c : '\0';
            }
            else
            {
                joined.Append(c);
            }
        }

        return joined.ToString();
    }

    // The components of a path after its root, empty ones and "." left out.
    private static List<string> Components(string rest) =>
        rest.Split('\\', '/').Where(p => p is not ("" or ".")).ToList();

    // The 8.3 short-name shape: up to six characters, a tilde and a number, eight in all, then an
    // extension of up to three (CLAUDE~1, SOMEON~2.JSO, SE1A2B~1.JSO). A backup name (x.~1~) is not one.
    // Windows strips trailing dots and spaces and reads a ::stream after the name, so they are left out first.
    private static bool IsShortName(string component)
    {
        var name = ShortStem(component);
        return Ps.Match(name, @"^[^\s.~\\/""*?<>|:]{1,6}~\d{1,6}(\.[^\s.~\\/""*?<>|:]{1,3})?$") && name.Split('.')[0].Length <= 8;
    }

    // A component without what Windows reads past its name: a :stream suffix, trailing dots and spaces.
    private static string ShortStem(string component)
    {
        var colon = component.IndexOf(':', StringComparison.Ordinal);
        return (colon < 0 ? component : component[..colon]).TrimEnd('.', ' ');
    }

    // Whether a path's own entry exists (a link is not followed), with its attributes; readable is false when it could not be read.
    private static bool Exists(string path, out bool readable, out FileAttributes attributes)
    {
        readable = true;
        attributes = 0;
        try
        {
            attributes = File.GetAttributes(path);
            return true;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            readable = false;
            return false;
        }
    }

    // The profile as a session writes it, before the rest of a path.
    private const string ProfilePrefix = @"(?i)^(~|\$HOME|\$\{HOME\}|%USERPROFILE%|\$env:USERPROFILE|%HOMEDRIVE%%HOMEPATH%)(?=$|[\\/])";

    // A value the guard cannot read before it runs: a variable, a substitution, an escape.
    private const string Variable = @"\$|%\w+%|`";

    // A guard folder anywhere in the path, or a guard file at its end.
    private const string GuardComponent = @"(?i)(^|[\\/])(\.claude|\.agentic|\.git)([\\/]|$)";
    private const string GuardLeaf = @"(?i)(^|[\\/])(\.mcp\.json|\.claude\.json|\.gitconfig)$";

    // A drive root, the folder of profiles, a profile.
    private const string AboveGuards = @"(?i)^([A-Za-z]:[\\/]?|[\\/]|[A-Za-z]:[\\/]Users([\\/][^\\/]+)?|/(home|Users)(/[^/]+)?|/root)$";

    // A folder that holds one of these is above a guard path.
    private static readonly string[] GuardEntries = [".claude", ".agentic", ".git", ".mcp.json", ".claude.json", ".gitconfig"];

    /// <summary>
    /// True when a link onto <paramref name="path"/> could change a guard file: it is a guard path, lies
    /// in one, or is a folder above one (a drive root, the folder of profiles, a profile, a readable
    /// folder holding .claude, .agentic, .git, .mcp.json, .claude.json or .gitconfig), or it is held in a
    /// variable. A rooted path is read directly.
    /// </summary>
    public static bool IsGuardOrAbove(string path) => IsGuardOrAbove(path, null, p => HostPath.IsRooted(p) ? p : null, null, null);

    /// <summary>
    /// <see cref="IsGuardOrAbove(string)"/> as the rule asks it: <paramref name="target"/> relative to
    /// <paramref name="cwd"/>, read through <paramref name="toLocal"/> (null: not readable, so it passes
    /// unless its spelling says otherwise), with the Project root and the rule's own guard patterns.
    /// </summary>
    internal static bool IsGuardOrAbove(string target, string? cwd, Func<string, string?>? toLocal, string? projectRoot, Func<string, bool>? isGuardPath)
    {
        var t = target.Trim().Trim('"', '\'');
        if (t == "")
        {
            return false;
        }

        var profile = Ps.Matches(t, ProfilePrefix);
        var rest = profile.Success ? t[profile.Length..] : t;
        if (Ps.CMatch(rest, Variable))
        {
            return true;
        }

        if (profile.Success && rest.Trim('\\', '/') == "")
        {
            return true;
        }

        // A network or device path, as written, is never opened (R1): a link onto one cannot be judged.
        if (NetworkPath.Is(t))
        {
            return true;
        }

        var spelled = Spell(t, profile.Success ? null : cwd);
        bool Guarded(string p) =>
            Ps.Match(p, GuardComponent) || Ps.Match(p, GuardLeaf) || Ps.Match(p, AboveGuards) || (isGuardPath?.Invoke(p) ?? false) ||
            (projectRoot is not null && HostPath.Relative(projectRoot, p) is not null);
        if (Guarded(spelled))
        {
            return true;
        }

        // The profile's own folders cannot be read: the guard does not know where the profile is. A
        // short name there cannot be expanded: it might be a guard folder.
        if (profile.Success || toLocal?.Invoke(spelled) is not { } local)
        {
            return ShortNameReadings(spelled).Any(Guarded);
        }

        // A network or device path is never opened (R1): a link onto one cannot be judged.
        if (NetworkPath.Is(local))
        {
            return true;
        }

        var walk = Walk(local);
        var resolved = walk.Path;
        if (NetworkPath.Is(resolved) || UnsureReadings(walk).Any(r => Guarded(Spell(r, null))))
        {
            return true;
        }

        // A folder the walk could not read (a cycle, a long chain) is not read further.
        if (walk.Unsure.Count > 0)
        {
            return false;
        }

        if (walk.Changed && Guarded(Spell(resolved, null)))
        {
            return true;
        }

        try
        {
            return Directory.Exists(resolved) && GuardEntries.Any(n => File.Exists(System.IO.Path.Join(resolved, n)) || Directory.Exists(System.IO.Path.Join(resolved, n)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}

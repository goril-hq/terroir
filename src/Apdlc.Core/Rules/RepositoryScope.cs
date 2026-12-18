using System.Text.RegularExpressions;
using Apdlc.Core.Hooks;
using Apdlc.Core.Platform;
using Apdlc.Core.Projects;
using Apdlc.Core.Shell;

namespace Apdlc.Core.Rules;

/// <summary>
/// The authorized repositories (B01, POL-05) and the repositories a command writes to: a push (its
/// remote read from the repository's own git config, a worktree's included), and gh, glab or az
/// repos writes (their <c>-R</c>/<c>--repo</c>/<c>--repository</c>, or the checkout's remote). A
/// write to a repository outside the list, or to a read-only one, is R13 (FORBIDDEN). A target that
/// cannot be told (several remotes and none named, a <c>cd</c> or <c>git -C</c> before it, a config
/// that rewrites URLs or includes another file) is not outside, but it is not inside either: a row at
/// AUTONOMOUS does not pass it. Only the repository's own config is read: a URL rewrite in the user's
/// global config is not seen (git itself is never run from a hook, ADR 0011).
/// </summary>
public static class RepositoryScope
{
    /// <summary>
    /// A write's target: a normalised URL, or a path suffix (<c>owner/name</c>); both null when it
    /// cannot be told. A partial target (an Azure DevOps repository name whose organization or
    /// project is not known, <paramref name="Prefix"/> holding the organization when it is) can be
    /// proven outside the list, never inside it.
    /// </summary>
    public sealed record Target(string? Url, string? Suffix, string? Prefix = null, bool Partial = false)
    {
        public bool Known => Url is not null || Suffix is not null;

        public override string ToString() => Url ?? Suffix ?? "an unknown repository";
    }

    private static readonly Target Unknown = new(null, null);

    public static bool Configured(HookContext context) => context.Project is { } p && p.Config.Repositories.Count > 0;

    /// <summary>The reason a command writes outside the authorized repositories, or null (also with no list).</summary>
    public static string? OutsideReason(HookContext context, string command, string shell, Func<string, bool> isWrite)
    {
        if (!Configured(context))
        {
            return null;
        }

        var repos = context.Project!.Config.Repositories;
        // A listed repository whose URL is not recorded could be any target the list does not match:
        // such a target cannot be proven outside.
        var unrecorded = repos.Any(r => !r.UrlRecorded);
        foreach (var t in Targets(context, command, shell, isWrite).Where(t => t.Known && !Matches(repos, t, writable: true)))
        {
            if (unrecorded && !Matches(repos, t, writable: false))
            {
                continue;
            }

            var why = Matches(repos, t, writable: false) ? "is read-only for this Project" : "is not among this Project's authorized repositories";
            return $"a write to {t}, which {why} (B01, POL-05). Acting outside the authorized repositories is FORBIDDEN (row R13): " +
                "there is no route for it here, the approval marker included. The user does it, or adds the repository to .agentic/project.json.";
        }

        return null;
    }

    /// <summary>True when a list exists and every repository the command writes to is known and authorized.</summary>
    public static bool AllInside(HookContext context, string command, string shell, Func<string, bool> isWrite) =>
        Configured(context) &&
        Targets(context, command, shell, isWrite).All(t => t.Known && !t.Partial && Matches(context.Project!.Config.Repositories, t, writable: true));

    /// <summary>An MCP call's repository (its name or id) is an authorized, writable repository.</summary>
    public static bool McpInside(HookContext context, string repository) =>
        Configured(context) && repository != "" &&
        context.Project!.Config.Repositories.Any(r => r.Writable &&
            (Ps.Eq(r.Name, repository) || (r.Url is { } u && Normalise(u).EndsWith("/_git/" + repository.ToLowerInvariant(), StringComparison.Ordinal))));

    /// <summary>
    /// A remote URL in one form: lower case, no scheme, user, port, trailing slash or <c>.git</c>; the
    /// SSH and visualstudio.com forms of Azure DevOps as <c>dev.azure.com/org/project/_git/repo</c>.
    /// </summary>
    public static string Normalise(string url)
    {
        var s = url.Trim().ToLowerInvariant().Replace('\\', '/');
        var scp = Regex.Match(s, @"^(?:[^@/]+@)?([^:/]+):(?!//)(.+)$");
        if (!s.Contains("://", StringComparison.Ordinal) && scp.Success && scp.Groups[1].Value.Length > 1)
        {
            s = scp.Groups[1].Value + "/" + scp.Groups[2].Value;
        }
        else
        {
            s = Regex.Replace(s, @"^[a-z][a-z0-9+.-]*://", "");
            s = Regex.Replace(s, @"^[^/@]+@", "");
        }

        s = Regex.Replace(s, @"^([^/:]+):\d+/", "$1/");
        s = s.TrimEnd('/');
        if (s.EndsWith(".git", StringComparison.Ordinal))
        {
            s = s[..^4];
        }

        s = Regex.Replace(s, @"^(?:ssh\.dev\.azure\.com|vs-ssh\.visualstudio\.com)/v3/([^/]+)/([^/]+)/([^/]+)$", "dev.azure.com/$1/$2/_git/$3");
        s = Regex.Replace(s, @"^([^/.]+)\.visualstudio\.com/(?:defaultcollection/)?", "dev.azure.com/$1/");
        return s;
    }

    private static bool Matches(IReadOnlyList<AuthorizedRepository> repos, Target t, bool writable) =>
        repos.Any(r => (!writable || r.Writable) && r.Url is { } u && Hit(Normalise(u), t));

    private static bool Hit(string url, Target t) =>
        t.Url is not null ? url == t.Url
            : url.EndsWith("/" + t.Suffix, StringComparison.Ordinal) && (t.Prefix is null || url.StartsWith(t.Prefix, StringComparison.Ordinal));

    // ---- the targets of a command ----

    private const string Forge =
        @"(?i)(?<![\w.-])(?<cli>gh|glab)(?:\.exe)?\s+[a-z][\w-]*\b[^;&|\r\n]*|(?<![\w.-])(?<cli>az)(?:\.cmd)?\s+repos\b[^;&|\r\n]*";

    /// <summary>The target of every repository write in the command; <see cref="Unknown"/> where it cannot be told.</summary>
    public static List<Target> Targets(HookContext context, string command, string shell, Func<string, bool> isWrite)
    {
        var targets = new List<Target>();
        // Remotes are read only when needed, and never when the command moves before it acts.
        var moves = Ps.Match(command, @"(?i)(^|[\s;&|(])(cd|pushd|chdir|Set-Location|sl)\s") ||
                    Ps.Match(command, @"(?i)\bgit(\.exe)?\s+(-\S+\s+)*(-C|--git-dir|--work-tree)\b");
        Dictionary<string, List<string>>? remotes = null;
        var read = false;
        Dictionary<string, List<string>>? Remotes()
        {
            if (!read)
            {
                read = true;
                remotes = moves ? null : ReadRemotes(context);
            }

            return remotes;
        }

        IEnumerable<Target> OfRemote(string? name)
        {
            var r = Remotes();
            if (r is null)
            {
                return [Unknown];
            }

            if (name is null)
            {
                return r.Count == 1 ? r.Values.First().Select(u => new Target(Normalise(u), null)) : [Unknown];
            }

            return r.TryGetValue(name, out var urls) ? urls.Select(u => new Target(Normalise(u), null)) : [Unknown];
        }

        foreach (var call in GitCallAnalysis.Calls(command, shell).Where(c => !c.Foreign && c.Verb == "push"))
        {
            var remote = PushRemote(call.Args);
            targets.AddRange(remote == NotARemote ? [Unknown]
                : remote is not null && IsUrl(remote) ? [new Target(Normalise(remote), null)]
                : OfRemote(remote));
        }

        foreach (Match m in Ps.Rx(Forge, true).Matches(command))
        {
            if (!isWrite(m.Value))
            {
                continue;
            }

            var cli = m.Groups["cli"].Value.ToLowerInvariant();
            if (cli == "az")
            {
                targets.AddRange(AzTargets(m.Value, shell, OfRemote));
                continue;
            }

            var repo = Ps.Matches(m.Value, @"\s(?:-R|--repo)(?:=|\s+)['""]?([^\s'""]+)");
            var api = Ps.Matches(m.Value, @"\brepos/([\w.-]+/[\w.-]+)");
            if (repo.Success)
            {
                var v = repo.Groups[1].Value;
                targets.Add(IsUrl(v) ? new Target(Normalise(v), null)
                    : v.Count(ch => ch == '/') >= 2 && cli == "gh" ? new Target(Normalise("https://" + v), null)
                    : new Target(null, v.ToLowerInvariant().TrimEnd('/')));
            }
            else if (api.Success)
            {
                targets.Add(new Target(null, api.Groups[1].Value.ToLowerInvariant()));
            }
            else
            {
                targets.AddRange(OfRemote(null));
            }
        }

        return targets;
    }

    private const string AzureRepoUrl = @"^(dev\.azure\.com/[^/]+)/([^/]+)/_git/([^/]+)$";

    // An az repos call's repository, read word by word as az resolves it: --org (--organization),
    // --project (-p) and --repository (-r); what is not given comes from the checkout's remote when
    // az would detect it (--detect is on by default, and the remote is in the same organization).
    // A value az takes from its own defaults, or one held in a variable, cannot be told.
    private static IEnumerable<Target> AzTargets(string call, string shell, Func<string?, IEnumerable<Target>> ofRemote)
    {
        var words = HttpCallAnalysis.SplitCallWords(call, shell != "powershell");
        string? org = null, project = null, repo = null;
        var detect = true;
        for (var i = 0; i < words.Count; i++)
        {
            var w = words[i];
            var eq = w.StartsWith("--", StringComparison.Ordinal) ? w.IndexOf('=', StringComparison.Ordinal) : -1;
            var key = (eq > 0 ? w[..eq] : w).ToLowerInvariant() switch
            {
                "--org" or "--organization" => "org",
                "--project" or "-p" => "project",
                "--repository" or "-r" => "repo",
                "--detect" => "detect",
                _ => "",
            };
            if (key == "")
            {
                continue;
            }

            string raw;
            if (eq > 0)
            {
                raw = w[(eq + 1)..];
            }
            else if (i + 1 < words.Count)
            {
                raw = words[++i];
            }
            else
            {
                return [Unknown];
            }

            if (raw.Contains('$', StringComparison.Ordinal) || raw.Contains('`', StringComparison.Ordinal))
            {
                return [Unknown];
            }

            var value = Ps.Unquote(raw);
            switch (key)
            {
                case "org":
                    org = value;
                    break;
                case "project":
                    project = value;
                    break;
                case "repo":
                    repo = value;
                    break;
                default:
                    detect = !Ps.In(value, ["false", "f", "no", "n", "0", "off"]);
                    break;
            }
        }

        string? orgPath = null;
        if (org is not null)
        {
            orgPath = Regex.Replace(Normalise(org), @"^([^/.]+)\.visualstudio\.com(?:/defaultcollection)?$", "dev.azure.com/$1");
            if (!Regex.IsMatch(orgPath, @"^dev\.azure\.com/[^/]+$"))
            {
                return [Unknown];
            }
        }

        // The remote az would detect: the checkout's one remote, on Azure DevOps.
        string? remoteOrg = null, remoteProject = null, remoteUrl = null;
        if (detect && ofRemote(null).ToList() is [{ Url: { } only }] && Regex.Match(only, AzureRepoUrl) is { Success: true } rm)
        {
            (remoteUrl, remoteOrg, remoteProject) = (only, rm.Groups[1].Value, rm.Groups[2].Value);
        }

        var o = orgPath ?? remoteOrg;
        var p = project is not null ? Segment(project) : o is not null && o == remoteOrg ? remoteProject : null;
        if (repo is null)
        {
            if (org is null && project is null)
            {
                return detect ? ofRemote(null) : [Unknown];
            }

            return o is not null && o == remoteOrg && p == remoteProject ? [new Target(remoteUrl, null)] : [Unknown];
        }

        return o is not null && p is not null
            ? [new Target($"{o}/{p}/_git/{Segment(repo)}", null)]
            : [new Target(null, "_git/" + Segment(repo), o is null ? null : o + "/", Partial: true)];
    }

    // A project or repository name as it appears in a normalised URL.
    private static string Segment(string name) => name.Trim().ToLowerInvariant().Replace(" ", "%20", StringComparison.Ordinal);

    private static bool IsUrl(string s) => s.Contains("://", StringComparison.Ordinal) || Regex.IsMatch(s, @"^[^@/\s]+@[^:/\s]+:") ||
        Regex.IsMatch(s, @"^[^/\s:]{2,}:[^\\]") && s.Contains('/', StringComparison.Ordinal);

    // A word that holds a blank, a substitution or a quote inside it names no remote anyone can read.
    private const string NotARemote = "\0";

    // The remote a push names: its first word that is not an option (or --repo's value).
    private static string? PushRemote(IReadOnlyList<string> args)
    {
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if (Regex.IsMatch(Ps.Unquote(a), @"[\s$`()'""]"))
            {
                return a.StartsWith('-') ? null : NotARemote;
            }

            if (a.StartsWith("--repo=", StringComparison.Ordinal))
            {
                return a[7..];
            }

            if (a == "--repo" && i + 1 < args.Count)
            {
                return args[i + 1];
            }

            if (a is "-o" or "--push-option" or "--receive-pack" or "--exec")
            {
                i++;
                continue;
            }

            if (!a.StartsWith('-'))
            {
                return Ps.Unquote(a);
            }
        }

        return null;
    }

    // The checkout's remotes, name to push URLs (pushurl over url), from its own config; null when it
    // cannot be read, or when the config rewrites URLs or includes another file.
    private static Dictionary<string, List<string>>? ReadRemotes(HookContext context)
    {
        try
        {
            var cwd = context.Payload.Cwd;
            var top = CommitMessageRule.RepositoryTop(context, HostPath.Normalise(cwd, cwd));
            if (top is null || context.Paths.Resolve(HostPath.Join(top, ".git"), null) is not { } git)
            {
                return null;
            }

            string? config;
            if (Directory.Exists(git))
            {
                config = Path.Combine(git, "config");
            }
            else if (File.Exists(git) && Regex.Match(File.ReadAllText(git), @"(?m)^gitdir:\s*(.+?)\s*$") is { Success: true } g)
            {
                // The gitdir and the commondir are file content: a network or device path in either
                // is never opened (the remotes are then unknown), and both go through the resolver.
                var gitdir = NetworkPath.Is(g.Groups[1].Value) ? null : HostPath.Normalise(g.Groups[1].Value, top);
                var local = gitdir is null ? null : context.Paths.Resolve(gitdir, null);
                if (local is null)
                {
                    return null;
                }

                var common = Path.Combine(local, "commondir");
                if (File.Exists(common))
                {
                    var text = File.ReadAllText(common).Trim();
                    var commonHost = NetworkPath.Is(text) ? null : HostPath.Normalise(text, gitdir);
                    if (commonHost is null || context.Paths.Resolve(commonHost, null) is not { } commonLocal)
                    {
                        return null;
                    }

                    config = Path.Combine(commonLocal, "config");
                }
                else
                {
                    config = Path.Combine(local, "config");
                }
            }
            else
            {
                return null;
            }

            return File.Exists(config) ? ParseRemotes(File.ReadAllText(config)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static Dictionary<string, List<string>>? ParseRemotes(string config)
    {
        var urls = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var pushUrls = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        string? remote = null;
        foreach (var raw in config.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith('['))
            {
                if (Regex.IsMatch(line, @"(?i)^\[\s*include(if)?\b"))
                {
                    return null;
                }

                var m = Regex.Match(line, @"(?i)^\[\s*remote\s+""([^""]+)""\s*\]");
                remote = m.Success ? m.Groups[1].Value : null;
                continue;
            }

            var kv = Regex.Match(line, @"^([\w.-]+)\s*=\s*(.*)$");
            if (!kv.Success)
            {
                continue;
            }

            var key = kv.Groups[1].Value.ToLowerInvariant();
            if (key is "insteadof" or "pushinsteadof")
            {
                return null;
            }

            if (remote is not null && key is "url" or "pushurl")
            {
                var map = key == "url" ? urls : pushUrls;
                (map.TryGetValue(remote, out var l) ? l : map[remote] = []).Add(Ps.Unquote(kv.Groups[2].Value.Trim()));
            }
        }

        foreach (var (name, list) in pushUrls)
        {
            urls[name] = list;
        }

        return urls;
    }
}

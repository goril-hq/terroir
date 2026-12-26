using System.Text.RegularExpressions;
using Terroir.Core.Shell;

namespace Terroir.Core.Projects;

/// <summary>What a shell command does, as far as claims care, and which resource it writes to.</summary>
public sealed record ShellWrite(Launch? Launch, bool Test, bool Build, bool GitMut, string? Resource, bool SharedBulkStage);

/// <summary>
/// A claim held by a session on a resource. <paramref name="InLegacy"/>: the Project's own claims folder
/// (<c>legacy_claims_dir</c>) held the same session's claim when this one was recorded, so a release
/// made in that folder, which the service never sees, ends it (core.claims).
/// </summary>
public sealed record Claim(string Resource, string Session, DateTimeOffset Since, DateTimeOffset Last, string Detail, bool InLegacy = false);

/// <summary>
/// The shell and path analysis behind core.claims, ported by parity from the first Project's
/// parallel-session guard (2026-11-28), with everything specific to that Project moved to its
/// configuration: resource mappings, its own tools, its launches, its shared repositories.
/// </summary>
public static class ClaimsAnalysis
{
    private const string LeadingCd = @"(?i)(?:^|[;&|]\s*)(?:cd|Set-Location|pushd)\s+(?:/d\s+)?(""[^""]+""|'[^']+'|[^\s;&|]+)";
    private const string GitMutation =
        @"(?i)\bgit\s+(?:-C\s+(""[^""]+""|'[^']+'|\S+)\s+)?(switch|checkout|commit|merge(?!-base)|rebase|reset|stash(?!\s+(list|show))|cherry-pick|revert|am|apply|pull|clean|restore|rm|mv|add|worktree\s+(?:add|remove|move))\b";
    private const string CommandBody = @"(?:-Command|-c|eval|iex|Invoke-Expression)\s+";

    /// <summary>The command with the text it only carries, never runs, taken out (Remove-ProseText).</summary>
    public static string RemoveProseText(string cmd)
    {
        var s = Ps.RxReplace(cmd, @"(?ms)<<-?[ \t]*(['""]?)([A-Za-z_]\w*)\1([^\r\n]*)\r?\n.*?(?:^[ \t]*\2[ \t]*\r?$|\z)", "<<$2$3");
        s = Ps.RxReplace(s, @"(?s)@(['""])\r?\n.*?\r?\n\1@", "''");
        s = Ps.RxReplace(s, @"(?i)(\b(?:echo|printf|Write-Host|Write-Output)\b(?:\s+-\w+)*|(?:^|\s)(?:-m|--message)(?:\s+|=))\s*(""(?:[^""\\]|\\.)*""|'[^']*')", "$1 ''");
        return s;
    }

    /// <summary>The resource a host path belongs to, with the mapping that gave it; nulls when none.</summary>
    public static (string? Resource, ResourceMapping? Mapping) ResourceOf(ClaimsConfig c, string? fullHostPath, string root)
    {
        var rel = HostPath.Relative(fullHostPath, root);
        if (rel is null)
        {
            return (null, null);
        }

        foreach (var m in c.Resources)
        {
            var (matched, resource) = m.Apply(rel);
            if (matched)
            {
                return (resource, m);
            }
        }

        return (null, null);
    }

    private static string EffectiveCwd(string scan, string cwd)
    {
        var cd = Ps.RxMatch(scan, LeadingCd);
        return cd.Success ? HostPath.Normalise(cd.Groups[1].Value, cwd) ?? cwd : cwd;
    }

    private static bool InShared(ClaimsConfig c, string? target, string root) =>
        target is not null && c.SharedRepositories.Any(r =>
        {
            var rel = HostPath.Relative(target, root);
            return rel is not null && (string.Equals(rel, r, StringComparison.OrdinalIgnoreCase) || rel.StartsWith(r.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase));
        });

    /// <summary>Get-ShellWrite.</summary>
    public static ShellWrite Analyse(ClaimsConfig c, string root, string command, string cwd)
    {
        var scan = RemoveProseText(command);
        var effCwd = EffectiveCwd(scan, cwd);
        var launch = c.Launches.FirstOrDefault(l => l.Match.IsMatch(scan));
        var gitMut = Ps.RxMatch(scan, GitMutation);
        var isTest = Ps.Match(scan, @"(?i)(\bdotnet\s+test\b|\bvstest\.console)");
        var isBuild = Ps.Match(scan, @"(?i)(\bdotnet\s+(build|restore|clean|msbuild)\b|\bmsbuild(\.exe)?\b)");

        // The Project's own tools that write to one checkout, decided before anything else.
        foreach (var w in c.WriteCommands.Where(w => w.Kind == "tool"))
        {
            if (w.Match.IsMatch(scan))
            {
                return new ShellWrite(launch, isTest, isBuild, true, CommandResource(w, scan), false);
            }
        }

        var projectTest = c.WriteCommands.FirstOrDefault(w => w.Kind != "tool" && w.Match.IsMatch(scan));
        isTest |= projectTest?.Kind == "test";
        isBuild |= projectTest?.Kind == "build";
        if (!(isTest || isBuild || gitMut.Success || projectTest is not null))
        {
            return new ShellWrite(launch, false, false, false, null, false);
        }

        if (gitMut.Success && Ps.Match(gitMut.Groups[2].Value, "^(?i)worktree"))
        {
            foreach (var m in c.WorktreeResources)
            {
                var (matched, resource) = m.Apply(scan);
                if (matched)
                {
                    return new ShellWrite(launch, isTest, isBuild, true, resource, false);
                }
            }
        }

        if (projectTest is not null)
        {
            return new ShellWrite(launch, isTest, isBuild, gitMut.Success, CommandResource(projectTest, scan), false);
        }

        string? target = gitMut.Success && gitMut.Groups[1].Success ? HostPath.Normalise(gitMut.Groups[1].Value, effCwd) : null;
        string? res;
        if (target is not null)
        {
            res = ResourceOf(c, target, root).Resource;
        }
        else
        {
            var found = false;
            res = null;
            foreach (var m in c.TextResources)
            {
                var (matched, resource) = m.Apply(scan);
                if (matched)
                {
                    res = resource;
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                res = ResourceOf(c, effCwd, root).Resource;
            }

            target = effCwd;
        }

        var bulk = InShared(c, target, root) &&
                   (Ps.Match(scan, @"(?i)\bgit\b[^\r\n;&|]*\badd\s+(-A\b|--all\b|-u\b|\.(\s|$)|\*)") ||
                    Ps.Match(scan, @"(?i)\bgit\b[^\r\n;&|]*\bcommit\b[^\r\n;&|]*\s-(a|am)\b"));
        return new ShellWrite(launch, isTest, isBuild, gitMut.Success, res, bulk);
    }

    private static string? CommandResource(WriteCommand w, string scan)
    {
        var source = w.ResourceMatch ?? w.Match;
        var (matched, resource) = new ResourceMapping(source, w.Resource, null, false, false).Apply(scan);
        return matched && resource is not null ? resource : w.DefaultResource;
    }

    /// <summary>
    /// Adds and commits in a shared repository, stage by stage (Get-DocsWriteCheck): a commit names
    /// its paths after <c>--</c>; a single-writer file another session holds is left alone.
    /// </summary>
    public static (string? Problem, List<string> SingleWriter) SharedRepositoryCheck(
        ClaimsConfig c, string root, string command, string cwd, Func<string, Claim?> foreign)
    {
        var held = new List<string>();
        var scan = RemoveProseText(command);
        var effCwd = EffectiveCwd(scan, cwd);
        // A quoted string carrying a git command is data unless it is a command body.
        scan = Ps.Rx($@"(?i)(?<!{CommandBody})(""(?:[^""\\]|\\.)*""|'[^']*')", false)
            .Replace(scan, q => Ps.Match(q.Value, @"(?i)\bgit\s") ? "''" : q.Value);
        foreach (Match m in Ps.RxMatches(scan, $@"(?i)(?:^|[;&|({{\r\n]|{CommandBody}[""'])\s*git\s+(?:-C\s+(""[^""]+""|'[^']+'|\S+)\s+)?(add|commit)\b([^;&|\r\n]*)"))
        {
            var dir = m.Groups[1].Success ? HostPath.Normalise(m.Groups[1].Value, effCwd) : HostPath.Normalise(effCwd, null);
            if (!InShared(c, dir, root))
            {
                continue;
            }

            var verb = m.Groups[2].Value.ToLowerInvariant();
            var rest = m.Groups[3].Value;
            var sep = Ps.RxMatch(rest, @"(?:^|\s)--(?:\s|$)");
            string paths;
            if (verb == "commit")
            {
                if (!sep.Success)
                {
                    return ("A commit in a shared repository must name its paths after --: git -C <repo> commit -m <message> -- <path> <path>. " +
                            "A plain git commit takes everything staged, and the index is shared: another session's staged files would go under your message. " +
                            "Stage and commit in one command: git -C <repo> add -- <paths> && git -C <repo> commit -m <message> -- <paths>.", held);
                }

                paths = rest[(sep.Index + sep.Length)..];
            }
            else
            {
                paths = sep.Success ? rest[(sep.Index + sep.Length)..] : rest;
            }

            foreach (Match t in Ps.RxMatches(paths, @"(""[^""]+""|'[^']+'|\S+)"))
            {
                var p = Ps.Unquote(t.Value);
                if (p == "" || (p.StartsWith('-') && !sep.Success))
                {
                    continue;
                }

                var (res, mapping) = ResourceOf(c, HostPath.Normalise(p, dir), root);
                if (res is null || mapping?.SingleWriterFile != true)
                {
                    continue;
                }

                if (foreign(res) is { } claim)
                {
                    return ($"{p} is held by another session ({res}, {claim.Session}), last: {claim.Detail}.\n\n" +
                            "It carries that session's uncommitted lines: staging or committing it would put them under your message. " +
                            "Leave it: draft your change elsewhere and tell the user, or wait until the claim is released.", held);
                }

                held.Add(res);
            }
        }

        return (null, held);
    }
}

using Terroir.Core.Hooks;
using Terroir.Core.Platform;
using Terroir.Core.Projects;
using Terroir.Core.Shell;

namespace Terroir.Core.Rules;

/// <summary>
/// Files the Project creates new and never rewrites whole (applied sheets, creation scripts): a Write
/// onto an existing one is refused. Paths from the Project's <c>rules.write_once</c> (ported from the
/// first Project's written-text guard, its board-file part).
/// </summary>
public sealed class WriteOnceRule : IRule
{
    public string Id => "core.write-once";

    public IReadOnlyCollection<string> Events { get; } = ["PreToolUse"];

    public bool FailClosed => false;

    public RuleVerdict Evaluate(HookContext context)
    {
        var payload = context.Payload;
        if (context.Project is not { } project || project.Config.Rules.WriteOnce.Count == 0)
        {
            return RuleVerdict.None(Id);
        }

        if (payload.ToolName == "Write")
        {
            return Refuses(project, payload.Input("file_path"), payload.Cwd, context.Paths) is { } why
                ? new RuleVerdict(Id, Decision.Deny, why)
                : RuleVerdict.None(Id);
        }

        // The same file overwritten from the shell (a redirect, tee, Set-Content, cp or mv onto it).
        if (payload.IsShellTool)
        {
            foreach (var target in ShellWrites.Overwrites(payload.Input("command")))
            {
                if (Refuses(project, target, payload.Cwd, context.Paths) is { } why)
                {
                    return new RuleVerdict(Id, Decision.Deny, why + "\n(written here by the shell command)");
                }
            }
        }

        return RuleVerdict.None(Id);
    }

    /// <summary>The reason a Write onto <paramref name="filePath"/> is refused, or null.</summary>
    public static string? Refuses(ProjectContext project, string filePath, string cwd, IPathResolver paths)
    {
        var full = HostPath.Normalise(filePath, cwd);
        var rel = ProjectResolver.ProjectRelative(project, full, paths);
        if (full is null || rel is null || !project.Config.Rules.WriteOnce.Any(p => p.IsMatch(rel)))
        {
            return null;
        }

        var local = paths.Resolve(full, null);
        if (local is null || !File.Exists(local))
        {
            return null;
        }

        return $"{full} already exists.\n\nThis Project creates such files new and never rewrites them whole: another session may have written this one seconds ago. Read it first, then:\n" +
               "  - another session's file: pick a distinct name, or drop your draft and tell the user\n" +
               "  - your own draft: change it with Edit\n" +
               "  - an applied one: never rewritten, write a new dated one";
    }
}

/// <summary>
/// One writer per checkout (core.claims): the first write a session makes to a resource claims it,
/// and the same write from another session is refused while the claim is fresh; starting an
/// application asks; a shared repository is staged and committed by named path. Configured by the
/// Project's <c>rules.claims</c>. Claims made here go to this system's own store; during the
/// migration the Project's existing claims are read too. Released at session end.
/// </summary>
public sealed class ClaimsRule(Func<ProjectContext, IClaimStore> storeFor, TimeProvider? clock = null) : IRule
{
    private static readonly string[] EditTools = ["Edit", "Write", "MultiEdit", "NotebookEdit"];
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public string Id => "core.claims";

    public IReadOnlyCollection<string> Events { get; } = ["PreToolUse", "PostToolUse", "SessionEnd"];

    public bool FailClosed => false;

    public RuleVerdict Evaluate(HookContext context)
    {
        // Before the call, claims are reservations: the dispatcher takes them only if no rule refuses
        // or asks, and another session that took one since this rule looked turns the call into an ask.
        var effects = new List<Action>();
        var reservations = new List<Func<string?>>();
        var verdict = Judge(context, effects, reservations);

        // After the call ran (PostToolUse) the claims it implies are written, an approved takeover
        // included; nothing is decided then.
        return (context.Payload.HookEvent == "PostToolUse" ? RuleVerdict.None(Id) : verdict) with { Effects = effects.ToArray(), Reservations = reservations.ToArray() };
    }

    private RuleVerdict Judge(HookContext context, List<Action> effects, List<Func<string?>> reservations)
    {
        var payload = context.Payload;
        if (context.Project is not { } project || project.Config.Rules.Claims is not { } c || payload.SessionId == "")
        {
            return RuleVerdict.None(Id);
        }

        var store = storeFor(project);
        if (payload.HookEvent == "SessionEnd")
        {
            effects.Add(() => store.ReleaseSession(payload.SessionId));
            return RuleVerdict.None(Id);
        }

        // The Project's own claims folder, read during the migration. It is trusted for a release only
        // while it is there to read: a folder that cannot be found proves nothing (fail closed).
        FileClaimStore? legacy = null;
        var legacyThere = false;
        if (c.LegacyClaimsDir is { } dir && context.Paths.Resolve(HostPath.Join(project.HostRoot, dir), null) is { } local)
        {
            legacy = new FileClaimStore(local, readOnly: true);
            legacyThere = Directory.Exists(local);
        }

        var session = payload.SessionId;
        var root = project.HostRoot;
        var ran = payload.HookEvent == "PostToolUse";

        bool Live(Claim? claim, string resource) =>
            claim is not null && claim.Session != session && (_clock.GetUtcNow() - claim.Last).TotalMinutes <= c.TtlFor(resource);

        // The Project releases a claim with its own script that deletes the file in its folder, and
        // the service is never told. A claim of ours recorded while that folder held the session's
        // claim too ends when the folder no longer holds it, or holds another session's: the folder is
        // the authority for what it also held. Anything it never held, or cannot show, still counts.
        bool Released(Claim ours, string resource)
        {
            if (!ours.InLegacy || !legacyThere)
            {
                return false;
            }

            var seen = legacy!.Lookup(resource);
            return seen.State == ClaimState.Free || (seen.State == ClaimState.Held && seen.Claim!.Session != ours.Session);
        }

        Claim? Foreign(string resource)
        {
            var ours = store.Read(resource);
            if (ours is not null && Live(ours, resource) && !Released(ours, resource))
            {
                return ours;
            }

            return legacy?.Read(resource) is { } theirs && Live(theirs, resource) ? theirs : null;
        }

        void Set(string resource, string detail)
        {
            var now = _clock.GetUtcNow();
            var old = store.Read(resource);
            var inLegacy = legacyThere && legacy!.Lookup(resource) is { State: ClaimState.Held, Claim: { } held } && held.Session == session;
            var claim = new Claim(resource, session, old?.Session == session ? old.Since : now, now, detail.Length > 90 ? detail[..90] : detail, inLegacy);
            if (ran)
            {
                effects.Add(() => store.Write(claim));
                return;
            }

            reservations.Add(() =>
            {
                try
                {
                    return store.Take(claim, other => Live(other, resource) && !Released(other, resource), out var holder) == ClaimTake.Taken
                        ? null
                        : HeldBy(holder!, resource);
                }
                catch (ClaimNameException)
                {
                    // Every write there asks until the mapping is fixed, so the reason says what to fix.
                    return "this Project's claims mapping (rules.claims in its .agentic/project.json) gives this resource a name terroir cannot record " +
                           "as a claim, so another session may be working there too. Fix the mapping: \"sanitize\": true replaces the characters " +
                           "a name cannot hold. Approve only if no other session works there.";
                }
            });
        }

        // Only the user knows whether that session still works there: asked. An approval hands the
        // checkout over once the call has run (PostToolUse); a refusal changes nothing.
        static string HeldBy(Claim claim, string resource) =>
            $"{resource} is claimed by another session ({claim.Session}), since {claim.Since:o}, last write: {claim.Detail}.\n\n" +
            "One writer per checkout. Approve only if that session no longer works there; this session then takes the checkout over. " +
            "Otherwise refuse, and work in your own worktree or stay read-only here.";

        RuleVerdict Use(string? resource, string detail)
        {
            if (resource is null)
            {
                return RuleVerdict.None(Id);
            }

            if (!ran && Foreign(resource) is { } claim)
            {
                return new RuleVerdict(Id, Decision.Ask, HeldBy(claim, resource));
            }

            Set(resource, detail);
            return RuleVerdict.None(Id);
        }

        RuleVerdict? AskFor(string? resource) =>
            resource is null || ran ? null : c.AskResources.FirstOrDefault(a => a.Match.IsMatch(resource)) is { } ask ? new RuleVerdict(Id, Decision.Ask, ask.Reason) : null;

        // File edits.
        if (EditTools.Contains(payload.ToolName))
        {
            var path = payload.Input("file_path");
            if (path == "")
            {
                path = payload.Input("notebook_path");
            }

            var full = HostPath.Normalise(path, payload.Cwd);
            var res = ClaimsAnalysis.ResourceOf(c, full, root).Resource;
            return AskFor(res) ?? Use(res, $"{payload.ToolName} {Path.GetFileName(full ?? "")}");
        }

        // The Project's IDE or other tools that start, attach or write.
        if (c.ToolAsks.FirstOrDefault(t => t.Tool.IsMatch(payload.ToolName)) is { } toolAsk)
        {
            return new RuleVerdict(Id, Decision.Ask, toolAsk.Reason);
        }

        if (c.ToolWrites.FirstOrDefault(t => t.Tool.IsMatch(payload.ToolName)) is { } toolWrite)
        {
            var folder = toolWrite.PathField is { } f ? payload.Input(f) : "";
            var full = folder != "" ? HostPath.Normalise(folder, payload.Cwd) : toolWrite.DefaultPath is { } d ? HostPath.Normalise(d, root) : null;
            var res = ClaimsAnalysis.ResourceOf(c, full, root).Resource;
            return AskFor(res) ?? Use(res, payload.ToolName);
        }

        if (!payload.IsShellTool)
        {
            return RuleVerdict.None(Id);
        }

        var command = payload.Input("command");
        if (command == "")
        {
            return RuleVerdict.None(Id);
        }

        var w = ClaimsAnalysis.Analyse(c, root, command, payload.Cwd);
        if (w.Launch is { } launch)
        {
            if (!ran && launch.DenyWhenForeign && Foreign(launch.RuntimeResource) is { } running)
            {
                return new RuleVerdict(Id, Decision.Deny,
                    $"This application was started by another session ({running.Session}), last: {running.Detail}. Only one runs at a time: wait for it, or ask the user.");
            }

            // The start is asked, so nothing is taken before it: its claim is written once it has run.
            if (ran)
            {
                Set(launch.RuntimeResource, "application launch");
            }

            return new RuleVerdict(Id, Decision.Ask, launch.Reason);
        }

        // The suite while the application runs needs the host's process list: a host rule (ADR 0011).
        if (!(w.Test || w.Build || w.GitMut))
        {
            return RuleVerdict.None(Id);
        }

        if (w.SharedBulkStage)
        {
            return new RuleVerdict(Id, Decision.Deny,
                "This repository is shared by every session and holds other sessions' uncommitted work. Stage by named path only (git -C <repo> add <file> <file>), after checking its status. Files you did not write belong to someone else: leave them.");
        }

        var (problem, held) = ClaimsAnalysis.SharedRepositoryCheck(c, root, command, payload.Cwd, Foreign);
        if (problem is not null)
        {
            return new RuleVerdict(Id, Decision.Deny, problem);
        }

        foreach (var res in held.Distinct(StringComparer.Ordinal))
        {
            Set(res, "git add/commit of a single-writer file");
        }

        if (w.GitMut && AskFor(w.Resource) is { } siblingAsk)
        {
            return siblingAsk;
        }

        return Use(w.Resource, System.Text.RegularExpressions.Regex.Replace(command, @"\s+", " ").Trim());
    }
}

/// <summary>
/// Text a commit must not carry (core.commit-forbidden), configured by the Project's
/// <c>rules.commit_forbidden</c>: on a git commit in a matching repository, the listed files of the
/// working tree are read and the commit is refused while a line matches. Ported from the first
/// Project's guard-mock-switches.ps1 (a mock switch left on reached a machine build once).
/// </summary>
public sealed class CommitForbiddenRule : IRule
{
    public string Id => "core.commit-forbidden";

    public IReadOnlyCollection<string> Events { get; } = ["PreToolUse"];

    public bool FailClosed => true;

    public RuleVerdict Evaluate(HookContext context)
    {
        var payload = context.Payload;
        if (!payload.IsShellTool || context.Project is not { } project || project.Config.Rules.CommitForbidden.Count == 0)
        {
            return RuleVerdict.None(Id);
        }

        var command = payload.Input("command");
        if (CommitAnalysis.CommitStages(command).Count == 0)
        {
            return RuleVerdict.None(Id);
        }

        var top = CommitMessageRule.RepositoryTop(context, HostPath.Normalise(CommitAnalysis.CommitDirectory(command, payload.Cwd), payload.Cwd));
        var rel = ProjectResolver.ProjectRelative(project, top, context.Paths);
        if (top is null || rel is null)
        {
            return RuleVerdict.None(Id);
        }

        var offenders = new List<string>();
        var reasons = new List<string>();
        foreach (var rule in project.Config.Rules.CommitForbidden.Where(r => r.Repositories.IsMatch(rel)))
        {
            foreach (var file in rule.Files)
            {
                var local = context.Paths.Resolve(HostPath.Join(top, file), null);
                if (local is null || !File.Exists(local))
                {
                    continue;
                }

                string text;
                try
                {
                    text = PlainFile.ReadChecked(local);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return new RuleVerdict(Id, Decision.Deny,
                        $"{file} is there and cannot be read (no plain file, over 256 MB, held by another program, or no right to it), so terroir cannot check that this commit may carry it. Repair it and commit again.");
                }

                var n = 0;
                using var lines = new StringReader(text);
                while (lines.ReadLine() is { } line)
                {
                    n++;
                    if (rule.Pattern.Match(line) is { Success: true } m)
                    {
                        offenders.Add($"{(m.Groups.Count > 1 && m.Groups[1].Success ? m.Groups[1].Value : m.Value.Trim())}  ({Path.GetFileName(file)}:{n})");
                        if (!reasons.Contains(rule.Reason))
                        {
                            reasons.Add(rule.Reason);
                        }
                    }
                }
            }
        }

        return offenders.Count == 0
            ? RuleVerdict.None(Id)
            : new RuleVerdict(Id, Decision.Deny,
                "The working tree holds what this repository must never commit:\n  " + string.Join("\n  ", offenders) +
                (reasons.Any(r => r != "") ? "\n\n" + string.Join("\n", reasons.Where(r => r != "")) : "") +
                "\n\nFix it, rebuild, and commit again.");
    }
}

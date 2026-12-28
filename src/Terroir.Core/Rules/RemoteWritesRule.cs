using System.Text;
using System.Text.RegularExpressions;
using Terroir.Core.Hooks;
using Terroir.Core.Platform;
using Terroir.Core.Projects;
using Terroir.Core.Shell;

namespace Terroir.Core.Rules;

/// <summary>A content check of the remote-writes rule: the reason a text writes remotely, or null.</summary>
public delegate string? RemoteWriteCheck(string text, string shell, RemoteWritePolicy policy);

/// <summary>
/// What a pack adds to the remote-writes rule: checks on the command and script text, write
/// endpoints for the per-call POST test, and the scripts that gate their own writes behind
/// <c>-Apply</c> (dry runs are not scanned).
/// </summary>
public sealed record RemoteWritePack(
    string Name,
    IReadOnlyList<RemoteWriteCheck> Checks,
    IReadOnlyList<string> WriteTargets,
    IReadOnlyList<string> GatedScriptNames,
    IReadOnlyList<(string Name, string Folder)> GatedFolderScripts,
    IReadOnlyList<string> SelfGatingScripts,
    IReadOnlyList<string> Requires)
{
    /// <summary>The MCP servers whose tools this pack judges: the server part of <c>mcp__&lt;server&gt;__&lt;tool&gt;</c>.</summary>
    public IReadOnlyList<string> McpServers { get; init; } = [];

    /// <summary>The tools of those servers that only read; every other tool of theirs is taken as a write.</summary>
    public string? McpReadTools { get; init; }

    /// <summary>
    /// For servers that group operations in one tool with an <c>action</c> input: the actions that
    /// only read. When a call carries an action, the action decides, whatever the tool's name.
    /// </summary>
    public string? McpReadActions { get; init; }

    /// <summary>Tools put to the user instead of refused (a download to a local path, for example).</summary>
    public string? McpAskTools { get; init; }
}

/// <summary>The core checks plus the packs a Project enables, in a fixed order.</summary>
public sealed class RemoteWritePolicy
{
    private RemoteWritePolicy(IReadOnlyList<RemoteWritePack> packs)
    {
        Packs = packs;
        var targets = packs.SelectMany(p => p.WriteTargets).ToList();
        WriteTarget = targets.Count == 0 ? null : "(?i)(" + string.Join("|", targets) + ")";
        var names = packs.SelectMany(p => p.GatedScriptNames).ToList();
        GatedName = names.Count == 0 ? null : "(?i)^(" + string.Join("|", names) + @")\.ps1$";
    }

    public IReadOnlyList<RemoteWritePack> Packs { get; }

    /// <summary>Every pack's write endpoints as one pattern; null without a pack.</summary>
    public string? WriteTarget { get; }

    internal string? GatedName { get; }

    public static RemoteWritePolicy Core { get; } = new([]);

    /// <summary>The known packs by name.</summary>
    public static IReadOnlyDictionary<string, RemoteWritePack> KnownPacks { get; } =
        new Dictionary<string, RemoteWritePack>(StringComparer.OrdinalIgnoreCase)
        {
            [AzureDevOpsPack.Pack.Name] = AzureDevOpsPack.Pack,
            [TfvcPack.Pack.Name] = TfvcPack.Pack,
            [GitHubPack.Pack.Name] = GitHubPack.Pack,
            [GitLabPack.Pack.Name] = GitLabPack.Pack,
            // Declared by ADR 0002; it brings no remote-write check.
            ["dotnet"] = new RemoteWritePack("dotnet", [], [], [], [], [], []),
        };

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, RemoteWritePolicy> ByList = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The policy for a Project's pack list, built once per distinct list.</summary>
    public static RemoteWritePolicy ForPacks(IReadOnlyList<string> packs) =>
        ByList.GetOrAdd(string.Join(",", packs), FromList);

    /// <summary>A policy from a comma-separated pack list (TERROIR_PACKS until Project configuration loads, I1).</summary>
    public static RemoteWritePolicy FromList(string? list)
    {
        var names = (list ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var unknown = names.Where(n => !KnownPacks.ContainsKey(n)).ToList();
        if (unknown.Count > 0)
        {
            throw new ArgumentException($"unknown pack(s): {string.Join(", ", unknown)}; known: {string.Join(", ", KnownPacks.Keys)}");
        }

        return names.Length == 0 ? Core : With(names.Select(n => KnownPacks[n]).Distinct().ToArray());
    }

    public static RemoteWritePolicy With(params RemoteWritePack[] packs)
    {
        foreach (var p in packs)
        {
            var missing = p.Requires.Where(r => packs.All(q => q.Name != r)).ToList();
            if (missing.Count > 0)
            {
                throw new ArgumentException($"pack {p.Name} needs {string.Join(", ", missing)}");
            }
        }

        return new RemoteWritePolicy(packs);
    }

    /// <summary>Test-Rules: the first reason a text writes remotely, or null.</summary>
    /// <param name="script">True for the body of a script the command runs: there an unreadable git verb
    /// (a wrapper passing its arguments on) is not refused, only the writes the text names.</param>
    public string? Check(string text, string shell = "powershell", bool script = false)
    {
        var why = CoreRemoteWrites.Push(text, shell, script);
        if (why is not null)
        {
            return why;
        }

        foreach (var check in Packs.SelectMany(p => p.Checks))
        {
            why = check(text, shell, this);
            if (why is not null)
            {
                return why;
            }
        }

        // A history rewrite is local: core.destructive-local asks for it; its force push is refused above.
        return null;
    }

    /// <summary>The reason an MCP tool call writes through a server a pack covers, or null.</summary>
    public string? McpCheck(string toolName) => McpJudge(toolName, _ => "", null)?.Reason;

    /// <summary>
    /// An MCP call on a server a pack covers (by the pack's own server names, or the Project's
    /// <c>mcp_servers</c> map): null for a read, otherwise the decision (deny for a write, ask for a
    /// tool the pack puts to the user) and its reason. A tool or action not listed as a read is a write.
    /// </summary>
    public (Decision Decision, string Reason)? McpJudge(string toolName, Func<string, string> input, IReadOnlyDictionary<string, string>? projectServers)
    {
        if (McpTool.Split(toolName) is not var (server, tool))
        {
            return null;
        }

        foreach (var p in Packs)
        {
            var covered = Ps.In(server, p.McpServers) ||
                (projectServers is not null && projectServers.TryGetValue(server, out var pack) && Ps.Eq(pack, p.Name));
            if (!covered)
            {
                continue;
            }

            if (p.McpAskTools is { } asks && Ps.Match(tool, asks))
            {
                return (Decision.Ask, $"the MCP tool {tool} of the server {server} (pack {p.Name}) brings data onto this PC or acts beyond a read. Approve only if you asked for it.");
            }

            var action = input("action");
            var read = action != "" && p.McpReadActions is { } actions
                ? Ps.Match(action, actions)
                : p.McpReadTools is { } reads && Ps.Match(tool, reads);
            if (!read)
            {
                var what = action != "" ? $"{tool} action {action}" : tool;
                return (Decision.Deny, $"the MCP tool {what} of the server {server}, a write (pack {p.Name}). Ask the user first. Once they say yes, run the same write from the shell with the approval marker: the user then confirms it in Claude Code's own prompt. Or the user does it.");
            }
        }

        return null;
    }

    internal bool IsSelfGating(string leaf) => Packs.Any(p => Ps.In(leaf, p.SelfGatingScripts));

    internal bool IsGatedFolderScript(string leaf, string fullPath) =>
        Packs.SelectMany(p => p.GatedFolderScripts).Any(g => Ps.Match(leaf, g.Name) && Ps.Match(fullPath, g.Folder));
}

/// <summary>
/// The check true everywhere: a git push and the bridges that write to another system. Read word by word
/// (<see cref="GitCallAnalysis"/>): the program however it is written, global options before the
/// verb, the verb; a git call a shell runs from a string counts, one a command only prints does not.
/// </summary>
public static class CoreRemoteWrites
{
    // Verbs that send commits to a remote: push and its plumbing.
    private static readonly string[] PushVerbs = ["push", "send-pack", "http-push"];

    public static string? Push(string t, string shell = "powershell", bool script = false)
    {
        // git started as a process with its arguments in a list.
        if (Ps.Match(t, @"(?i)\b(Start-Process|saps)\s+[""']?(\S*[\\/])?git(\.exe)?[""']?\s[^;\r\n]*\bpush\b"))
        {
            return "git push, started with Start-Process. Nothing goes to a remote without the user saying so.";
        }

        // An alias set through the environment (GIT_CONFIG_PARAMETERS, GIT_CONFIG_KEY_<n>), like one set
        // in the config below or with -c (an unreadable call), runs something unread.
        if (!script && GitRunConfig.AliasInEnvironment(t, shell) is { } envAlias)
        {
            return envAlias;
        }

        foreach (var call in GitCallAnalysis.Calls(t, shell))
        {
            if (call.Unreadable is { } why && !script && !call.Foreign)
            {
                return why;
            }

            // An alias set in the config (or by a clone's -c, -c<value> or --conf[ig]=, in the new one) makes a later `git <alias>` run something unread.
            if (call.Verb is "config" or "clone" && !script && !call.Foreign &&
                call.Args.Any(a => Ps.Match(a, @"^(?:-[A-Za-z]*?c|--c[a-z]*=)?alias\.")) && !call.Args.Any(a => a.StartsWith("--get", StringComparison.Ordinal)))
            {
                return "a git alias set in the config: what a later git call runs through it cannot be read before it runs.";
            }

            // The bridges write to another system too: git subtree push, git svn dcommit, git p4 submit.
            var sub = call.Verb switch
            {
                "subtree" => "push",
                "svn" => "dcommit",
                "p4" => "submit",
                _ => null,
            };
            if (Ps.In(call.Verb, PushVerbs) || (sub is not null && call.Args.Any(a => Ps.Eq(a, sub))))
            {
                return $"git {call.Verb}{(sub is null ? "" : " " + sub)}. Nothing goes to a remote without the user saying so.";
            }
        }

        return null;
    }

}

/// <summary>Board and pull request writes on Azure DevOps (pack <c>azure-devops</c>).</summary>
public static class AzureDevOpsPack
{
    public const string Host = @"(?i)(visualstudio\.com|dev\.azure\.com)";

    /// <summary>
    /// A use of Azure DevOps through the Azure CLI, which names no host: the program (by path, as
    /// <c>az.cmd</c>, quoted or spliced) then, within its statement, one of its DevOps groups; a group
    /// held in a variable or a substitution, which cannot be read before it runs; or a token asked for
    /// the Azure DevOps resource (its application id).
    /// </summary>
    public const string AzCall =
        @"(?i)(?<![\w.$-])[""'\\]?a[""'\\]*z(\.cmd|\.exe|\.bat)?[""']?\s+(?:[^;&|\r\n]*?(?<![\w-])(repos|boards|pipelines|artifacts|devops)(?![\w-])|[""']?(\$|`))" +
        @"|\b499b84ac-1321-427f-aa17-267ca6975798\b";
    private const string Destructive = @"(?i)(-Me(?:t(?:h(?:o(?:d)?)?)?)?[:\s]\s*['""]?(Patch|Put|Delete)\b|-X\s*'?(PATCH|PUT|DELETE)\b|\.Upload(String|Data|File|Values)(Async)?\s*\()";

    // The Azure CLI's DevOps extension: its write verbs, and invoke with a write method.
    private const string AzWrite =
        @"(?i)\baz(\.cmd)?\s+(repos|boards|pipelines|artifacts|devops)\b[^;&|\r\n]*?\s(create|update|delete|set-vote|add|remove|run|import|queue|cancel|reset|lock|unlock|publish)\b" +
        @"|\baz(\.cmd)?\s+devops\s+invoke\b[^;&|\r\n]*--http-method\s+['""]?(POST|PATCH|PUT|DELETE)\b";

    /// <summary>The sheet applier: holds the board PATCH by design and writes only with its switch.</summary>
    public const string SheetApplier = "apply-workitem-updates.ps1";

    public static RemoteWritePack Pack { get; } = new(
        "azure-devops",
        [SheetApply, DestructiveCall, PostToWriteEndpoint, AzCli],
        // workitems/$Type is a creation; workitems/$( is a subexpression giving an id, a read.
        [@"pullrequests", @"/comments", @"workitems/`?\$(?!\()", @"/updates\b", @"/attachments\b"],
        [@"(create-items?|edit-comment|edit-links|edit-fields)-[\w.-]+", "kb", "create-items"],
        [(@"(?i)^(attach|reword|replace)-[\w.-]+\.ps1$", @"(?i)(^|[\\/])docs[\\/][^\\/]+[\\/]ado[\\/][^\\/]+$")],
        [SheetApplier],
        [])
    {
        // The Azure DevOps MCP server (@azure-devops/mcp). A Project names its own instances in its
        // mcp_servers map (one per organisation, for example).
        McpServers = ["azure-devops", "ado"],
        // Version 2 groups operations in tools with an action (wit_work_item action=get, wit_query
        // action=wiql): the action decides. Earlier tool names: get_*, list_*, search_*, *_get_*.
        McpReadActions = @"(?i)^(get|list|search|query|wiql)(_\w+)?$",
        McpReadTools = @"(?i)^(\w+_)?(get|list|search)(_\w+)?$|^core_get_identity_ids$|^wit_query$|^repo_search_commits$",
        // It downloads a file, possibly to a local path (the first Project's guard asked too).
        McpAskTools = @"(?i)^wit_work_item_attachment$",
    };

    private static string? SheetApply(string t, string shell, RemoteWritePolicy policy) =>
        Ps.Match(t, Regex.Escape(SheetApplier) + @"[^\r\n]*-Apply\b") ? $"{SheetApplier} -Apply. Dry run first, show the diff, then ask." : null;

    private static string? AzCli(string t, string shell, RemoteWritePolicy policy) =>
        Ps.Match(t, AzWrite) ? "an Azure CLI write to Azure DevOps (az repos, boards, pipelines, artifacts or devops)." : null;

    private static string? DestructiveCall(string t, string shell, RemoteWritePolicy policy) =>
        Ps.Match(t, Host) && Ps.Match(t, Destructive) ? "a PATCH, PUT or DELETE against Azure DevOps. Board writes go through a sheet." : null;

    private static string? PostToWriteEndpoint(string t, string shell, RemoteWritePolicy policy) =>
        policy.WriteTarget is { } target && Ps.Match(t, Host) && Ps.Match(t, target) && HttpCallAnalysis.PostToWriteEndpoint(t, shell, target)
            ? "a POST to an Azure DevOps write endpoint (pull request, comment, work item update or creation)."
            : null;
}

/// <summary>TFVC check-ins (pack <c>tfvc</c>); TFVC lives on Azure DevOps, so it needs that pack.</summary>
public static class TfvcPack
{
    public static RemoteWritePack Pack { get; } = new(
        "tfvc",
        [CheckIn],
        // A POST there is a check-in through REST; a GET (history, details) stays a read.
        [@"_apis/tfvc/changesets\b"],
        ["tfvc-checkin"],
        [],
        [],
        ["azure-devops"]);

    // The tf command followed by the check-in verb, or the verb as a quoted array element to a
    // wrapper; the verb followed only by /? or /help prints the usage.
    private static string? CheckIn(string t, string shell, RemoteWritePolicy policy)
    {
        var tc = Ps.Replace(t, @"(?i)\bcheckin\s+(/\?|/help)(?=[\s|;&)]|$)", "usage-request");
        if (Ps.Match(tc, @"(?i)\btf(\.exe)?[""']?\s+(vc\s+)?checkin\b") || Ps.Match(tc, @"(?i)[""']checkin[""']"))
        {
            return "a TFVC check-in. Shared source control: a check-in is immediately visible to everyone.";
        }

        // Verbs that act on the server at once, with no check-in: destroy (permanent), labels,
        // locks, shelvesets, permissions, a server workspace deleted.
        var m = Ps.Matches(tc, @"(?i)\btf(\.exe)?[""']?\s+(vc\s+)?(destroy|label|unlabel|lock|unlock|shelve|permission|workspace\s+/delete)\b");
        return m.Success && !Ps.Match(tc, @"(?i)\btf(\.exe)?[""']?\s+(vc\s+)?\w+[^;&|\r\n]*\s(/\?|/help)(\s|$)")
            ? $"tf {m.Groups[3].Value.ToLowerInvariant()}: it changes the TFVC server at once, for everyone."
            : null;
    }
}

/// <summary>An MCP tool name, <c>mcp__&lt;server&gt;__&lt;tool&gt;</c>, split into its server and tool.</summary>
public static class McpTool
{
    public static (string Server, string Tool)? Split(string toolName)
    {
        if (!toolName.StartsWith("mcp__", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var rest = toolName[5..];
        var sep = rest.IndexOf("__", StringComparison.Ordinal);
        return sep <= 0 || sep + 2 >= rest.Length ? null : (rest[..sep], rest[(sep + 2)..]);
    }
}

/// <summary>
/// Nothing reaches a remote without the user's word (POL-02, H07): no push, and
/// what the enabled packs add (board writes, pull requests, check-ins, GitHub and GitLab writes, the write tools
/// of the MCP servers a pack covers). Reads the command, the
/// scripts it may run, and refuses text it cannot read before it runs. Ported by parity from the
/// first Project's guard-remote-writes.ps1 (2026-11-28). A rule error refuses the call.
/// </summary>
public sealed class RemoteWritesRule(RemoteWritePolicy policy, Func<string, string, string?>? analyse = null) : IRule
{
    /// <summary>The legacy approval marker, accepted during the migration to action IDs (ADR 0006).</summary>
    public const string LegacyMarker = @"CLAUDE_REMOTE_WRITE_OK\s*=\s*1";

    public string Id => "core.remote-writes";

    public IReadOnlyCollection<string> Events { get; } = ["PreToolUse"];

    public bool FailClosed => true;

    public RuleVerdict Evaluate(HookContext context)
    {
        var payload = context.Payload;
        // A Project's own pack list wins over the service default (ADR 0002).
        var effective = context.Project is { } project && project.Config.Packs.Count > 0 ? RemoteWritePolicy.ForPacks(project.Config.Packs) : policy;
        if (!payload.IsShellTool)
        {
            // An alias written into a git configuration file, refused as git config alias. is.
            if (GitRunConfig.AliasWrite(context) is { } alias)
            {
                return Refuse(alias);
            }

            // An MCP tool of a server a pack covers: its reads pass, anything else is a write.
            return effective.McpJudge(payload.ToolName, payload.Input, context.Project?.Config.McpServers) is { } mcp
                ? mcp.Decision == Decision.Ask ? new RuleVerdict(Id, Decision.Ask, mcp.Reason)
                : MatrixRows.McpAutonomous(context, payload.ToolName, payload.Input) ? RuleVerdict.None(Id)
                : Refuse(mcp.Reason)
                : RuleVerdict.None(Id);
        }

        // A here-string written to a file is data, not code (task 5c).
        var raw = PsIndirection.CommandAsCode(context);
        if (raw == "")
        {
            return RuleVerdict.None(Id);
        }

        var shell = payload.ToolName == "PowerShell" ? "powershell" : "bash";
        bool IsWrite(string stage) => effective.Check(stage, shell) is not null;

        // A write outside the authorized repositories (B01) is R13: denied with no route, the
        // marker included (spec 3.0 POL-05).
        if (RepositoryScope.OutsideReason(context, raw, shell, IsWrite) is { } outside)
        {
            return new RuleVerdict(Id, Decision.Deny, outside);
        }

        // The calls of a row the Project sets to AUTONOMOUS are taken out before the command is
        // judged (spec 3.0 §6.4 item 3); everything else in it is judged as before.
        var command = MatrixRows.WithoutAutonomous(context, raw, shell, IsWrite);
        if (command != raw && command.Trim() == "")
        {
            return RuleVerdict.None(Id);
        }

        string? JudgeText(string text, bool shared) => analyse is not null
            ? analyse(text, shell)
            : Verdict(effective, text, shell, path => context.Paths.Resolve(path, payload.Cwd), 0,
                shared ? RemoteWriteAnalyzer.RuleTextFor(context, text, shell) : null,
                shared ? RemoteWriteAnalyzer.For(context) : null);
        // The parser joins line continuations with models of comments, quotes and heredocs; the text
        // with every backslash-newline pair removed is judged too when it differs (ShellParser.Joinings),
        // and a refusal of either wins (fail closed).
        string? Judge()
        {
            var why = JudgeText(command, command == raw);
            if (why is not null || shell != "bash")
            {
                return why;
            }

            foreach (var other in ShellParser.Joinings(command).Skip(1))
            {
                if (JudgeText(other, false) is { } more)
                {
                    return more;
                }
            }

            return null;
        }

        // The legacy marker (ADR 0006, until action IDs): the model writes it, so it proves nothing
        // by itself. A write that carries it is put to the user in Claude Code's own prompt, which a
        // session cannot answer; the user sees the whole command, every write in it included.
        if (Ps.Match(raw, LegacyMarker))
        {
            string? why;
            try
            {
                why = Judge();
            }
            catch (Exception e) when (e is not (OutOfMemoryException or DeadlineExceededException))
            {
                why = $"the rule could not read this command ({e.GetType().Name})";
            }

            // A merge, pull request completion or check-in (row R8) at FORBIDDEN is denied with no
            // route, the marker included (spec 3.0 §6.4 item 2); the default for a new Project.
            if (why is not null && R8Forbidden(context, command, shell))
            {
                return ForbiddenR8(why);
            }

            return why is null
                ? RuleVerdict.None(Id)
                : new RuleVerdict(Id, Decision.Ask,
                    $"{why}\n\nThis command carries the approval marker. Approve it here only if you asked for exactly this, every write in it included.");
        }

        var reason = Judge();
        return reason is not null && R8Forbidden(context, command, shell) ? ForbiddenR8(reason) : Refuse(reason);
    }

    // Row R8 (spec 3.0 §6.2) at FORBIDDEN, and the command holds a merge, a pull request completion
    // or a check-in: judged from the calls' verbs, not from words in their text (R8Action).
    private static bool R8Forbidden(HookContext context, string command, string shell) =>
        MatrixRows.Level(context, "R8") == AutonomyPolicy.Forbidden && R8Action.Holds(command, shell);

    private RuleVerdict ForbiddenR8(string why) => new(Id, Decision.Deny,
        $"{why}\n\nMerging, completing a pull request and checking in are FORBIDDEN for this Project (row R8 of its autonomy policy): " +
        "there is no route for it here, the approval marker included. The user does it, or changes the policy.");

    private RuleVerdict Refuse(string? why) =>
        why is null
            ? RuleVerdict.None(Id)
            : new RuleVerdict(Id, Decision.Deny,
                $"{why}\n\nNever push or check in, open or complete a pull request, or write to a board without asking first. " +
                "Say exactly what you want to run and what it would change, and ask the user.");

    // The whole bash command is one pwsh or powershell call with a single-quoted -Command body, at
    // most followed by 2>&1 and a head or tail (the first Project's guard, 2026-12-07).
    private const string PwshCommandOnly =
        @"(?s)^\s*(?:pwsh|powershell)(?:\.exe)?(?:\s+-(?:NoProfile|NonInteractive|NoLogo))*\s+-(?:Command|c)\s+'([^']*)'(?:\s+2>&1)?(?:\s*\|\s*(?:head|tail)(?:\s+-n)?\s+-?\d+)?\s*$";

    /// <summary>Get-RemoteWriteVerdict: null to allow, otherwise the reason to refuse.</summary>
    public string? Verdict(string command, string shell, Func<string, string?> resolve) => Verdict(policy, command, shell, resolve);

    private static string? Verdict(RemoteWritePolicy policy, string command, string shell, Func<string, string?> resolve, int depth = 0, string? ruleText = null,
        RemoteWriteAnalyzer? shared = null)
    {
        var analyser = shared ?? new RemoteWriteAnalyzer(resolve);
        var why = policy.Check(ruleText ?? analyser.RuleText(command, shell), shell);
        if (why is not null)
        {
            return why;
        }

        // A bash command that is only pwsh -Command '<body>' (the first Project's guard, 2026-12-07):
        // bash passes a single-quoted string as it is, and nothing else in the command could run what
        // the body names, so the body is judged by the PowerShell rules, which tell a read
        // ($t = (Get-Content x.ps1)) from a run (& x.ps1, | iex). Any other shape (a second command,
        // another pipe, a redirect, a double-quoted body bash may expand, -File, -EncodedCommand) is
        // judged as before.
        if (shell != "powershell" && Ps.Matches(command, PwshCommandOnly) is { Success: true } only &&
            only.Groups[1].Value.Trim() is not ("" or "-"))
        {
            return Verdict(policy, only.Groups[1].Value, "powershell", resolve, depth);
        }

        why = analyser.UnreadableRunReason(command, shell);
        if (why is not null)
        {
            return why;
        }

        // The scripts judged there, from where they run, are not read again below from the call's
        // folder: after a cd, that is another file.
        var judged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        why = ScriptRunsVerdict(policy, analyser, command, shell, judged);
        if (why is not null)
        {
            return why;
        }

        foreach (var p in analyser.ScriptsToScan(command, shell).Where(p => !string.IsNullOrEmpty(p)))
        {
            var leaf = Leaf(p);
            if (policy.IsSelfGating(leaf) || judged.Contains(leaf))
            {
                continue;
            }

            var local = analyser.ExistingFile(p);
            var body = "";
            if (local is not null && !TryNamedText(local, out body))
            {
                return Unread(leaf);
            }

            if (ShellNesting.Exceeds(body))
            {
                return TooDeep(leaf);
            }

            if (body == "" || GatedDryRun(policy, command, leaf, local!, body))
            {
                continue;
            }

            why = policy.Check(body, script: true);
            if (why is not null)
            {
                return $"{why} (found inside {leaf}, which this command runs)";
            }
        }

        if (shell == "powershell")
        {
            // The indirections the command sets up for itself (audit SEC-A02): an alias it defines, a
            // call operator on Get-Command, gcm or a concatenation of literals, a variable it sets to
            // one of those. What resolves is judged as the call it makes; a function or script block
            // passing its arguments on, or a call operator on an expression that does not resolve,
            // cannot be read. A variable holding a command's output (a tool path from vswhere) is
            // refused for a call that can change something (decision D1, 2026-12-16, superseding the
            // row of 2026-11-28): the agent runs the locator first and calls the path it prints.
            var rewritten = PsIndirection.Rewrite(command, out var indirect);
            if ((indirect ?? PsIndirection.UnresolvedCall(command)) is { } unread)
            {
                return unread;
            }

            // The call site (rulings D-a to D-d, 2026-12-16): a program the guard does not know, or
            // any program once the command can define one, is judged as each guarded program would
            // run its arguments. Read once, on the command as its own indirections resolve it.
            if (depth == 0)
            {
                var reading = PsIndirection.CallSiteReading(command, PsIndirection.RemoteWritePrograms, out var tooMany, rewritten);
                if (tooMany is not null)
                {
                    return tooMany;
                }

                if (reading is not null && policy.Check(EnvironmentWords(reading, command), shell) is { } atCallSite)
                {
                    return $"{atCallSite} (Read at the call site: a program the guard does not know, or any program once the command can define one, is judged as each guarded program would run the same arguments. Call the program itself.)";
                }

                // The processes the command starts ([Diagnostics.Process]::Start, a start-information
                // object, WMI), each judged as the call it makes (gate of 2026-12-18: the start reading
                // fed only the autonomy rows, so [Diagnostics.Process]::Start('git', 'push') passed here).
                var (started, _) = PsIndirection.StartedCalls(command);
                foreach (var call in started)
                {
                    if (policy.Check(string.Join(" ", call), shell) is { } asStarted)
                    {
                        return $"{asStarted} (Started as a process.)";
                    }
                }
            }

            if (rewritten != command)
            {
                return depth > 0 ? policy.Check(rewritten, shell) : Verdict(policy, rewritten, shell, resolve, depth + 1);
            }

            return null;
        }

        // POSIX shells: a program, eval text or script path in a variable is refused; the shell
        // scripts the command runs are read like .ps1 scripts.
        var (scripts, resolved, unreadable) = analyser.PosixRuns(command);
        if (unreadable is not null)
        {
            return unreadable;
        }

        // The calls as they will run, judged whole (scripts they name included), one level deep.
        foreach (var call in resolved)
        {
            why = depth > 0 ? policy.Check(call, shell) : Verdict(policy, call, shell, resolve, depth + 1);
            if (why is not null)
            {
                return why;
            }
        }

        foreach (var p in scripts.Where(p => !judged.Contains(Leaf(p))))
        {
            var local = analyser.ExistingFile(p);
            string body;
            try
            {
                body = local is null ? "" : ScriptText(local);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                body = "";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return Unread(Leaf(p));
            }

            if (ShellNesting.Exceeds(body))
            {
                return TooDeep(Leaf(p));
            }

            why = body == "" ? null : policy.Check(body, "bash", script: true);
            if (why is not null)
            {
                return $"{why} (found inside {Leaf(p)}, which this command runs)";
            }
        }

        return null;
    }

    // The call-site reading with each $env:NAME the command does not set read as one plain word
    // (task 4f): a value from the environment the command cannot choose, as `kubectl -n $env:NS get
    // pods` passes. A name the command sets (an assignment, the env: drive, SetEnvironmentVariable) stays
    // a variable.
    private static string EnvironmentWords(string reading, string command)
    {
        if (!reading.Contains("$env:", StringComparison.OrdinalIgnoreCase))
        {
            return reading;
        }

        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Text.RegularExpressions.Match m in Ps.RxMatches(command, EnvironmentSet))
        {
            set.Add(m.Groups["name"].Value);
        }

        if (Ps.Match(command, @"(?i)SetEnvironmentVariable|\benv:[\\/]?\s*$|[-\s]Path\s+['""]?env:"))
        {
            return reading; // the drive or the API in a form the guard does not name: no exception
        }

        return Ps.Rx(@"(?i)\$env:(?<name>\w+)", false).Replace(reading, m => set.Contains(m.Groups["name"].Value) ? m.Value : "env-" + m.Groups["name"].Value);
    }

    private const string EnvironmentSet = @"(?i)\$\{?env:(?<name>\w+)\}?\s*(?:[+\-*/]?=)(?!=)|(?<![\w$])env:[\\/]?(?<name>\w+)";

    // Every script the command runs is read before it runs, from where it runs (after a cd): one the
    // guard cannot read (not there, a path it cannot know, a folder the service may not read) is
    // refused, since it could hold any write (decision log, 2026-12-09).
    private static string? ScriptRunsVerdict(RemoteWritePolicy policy, RemoteWriteAnalyzer analyser, string command, string shell, HashSet<string> judged)
    {
        var runs = analyser.ScriptRuns(command, shell);
        foreach (var (written, path, oneOfSeveral) in runs)
        {
            // A self-gating script the policy names is judged by its -Apply, as in the scan below.
            var leaf = Leaf(path ?? written);
            if (policy.IsSelfGating(leaf))
            {
                continue;
            }

            if (path is null)
            {
                return $"this command runs {written}, a script whose path is known only when the command runs (a variable it does not set to a fixed value, another command's output) or whose folder the guard cannot follow (a cd it cannot read, or one inside a loop, a branch, a block or a subshell, env -C): it cannot be read before it runs. Write its path out in full.";
            }

            var local = analyser.ExistingFile(path);
            // One of several folders it may run from (where a command before a cd may fail): a folder
            // where it is provably not there runs nothing, as long as it is there in another.
            if (local is null && oneOfSeveral && analyser.ProvablyAbsent(path) &&
                runs.Any(r => r.Written == written && r.Path is { } other && other != path && analyser.ExistingFile(other) is not null))
            {
                continue;
            }

            string? body;
            try
            {
                body = local is null ? null : ScriptText(local);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                body = null;
            }

            if (body is null)
            {
                return $"this command runs {leaf}, a script the guard cannot read before it runs: it is not there, is no plain file, is over 256 MB, or the service has no right to read its folder. " +
                       "Keep the scripts you run in the Project or in a session scratch folder the service reads.";
            }

            if (ShellNesting.Exceeds(body))
            {
                return TooDeep(leaf);
            }

            if (body == "" || GatedDryRun(policy, command, leaf, local!, body))
            {
                judged.Add(leaf);
                continue;
            }

            var why = policy.Check(body, Ps.Match(leaf, @"\.ps1$") ? "powershell" : "bash", script: true);
            if (why is not null)
            {
                return $"{why} (found inside {leaf}, which this command runs)";
            }

            judged.Add(leaf);
        }

        return null;
    }

    // The text of a script the command runs, or "" for a file that is no text (a program, an
    // assembly, a document it opens: a NUL byte in its first 8 KB and no UTF-16 or UTF-32 byte order
    // mark, the test git uses): those are judged as programs, not read as scripts (gate of 2026-12-18).
    // A script by its extension stays read, so one written with NUL bytes is judged on its text.
    internal static string ScriptText(string path)
    {
        // Opened once: a program is told by its first bytes, whatever its size, and the text read on from there.
        var head = new byte[8192];
        using var file = PlainFile.Open(path);
        var read = file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);

        var unicode = read >= 2 && (head[0] == 0xFF && head[1] == 0xFE || head[0] == 0xFE && head[1] == 0xFF) ||
            read >= 4 && head[0] == 0 && head[1] == 0 && head[2] == 0xFE && head[3] == 0xFF;
        if (!unicode && Array.IndexOf(head, (byte)0, 0, read) >= 0 && !Ps.Match(path, ScriptExtension))
        {
            return "";
        }

        return PlainFile.ReadRest(file, head.AsSpan(0, read), PlainFile.MaxCheckedBytes);
    }

    // The text of a file the command names, "" where there is none to judge; false when it is there, gives no
    // text (a pipe, a device, too big) and may hold any write. Not only scripts are named: a data file whose
    // content the command uses later is too, and a log is held by its writer every day.
    internal static bool TryNamedText(string path, out string text)
    {
        text = "";
        try
        {
            text = ScriptText(path);
            return true;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)
        {
            return true;
        }
        catch (IOException e)
        {
            return !Ps.Match(path, ScriptExtension) && (PlainFile.IsHeld(e) || PlainFile.IsOwnStream(path));
        }
    }

    private static string Unread(string leaf) =>
        $"this command uses {leaf}, which the guard cannot read before it runs: it is no plain file, is over 256 MB, another program holds it, or the service has no right to it. Put what the command needs in a plain file.";

    private const string ScriptExtension = @"(?i)\.(?:ps1|psm1|psd1|sh|bash|zsh|ksh|cmd|bat)$";

    // A script nested past the parser's bound is refused, as a command is (audit CTRL-02): no reader
    // follows it, so it cannot be read before it runs.
    private static string TooDeep(string leaf) =>
        $"this command runs {leaf}, a script that nests deeper than {ShellParser.MaxNesting} levels: it cannot be read before it runs. Split it into simpler scripts.";

    private static string Leaf(string path) => Ps.LastPiece(path.TrimEnd('\\', '/'), @"[\\/]");

    // A self-gating script (a [switch] $Apply and a gate before its writes) run without -Apply.
    private static bool GatedDryRun(RemoteWritePolicy policy, string command, string leaf, string fullPath, string body)
    {
        var named = policy.GatedName is { } g && Ps.Match(leaf, g);
        if (!named && !policy.IsGatedFolderScript(leaf, fullPath))
        {
            return false;
        }

        if (Ps.Match(command, @"(?i)(^|\s)-Apply\b") || !Ps.Match(body, @"(?i)\[switch\]\s*\$Apply\b"))
        {
            return false;
        }

        if (Ps.Match(body, @"(?i)if\s*\(\s*-not\s+\$Apply\s*\)"))
        {
            return true;
        }

        // The block form: a dry run when nothing outside the `if ($Apply)` blocks writes.
        var rest = PowerShellText.WithoutApplyBlocks(body);
        return rest is not null && policy.Check(rest) is null;
    }
}

/// <summary>
/// The guard read a script's <c>if ($Apply) { ... }</c> bodies with the PowerShell parser, which a
/// native binary does not carry. This scanner finds the same clauses (<c>if</c> or <c>elseif</c>
/// whose whole condition is <c>$Apply</c>), skipping strings, here-strings and comments; it gives
/// null when the braces do not balance, so nothing is taken out on trust.
/// </summary>
public static class PowerShellText
{
    private static readonly Regex Clause = new(@"\G(?i:(?:else)?if)\s*\(\s*\$Apply\s*\)\s*\{", RegexOptions.CultureInvariant);

    public static string? WithoutApplyBlocks(string body)
    {
        var output = new StringBuilder();
        var i = 0;
        var n = body.Length;
        var at = 0;
        while (i < n)
        {
            var skip = SkipInert(body, i);
            if (skip < 0)
            {
                return null;
            }

            if (skip > i)
            {
                i = skip;
                continue;
            }

            var startsWord = i == 0 || !(char.IsLetterOrDigit(body[i - 1]) || body[i - 1] is '_' or '-' or '$');
            var m = startsWord ? Clause.Match(body, i) : Match.Empty;
            if (m.Success)
            {
                var open = i + m.Length - 1;
                var close = MatchingBrace(body, open);
                if (close < 0)
                {
                    return null;
                }

                output.Append(body, at, open - at).Append("{ }");
                at = close + 1;
                i = at;
                continue;
            }

            i++;
        }

        if (MatchingBraceBalance(body) != 0)
        {
            return null;
        }

        output.Append(body, at, n - at);
        return output.ToString();
    }

    // Index after a string, here-string or comment starting at i; i when none starts; -1 when unterminated.
    private static int SkipInert(string s, int i)
    {
        var n = s.Length;
        var c = s[i];
        if (c == '#')
        {
            var e = s.IndexOf('\n', i);
            return e < 0 ? n : e;
        }

        if (c == '<' && i + 1 < n && s[i + 1] == '#')
        {
            var e = s.IndexOf("#>", i + 2, StringComparison.Ordinal);
            return e < 0 ? -1 : e + 2;
        }

        if (c == '@' && i + 1 < n && (s[i + 1] == '\'' || s[i + 1] == '"'))
        {
            var m = Regex.Match(s[i..], @"^@(['""])[ \t]*\r?\n[\s\S]*?\r?\n\1@", RegexOptions.CultureInvariant);
            if (m.Success)
            {
                return i + m.Length;
            }
        }

        if (c == '\'')
        {
            var j = i + 1;
            while (j < n)
            {
                if (s[j] == '\'')
                {
                    if (j + 1 < n && s[j + 1] == '\'')
                    {
                        j += 2;
                        continue;
                    }

                    return j + 1;
                }

                j++;
            }

            return -1;
        }

        if (c == '"')
        {
            var j = i + 1;
            while (j < n)
            {
                if (s[j] == '`')
                {
                    j += 2;
                    continue;
                }

                if (s[j] == '"')
                {
                    if (j + 1 < n && s[j + 1] == '"')
                    {
                        j += 2;
                        continue;
                    }

                    return j + 1;
                }

                j++;
            }

            return -1;
        }

        if (c == '`')
        {
            return Math.Min(i + 2, n);
        }

        return i;
    }

    private static int MatchingBrace(string s, int open)
    {
        var depth = 0;
        var i = open;
        while (i < s.Length)
        {
            var skip = SkipInert(s, i);
            if (skip < 0)
            {
                return -1;
            }

            if (skip > i)
            {
                i = skip;
                continue;
            }

            if (s[i] == '{')
            {
                depth++;
            }
            else if (s[i] == '}' && --depth == 0)
            {
                return i;
            }

            i++;
        }

        return -1;
    }

    private static int MatchingBraceBalance(string s)
    {
        var depth = 0;
        var i = 0;
        while (i < s.Length)
        {
            var skip = SkipInert(s, i);
            if (skip < 0)
            {
                return -1;
            }

            if (skip > i)
            {
                i = skip;
                continue;
            }

            if (s[i] == '{')
            {
                depth++;
            }
            else if (s[i] == '}')
            {
                depth--;
            }

            i++;
        }

        return depth;
    }
}

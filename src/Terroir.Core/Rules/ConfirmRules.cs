using Terroir.Core.Hooks;
using Terroir.Core.Shell;

namespace Terroir.Core.Rules;

/// <summary>
/// Destroying local work nobody can get back (core.destructive-local): uncommitted or untracked work
/// (<c>reset --hard</c>, <c>restore .</c>, <c>checkout -- .</c>, <c>clean -f</c>, <c>worktree remove
/// --force</c>, <c>stash drop|clear</c>), git's own recovery (<c>reflog expire</c>, <c>gc --prune</c>,
/// <c>update-ref -d</c>, <c>rm -rf .git</c>), a history rewrite, a home or root folder removed. Asked:
/// only the user knows whether that work matters. What git can undo (<c>branch -D</c>, a soft reset)
/// passes. Measured on the first Project's real calls: these come up a few times a week.
/// </summary>
public sealed class DestructiveLocalRule : IRule
{
    // A recursive delete of .git (or part of it), a home folder or the root.
    private const string RecursiveDelete =
        @"(?i)(^|[\s;&|(])(rm\s+(-\w+\s+)*-\w*[rR]\w*|Remove-Item\b[^;&|\r\n]*-Recurse|rmdir\s+/s|rd\s+/s)[^;&|\r\n]*?" +
        @"(\.git([\\/][^\s;&|""']*)?(?=[\s;&|)""']|$)|(?<=\s)[""']?(~|/|\$HOME|\$env:USERPROFILE|\$env:HOME)[""']?(?=[\s;&|)]|$))";

    public string Id => "core.destructive-local";

    public IReadOnlyCollection<string> Events { get; } = ["PreToolUse"];

    public bool FailClosed => false;

    public RuleVerdict Evaluate(HookContext context)
    {
        var payload = context.Payload;
        // A here-string written to a file is data, not code (task 5c).
        var command = PsIndirection.CommandAsCode(context);
        if (command == "")
        {
            return RuleVerdict.None(Id);
        }

        var shell = payload.ToolName == "PowerShell" ? "powershell" : "bash";
        var text = RemoteWriteAnalyzer.RuleTextFor(context, command, shell);
        foreach (var call in GitCallAnalysis.Calls(text, shell))
        {
            if (What(call) is { } what)
            {
                return Ask(what);
            }
        }

        // The raw command: the remote-writes text hides local stages such as rm.
        return Ps.Match(command, RecursiveDelete) ? Ask("a recursive delete of a .git folder, a home folder or the root") : RuleVerdict.None(Id);
    }

    private static string? What(GitCallAnalysis.GitCall call)
    {
        var a = call.Args;
        bool Has(string pattern) => a.Any(w => Ps.CMatch(w, pattern));
        var whole = Has(@"^(\.|:/|\*|\.[\\/])$");
        return call.Verb switch
        {
            "reset" when Has("^--hard$") => "git reset --hard: uncommitted changes are lost",
            "restore" when whole && !(Has("^(--staged|-S)$") && !Has("^(--worktree|-W)$")) => "git restore of the whole tree: uncommitted changes are lost",
            "checkout" when (Has("^--$") && whole) || Has("^(-f|--force)$") => "git checkout that overwrites the working tree: uncommitted changes are lost",
            "clean" when Has(@"^-[a-zA-Z]*f") || Has("^--force$") => "git clean: untracked files are deleted",
            "worktree" when a.Count > 0 && a[0] == "remove" && Has("^(-f|--force)$") => "git worktree remove --force: that worktree's uncommitted changes are lost",
            "stash" when a.Count > 0 && a[0] is "drop" or "clear" => $"git stash {a[0]}: stashed work is dropped",
            "reflog" when a.Count > 0 && a[0] == "expire" => "git reflog expire: git's own recovery is erased",
            "gc" when Has("^--prune") => "git gc --prune: unreachable commits are erased",
            "update-ref" when Has("^-d$") => "git update-ref -d: a ref (often a backup) is erased",
            "filter-branch" or "filter-repo" => $"git {call.Verb}: the branch history is rewritten",
            _ => null,
        };
    }

    private RuleVerdict Ask(string what) => new(Id, Decision.Ask,
        $"{what}. Approve only if nobody needs that work, other sessions' included.");
}

/// <summary>
/// A shell, a file copy or a mail that leaves the PC (core.egress): <c>ssh</c>, <c>scp</c>,
/// <c>rsync</c> or <c>sftp</c> to another host, a PowerShell remote session, mail. Asked: nothing
/// leaves the PC without the user's word. HTTP writes are judged by the remote-writes packs.
/// </summary>
public sealed class EgressRule : IRule
{
    // A file as a request body or an upload: curl -T, -F field=@file, -d @file, wget --post-file,
    // PowerShell -InFile.
    private const string Upload =
        @"(?i)\b(curl|wget|Invoke-RestMethod|irm|Invoke-WebRequest|iwr)(\.exe)?\b[^;&|\r\n]*(\s(-T|--upload-file)\s|\s-F\s*[""']?[^\s=""']+=@|\s(-d|--data|--data-binary|--data-raw|--data-urlencode)\s*[""']?@|--post-file\b|\s-InFile\b)";

    private const string UnixSocket = @"(?i)\s(--(abstract-)?unix-socket[\s=]|-UnixSocket\b)";

    // curl --next (or -:) starts another transfer in the same call, with options of its own: such a
    // call is not local because one of its transfers uses a socket.
    private const string NextTransfer = @"\s(--next|-:)(\s|$)";

    private const string Egress =
        @"(?i)(^|[\s;&|(])(ssh|scp|sftp|rsync)(\.exe)?\s|\b(Enter-PSSession|New-PSSession|Send-MailMessage|sendmail)\b|" +
        @"\bInvoke-Command\b[^;&|\r\n]*-(ComputerName|Session|HostName)\b|(^|[\s;&|(])mail\s+-s\b|\bsmtps?://|\bgit\b[^;&|\r\n]*\bsend-email\b";

    // Every literal the two patterns need, searched first ("mail" stands for Send-MailMessage,
    // sendmail, mail -s and send-email).
    private static readonly System.Buffers.SearchValues<string> UploadWords = Ps.Words("curl", "wget", "Invoke-RestMethod", "irm", "Invoke-WebRequest", "iwr");

    private static readonly System.Buffers.SearchValues<string> EgressWords = Ps.Words("ssh", "scp", "sftp", "rsync", "PSSession", "mail", "Invoke-Command", "smtp");

    public string Id => "core.egress";

    public IReadOnlyCollection<string> Events { get; } = ["PreToolUse"];

    public bool FailClosed => false;

    public RuleVerdict Evaluate(HookContext context)
    {
        var payload = context.Payload;
        // A here-string written to a file is data, not code (task 5c).
        var command = PsIndirection.CommandAsCode(context);
        if (command == "")
        {
            return RuleVerdict.None(Id);
        }

        var shell = payload.ToolName == "PowerShell" ? "powershell" : "bash";
        var text = RemoteWriteAnalyzer.RuleTextFor(context, command, shell);
        // A file sent as a body or an upload to a host that is not this PC. The hosts a pack judges
        // (Azure DevOps, GitHub, GitLab) are left to it: its remote-writes check refuses their writes
        // and lets their reads (a query posted from a file) through.
        // Judged per call: a call over a local Unix socket (curl --unix-socket, Invoke-RestMethod
        // -UnixSocket) never reaches the host its URL names, so nothing leaves the PC. A call whose
        // URL sits elsewhere in the command (in a variable) is judged on every URL the command holds.
        const string Url = @"(?i)\bhttps?://([^\s""']+)";
        if (Ps.HoldsAny(text, UploadWords) && Ps.Match(text, Upload) && Ps.Split(text, @"[;&|\r\n]+").Any(call => Ps.Match(call, Upload) && !(Ps.Match(call, UnixSocket) && ShellWrites.SurelyOutsideQuotes(call, UnixSocket, shell) && !Ps.Match(call, NextTransfer)) &&
            (Ps.RxMatches(call, Url) is { Count: > 0 } own ? own : Ps.RxMatches(text, Url)).Select(m => m.Groups[1].Value).DefaultIfEmpty("")
                .Any(url => !Ps.Match(url, @"(?i)^(localhost|127\.\d+\.\d+\.\d+|\[::1\]|::1)([:/]|$)") &&
                            !Ps.Match("https://" + url, AzureDevOpsPack.Host) && !Ps.Match(url, GitHubPack.Host) && !Ps.Match("/" + url, GitLabPack.Host))))
        {
            return new RuleVerdict(Id, Decision.Ask,
                "a command that sends a file beyond this PC (an upload or a request body read from a file). Approve only if you asked for exactly this.");
        }

        if (!Ps.HoldsAny(text, EgressWords) || !Ps.Match(text, Egress) || ShellWrites.AllInsideQuotes(text, Egress, shell))
        {
            return RuleVerdict.None(Id);
        }

        // rsync between two local folders stays on the PC. A remote is [user@]host: with a host of
        // two characters or more (a Windows drive is one letter).
        if (Ps.Match(text, @"(?i)(^|[\s;&|(])rsync\s") && !Ps.Match(text, @"(?i)(^|[\s;&|(])(ssh|scp|sftp)\s") &&
            !Ps.Match(text, @"\s([\w.-]+@)?[A-Za-z0-9][\w.-]+:(?!\\)"))
        {
            return RuleVerdict.None(Id);
        }

        return new RuleVerdict(Id, Decision.Ask,
            "a command that opens a shell, copies files or sends mail beyond this PC. Approve only if you asked for exactly this.");
    }
}

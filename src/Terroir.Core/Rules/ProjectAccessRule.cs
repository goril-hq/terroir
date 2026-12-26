using Terroir.Core.Hooks;
using Terroir.Core.Projects;

namespace Terroir.Core.Rules;

/// <summary>
/// Registered Projects fail closed (core.project-access). When a call runs inside a Project listed
/// in service.json and the service cannot read that Project's root (the service account was never
/// granted it), no Project rule can be judged: a call that can change something is refused with the
/// script that grants access; a read passes. A folder outside every registered Project is not this
/// rule's business. The same holds for a Project whose autonomy policy or client.json cannot be read:
/// a file that is not JSON, an unknown <c>restricted_actions</c> name, or a list that is not a list
/// of names (D2, <see cref="RestrictedActions"/>).
/// </summary>
public sealed class ProjectAccessRule(IReadOnlyList<string> projects, IPathResolver paths) : IRule
{
    public string Id => "core.project-access";

    public IReadOnlyCollection<string> Events { get; } = ["PreToolUse"];

    public bool FailClosed => false;

    /// <summary>
    /// How to grant the service a Project, as the rule and <c>terroir doctor</c> say it: the command
    /// that prints the grant script with the root filled in, then the elevated run of that script.
    /// </summary>
    public static string GrantHint(string root) =>
        $"save the script printed by terroir service script grant \"{root}\" and run it elevated";

    /// <summary>
    /// The deny reason: what to do, naming no root. A hook answer reaches the session and its
    /// transcript, so it names no registered Project; <c>terroir doctor</c> names it to the user.
    /// </summary>
    public const string Reason =
        "terroir cannot read this Project, so no Project rule can judge this call. Ask the user to grant the service access: " +
        "terroir doctor names the Project; save the script printed by terroir service script grant \"<the Project's root>\" and run it elevated.";

    /// <summary>
    /// The deny reason for a Project whose R11 list cannot be judged: either file may be the cause,
    /// and doctor names it. Neither the name, the Project nor a path is quoted (a hook answer reaches
    /// the transcript).
    /// </summary>
    public const string PolicyReason =
        "The Project's autonomy policy or client.json cannot be read (not JSON, an unknown restricted_actions name, or a list " +
        "that is not a list of names), so no matrix row can judge this call: ask the user to run terroir doctor.";

    /// <summary>The registered Project root holding <paramref name="cwd"/> that the service cannot read, or null.</summary>
    public string? UnreadableRoot(string? cwd)
    {
        if (projects.Count == 0 || HostPath.Normalise(cwd, null) is not { } dir)
        {
            return null;
        }

        foreach (var project in projects)
        {
            if (HostPath.Normalise(project, null) is { } root && HostPath.Within(dir, root) && !CanRead(project))
            {
                return project;
            }
        }

        return null;
    }

    public RuleVerdict Evaluate(HookContext context)
    {
        var unreadable = UnreadableRoot(context.Payload.Cwd) is not null;
        var policy = !unreadable && context.Project is not null && !RestrictedActions.For(context).Readable;
        if (!(unreadable || policy) || !Dispatcher.CanChange(context))
        {
            return RuleVerdict.None(Id);
        }

        return new RuleVerdict(Id, Decision.Deny, unreadable ? Reason : PolicyReason);
    }

    private bool CanRead(string project)
    {
        if (paths.Resolve(project, null) is not { } local)
        {
            return false;
        }

        try
        {
            using var entries = Directory.EnumerateFileSystemEntries(local).GetEnumerator();
            entries.MoveNext();
            return true;
        }
        // Denied, absent, or not a folder the service can list (an offline share, a registered path
        // that is a file, a path too long): all but the first are IOExceptions. Either way the
        // service answers a deny with the grant hint instead of failing the request.
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }
}

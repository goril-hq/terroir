using Terroir.Core.Hooks;

namespace Terroir.Core.Rules;

/// <summary>
/// A call whose Project cannot be told is not judged without it (core.project-scope, SEC-A04): when
/// the resolver found two Projects among the call's targets, or a target under a registered root
/// whose configuration cannot be found (<see cref="HookContext.ProjectProblem"/>), a call that can
/// change something is refused with that problem; a read passes.
/// </summary>
public sealed class ProjectScopeRule : IRule
{
    public string Id => "core.project-scope";

    public IReadOnlyCollection<string> Events { get; } = ["PreToolUse"];

    public bool FailClosed => true;

    public RuleVerdict Evaluate(HookContext context) =>
        context.ProjectProblem is { } problem && Dispatcher.CanChange(context)
            ? new RuleVerdict(Id, Decision.Deny, problem)
            : RuleVerdict.None(Id);
}

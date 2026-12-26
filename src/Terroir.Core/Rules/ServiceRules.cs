using Terroir.Core.Control;
using Terroir.Core.Hooks;
using Terroir.Core.Projects;

namespace Terroir.Core.Rules;

/// <summary>
/// The rules the service runs on every hook call, in their fixed order (ADR 0005): the kill switch
/// first, then access, the Project's scope, self-protection, the tool table (core.tools), remote writes and the rest. One
/// list, so the tests that replay vectors through the whole set run exactly what the service runs.
/// </summary>
public static class ServiceRules
{
    public static IReadOnlyList<IRule> Build(
        Func<ControlState> control, ProjectAccessRule access, RemoteWritePolicy policy, Func<ProjectContext, IClaimStore> claims) =>
    [
        new KillSwitchRule(control), access, new ProjectScopeRule(), new SelfProtectionRule(), new ToolsRule(policy), new RemoteWritesRule(policy), new AutonomyRule(),
        new DestructiveLocalRule(), new EgressRule(), .. CoreRules.All, new WriteOnceRule(), new CommitForbiddenRule(), new ClaimsRule(claims),
    ];
}

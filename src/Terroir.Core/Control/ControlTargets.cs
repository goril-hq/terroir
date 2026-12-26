using System.Text.RegularExpressions;
using Terroir.Core.Rules;

namespace Terroir.Core.Control;

/// <summary>
/// What a kill, resume, revoke or restore may name (audit CTRL-04). A target that matches nothing
/// is refused before the control state is changed: a revoke of a mistyped pack, or a switch for a
/// Project id no registered Project has, would be stored and stop nothing. The global stop
/// (<c>kill</c> with no Project) names nothing and is never refused.
/// </summary>
public static class ControlTargets
{
    private static readonly Regex McpServer = new(@"^mcp:(?<server>[\w.-]{1,64})\z", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture);

    /// <summary>The refusal for a Project id no registered Project has (the text names no other Project).</summary>
    public const string UnknownProject = "no registered Project has this id.";

    /// <summary>
    /// Null when <paramref name="integration"/> can be revoked or restored: a pack with a usage pattern
    /// (any case), or <c>mcp:&lt;server&gt;</c>. <paramref name="canonical"/> is the name to store: a pack in
    /// lower case, an MCP server as typed. Otherwise the reason, and <paramref name="canonical"/> is the input.
    /// </summary>
    public static string? IntegrationProblem(string integration, out string canonical)
    {
        canonical = integration;
        if (McpServer.IsMatch(integration))
        {
            return null;
        }

        if (KillSwitchRule.PackIntegrations.ContainsKey(integration))
        {
            canonical = integration.ToLowerInvariant();
            return null;
        }

        if (RemoteWritePolicy.KnownPacks.ContainsKey(integration))
        {
            return $"{integration.ToLowerInvariant()} brings no remote-write check: revoking it would stop nothing.";
        }

        return $"{integration} is not a pack ({string.Join(", ", KillSwitchRule.PackIntegrations.Keys)}) or mcp:<server>.";
    }

    /// <summary>
    /// Null when <paramref name="project"/> is null (everything), when <paramref name="knownIds"/> is
    /// null (no registry known: the id cannot be checked), or when a registered Project has this id
    /// (any case); otherwise <see cref="UnknownProject"/>.
    /// </summary>
    public static string? ProjectProblem(string? project, IReadOnlyCollection<string>? knownIds) =>
        project is null || knownIds is null || knownIds.Contains(project, StringComparer.OrdinalIgnoreCase) ? null : UnknownProject;
}

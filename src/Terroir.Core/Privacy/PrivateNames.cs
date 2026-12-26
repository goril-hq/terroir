using Terroir.Core.Projects;

namespace Terroir.Core.Privacy;

/// <summary>
/// Client, customer and host names that must never reach the system repository (UR-06). The list
/// lives in each Project's own <c>.agentic/project.json</c>, key <c>private_names</c>, so the system
/// repository never holds it.
/// </summary>
public static class PrivateNames
{
    public const string Key = "private_names";

    /// <summary>Reads <c>private_names</c> from a project.json text (JSON with comments).</summary>
    public static IReadOnlyList<string> ParseProjectJson(string json) =>
        ProjectConfig.Parse(json).PrivateNames;
}

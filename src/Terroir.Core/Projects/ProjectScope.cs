namespace Terroir.Core.Projects;

/// <summary>
/// Every Project a call may belong to, for what must act even when the Project cannot be told: a
/// Project's own kill and its revoked integrations (<see cref="Rules.KillSwitchRule"/>).
/// </summary>
/// <param name="found">The Projects the call's targets lie in.</param>
/// <param name="unidentified">A target lies in a Project whose id cannot be read (its configuration missing, broken or out of reach).</param>
/// <param name="anywhere">A target cannot be read before the call runs (<c>git -C "$D"</c>): it may lie in any Project.</param>
/// <param name="readableIds">The ids of the registered Projects that can be read; asked only for an unidentified target.</param>
public sealed class ProjectScope(IReadOnlyList<ProjectContext> found, bool unidentified, bool anywhere, Func<IReadOnlySet<string>> readableIds)
{
    private static readonly HashSet<string> NoIds = [];
    private readonly Lazy<IReadOnlySet<string>> _readable = new(readableIds);

    /// <summary>The scope of a call whose Project is known, or that belongs to none.</summary>
    public static ProjectScope Of(ProjectContext? project) => new(project is null ? [] : [project], false, false, () => NoIds);

    /// <summary>True when a target lies in a Project whose configuration cannot be read: its MCP servers are unknown.</summary>
    public bool Unidentified => unidentified;

    /// <summary>The Project of this id when the call touches it for certain, or null.</summary>
    public ProjectContext? Touched(string id) => found.FirstOrDefault(p => string.Equals(p.Config.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// True when the call may belong to the Project of this id: it touches it, it may reach any
    /// Project, or it touches one whose id cannot be read and no readable registered Project has this
    /// id (by elimination, it may be that one's).
    /// </summary>
    public bool MayBe(string id) => Touched(id) is not null || anywhere || (unidentified && !_readable.Value.Contains(id));
}

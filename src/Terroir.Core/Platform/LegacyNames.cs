namespace Terroir.Core.Platform;

/// <summary>
/// The variables of the product's first name. The rename kept no alias, so one that is still set
/// would be ignored and leave the user on a mode, a data root or a socket they did not choose: the
/// program refuses to run instead (kill and revoke on an install only warn). The hook script
/// (<c>send.sh</c>) makes the same check.
/// </summary>
public static class LegacyNames
{
    private const string OldPrefix = "APDLC_";
    private const string NewPrefix = "TERROIR_";

    /// <summary>
    /// Null when no variable named <c>APDLC_*</c> (any case) is set, else one line that names each of
    /// them, in ordinal order, with its replacement. Values are never read, so none can be shown.
    /// </summary>
    public static string? Refusal(IHostEnvironment host)
    {
        var names = host.VariableNames
            .Where(name => name.StartsWith(OldPrefix, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal)
            .Select(name => $"{name} (now {NewPrefix}{name[OldPrefix.Length..].ToUpperInvariant()})")
            .ToList();
        return names.Count == 0
            ? null
            : $"variables from before the rename to terroir are still set; rename or remove them: {string.Join(", ", names)}";
    }
}

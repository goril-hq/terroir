using Terroir.Core.Hooks;

namespace Terroir.Core.Platform;

/// <summary>
/// The one reader of TERROIR_MODE, for every install (native service, container, hand-run serve).
/// A mode it does not know is an error, never a silent fall back to shadow.
/// </summary>
public static class ServiceMode
{
    public static DispatchMode Parse(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return DispatchMode.Shadow;
        }

        return value.Trim() switch
        {
            "shadow" => DispatchMode.Shadow,
            "enforce" => DispatchMode.Enforce,
            _ => throw new InvalidDataException($"TERROIR_MODE must be 'shadow' or 'enforce', not '{value}'"),
        };
    }
}

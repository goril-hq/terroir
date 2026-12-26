using System.Runtime.CompilerServices;

namespace Terroir.Core.Platform;

/// <summary>
/// The match timeout every <see cref="System.Text.RegularExpressions.Regex"/> in the process gets
/// unless it names its own. A pattern that backtracks for too long throws, the rule that ran it
/// fails, and a call that can change something is refused, instead of a crafted command hanging
/// the service. Regex reads the default once, at its first use, so <see cref="Ensure"/> runs from
/// this assembly's module initializer and again first thing in the CLI's entry point. The
/// initializer has no effect when the host already used Regex before this assembly loaded (the test
/// host does); <c>terroir doctor</c> reports the limit a process really got.
/// </summary>
public static class RegexTimeout
{
    public static readonly TimeSpan Value = TimeSpan.FromMilliseconds(200);

    private const string Key = "REGEX_DEFAULT_MATCH_TIMEOUT";

    /// <summary>Sets the process default unless one is already set. Idempotent.</summary>
    public static void Ensure()
    {
        if (AppContext.GetData(Key) is null)
        {
            AppContext.SetData(Key, Value);
        }
    }

    // A library cannot rely on its host calling Ensure before the first Regex: the tests and the service do not.
#pragma warning disable CA2255
    [ModuleInitializer]
    internal static void Initialize() => Ensure();
#pragma warning restore CA2255
}

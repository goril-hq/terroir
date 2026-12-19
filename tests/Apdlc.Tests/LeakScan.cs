using System.Text.Json;
using Apdlc.Core.Hooks;
using Apdlc.Core.Rules;

namespace Apdlc.Tests;

/// <summary>
/// A leak vector's text scanned as the rule scans a payload: raw, and when the text is JSON, its
/// decoded strings too (<see cref="HookPayload.DecodedText"/>).
/// </summary>
internal static class LeakScan
{
    public static IReadOnlyList<string> Of(ISecretSource secrets, string text) => SecretLeakRule.Scan(secrets, text, Decoded(text));

    public static string Decoded(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            return HookPayload.Decode(doc.RootElement);
        }
        catch (JsonException)
        {
            return "";
        }
    }
}

using System.Net;
using System.Text.Json;

namespace Terroir.Core.Rules;

/// <summary>
/// The targets a browser call opens (guard hardening design, slice (a), point 2, mode B): the
/// <c>url</c> of <c>navigate</c>, <c>preview_start</c> and <c>tabs_create</c> (<c>tabs_create_mcp</c>
/// in Chrome); whether a target is local; and how a target is shown in a reason. A batch is walked
/// by core.tools (ToolsRule), item by item, so each item's own tool comes here.
/// </summary>
public static class AppTargets
{
    /// <summary>The longest target quoted in a reason; a longer one is cut and ends with an ellipsis.</summary>
    public const int MaxShown = 200;

    /// <summary>
    /// The target the call carries, for a navigation tool (<c>navigate</c>, <c>preview_start</c>,
    /// <c>tabs_create</c>, <c>tabs_create_mcp</c>); nothing for any other tool. A <c>url</c> that cannot
    /// be read (missing for <c>navigate</c>, or present and not a string) yields an empty string, which
    /// is not local, so the call is never passed on a target nobody read. <c>back</c> and
    /// <c>forward</c> come out as they are (not local either).
    /// </summary>
    public static IEnumerable<string> Urls(string tool, JsonElement input)
    {
        var navigate = Is(tool, "navigate");
        if (!navigate && !Is(tool, "preview_start") && !Is(tool, "tabs_create") && !Is(tool, "tabs_create_mcp"))
        {
            yield break;
        }

        if (input.ValueKind == JsonValueKind.Object && input.TryGetProperty("url", out var u))
        {
            yield return u.ValueKind == JsonValueKind.String ? u.GetString()! : "";
        }
        else if (navigate)
        {
            yield return "";
        }
    }

    /// <summary>A target (or a name read from the input) as a reason quotes it: at most <see cref="MaxShown"/> characters, then an ellipsis.</summary>
    public static string Shown(string text) => text.Length <= MaxShown ? text : string.Concat(text.AsSpan(0, MaxShown), "...");

    /// <summary>
    /// True when the URL is absolute, http or https, carries no user information, no backslash and no
    /// blank or control character, and its host (one trailing dot trimmed) is <c>localhost</c>, ends
    /// with <c>.localhost</c> or <c>.test</c> (on a label boundary), or is a loopback IP address (an IPv4-mapped IPv6 address mapped first).
    /// Anything else, an unparsable URL included, is not local.
    /// </summary>
    public static bool IsLocal(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            uri.UserInfo.Length > 0 || Ambiguous(url))
        {
            return false;
        }

        var host = uri.Host;
        if (host.Length > 1 && host[0] == '[' && host[^1] == ']')
        {
            host = host[1..^1];
        }

        if (host.EndsWith('.'))
        {
            host = host[..^1];
        }

        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) || Below(host, ".localhost") || Below(host, ".test"))
        {
            return true;
        }

        if (!IPAddress.TryParse(host, out var ip))
        {
            return false;
        }

        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        return IPAddress.IsLoopback(ip);
    }

    // A name under the suffix: at least one label before it.
    private static bool Below(string host, string suffix) =>
        host.Length > suffix.Length && host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);

    // Text a parser may read in more than one way: an '@' anywhere (user information, even empty,
    // which Uri.UserInfo reports as empty), a backslash (read as a slash by browsers, so it can move
    // where the authority ends), or a blank or control character (stripped or kept, depending on the
    // reader). Such a URL is never local; a local page with one in its path is asked, not refused.
    private static bool Ambiguous(string url) =>
        url.AsSpan().IndexOfAny('@', '\\') >= 0 || url.Any(c => c <= ' ' || c == (char)0x7F);

    private static bool Is(string tool, string name) => string.Equals(tool, name, StringComparison.OrdinalIgnoreCase);
}

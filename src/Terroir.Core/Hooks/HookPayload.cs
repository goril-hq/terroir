using System.Text.Json;

namespace Terroir.Core.Hooks;

/// <summary>A Claude Code hook payload, as the curl shim posts it (ADR 0005, 0011).</summary>
public sealed class HookPayload
{
    private HookPayload(JsonElement root, string hookEvent)
    {
        Root = root;
        HookEvent = hookEvent;
        SessionId = Text(root, "session_id");
        ToolName = Text(root, "tool_name");
        Cwd = Text(root, "cwd");
        ToolInput = root.TryGetProperty("tool_input", out var input) && input.ValueKind == JsonValueKind.Object ? input : default;
    }

    public JsonElement Root { get; }

    /// <summary>The event the hook was registered for (taken from the URL, the payload may omit it).</summary>
    public string HookEvent { get; }

    public string SessionId { get; }

    public string ToolName { get; }

    public string Cwd { get; }

    public JsonElement ToolInput { get; }

    /// <summary>The raw payload text; secret-leak rules search all of it (input and response).</summary>
    public string RawText { get; private init; } = "";

    private string? _decoded;

    /// <summary>
    /// Every string of the payload, property names included, JSON-decoded and each followed by
    /// <c>\0</c>: the text as the tool wrote or read it, where <see cref="RawText"/> holds a quote as
    /// <c>\"</c>, a backslash as <c>\\</c>, a tab as <c>\t</c> and any character as a <c>\u</c>
    /// escape. The separator keeps a match from spanning two strings. Built once per call, on first
    /// use, in one pass over the raw text (<see cref="Decode"/>).
    /// </summary>
    public string DecodedText => _decoded ??= Decode(RawText);

    /// <summary>True once <see cref="DecodedText"/> was built (tests: the leak rule skips it when it can).</summary>
    internal bool IsDecoded => _decoded is not null;

    /// <summary>
    /// The strings of a JSON text, decoded, each followed by <c>\0</c> (see <see cref="DecodedText"/>).
    /// Decoded here, not through <see cref="JsonElement.GetString"/>: that throws on a lone surrogate
    /// escape (<c>\ud800</c>, truncated output or one added on purpose), which the parser accepts. A
    /// lone surrogate becomes U+FFFD and the rest of its string stays readable. Never throws: an
    /// escape it cannot read is kept as written. Linear in the text.
    /// </summary>
    public static string Decode(string json)
    {
        var text = new System.Text.StringBuilder(json.Length);
        var i = 0;
        while (i < json.Length)
        {
            if (json[i] != '"')
            {
                i++;
                continue;
            }

            char? high = null;
            i++;
            while (i < json.Length && json[i] != '"')
            {
                var c = json[i++];
                if (c == '\\' && i < json.Length)
                {
                    var e = json[i++];
                    switch (e)
                    {
                        case 'b': c = '\b'; break;
                        case 'f': c = '\f'; break;
                        case 'n': c = '\n'; break;
                        case 'r': c = '\r'; break;
                        case 't': c = '\t'; break;
                        case 'u' when i + 4 <= json.Length && ushort.TryParse(json.AsSpan(i, 4), System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, out var unit):
                            c = (char)unit;
                            i += 4;
                            break;
                        case 'u':
                            Emit(text, ref high, '\\');
                            c = e;
                            break;
                        default: c = e; break;
                    }
                }

                Emit(text, ref high, c);
            }

            i++;
            if (high is not null)
            {
                text.Append('\uFFFD');
            }

            text.Append('\0');
        }

        return text.ToString();
    }

    // Appends one UTF-16 unit, pairing surrogates as they come: a lone one becomes U+FFFD.
    private static void Emit(System.Text.StringBuilder text, ref char? high, char c)
    {
        if (high is { } h)
        {
            high = null;
            if (char.IsLowSurrogate(c))
            {
                text.Append(h).Append(c);
                return;
            }

            text.Append('\uFFFD');
        }

        if (char.IsHighSurrogate(c))
        {
            high = c;
        }
        else
        {
            text.Append(char.IsLowSurrogate(c) ? '\uFFFD' : c);
        }
    }

    /// <summary>
    /// A tool that runs a shell command: Bash, PowerShell, Monitor (it runs its <c>command</c> input and
    /// watches the output), or a tool of the app's terminal server that runs its <c>command</c> input
    /// (ToolTables). Judged as a shell command, so a push sent through it is seen like any other. Every
    /// rule picks the shell as PowerShell for the PowerShell tool and bash for the rest, so Monitor and
    /// the terminal tools are read as bash, as the terminal tools were before.
    /// </summary>
    public bool IsShellTool => ToolName is "Bash" or "PowerShell" or "Monitor" || IsTerminalTool;

    // Only the servers the table lists as terminal servers: a tool named like a terminal on another
    // server is not a shell tool (core.tools refuses an unmapped server).
    private bool IsTerminalTool =>
        Rules.McpTool.Split(ToolName) is var (server, tool) && Rules.ToolTables.IsTerminal(server, tool) && Input("command") != "";

    public static HookPayload Parse(string json, string hookEvent)
    {
        using var doc = JsonDocument.Parse(json);
        return new HookPayload(doc.RootElement.Clone(), hookEvent) { RawText = json };
    }

    public string Input(string name) => ToolInput.ValueKind == JsonValueKind.Object ? Text(ToolInput, name) : "";

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
}

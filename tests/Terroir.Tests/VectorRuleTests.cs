using System.Text;
using System.Text.Json;
using Terroir.Core.Hooks;
using Terroir.Core.Platform;
using Terroir.Core.Rules;
using Terroir.Core.Shell;

namespace Terroir.Tests;

/// <summary>
/// The ported rules against their vectors (roadmap I1): each vector must give the verdict the old
/// guard gave. Paths in the vectors are Windows paths (the origin PC); these tests run on Windows.
/// </summary>
public sealed class VectorRuleTests : IDisposable
{
    private const string ProjectRoot = @"D:\work\project-a";

    /// <summary>
    /// Vectors where the new behaviour must differ from the old guard, on purpose. Each is asserted
    /// to give the new verdict, so a deviation can never slip in unnoticed.
    /// </summary>
    private static readonly Dictionary<string, (string NewVerdict, string Why)> DeliberateDeviations = new()
    {
        ["dispatch: unparsable input fails open"] = ("2", "ADR 0011: a payload the service cannot read fails closed (HTTP error, curl -f, exit 2)"),
    };

    // {temp} in a vector is a host path (Windows form) whose files live in the fixture's folder.
    private readonly HostFixture _fixture = new("terroir-vectors-");

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public void Secret_leak_vectors_match_the_old_guard()
    {
        var doc = Load("core/secret-leak.json");
        var secrets = JsonSerializer.Deserialize(Fixture(doc, "{secrets}"), TestJson.Default.DictionaryStringString)!;

        AssertAll(doc, v =>
        {
            var found = LeakScan.Of(new FixedSecretSource(secrets), v.Input.GetProperty("Text").GetString()!);
            return string.Join(",", found);
        });
    }

    [Fact]
    public void Secret_leak_through_the_dispatcher_on_PostToolUse()
    {
        // Each leak vector as a tool's output, through every rule the service runs, with the secrets
        // registered in a SecretStore (what the service reads), enforcing: a vector that names a
        // secret is refused by core.secret-leak, one that names none passes.
        var doc = Load("core/secret-leak.json");
        var secrets = JsonSerializer.Deserialize(Fixture(doc, "{secrets}"), TestJson.Default.DictionaryStringString)!;
        using var data = new TempDir();
        var store = new SecretStore(data.Path);
        foreach (var (name, value) in secrets)
        {
            store.Set(name, value);
        }

        var dispatcher = new Dispatcher(
            ServiceRules.Build(new Core.Control.ControlStore(data.Path).Read, new ProjectAccessRule([], _fixture.Paths), RemoteWritePolicy.Core,
                _ => new Core.Projects.FileClaimStore(Path.Combine(data.Path, "claims"))),
            new JsonLinesAuditSink(Path.Combine(data.Path, "audit")));

        AssertAll(doc, v =>
        {
            var context = new HookContext(HookPayload.Parse(PostToolUse(v.Input.GetProperty("Text").GetString()!), "PostToolUse"), _fixture.Paths,
                store, new RuleOptions());
            var answer = dispatcher.Answer(context, DispatchMode.Enforce);
            if (answer == "{}")
            {
                return "";
            }

            Assert.StartsWith("{\"decision\":\"block\",\"reason\":\"[core.secret-leak] SECRET LEAK:", answer, StringComparison.Ordinal);
            var named = secrets.Keys.Where(n => answer.Contains(n, StringComparison.Ordinal)).Order(StringComparer.Ordinal);
            return string.Join(",", named);
        });

        // Neither an answer nor the audit holds a value, in any form (escaped slashes and JSON escapes included).
        var audit = string.Concat(Directory.GetFiles(Path.Combine(data.Path, "audit")).Select(File.ReadAllText));
        Assert.Contains("core.secret-leak:deny", audit, StringComparison.Ordinal);
        foreach (var value in secrets.Values)
        {
            foreach (var form in new[] { value, Convert.ToBase64String(Encoding.UTF8.GetBytes(value)), Convert.ToBase64String(Encoding.UTF8.GetBytes(":" + value)) })
            {
                Assert.DoesNotContain(form, audit, StringComparison.Ordinal);
                Assert.DoesNotContain(form.Replace("/", "\\/", StringComparison.Ordinal), audit, StringComparison.Ordinal);
                Assert.DoesNotContain(JsonEncodedText.Encode(form).ToString(), audit, StringComparison.Ordinal);
            }
        }
    }

    // A PostToolUse payload holding the text: a JSON text (a payload fragment) as its tool_response,
    // verbatim, any other text as its stdout. Non-ASCII and + stay as they are (Claude Code's encoder
    // escapes neither); a \/ in the text stands for a slash its encoder escaped.
    private static string PostToolUse(string text)
    {
        if (LeakScan.Decoded(text) != "" && text.TrimStart().StartsWith('{'))
        {
            return "{\"session_id\":\"vector\",\"hook_event_name\":\"PostToolUse\",\"tool_name\":\"Bash\",\"cwd\":\"C:\\\\work\"," +
                "\"tool_input\":{\"command\":\"example\"},\"tool_response\":" + text + "}";
        }

        var stdout = "\"" + System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping.Encode(text)
            .Replace("\\\\/", "\\/", StringComparison.Ordinal) + "\"";
        return "{\"session_id\":\"vector\",\"hook_event_name\":\"PostToolUse\",\"tool_name\":\"Bash\",\"cwd\":\"C:\\\\work\"," +
            "\"tool_input\":{\"command\":\"example\"},\"tool_response\":{\"stdout\":" + stdout + ",\"stderr\":\"\"}}";
    }

    [Fact]
    public void Em_dash_vectors_match_the_old_guard()
    {
        var doc = Load("core/written-text.json");
        Materialise(doc);

        AssertAll(doc, v =>
        {
            if (v.Kind == "dispatch")
            {
                return ExitCode(Dispatch(v.Input.GetProperty("Json").GetString()!, "PreToolUse", requireCard: false));
            }

            var cwd = v.Input.TryGetProperty("Cwd", out var c) ? c.GetString()! : ProjectRoot;
            var json = Payload(v.Input.GetProperty("Tool").GetString()!, cwd, Subst(v.Input.GetProperty("In").GetRawText(), json: true));
            var verdict = new EmDashRule().Evaluate(Context(json, "PreToolUse", requireCard: false));
            return verdict.Decision == Decision.Deny ? "deny" : "allow";
        });
    }

    [Fact]
    public void Commit_message_vectors_match_the_old_guard()
    {
        var doc = Load("core/commit-message.json");
        Materialise(doc);

        AssertAll(doc, v =>
        {
            var command = Subst(v.Input.GetProperty("Cmd").GetString()!, json: false);
            switch (v.Kind)
            {
                case "stage":
                    return CommitAnalysis.CommitStages(command).Count.ToString();
                case "dispatch":
                    return ExitCode(Dispatch(Payload("Bash", ProjectRoot + @"\.claude", ToolInput(command)), "PreToolUse", requireCard: false));
                default:
                    var requireCard = v.Input.GetProperty("Kind").GetString() == "card";
                    var verdict = new CommitMessageRule().Evaluate(Context(Payload("Bash", ProjectRoot, ToolInput(command)), "PreToolUse", requireCard));
                    return verdict.Decision == Decision.Deny ? "refuse" : "ok";
            }
        });
    }

    // --- helpers -----------------------------------------------------------------------------------

    private sealed record Vector(string Id, string Name, string Kind, JsonElement Input, string Expect);

    private static void AssertAll(JsonElement doc, Func<Vector, string> evaluate)
    {
        var failures = new List<string>();
        var count = 0;
        foreach (var e in doc.GetProperty("vectors").EnumerateArray())
        {
            count++;
            var expect = e.GetProperty("expect");
            var v = new Vector(e.GetProperty("id").GetString()!, e.GetProperty("name").GetString()!, e.GetProperty("kind").GetString()!,
                e.GetProperty("input"), expect.ValueKind == JsonValueKind.String ? expect.GetString()! : expect.GetRawText());
            var wanted = DeliberateDeviations.TryGetValue(v.Name, out var dev) ? dev.NewVerdict : v.Expect;
            string got;
            try
            {
                got = evaluate(v);
            }
            catch (Exception ex)
            {
                got = "exception: " + ex.Message;
            }

            if (got != wanted)
            {
                failures.Add($"{v.Id} got [{got}] expect [{wanted}] {v.Name}");
            }
        }

        Assert.True(count > 0, "no vectors");
        Assert.True(failures.Count == 0, $"{failures.Count} of {count} vectors failed:\n" + string.Join("\n", failures));
    }

    private static JsonElement Load(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "terroir.slnx")))
        {
            dir = dir.Parent;
        }

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir!.FullName, "tests", "vectors", relative)));
        return doc.RootElement.Clone();
    }

    private static string Fixture(JsonElement doc, string path) =>
        doc.GetProperty("fixtures").EnumerateArray().First(f => f.GetProperty("path").GetString() == path).GetProperty("content").GetString()!;

    private void Materialise(JsonElement doc)
    {
        foreach (var f in doc.GetProperty("fixtures").EnumerateArray())
        {
            var path = f.GetProperty("path").GetString()!;
            if (!path.StartsWith("{temp}", StringComparison.Ordinal))
            {
                continue;
            }

            _fixture.Write(path["{temp}".Length..].TrimStart('/', '\\'), f.GetProperty("content").GetString()!);
        }
    }

    // {temp} becomes this test's folder as the host writes it, JSON-escaped when it sits inside JSON text.
    private string Subst(string s, bool json) =>
        s.Replace("{temp}", json ? JsonEncodedText.Encode(_fixture.HostRoot).ToString() : _fixture.HostRoot);

    private static string ToolInput(string command)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("command", command);
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string Payload(string tool, string cwd, string toolInputJson)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("session_id", "vector");
            w.WriteString("tool_name", tool);
            w.WriteString("cwd", cwd);
            w.WritePropertyName("tool_input");
            w.WriteRawValue(toolInputJson);
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private HookContext Context(string json, string hookEvent, bool requireCard) =>
        new(HookPayload.Parse(json, hookEvent), _fixture.Paths,
            new FixedSecretSource(new Dictionary<string, string>()), new RuleOptions(requireCard));

    // Through the dispatcher in enforce mode, as the hook would answer; null when the payload cannot be read.
    private DispatchResult? Dispatch(string json, string hookEvent, bool requireCard)
    {
        try
        {
            return new Dispatcher(CoreRules.All, new NullAuditSink()).Evaluate(Context(json, hookEvent, requireCard));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // The exit code the curl shim gives: 2 for a deny or an unreadable payload (fail closed), else 0.
    private static string ExitCode(DispatchResult? result) =>
        result is null || result.Decision == Decision.Deny ? "2" : "0";
}

[System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class TestJson : System.Text.Json.Serialization.JsonSerializerContext;

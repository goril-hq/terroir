using System.Text;
using System.Text.Encodings.Web;
using Terroir.Core.Control;
using Terroir.Core.Hooks;
using Terroir.Core.Projects;
using Terroir.Core.Rules;

namespace Terroir.Tests;

/// <summary>
/// The leak detector end to end (audit CTRL-01, ruling R-PF3): a secret registered in the
/// <see cref="SecretStore"/> of the data root, passed to the rules through <see cref="HookContext"/>
/// as the service does, is caught in a tool's output or input by every rule the service runs. The
/// answer and the audit name the secret, never its value in any form.
/// </summary>
public sealed class SecretLeakDispatchTests : IDisposable
{
    private const string Ascii = "example-secret-0001-qwzvbnmkdjfh";

    // Non-ASCII, and its base64 (UTF-8) holds a slash: the escaped-slash form is exercised too.
    private const string NonAscii = "example-secret-0003-\u00e9\u00e8\u00ea\u00eb\u00ff?";

    // A quote, a backslash and a tab: JSON-escaped in the payload, found in its decoded view.
    private const string Escaped = "example-secret-0007\"q\\b\tt";

    private readonly TempDir _data = new();
    private readonly HostFixture _fixture = new("terroir-leak-");
    private readonly SecretStore _store;
    private readonly Dispatcher _dispatcher;

    public SecretLeakDispatchTests()
    {
        _store = new SecretStore(_data.Path);
        _store.Set("EXAMPLE_TOKEN", Ascii);
        _store.Set("EXAMPLE_SECRET", NonAscii);
        _store.Set("EXAMPLE_PASSWORD", Escaped);
        _dispatcher = new Dispatcher(
            ServiceRules.Build(new ControlStore(_data.Path).Read, new ProjectAccessRule([], _fixture.Paths), RemoteWritePolicy.Core,
                _ => new FileClaimStore(Path.Combine(_data.Path, "claims"))),
            new JsonLinesAuditSink(Path.Combine(_data.Path, "audit")));
    }

    public void Dispose()
    {
        _fixture.Dispose();
        _data.Dispose();
    }

    public static TheoryData<string, string, string> Leaks()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var (name, value) in new[] { ("EXAMPLE_TOKEN", Ascii), ("EXAMPLE_SECRET", NonAscii), ("EXAMPLE_PASSWORD", Escaped) })
        {
            foreach (var form in Forms(value))
            {
                data.Add(name, form, "Bash");
                data.Add(name, form, "Write");
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Leaks))]
    public void A_registered_secret_is_caught_by_name_never_by_value(string name, string form, string tool)
    {
        var answer = _dispatcher.Answer(Context(tool, form), DispatchMode.Enforce);

        Assert.StartsWith("{\"decision\":\"block\",\"reason\":\"[core.secret-leak] SECRET LEAK: the value of " + name + " appeared in this " + tool + " call",
            answer, StringComparison.Ordinal);
        var audit = AuditText();
        Assert.Contains("core.secret-leak:deny", audit, StringComparison.Ordinal);
        foreach (var value in new[] { Ascii, NonAscii, Escaped })
        {
            foreach (var f in Forms(value).SelectMany(f => new[] { f, JavaScriptEncoder.UnsafeRelaxedJsonEscaping.Encode(f) }))
            {
                Assert.DoesNotContain(f, answer, StringComparison.Ordinal);
                Assert.DoesNotContain(f, audit, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void Text_without_a_registered_value_passes()
    {
        Assert.Equal("{}", _dispatcher.Answer(Context("Bash", Ascii[..^1]), DispatchMode.Enforce));
        Assert.Equal("{}", _dispatcher.Answer(Context("Write", "token=<redacted>"), DispatchMode.Enforce));
    }

    [Fact]
    public void A_removed_secret_is_no_longer_caught()
    {
        Assert.True(_store.Remove("EXAMPLE_TOKEN"));

        Assert.Equal("{}", _dispatcher.Answer(Context("Bash", Ascii), DispatchMode.Enforce));
        Assert.StartsWith("{\"decision\":\"block\"", _dispatcher.Answer(Context("Bash", NonAscii), DispatchMode.Enforce), StringComparison.Ordinal);
    }

    [Fact]
    public void The_store_is_the_secret_source()
    {
        ISecretSource source = _store;

        Assert.Equal(3, source.Count);
        Assert.Equal(["EXAMPLE_SECRET", "EXAMPLE_TOKEN"], source.Find(Ascii + " " + NonAscii));
        Assert.Empty(source.Find("nothing here"));
    }

    [Fact]
    public void A_store_it_cannot_read_is_reported_without_a_path_or_a_value()
    {
        File.WriteAllText(_store.Path, "{ not json");

        foreach (var _ in new[] { 1, 2 })
        {
            var result = _dispatcher.Evaluate(Context("Bash", Ascii));
            Assert.Equal(Decision.Deny, result.Decision);
            Assert.Equal(Decision.Deny, Assert.Single(result.Verdicts, v => v.RuleId == "core.secret-leak").Decision);
            var answer = _dispatcher.Answer(Context("Bash", Ascii), DispatchMode.Enforce);

            Assert.StartsWith("{\"decision\":\"block\",\"reason\":\"[core.secret-leak] the leak detector cannot read its secret store", answer, StringComparison.Ordinal);
            Assert.Contains("run terroir doctor", answer, StringComparison.Ordinal);
            Assert.DoesNotContain("secrets.json", answer, StringComparison.Ordinal);
            Assert.DoesNotContain(JavaScriptEncoder.UnsafeRelaxedJsonEscaping.Encode(_data.Path), answer, StringComparison.Ordinal);
            Assert.DoesNotContain(Ascii, answer, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_split_value_is_not_a_leak()
    {
        var json = "{\"session_id\":\"s\",\"tool_name\":\"Bash\",\"cwd\":\"C:\\\\work\",\"tool_input\":{\"command\":\"example\"}," +
            "\"tool_response\":{\"stdout\":\"" + Ascii[..10] + "\",\"stderr\":\"" + Ascii[10..] + "\"}}";
        var context = new HookContext(HookPayload.Parse(json, "PostToolUse"), _fixture.Paths, _store, new RuleOptions());

        Assert.Equal("{}", _dispatcher.Answer(context, DispatchMode.Enforce));
    }

    // The value, base64 of the value and of ":" + value (UTF-8), each also with "/" written "\/".
    private static IEnumerable<string> Forms(string value)
    {
        foreach (var form in new[] { value, Convert.ToBase64String(Encoding.UTF8.GetBytes(value)), Convert.ToBase64String(Encoding.UTF8.GetBytes(":" + value)) })
        {
            yield return form;
            if (form.Contains('/'))
            {
                yield return form.Replace("/", "\\/", StringComparison.Ordinal);
            }
        }
    }

    // A lone surrogate escape (truncated output, or added on purpose) parses, but GetString throws on
    // it: it must never blind the detector. Each stdout is JSON string content, written as sent.
    [Theory]
    [InlineData("x\\ud800y " + Ascii, "EXAMPLE_TOKEN")]
    [InlineData(Ascii + " \\udfff", "EXAMPLE_TOKEN")]
    [InlineData("\\ud800 example-secret-0007\\\"q\\\\b\\tt", "EXAMPLE_PASSWORD")]
    [InlineData("example-secret-0007\\\"q\\\\b\\tt\\udc00\\ud800", "EXAMPLE_PASSWORD")]
    [InlineData("\\ud800", "")]
    [InlineData("a\\udc00\\ud800b\\ud800", "")]
    public void A_lone_surrogate_never_blinds_the_detector(string stdout, string expected)
    {
        var json = "{\"session_id\":\"s\",\"tool_name\":\"Bash\",\"cwd\":\"C:\\\\work\",\"tool_input\":{\"command\":\"example\"}," +
            "\"tool_response\":{\"stdout\":\"" + stdout + "\",\"stderr\":\"\"}}";
        var context = new HookContext(HookPayload.Parse(json, "PostToolUse"), _fixture.Paths, _store, new RuleOptions());

        var answer = _dispatcher.Answer(context, DispatchMode.Enforce);

        if (expected == "")
        {
            Assert.Equal("{}", answer);
        }
        else
        {
            Assert.StartsWith("{\"decision\":\"block\",\"reason\":\"[core.secret-leak] SECRET LEAK: the value of " + expected + " appeared", answer, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Decode_reads_every_escape_and_never_throws()
    {
        Assert.Equal("a\0q\"b\\c/d\te\n\b\f\r\0", HookPayload.Decode("{\"a\":\"q\\\"b\\\\c\\/d\\te\\n\\b\\f\\r\"}"));
        // A pair (escaped or raw) stays a pair; a lone surrogate becomes U+FFFD and the string goes on.
        Assert.Equal("x\0\ud83d\ude00 \ud83d\ude00\0", HookPayload.Decode("{\"x\":\"\\ud83d\\ude00 \ud83d\ude00\"}"));
        Assert.Equal("x\0\ufffdy\ufffd\ufffdz\ufffd\0", HookPayload.Decode("{\"x\":\"\\ud800y\\udc00\\ud800z\\ud800\"}"));
        Assert.Equal("s\0", HookPayload.Decode("[1,true,null,\"s\"]"));
    }

    [Fact]
    public void Decode_keeps_a_bad_or_cut_escape_and_never_throws()
    {
        // Not valid JSON (the parser refuses it first), but Decode is public: it must stay safe.
        Assert.Equal("\\u12\0", HookPayload.Decode("\"\\u12\""));
        Assert.Equal("\\uZZZZ\0", HookPayload.Decode("\"\\uZZZZ\""));
        // A \u escape that ends the text exactly is still read.
        Assert.Equal("A\0", HookPayload.Decode("\"\\u0041"));
        // A backslash, or a \u, cut by the end of the text.
        Assert.Equal("ab\\\0", HookPayload.Decode("\"ab\\"));
        Assert.Equal("\\u00\0", HookPayload.Decode("\"\\u00"));
    }

    [Fact]
    public void Nothing_watched_means_no_scan_and_no_decoded_view()
    {
        using var empty = new TempDir();
        var payload = HookPayload.Parse(EscapedPayload(Escaped), "PostToolUse");

        var verdict = new SecretLeakRule().Evaluate(new HookContext(payload, _fixture.Paths, new SecretStore(empty.Path), new RuleOptions()));

        Assert.Equal(Decision.None, verdict.Decision);
        Assert.False(payload.IsDecoded);
    }

    [Fact]
    public void Every_secret_found_raw_means_no_decoded_view()
    {
        using var one = new TempDir();
        var store = new SecretStore(one.Path);
        store.Set("EXAMPLE_TOKEN", Ascii);
        var payload = HookPayload.Parse(EscapedPayload(Ascii), "PostToolUse");

        var verdict = new SecretLeakRule().Evaluate(new HookContext(payload, _fixture.Paths, store, new RuleOptions()));

        Assert.Equal(Decision.Deny, verdict.Decision);
        Assert.False(payload.IsDecoded);
        // With a secret not found raw, the decoded view is built.
        var again = HookPayload.Parse(EscapedPayload(Ascii), "PostToolUse");
        new SecretLeakRule().Evaluate(new HookContext(again, _fixture.Paths, _store, new RuleOptions()));
        Assert.True(again.IsDecoded);
    }

    [Fact]
    public void Names_are_sorted_when_found_in_both_views()
    {
        // EXAMPLE_TOKEN is found raw; EXAMPLE_PASSWORD only in the decoded view.
        var payload = HookPayload.Parse(EscapedPayload(Ascii + " " + Escaped), "PostToolUse");

        var verdict = new SecretLeakRule().Evaluate(new HookContext(payload, _fixture.Paths, _store, new RuleOptions()));

        Assert.StartsWith("SECRET LEAK: the value of EXAMPLE_PASSWORD, EXAMPLE_TOKEN appeared", verdict.Reason, StringComparison.Ordinal);
    }

    public static TheoryData<string> StoreFailures() => ["io", "access", "data"];

    [Theory]
    [MemberData(nameof(StoreFailures))]
    public void A_store_that_fails_is_a_deny_that_names_no_path(string failure)
    {
        var payload = HookPayload.Parse(EscapedPayload(Ascii), "PostToolUse");

        var verdict = new SecretLeakRule().Evaluate(new HookContext(payload, _fixture.Paths, new FailingSource(failure), new RuleOptions()));

        Assert.Equal(Decision.Deny, verdict.Decision);
        Assert.StartsWith("the leak detector cannot read its secret store", verdict.Reason, StringComparison.Ordinal);
        Assert.Contains("The call itself ran: keep working", verdict.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain(FailingSource.Where, verdict.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_fixed_source_counts_its_secrets()
    {
        var source = new FixedSecretSource(new Dictionary<string, string> { ["EXAMPLE_TOKEN"] = Ascii, ["EXAMPLE_SECRET"] = NonAscii });

        Assert.Equal(2, source.Count);
        Assert.Same(source, source.Current());
    }

    private sealed class FailingSource(string failure) : ISecretSource
    {
        public const string Where = "C:\\secret-store-folder";

        public int Count => throw Failure();

        public IReadOnlyList<string> Find(string text) => throw Failure();

        public ISecretSource Current() => throw Failure();

        private Exception Failure() => failure switch
        {
            "io" => new IOException("cannot open " + Where),
            "access" => new UnauthorizedAccessException("denied " + Where),
            _ => new InvalidDataException("corrupt " + Where),
        };
    }

    // A PostToolUse Bash payload whose stdout is the text, JSON-escaped as Claude Code writes it.
    private static string EscapedPayload(string text) =>
        "{\"session_id\":\"s\",\"tool_name\":\"Bash\",\"cwd\":\"C:\\\\work\",\"tool_input\":{\"command\":\"example\"}," +
        "\"tool_response\":{\"stdout\":\"" + JavaScriptEncoder.UnsafeRelaxedJsonEscaping.Encode(text) + "\",\"stderr\":\"\"}}";

    // PostToolUse of a Bash call printing the text, or of a Write whose content holds it. JSON as
    // Claude Code writes it: non-ASCII and + unescaped; a \/ in the text stands for an escaped slash.
    private HookContext Context(string tool, string text)
    {
        var encoded = "\"" + JavaScriptEncoder.UnsafeRelaxedJsonEscaping.Encode(text).Replace("\\\\/", "\\/", StringComparison.Ordinal) + "\"";
        var cwd = JavaScriptEncoder.UnsafeRelaxedJsonEscaping.Encode(_fixture.HostRoot);
        var (input, response) = tool == "Bash"
            ? ("{\"command\":\"example\"}", "{\"stdout\":" + encoded + ",\"stderr\":\"\"}")
            : ("{\"file_path\":\"" + cwd + "\\\\notes.txt\",\"content\":" + encoded + "}", "{\"success\":true}");
        var json = "{\"session_id\":\"s\",\"hook_event_name\":\"PostToolUse\",\"tool_name\":\"" + tool + "\",\"cwd\":\"" + cwd + "\"," +
            "\"tool_input\":" + input + ",\"tool_response\":" + response + "}";
        return new HookContext(HookPayload.Parse(json, "PostToolUse"), _fixture.Paths, _store, new RuleOptions());
    }

    private string AuditText()
    {
        var dir = Path.Combine(_data.Path, "audit");
        return Directory.Exists(dir) ? string.Concat(Directory.GetFiles(dir).Select(File.ReadAllText)) : "";
    }
}

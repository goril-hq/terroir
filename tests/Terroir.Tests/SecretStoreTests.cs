using System.Text;
using System.Text.Json;
using Terroir.Core.Hooks;
using Terroir.Core.Rules;

namespace Terroir.Tests;

/// <summary>
/// The machine-wide secret store (audit CTRL-01, decision D4): it keeps a hash of each form of a
/// value, never the value, and finds a value in a text the way <see cref="SecretLeakRule.Find"/>
/// does. In the timing collection, for its megabyte budget.
/// </summary>
[Collection(nameof(GuardPerformanceTests))]
public sealed class SecretStoreTests : IDisposable
{
    // Obviously fake values, at least 16 characters.
    private const string Fake = "fake-value-0123456789/abcdef+xyz";
    private const string Other = "another-fake-value-9876543210";

    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private SecretStore NewStore() => new(_dir.Path);

    [Fact]
    public void Find_matches_every_form_the_fixed_source_matches()
    {
        var doc = LoadVectors("core/secret-leak.json");
        var secrets = JsonSerializer.Deserialize(Fixture(doc, "{secrets}"), TestJson.Default.DictionaryStringString)!;
        var store = NewStore();
        foreach (var (name, value) in secrets)
        {
            store.Set(name, value);
        }

        var count = 0;
        foreach (var v in doc.GetProperty("vectors").EnumerateArray())
        {
            var text = v.GetProperty("input").GetProperty("Text").GetString()!;
            var expected = v.GetProperty("expect").GetString()!;
            Assert.Equal(SecretLeakRule.Find(text, secrets), store.Find(text));
            Assert.Equal(SecretLeakRule.Find(LeakScan.Decoded(text), secrets), store.Find(LeakScan.Decoded(text)));
            Assert.Equal(expected, string.Join(",", LeakScan.Of(store, text)));
            count++;
        }

        Assert.True(count > 0, "no vectors");
        Assert.Equal(secrets.Count, store.Count);
    }

    [Fact]
    public void Find_sees_each_form_with_escaped_slashes()
    {
        var store = NewStore();
        store.Set("FAKE_A_PAT", Fake);
        var forms = new[]
        {
            Fake,
            Convert.ToBase64String(Encoding.UTF8.GetBytes(Fake)),
            Convert.ToBase64String(Encoding.UTF8.GetBytes(":" + Fake)),
        };

        foreach (var form in forms)
        {
            Assert.Equal(["FAKE_A_PAT"], store.Find("x " + form + " y"));
            Assert.Equal(["FAKE_A_PAT"], store.Find("x " + form.Replace("/", "\\/") + " y"));
        }

        Assert.Empty(store.Find(Fake[..^1]));
        Assert.Empty(store.Find(""));
    }

    [Fact]
    public void The_file_holds_no_value()
    {
        var store = NewStore();
        store.Set("FAKE_A_PAT", Fake);

        var file = File.ReadAllText(store.Path);

        Assert.DoesNotContain(Fake, file);
        Assert.DoesNotContain(Convert.ToBase64String(Encoding.UTF8.GetBytes(Fake)), file);
        Assert.DoesNotContain(Convert.ToBase64String(Encoding.UTF8.GetBytes(":" + Fake)), file);
        Assert.DoesNotContain(Fake[..16], file);
        Assert.Contains("\"schema\":\"apdlc-secrets/1\"", file);
        Assert.Contains("FAKE_A_PAT", file);
        Assert.Equal(Path.Combine(_dir.Path, "secrets.json"), store.Path);
    }

    [Fact]
    public void Set_refuses_a_short_value_or_a_bad_name()
    {
        var store = NewStore();

        var shortValue = Assert.Throws<ArgumentException>(() => store.Set("FAKE_A_PAT", "fifteen-chars-x"));
        Assert.Throws<ArgumentException>(() => store.Set("lower_case", Fake));
        Assert.Throws<ArgumentException>(() => store.Set("X", Fake));
        Assert.Throws<ArgumentException>(() => store.Set("1ABC", Fake));
        Assert.Throws<ArgumentException>(() => store.Set("A" + new string('B', 64), Fake));
        var twoLines = Assert.Throws<ArgumentException>(() => store.Set("FAKE_A_PAT", "first-line-fake-value\nsecond-line-fake-value"));

        Assert.DoesNotContain("fifteen-chars-x", shortValue.Message);
        Assert.DoesNotContain("first-line", twoLines.Message);
        Assert.Equal(0, store.Count);
        Assert.False(File.Exists(store.Path));
        store.Set("AB", "sixteen-chars-xy");
        Assert.Equal(["AB"], store.Names());
    }

    [Fact]
    public void Set_trims_line_endings_only()
    {
        var store = NewStore();
        store.Set("X_TOKEN", Fake + " \r\n");

        Assert.Equal(["X_TOKEN"], store.Find("a " + Fake + " b"));
        Assert.Empty(store.Find("a " + Fake + "\r"));
        Assert.Empty(store.Find(Fake));
    }

    [Fact]
    public void Remove_stops_watching()
    {
        var store = NewStore();
        store.Set("FAKE_A_PAT", Fake);
        store.Set("FAKE_B_TOKEN", Other);

        Assert.True(store.Remove("FAKE_A_PAT"));
        Assert.False(store.Remove("FAKE_A_PAT"));

        Assert.Empty(store.Find(Fake));
        Assert.Equal(["FAKE_B_TOKEN"], store.Find(Other));
        Assert.Equal(["FAKE_B_TOKEN"], store.Names());
        Assert.Equal(1, store.Count);
    }

    [Fact]
    public void Set_again_replaces_the_value()
    {
        var store = NewStore();
        store.Set("FAKE_A_PAT", Fake);
        store.Set("FAKE_A_PAT", Other);

        Assert.Empty(store.Find(Fake));
        Assert.Equal(["FAKE_A_PAT"], store.Find(Other));
        Assert.Equal(1, store.Count);
    }

    [Fact]
    public void A_second_store_sees_a_change()
    {
        var writer = NewStore();
        var reader = NewStore();
        Assert.Empty(reader.Find(Fake));
        Assert.Equal(0, reader.Count);

        writer.Set("FAKE_A_PAT", Fake);
        Assert.Equal(["FAKE_A_PAT"], reader.Find(Fake));

        writer.Set("FAKE_B_TOKEN", Other);
        Assert.Equal(["FAKE_A_PAT", "FAKE_B_TOKEN"], reader.Find(Fake + Other));

        writer.Remove("FAKE_A_PAT");
        Assert.Empty(reader.Find(Fake));
        Assert.Equal(["FAKE_B_TOKEN"], reader.Names());
    }

    [Fact]
    public void A_rewrite_of_the_same_length_is_read_by_its_write_time()
    {
        // Two stores, one name, values of the same length: their files have the same length.
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 19, 9, 0, 0, TimeSpan.Zero));
        var store = NewStore();
        store.Set("FAKE_A_PAT", "first-fake-value-0000000000", clock);
        using var other = new TempDir();
        new SecretStore(other.Path).Set("FAKE_A_PAT", "other-fake-value-1111111111", clock);
        var replacement = File.ReadAllBytes(Path.Combine(other.Path, "secrets.json"));
        Assert.Equal(new FileInfo(store.Path).Length, replacement.Length);
        Assert.Equal(["FAKE_A_PAT"], store.Find("first-fake-value-0000000000"));

        var written = File.GetLastWriteTimeUtc(store.Path);
        File.WriteAllBytes(store.Path, replacement);
        File.SetLastWriteTimeUtc(store.Path, written.AddSeconds(2));

        Assert.Empty(store.Find("first-fake-value-0000000000"));
        Assert.Equal(["FAKE_A_PAT"], store.Find("other-fake-value-1111111111"));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public void A_corrupt_file_is_refused_and_never_overwritten()
    {
        var store = NewStore();
        File.WriteAllText(store.Path, "{ not json");

        Assert.Throws<InvalidDataException>(() => store.Count);
        Assert.Throws<InvalidDataException>(() => store.Set("FAKE_A_PAT", Fake));
        Assert.Equal("{ not json", File.ReadAllText(store.Path));
    }

    [Fact]
    public void Writes_leave_no_temp_file()
    {
        var store = NewStore();
        store.Set("FAKE_A_PAT", Fake);
        store.Remove("FAKE_A_PAT");

        Assert.Equal(["secrets.json", "secrets.lock"], Directory.GetFiles(_dir.Path).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void A_megabyte_payload_is_parsed_decoded_and_scanned_in_budget()
    {
        // What the rule does per PostToolUse call: parse, build the decoded view, scan both views.
        var store = NewStore();
        store.Set("FAKE_A_PAT", Fake);
        store.Set("FAKE_B_TOKEN", Other);
        store.Set("FAKE_C_SECRET", "third-fake-secret-value-abcdefgh");
        store.Set("FAKE_D_QUOTE", "fourth-fake-\"quoted\"-value-00000");
        var stdout = new StringBuilder(1024 * 1024 + 64);
        var random = new Random(7);
        while (stdout.Length < 1024 * 1024)
        {
            stdout.Append((char)('a' + random.Next(26)));
            if (random.Next(64) == 0)
            {
                stdout.Append("\\\"\\t");
            }
        }

        stdout.Append(" fourth-fake-\\\"quoted\\\"-value-00000");
        var json = "{\"session_id\":\"s\",\"tool_name\":\"Bash\",\"cwd\":\"C:\\\\work\",\"tool_input\":{\"command\":\"example\"}," +
            "\"tool_response\":{\"stdout\":\"" + stdout + "\",\"stderr\":\"\"}}";
        IReadOnlyList<string> found = [];

        var median = Timing.Median(() =>
        {
            var payload = HookPayload.Parse(json, "PostToolUse");
            found = SecretLeakRule.Scan(store, payload.RawText, payload.DecodedText);
        });

        Assert.Equal(["FAKE_D_QUOTE"], found);
        Assert.True(median < TimeSpan.FromMilliseconds(500), $"parse, decode and scan took {median.TotalMilliseconds:0} ms over 1 MiB (budget 500 ms)");
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void Find_scans_a_megabyte_in_budget()
    {
        var store = NewStore();
        store.Set("FAKE_A_PAT", Fake);
        store.Set("FAKE_B_TOKEN", Other);
        store.Set("FAKE_C_SECRET", "third-fake-secret-value-abcdefgh");
        store.Set("FAKE_D_API_KEY", "fourth-fake/api+key-value-00000000000");
        var text = new StringBuilder(1024 * 1024 + 64);
        var random = new Random(7);
        while (text.Length < 1024 * 1024)
        {
            text.Append((char)('a' + random.Next(26)));
        }

        text.Append(' ').Append(Fake);
        var scanned = text.ToString();
        IReadOnlyList<string> found = [];

        var median = Timing.Median(() => found = store.Find(scanned));

        Assert.Equal(["FAKE_A_PAT"], found);
        Assert.True(median < TimeSpan.FromMilliseconds(500), $"Find took {median.TotalMilliseconds:0} ms over 1 MiB (budget 500 ms)");
    }

    [Fact]
    public void File_lock_is_exclusive_and_times_out()
    {
        var path = Path.Combine(_dir.Path, "sub", "x.lock");
        using (Terroir.Core.Platform.FileLock.Acquire(path, TimeSpan.FromSeconds(1)))
        {
            Assert.Throws<TimeoutException>(() => Terroir.Core.Platform.FileLock.Acquire(path, TimeSpan.FromMilliseconds(100)));
        }

        using var again = Terroir.Core.Platform.FileLock.Acquire(path, TimeSpan.FromMilliseconds(100));
    }

    private static JsonElement LoadVectors(string relative)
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
}

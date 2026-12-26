using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Terroir.Core.Platform;

namespace Terroir.Core.Hooks;

/// <summary>
/// The machine-wide secret store in the data root (audit CTRL-01, decision D4): the values the leak
/// detector watches for, registered by the user (elevated on a service install, through the nonce
/// door). It keeps no value: for each form a value can take in a transcript (the value, base64 of
/// the value, base64 of <c>":" + value</c>, each also with <c>/</c> written <c>\/</c>), its length
/// in UTF-16 code units, a 64-bit Rabin-Karp hash and a SHA-256 (of its UTF-16LE code units).
/// <see cref="Find"/> slides one rolling hash per distinct length over the text and confirms each
/// hit with SHA-256 of that substring: the exact-substring semantics of
/// <see cref="Rules.SecretLeakRule.Find"/>, linear per distinct length.
/// File: <c>{"schema":"apdlc-secrets/1","secrets":{"NAME":{"setAt":"...","forms":[{"length":n,"rk":"&lt;16 hex&gt;","sha256":"&lt;64 hex&gt;"}]}}}</c>.
/// Read without a lock, cached by the file's size and write time (like the control state); written
/// under <c>secrets.lock</c> with a temp file and a rename. A value never reaches a log, an answer,
/// an exception message or the audit.
/// </summary>
public sealed class SecretStore(string dataRoot) : ISecretSource
{
    public const string Schema = "apdlc-secrets/1";

    /// <summary>The shortest value registered: shorter ones would match ordinary text.</summary>
    public const int MinLength = 16;

    /// <summary>The Rabin-Karp base (the 64-bit FNV prime); the arithmetic is modulo 2^64.</summary>
    public const ulong Base = 1_099_511_628_211;

    private static readonly TimeSpan LockWait = TimeSpan.FromSeconds(5);

    private sealed record Form(int Length, ulong Rk, byte[] Sha256);

    private sealed record Entry(DateTimeOffset SetAt, Form[] Forms);

    // A file read once per stamp: its snapshot, or why it cannot be read (a corrupt file is not
    // parsed again on every call, only once it changes).
    private sealed record CacheEntry((long Length, DateTime Written) Stamp, Snapshot? State, string? Error);

    private CacheEntry? _cache;

    /// <summary><c>&lt;dataRoot&gt;/secrets.json</c>.</summary>
    public string Path => System.IO.Path.Combine(dataRoot, "secrets.json");

    public string LockPath => System.IO.Path.Combine(dataRoot, "secrets.lock");

    /// <summary>How many secrets are watched. Throws <see cref="InvalidDataException"/> on a file it cannot read.</summary>
    public int Count => Load().Entries.Count;

    /// <summary>The registered names, sorted ordinal.</summary>
    public IReadOnlyList<string> Names() => [.. Load().Entries.Keys];

    /// <summary>The names whose value appears in <paramref name="text"/> in any form, sorted ordinal.</summary>
    public IReadOnlyList<string> Find(string text) => Load().Find(text);

    /// <summary>The store as read now (one look at the file), frozen for the rest of a call.</summary>
    public ISecretSource Current() => Load();

    /// <summary>Null when <paramref name="name"/> reads <c>^[A-Z][A-Z0-9_]{1,63}$</c>; otherwise why not, never quoting it.</summary>
    public static string? NameProblem(string? name)
    {
        var ok = name is { Length: >= 2 and <= 64 } && name[0] is >= 'A' and <= 'Z'
            && name.All(c => c is (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_');
        // The name given is never quoted: a value typed where the name goes must not be printed back.
        return ok ? null : "a secret name is 2 to 64 characters of A-Z, 0-9 and _, starting with a letter (for example EXAMPLE_TOKEN); the one given is not";
    }

    /// <summary>The value as registered: CR and LF trimmed at the end only (a trailing space stays).</summary>
    public static string Clean(string value) => value.TrimEnd('\r', '\n');

    /// <summary>Null when the cleaned value can be registered; otherwise why not, never quoting it.</summary>
    public static string? ValueProblem(string cleaned) =>
        cleaned.Contains('\r') || cleaned.Contains('\n') ? "a secret value is one line"
        : cleaned.Length < MinLength ? $"a secret value is at least {MinLength.ToString(CultureInfo.InvariantCulture)} characters (this one has {cleaned.Length.ToString(CultureInfo.InvariantCulture)})"
        : null;

    /// <summary>Registers (or replaces) <paramref name="name"/>; its value is cleaned (<see cref="Clean"/>) and only hashes are stored.</summary>
    public void Set(string name, string value, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        var cleaned = Clean(value);
        if ((NameProblem(name) ?? ValueProblem(cleaned)) is { } problem)
        {
            throw new ArgumentException(problem);
        }

        var entry = new Entry((clock ?? TimeProvider.System).GetUtcNow(), FormsOf(cleaned));
        using (FileLock.Acquire(LockPath, LockWait))
        {
            var (entries, stamp) = ReadFresh();
            entries[name] = entry;
            Write(entries, stamp);
        }
    }

    /// <summary>Stops watching <paramref name="name"/>; false when it was not registered.</summary>
    public bool Remove(string name)
    {
        if (NameProblem(name) is { } problem)
        {
            throw new ArgumentException(problem);
        }

        using (FileLock.Acquire(LockPath, LockWait))
        {
            var (entries, stamp) = ReadFresh();
            if (!entries.Remove(name))
            {
                return false;
            }

            Write(entries, stamp);
            return true;
        }
    }

    private static Form[] FormsOf(string value)
    {
        var bases = new[]
        {
            value,
            Convert.ToBase64String(Encoding.UTF8.GetBytes(value)),
            Convert.ToBase64String(Encoding.UTF8.GetBytes(":" + value)),
        };
        var forms = new List<string>();
        foreach (var form in bases)
        {
            forms.Add(form);
            if (form.Contains('/'))
            {
                forms.Add(form.Replace("/", "\\/", StringComparison.Ordinal));
            }
        }

        return [.. forms.Distinct(StringComparer.Ordinal).Select(f => new Form(f.Length, Hash(f), Sha(f)))];
    }

    private static ulong Hash(ReadOnlySpan<char> text)
    {
        ulong h = 0;
        foreach (var c in text)
        {
            h = unchecked((h * Base) + c);
        }

        return h;
    }

    private static byte[] Sha(ReadOnlySpan<char> text) => SHA256.HashData(MemoryMarshal.AsBytes(text));

    private Snapshot Load()
    {
        var info = new FileInfo(Path);
        if (!info.Exists)
        {
            if (Directory.Exists(Path))
            {
                throw new InvalidDataException($"{Path} is a folder, not the secret store: remove it");
            }

            return Snapshot.Empty;
        }

        var stamp = (info.Length, info.LastWriteTimeUtc);
        if (Volatile.Read(ref _cache) is { } c && c.Stamp == stamp)
        {
            return c.State ?? throw new InvalidDataException(c.Error);
        }

        Snapshot state;
        try
        {
            state = new Snapshot(Parse(ReadShared(Path)));
        }
        catch (InvalidDataException e)
        {
            Volatile.Write(ref _cache, new CacheEntry(stamp, null, e.Message));
            throw;
        }

        Volatile.Write(ref _cache, new CacheEntry(stamp, state, null));
        return state;
    }

    // Under the lock: the file as it is now, never the cache, and its write time.
    private (SortedDictionary<string, Entry> Entries, DateTime? Stamp) ReadFresh()
    {
        var info = new FileInfo(Path);
        if (!info.Exists)
        {
            return Directory.Exists(Path)
                ? throw new InvalidDataException($"{Path} is a folder, not the secret store: remove it")
                : (new SortedDictionary<string, Entry>(StringComparer.Ordinal), null);
        }

        return (Parse(ReadShared(Path)), info.LastWriteTimeUtc);
    }

    private void Write(SortedDictionary<string, Entry> entries, DateTime? stamp)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("schema", Schema);
            w.WriteStartObject("secrets");
            foreach (var (name, entry) in entries)
            {
                w.WriteStartObject(name);
                w.WriteString("setAt", entry.SetAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
                w.WriteStartArray("forms");
                foreach (var form in entry.Forms)
                {
                    w.WriteStartObject();
                    w.WriteNumber("length", form.Length);
                    w.WriteString("rk", form.Rk.ToString("x16", CultureInfo.InvariantCulture));
                    w.WriteString("sha256", Convert.ToHexStringLower(form.Sha256));
                    w.WriteEndObject();
                }

                w.WriteEndArray();
                w.WriteEndObject();
            }

            w.WriteEndObject();
            w.WriteEndObject();
        }

        FileLock.WriteAtomic(Path, stream.ToArray(), stamp);
        Volatile.Write(ref _cache, null);
    }

    private static string ReadShared(string path)
    {
        // Share write and delete: a reader must not make the atomic replace of a write fail.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static SortedDictionary<string, Entry> Parse(string json)
    {
        static InvalidDataException Bad(string why) =>
            new($"secrets.json cannot be read ({why}): register the secrets again with terroir secret set after removing the file");

        var entries = new SortedDictionary<string, Entry>(StringComparer.Ordinal);
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("schema", out var schema) || schema.ValueKind != JsonValueKind.String || schema.GetString() != Schema
                || !root.TryGetProperty("secrets", out var secrets) || secrets.ValueKind != JsonValueKind.Object)
            {
                throw Bad($"not {Schema}");
            }

            foreach (var secret in secrets.EnumerateObject())
            {
                if (NameProblem(secret.Name) is not null || entries.ContainsKey(secret.Name))
                {
                    throw Bad("a bad or repeated name");
                }

                var value = secret.Value;
                if (value.ValueKind != JsonValueKind.Object
                    || !value.TryGetProperty("setAt", out var setAt) || setAt.ValueKind != JsonValueKind.String
                    || !DateTimeOffset.TryParseExact(setAt.GetString(), "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
                    || !value.TryGetProperty("forms", out var formsJson) || formsJson.ValueKind != JsonValueKind.Array)
                {
                    throw Bad($"the entry of {secret.Name}");
                }

                var forms = new List<Form>();
                foreach (var f in formsJson.EnumerateArray())
                {
                    if (f.ValueKind != JsonValueKind.Object
                        || !f.TryGetProperty("length", out var length) || !length.TryGetInt32(out var n) || n < 1
                        || !f.TryGetProperty("rk", out var rk) || rk.GetString() is not { Length: 16 } rkText
                        || !ulong.TryParse(rkText, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rkValue)
                        || !f.TryGetProperty("sha256", out var sha) || sha.GetString() is not { Length: 64 } shaText)
                    {
                        throw Bad($"a form of {secret.Name}");
                    }

                    forms.Add(new Form(n, rkValue, Convert.FromHexString(shaText)));
                }

                if (forms.Count == 0)
                {
                    throw Bad($"{secret.Name} has no form");
                }

                entries[secret.Name] = new Entry(at, [.. forms]);
            }
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException)
        {
            throw Bad(e.GetType().Name);
        }

        return entries;
    }

    /// <summary>One read of the file: its entries and, per distinct form length, what to look for.</summary>
    private sealed class Snapshot : ISecretSource
    {
        public static readonly Snapshot Empty = new(new SortedDictionary<string, Entry>(StringComparer.Ordinal));

        private readonly (int Length, ulong Power, (ulong Rk, byte[] Sha256, string Name)[] Items)[] _groups;

        public Snapshot(SortedDictionary<string, Entry> entries)
        {
            Entries = entries;
            _groups =
            [
                .. entries
                    .SelectMany(e => e.Value.Forms.Select(f => (f.Length, Item: (f.Rk, f.Sha256, Name: e.Key))))
                    .GroupBy(x => x.Length)
                    .Select(g => (g.Key, Power(g.Key), g.Select(x => x.Item).ToArray())),
            ];
        }

        public SortedDictionary<string, Entry> Entries { get; }

        public int Count => Entries.Count;

        public ISecretSource Current() => this;

        private static ulong Power(int length)
        {
            ulong p = 1;
            for (var i = 0; i < length; i++)
            {
                p = unchecked(p * Base);
            }

            return p;
        }

        public IReadOnlyList<string> Find(string text)
        {
            if (string.IsNullOrEmpty(text) || Entries.Count == 0)
            {
                return [];
            }

            var found = new HashSet<string>(StringComparer.Ordinal);
            var span = text.AsSpan();
            foreach (var (length, power, items) in _groups)
            {
                if (length > span.Length || found.Count == Entries.Count)
                {
                    continue;
                }

                var h = Hash(span[..length]);
                Check(span, 0, length, h, items, found);
                for (var i = length; i < span.Length; i++)
                {
                    h = unchecked((h * Base) + span[i] - (span[i - length] * power));
                    Check(span, i - length + 1, length, h, items, found);
                }
            }

            var names = found.ToList();
            names.Sort(StringComparer.Ordinal);
            return names;
        }

        private static void Check(ReadOnlySpan<char> text, int start, int length, ulong h, (ulong Rk, byte[] Sha256, string Name)[] items, HashSet<string> found)
        {
            foreach (var (rk, sha, name) in items)
            {
                if (rk == h && !found.Contains(name) && Sha(text.Slice(start, length)).AsSpan().SequenceEqual(sha))
                {
                    found.Add(name);
                }
            }
        }
    }
}

using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Terroir.Core.Projects;

/// <summary>Where claims are kept (SQLite later, ADR 0004; one JSON file per resource for now).</summary>
public interface IClaimStore
{
    Claim? Read(string resource);

    void Write(Claim claim);

    void ReleaseSession(string session);
}

/// <summary>What a claims folder says about one resource.</summary>
public enum ClaimState
{
    /// <summary>No claim file: nothing is held (or it was released).</summary>
    Free,

    /// <summary>A claim file naming a session.</summary>
    Held,

    /// <summary>The file cannot be read or understood (cut short, garbage, no access): not a release.</summary>
    Unreadable,
}

/// <summary>The answer of <see cref="FileClaimStore.Lookup"/>; <see cref="Claim"/> is set when a file was parsed.</summary>
public readonly record struct ClaimLookup(ClaimState State, Claim? Claim = null);

/// <summary>
/// One small JSON file per resource, <c>&lt;resource&gt;.json</c>, in the format the first Project's
/// own hooks keep (resource, session, since, last, detail), so either can read the other's during
/// the migration. A read-only store never writes. The service's own files add <c>in_legacy</c> when
/// the Project's own folder held the claim too (see <see cref="Claim.InLegacy"/>).
/// </summary>
public sealed class FileClaimStore(string directory, bool readOnly = false) : IClaimStore
{
    private static readonly object Gate = new();

    public Claim? Read(string resource) => Lookup(resource).Claim;

    /// <summary>
    /// The claim of a resource, told apart from "no file" and "a file that cannot be read": only the
    /// first is proof that nothing is held, so a caller that trusts an absence must not trust the second.
    /// </summary>
    public ClaimLookup Lookup(string resource)
    {
        if (PathOf(resource) is not { } path)
        {
            return new ClaimLookup(ClaimState.Unreadable);
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8).TrimStart('﻿'));
            var r = doc.RootElement;
            string S(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            var last = Time(S("last")) ?? DateTimeOffset.MinValue;
            var inLegacy = r.TryGetProperty("in_legacy", out var l) && l.ValueKind == JsonValueKind.True;
            var claim = new Claim(resource, S("session"), Time(S("since")) ?? last, last, S("detail"), inLegacy);

            // A file that names no session holds nothing a caller can compare with: not a release either.
            return new ClaimLookup(claim.Session == "" ? ClaimState.Unreadable : ClaimState.Held, claim);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return new ClaimLookup(ClaimState.Free);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return new ClaimLookup(ClaimState.Unreadable);
        }
    }

    public void Write(Claim claim)
    {
        if (readOnly || PathOf(claim.Resource) is not { } path)
        {
            return;
        }

        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("resource", claim.Resource);
            w.WriteString("session", claim.Session);
            w.WriteString("since", claim.Since.ToString("o", CultureInfo.InvariantCulture));
            w.WriteString("last", claim.Last.ToString("o", CultureInfo.InvariantCulture));
            w.WriteString("detail", claim.Detail);
            if (claim.InLegacy)
            {
                w.WriteBoolean("in_legacy", true);
            }

            w.WriteEndObject();
        }

        lock (Gate)
        {
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(path, stream.ToArray());
        }
    }

    public void ReleaseSession(string session)
    {
        if (readOnly || !Directory.Exists(directory))
        {
            return;
        }

        foreach (var f in Directory.GetFiles(directory, "*.json"))
        {
            var claim = Read(Path.GetFileNameWithoutExtension(f));
            if (claim?.Session == session)
            {
                try
                {
                    File.Delete(f);
                }
                catch (IOException)
                {
                }
            }
        }
    }

    // A resource name is a file name: nothing that could leave the folder.
    private string? PathOf(string resource) =>
        resource.Length == 0 || resource.IndexOfAny(['/', '\\', ':']) >= 0 || resource.Contains("..", StringComparison.Ordinal)
            ? null
            : Path.Combine(directory, resource + ".json");

    private static DateTimeOffset? Time(string s) =>
        DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) ? t : null;
}

using System.Globalization;
using System.Text;
using System.Text.Json;
using Terroir.Core.Platform;

namespace Terroir.Core.Projects;

/// <summary>Where claims are kept (SQLite later, ADR 0004; one JSON file per resource for now).</summary>
public interface IClaimStore
{
    Claim? Read(string resource);

    void Write(Claim claim);

    /// <summary>
    /// Compare and set: reads the resource again and writes <paramref name="claim"/> only when no
    /// other session's claim there <paramref name="blocks"/> it, with nothing able to write between the
    /// two. <paramref name="holder"/> is that claim when lost. Throws when the claim can be neither
    /// compared nor written (the lock not obtained, a file that cannot be read): that is not a win.
    /// </summary>
    ClaimTake Take(Claim claim, Func<Claim, bool> blocks, out Claim? holder);

    void ReleaseSession(string session);
}

/// <summary>The answer of <see cref="IClaimStore.Take"/>.</summary>
public enum ClaimTake
{
    /// <summary>The claim is written: the session holds the resource.</summary>
    Taken,

    /// <summary>Another session holds the resource; nothing was written.</summary>
    Lost,
}

/// <summary>A claim whose resource name cannot be a file name: the Project's claims mapping gives it.</summary>
public sealed class ClaimNameException() : InvalidOperationException("the resource name of this claim cannot be a file name");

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
/// Every write is made under <c>claims.lock</c>, which holds across processes, through a temp file
/// and a rename; reads take no lock and see the old claim or the new one, never a part. The lock is
/// waited for 2 seconds at most, less when the request has less left, then the write throws
/// <see cref="TimeoutException"/>.
/// </summary>
public sealed class FileClaimStore(string directory, bool readOnly = false) : IClaimStore
{
    private static readonly TimeSpan LockWait = TimeSpan.FromSeconds(2);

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
            var claim = Parse(resource, ReadShared(path));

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

    public ClaimTake Take(Claim claim, Func<Claim, bool> blocks, out Claim? holder)
    {
        holder = null;

        // Nothing would be recorded: never reported as taken.
        if (readOnly)
        {
            throw new InvalidOperationException("this store is read-only");
        }

        var path = PathOf(claim.Resource) ?? throw new ClaimNameException();

        using (Lock())
        {
            // Read under the lock: what the caller saw before may have changed since.
            if (Current(claim.Resource, path) is { } current && current.Session != claim.Session && blocks(current))
            {
                holder = current;
                return ClaimTake.Lost;
            }

            FileLock.WriteAtomic(path, Json(claim));
            return ClaimTake.Taken;
        }
    }

    public void Write(Claim claim)
    {
        if (readOnly || PathOf(claim.Resource) is not { } path)
        {
            return;
        }

        using (Lock())
        {
            FileLock.WriteAtomic(path, Json(claim));
        }
    }

    // The claim in the file, or null when there is none or the file does not parse (taken over). A
    // file that cannot be read throws: it may hold another session's claim.
    private static Claim? Current(string resource, string path)
    {
        try
        {
            return Parse(resource, ReadShared(path));
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static string ReadShared(string path)
    {
        // Shared with a writer. Where the system still refuses to replace an open file (Windows), the
        // write tries again: a read is short.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static Claim Parse(string resource, string json)
    {
        using var doc = JsonDocument.Parse(json.TrimStart('﻿'));
        var r = doc.RootElement;
        string S(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        var last = Time(S("last")) ?? DateTimeOffset.MinValue;
        var inLegacy = r.TryGetProperty("in_legacy", out var l) && l.ValueKind == JsonValueKind.True;
        return new Claim(resource, S("session"), Time(S("since")) ?? last, last, S("detail"), inLegacy);
    }

    private IDisposable Lock() => FileLock.Acquire(Path.Combine(directory, "claims.lock"), Deadline.Left(LockWait));

    private static byte[] Json(Claim claim)
    {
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

        return stream.ToArray();
    }

    public void ReleaseSession(string session)
    {
        if (readOnly || !Directory.Exists(directory))
        {
            return;
        }

        using var held = Lock();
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
            || resource.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            ? null
            : Path.Combine(directory, resource + ".json");

    private static DateTimeOffset? Time(string s) =>
        DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) ? t : null;
}

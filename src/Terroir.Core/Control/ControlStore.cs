using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using Terroir.Core.Platform;

namespace Terroir.Core.Control;

/// <summary>Who turned something on, when, and why.</summary>
public sealed record ControlEntry(string SetBy, DateTimeOffset SetAt, string Reason);

/// <summary>
/// The kill switch (global or per Project) and the revoked integrations per Project (SEC-11,
/// FR-029). An integration is a pack name (<c>azure-devops</c>, <c>tfvc</c>, <c>github</c>, <c>gitlab</c>) or an MCP server
/// (<c>mcp:&lt;server&gt;</c>). <paramref name="Version"/> grows with every change written.
/// </summary>
public sealed record ControlState(
    ControlEntry? KillAll,
    IReadOnlyDictionary<string, ControlEntry> KillProjects,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, ControlEntry>> Revoked,
    long Version = 0)
{
    public static ControlState Empty { get; } = new(null, new Dictionary<string, ControlEntry>(), new Dictionary<string, IReadOnlyDictionary<string, ControlEntry>>());

    /// <summary>The kill entry of a state that could not be read: it acts as the switch on, never as nothing switched off.</summary>
    public static ControlEntry Unreadable { get; } = new("terroir", DateTimeOffset.MinValue,
        "the control state could not be read: changes are stopped until it can be read. Run terroir kill to rewrite it.");

    /// <summary>The state file is gone though it existed (or a kill marker or the log shows it did).</summary>
    public static ControlEntry UnreadableMissing { get; } = new("terroir", DateTimeOffset.MinValue,
        "the control state file is missing though changes were made: changes are stopped until it is written again. Run terroir kill or terroir resume to write it.");

    /// <summary>A folder sits where the state file should be.</summary>
    public static ControlEntry UnreadableFolder { get; } = new("terroir", DateTimeOffset.MinValue,
        "a folder sits where the control state file should be: changes are stopped until the user removes it. Then run terroir kill or terroir resume.");

    /// <summary>The kill entry that applies to a Project (global first), or null.</summary>
    public ControlEntry? KillFor(string? projectId) =>
        KillAll ?? (projectId is not null && KillProjects.TryGetValue(projectId, out var e) ? e : null);

    public IReadOnlyDictionary<string, ControlEntry> RevokedFor(string? projectId) =>
        projectId is not null && Revoked.TryGetValue(projectId, out var r) ? r : new Dictionary<string, ControlEntry>();
}

/// <summary>A control change that stopped: the state is locked, corrupt or changed under it. Says what to do.</summary>
public sealed class ControlStateException(string message, Exception? inner = null) : IOException(message, inner)
{
}

/// <summary>
/// The control state in the data root (<c>control.json</c>, moving to the <c>control</c> table of
/// system.db with I3, data-model.md), and every change appended to <c>control-log.jsonl</c>. Read by
/// the service on each call, cached by file size and time, so a change applies to the next call.
/// A state that cannot be read acts as the kill switch on (see <see cref="Read"/>).
/// <para>
/// Tightening (kill, revoke) is never blockable: it takes <c>control.lock</c> when it can, and
/// without it when it cannot, re-reads and merges onto what it finds, and retries until it lands.
/// Loosening (resume, restore) needs the lock and stops, and says so, when the state changed
/// between its read and its replace. The test seam <c>beforeReplace</c> runs between the two.
/// </para>
/// <para>
/// <c>own</c> gives a file the owner a service install wants. It gets the path and, only for a file
/// the lift has just created, its open handle. Only loosening calls it, for each file it writes and
/// before the state is replaced: when it fails, the lift stops and the state stands. A kill never
/// calls it, so an owner can never stop one. With <c>own</c>, on Linux and macOS, the lift is root in
/// a folder of the service account: it opens the lock, the log, the state and the kill markers
/// without following a link or waiting on a pipe.
/// </para>
/// </summary>
public sealed class ControlStore(string dataRoot, Func<string, string>? readState = null, Action? beforeReplace = null, Action<string, SafeFileHandle?>? own = null)
{
    private static readonly object Gate = new();
    private static readonly TimeSpan LockWait = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan TightenLockWait = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan TightenBudget = TimeSpan.FromMilliseconds(800);
    private static readonly TimeSpan ReplaceWaitKill = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan ReplaceWaitLift = TimeSpan.FromSeconds(3);
    private const string MarkerPattern = "control.kill.*";
    private const int MaxMarkers = 256;
    private const int MaxMarkerBytes = 64 * 1024;
    private const int MaxStateBytes = 16 * 1024 * 1024;
    private const long TransientMs = 2000;

    // One immutable reference, read and written with Volatile: a reader never sees a torn pair.
    private sealed record CacheEntry((long Length, DateTime Written) Stamp, ControlState State, long VerifiedAt);

    private CacheEntry? _cache;
    private bool _seen;

    public string StatePath => Path.Combine(dataRoot, "control.json");

    public string LogPath => Path.Combine(dataRoot, "control-log.jsonl");

    public string LockPath => Path.Combine(dataRoot, "control.lock");

    // A lift by root in the folder of the service account (Linux and macOS), which could put anything there.
    [UnsupportedOSPlatformGuard("windows")]
    private bool AsRoot => own is not null && !OperatingSystem.IsWindows();

    // Share write and delete: a reader must not make the atomic replace of a change fail.
    private FileStream OpenShared(string path) =>
        AsRoot ? NoFollow.OpenRead(path) : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private string ReadShared(string path)
    {
        if (AsRoot)
        {
            // Not by its length: a file can grow while it is read. A mark at its start is no part of the JSON.
            return ReadUpTo(path, MaxStateBytes).TrimStart('\uFEFF');
        }

        using var stream = OpenShared(path);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static ControlState Stopped(ControlEntry? why = null) => new(why ?? ControlState.Unreadable, ControlState.Empty.KillProjects, ControlState.Empty.Revoked);

    /// <summary>
    /// The state. One that cannot be read (locked, no rights, corrupt, replaced by a folder, gone
    /// after it existed) acts as the switch on, <see cref="ControlState.Unreadable"/>: never as
    /// nothing switched off. Only a state file that never existed is empty: not for this store, nor
    /// in the log of changes, nor as a kill marker. The copy read before is used while the file is
    /// unchanged (size and time), and for a failure to look at the file (a sharing violation during a
    /// replace) within 2 s of the last check. Kill markers (<c>control.kill.*</c>) are merged on top.
    /// It takes no lock, so a read never waits (the dispatcher calls it on the deadline paths).
    /// </summary>
    public ControlState Read()
    {
        var state = ReadFile();
        if (state.KillAll is not null && state.KillAll.SetAt == DateTimeOffset.MinValue)
        {
            return state;
        }

        MarkerSet set;
        try
        {
            set = ListMarkers();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Stopped();
        }

        if (set.Items.Length == 0 && !set.Unreadable)
        {
            return state;
        }

        // The same state and the same listing: the merged state of the last read.
        if (Volatile.Read(ref _merged) is { } m && ReferenceEquals(m.Base, state) && m.Signature == set.Signature)
        {
            return m.Result;
        }

        var result = ApplyMarkers(state, set.Items);
        if (set.Unreadable)
        {
            // Too many, too big, unreadable or past the deadline: a kill of everything.
            result = result with { KillAll = result.KillAll ?? ControlState.Unreadable };
        }

        if (!set.Partial)
        {
            Volatile.Write(ref _merged, new MergedEntry(state, set.Signature, result));
        }

        return result;
    }
    private ControlState ReadFile()
    {
        var now = Environment.TickCount64;
        (long Length, DateTime Written)? stamp = null;
        try
        {
            var info = new FileInfo(StatePath);
            if (!info.Exists)
            {
                if (Directory.Exists(StatePath))
                {
                    return Stopped(ControlState.UnreadableFolder);
                }

                // Never existed: not for this store, not in the log of changes, no marker.
                return Volatile.Read(ref _seen) || LogHasChanges() || Markers().Length > 0 ? Stopped(ControlState.UnreadableMissing) : ControlState.Empty;
            }

            Volatile.Write(ref _seen, true);
            stamp = (info.Length, info.LastWriteTimeUtc);
            if (Volatile.Read(ref _cache) is { } c && c.Stamp == stamp)
            {
                Volatile.Write(ref _cache, c with { VerifiedAt = now });
                return c.State;
            }

            var state = Parse(readState is null ? ReadShared(StatePath) : readState(StatePath));
            Volatile.Write(ref _cache, new CacheEntry(stamp.Value, state, now));
            return state;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            // Only a failure to look at the file, shortly after it was last seen unchanged, is served
            // from the copy. A file that changed and cannot be read, or is corrupt, is stopped.
            return stamp is null && e is not JsonException && Volatile.Read(ref _cache) is { } c && now - c.VerifiedAt <= TransientMs
                ? c.State
                : Stopped();
        }
    }

    // The kill markers: control.kill.<guid>, each a kill (or revoke) written as a new file, which a
    // reader holding the state file cannot prevent. Sorted, so two listings compare.
    private string[] Markers()
    {
        try
        {
            return Directory.GetFiles(dataRoot, MarkerPattern).Order(StringComparer.Ordinal).ToArray();
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
    }

    private bool LogHasChanges() => new FileInfo(LogPath) is { Exists: true, Length: > 0 };

    private sealed record Marker(string Action, string? Project, string? Integration, ControlEntry Entry);

    // The parsed markers of one listing. Unreadable: one is too big or unreadable, or there are too
    // many to read. Partial: the read stopped at the request deadline (not kept).
    private sealed record MarkerSet(string Signature, Marker[] Items, bool Unreadable, bool Partial);

    private sealed record MergedEntry(ControlState Base, string Signature, ControlState Result);

    private MarkerSet? _markers;
    private MergedEntry? _merged;

    // The listing is cut at MaxMarkers and each marker at MaxMarkerBytes, so the cost of a read is
    // bounded whatever a folder holds. Markers are parsed again only when the listing (names, sizes,
    // times) changes, and the request deadline is checked in the loop.
    private MarkerSet ListMarkers()
    {
        var files = new List<FileInfo>();
        var tooMany = false;
        try
        {
            foreach (var file in new DirectoryInfo(dataRoot).EnumerateFiles(MarkerPattern))
            {
                if (files.Count >= MaxMarkers)
                {
                    tooMany = true;
                    break;
                }

                files.Add(file);
            }
        }
        catch (DirectoryNotFoundException)
        {
        }

        if (files.Count == 0)
        {
            return new MarkerSet("", [], false, false);
        }

        files.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        var signature = string.Join('|', files.Select(f => $"{f.Name}:{f.Length}:{f.LastWriteTimeUtc.Ticks}")) + (tooMany ? "+" : "");
        if (Volatile.Read(ref _markers) is { } cached && cached.Signature == signature)
        {
            return cached;
        }

        var items = new List<Marker>();
        var unreadable = tooMany;
        if (!tooMany)
        {
            foreach (var file in files)
            {
                if (Deadline.Expired)
                {
                    return new MarkerSet(signature, items.ToArray(), true, true);
                }

                if (file.Length > MaxMarkerBytes)
                {
                    unreadable = true;
                    continue;
                }

                var (exists, value) = ReadMarker(file.FullName);
                if (value is not null)
                {
                    items.Add(value);
                }
                else if (exists)
                {
                    unreadable = true;
                }
            }
        }

        var set = new MarkerSet(signature, items.ToArray(), unreadable, false);
        Volatile.Write(ref _markers, set);
        return set;
    }

    // All markers applied in one pass: the dictionaries are copied once, not once per marker.
    private static ControlState ApplyMarkers(ControlState s, IReadOnlyCollection<Marker> markers)
    {
        if (markers.Count == 0)
        {
            return s;
        }

        var kills = new Dictionary<string, ControlEntry>(s.KillProjects, StringComparer.OrdinalIgnoreCase);
        var revoked = s.Revoked.ToDictionary(p => p.Key, p => new Dictionary<string, ControlEntry>(p.Value, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        var all = s.KillAll;
        foreach (var m in markers)
        {
            if (m.Action == "kill" && m.Project is null)
            {
                all = m.Entry;
            }
            else if (m.Action == "kill")
            {
                kills[m.Project!] = m.Entry;
            }
            else
            {
                if (!revoked.TryGetValue(m.Project!, out var r))
                {
                    revoked[m.Project!] = r = new Dictionary<string, ControlEntry>(StringComparer.OrdinalIgnoreCase);
                }

                r[m.Integration!] = m.Entry;
            }
        }

        return new ControlState(all, kills, revoked.ToDictionary(p => p.Key, p => (IReadOnlyDictionary<string, ControlEntry>)p.Value, StringComparer.OrdinalIgnoreCase), s.Version);
    }

    // At most max bytes: a longer file is not parsed (a marker's caller treats it as unreadable).
    private string ReadUpTo(string path, int max)
    {
        using var stream = OpenShared(path);
        var buffer = new byte[max + 1];
        var n = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        if (n > max)
        {
            throw new IOException("it is too big");
        }

        return Encoding.UTF8.GetString(buffer, 0, n);
    }

    // (false, null): gone (a lift removed it). (true, null): there and unreadable.
    private (bool Exists, Marker? Value) ReadMarker(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(ReadUpTo(path, MaxMarkerBytes));
            var r = doc.RootElement;
            var action = Str(r, "action");
            var project = Str(r, "project");
            var integration = Str(r, "integration");
            if (!(action == "kill" || (action == "revoke" && project != "" && integration != "")))
            {
                return (true, null);
            }

            // No valid date: the reason names the marker, so the refusal reads whole (the rule leaves
            // the date out for an entry dated MinValue).
            var dated = DateTimeOffset.TryParse(Str(r, "set_at"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t);
            return (true, new Marker(action, project == "" ? null : project, integration == "" ? null : integration,
                new ControlEntry(Str(r, "set_by"), dated ? t : DateTimeOffset.MinValue,
                    dated ? Str(r, "reason") : $"a kill marker without a date ({Path.GetFileName(path)})")));
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return (false, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return (true, null);
        }
    }

    private void WriteMarker(string action, string? project, string? integration, ControlEntry e)
    {
        Directory.CreateDirectory(dataRoot);
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("action", action);
            if (project is not null)
            {
                w.WriteString("project", project);
            }

            if (integration is not null)
            {
                w.WriteString("integration", integration);
            }

            w.WriteString("set_by", e.SetBy);
            w.WriteString("set_at", e.SetAt.ToString("o", CultureInfo.InvariantCulture));
            w.WriteString("reason", e.Reason);
            w.WriteEndObject();
        }

        // CreateNew: a new file, no replace, so nothing holding another file can stop it.
        using var file = new FileStream(Path.Combine(dataRoot, "control.kill." + Guid.NewGuid().ToString("N")), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        file.Write(stream.ToArray());
    }

    // The exclusive lock file covers the CLI and the service (separate processes); Gate covers threads.
    // The wait ends at 5 s, or at the request deadline when one runs, so a call on a deadline path
    // never blocks past it: the caller then gets an exception, and Read (no lock) is not concerned.
    private FileStream TakeLock(string action)
    {
        var end = DateTime.UtcNow + LockWait;
        while (true)
        {
            Directory.CreateDirectory(dataRoot);
            if ((AsRoot ? OpenThere(LockPath, exclusive: true, action) : TryOpenLock()) is { } held)
            {
                return held;
            }

            Deadline.ThrowIfExpired();
            if (DateTime.UtcNow >= end)
            {
                throw new ControlStateException("the control state is locked by another process (control.lock); try again.");
            }

            Thread.Sleep(20);
        }
    }

    // Null while another holder has it (a sharing violation); a missing right propagates.
    private FileStream? TryOpenLock()
    {
        try
        {
            return new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }
    }

    // Tightening waits briefly for the lock and goes on without it: nothing about the lock, held,
    // a folder, read-only, no rights, ever stops a kill.
    private FileStream? TryTakeLock(TimeSpan wait)
    {
        var end = DateTime.UtcNow + wait;
        while (true)
        {
            try
            {
                Directory.CreateDirectory(dataRoot);
                if (TryOpenLock() is { } held)
                {
                    return held;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }

            if (DateTime.UtcNow >= end)
            {
                return null;
            }

            Thread.Sleep(10);
        }
    }

    /// <summary>Applies a change, saves the state atomically and logs it.</summary>
    public ControlState Change(string action, string? project, string? integration, string by, string reason, TimeProvider? clock = null) =>
        Change(action, project, integration, by, reason, out _, clock);

    /// <summary>
    /// <see cref="Change(string, string?, string?, string, string, TimeProvider?)"/>, with a
    /// <paramref name="note"/> when a kill or revoke was written without the lock, or as a kill
    /// marker because the state file could not be replaced.
    /// </summary>
    public ControlState Change(string action, string? project, string? integration, string by, string reason, out string? note, TimeProvider? clock = null)
    {
        note = null;
        if (action is not ("kill" or "revoke" or "resume" or "restore"))
        {
            throw new ArgumentException($"unknown control action {action}");
        }

        var entry = new ControlEntry(by, (clock ?? TimeProvider.System).GetUtcNow(), reason);
        if (action is "kill" or "revoke")
        {
            using var fileLock = TryTakeLock(TightenLockWait);
            if (fileLock is null)
            {
                note = "control.lock could not be taken: the change was written without it.";
            }

            return Tighten(action, project, integration, entry, ref note);
        }

        lock (Gate)
        {
            var created = CreateOwned(LockPath, action);
            using var fileLock = TakeLock(action);
            if (!created)
            {
                // Only once it is open: a caller without rights has been told so, not that an owner is wrong.
                Own(LockPath, null, action);
            }

            return Loosen(action, project, integration, entry);
        }
    }

    // The raw text of the state file, or null when there is none.
    private string? ReadRaw(string path)
    {
        try
        {
            return ReadShared(path);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private ControlState Loosen(string action, string? project, string? integration, ControlEntry entry)
    {
        string? text;
        ControlState current;
        try
        {
            text = ReadRaw(StatePath);
            current = text is null ? ControlState.Empty : Parse(text);
        }
        catch (Exception e) when (e is IOException and not ControlStateException || e is UnauthorizedAccessException)
        {
            throw new ControlStateException(AsRoot
                ? $"control.json could not be read ({e.Message}), {action} stopped: look at that file, remove it, run terroir kill, then {action}."
                : $"the control state is in use by another process (a program has control.json open), {action} stopped: close it and try again.", e);
        }
        catch (JsonException e)
        {
            throw new ControlStateException($"the control state is corrupt, {action} stopped: run terroir kill to rewrite it, then {action}.", e);
        }

        // Kill markers are folded into the state written and then removed: only the ones read here.
        var markers = Markers();
        var removable = new List<string>();
        var folded = new List<Marker>();
        foreach (var marker in markers)
        {
            var (exists, value) = ReadMarker(marker);
            if (value is not null)
            {
                folded.Add(value);
                removable.Add(marker);
            }
            else if (exists && action == "resume" && project is null)
            {
                // Unreadable, and everything is lifted: it goes too.
                removable.Add(marker);
            }
        }

        current = ApplyMarkers(current, folded);

        var next = Apply(current, action, project, integration, entry);
        // Now, not by the append below, so that its owner is set, or refused, before the state is replaced.
        var created = CreateOwned(LogPath, action);
        // Kept open until the line is added: what was looked at is what is written.
        using var log = AsRoot ? OpenThere(LogPath, exclusive: false, action) : null;
        if (own is not null && !created)
        {
            if (log is null)
            {
                using var there = new FileStream(LogPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            }

            Own(LogPath, null, action);
        }

        beforeReplace?.Invoke();
        if (!Replace(next, () => ReadRaw(StatePath) == text && Markers().SequenceEqual(markers), ReplaceWaitLift, (temp, handle) => Own(temp, handle, action)))
        {
            throw new ControlStateException($"the control state changed while {action} was prepared, {action} stopped: look at terroir control and run it again.");
        }

        Volatile.Write(ref _seen, true);
        foreach (var marker in removable)
        {
            try
            {
                File.Delete(marker);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new ControlStateException($"{action} wrote the state but could not remove the kill marker {Path.GetFileName(marker)}: the kill stays on until it is removed.", e);
            }
        }

        var line = LogLine(action, project, integration, entry);
        if (log is null)
        {
            File.AppendAllText(LogPath, line, new UTF8Encoding(false));
        }
        else
        {
            log.Write(new UTF8Encoding(false).GetBytes(line));
        }

        return next;
    }

    private ControlState Tighten(string action, string? project, string? integration, ControlEntry entry, ref string? note)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TightenBudget)
        {
            try
            {
                var text = ReadRaw(StatePath);
                var current = ControlState.Empty;
                if (text is not null)
                {
                    try
                    {
                        current = Parse(text);
                    }
                    catch (JsonException)
                    {
                        // A corrupt state is rewritten by a kill: there is nothing to merge onto.
                    }
                }

                var next = Apply(current, action, project, integration, entry);
                beforeReplace?.Invoke();
                if (Replace(next, () => ReadRaw(StatePath) == text, ReplaceWaitKill))
                {
                    Volatile.Write(ref _seen, true);
                    // Look again after a moment: a lift that read before this landed may replace it.
                    Thread.Sleep(25);
                    if (ReadRaw(StatePath) is { } written && Holds(Parse(written), action, project, integration))
                    {
                        AppendKillLog(action, project, integration, entry);
                        return next;
                    }
                }
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                // The state file cannot be replaced or read now: try again within the budget.
            }

            Thread.Sleep(10);
        }

        // The state file will not take it (a reader holds it, a folder sits there, it keeps changing):
        // the kill goes in as a new file, which nothing can hold open. A lift only removes the
        // markers it read, so one written after cannot be erased.
        WriteMarker(action, project, integration, entry);
        Volatile.Write(ref _seen, true);
        AppendKillLog(action, project, integration, entry);
        note = (note is null ? "" : note + " ") + "the state file could not be replaced (a program may hold it open): the change was written as a kill marker, control.kill.*, which the next resume folds in.";
        return Read();
    }

    private void AppendKillLog(string action, string? project, string? integration, ControlEntry entry)
    {
        try
        {
            File.AppendAllText(LogPath, LogLine(action, project, integration, entry), new UTF8Encoding(false));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The state is written; a log that cannot be appended must not undo it.
        }
    }

    private static bool Holds(ControlState s, string action, string? project, string? integration) => action switch
    {
        "kill" => s.KillAll is not null || (project is not null && s.KillProjects.ContainsKey(project)),
        _ => s.Revoked.TryGetValue(project!, out var r) && r.ContainsKey(integration!),
    };

    private static ControlState Apply(ControlState s, string action, string? project, string? integration, ControlEntry entry)
    {
        var kills = new Dictionary<string, ControlEntry>(s.KillProjects, StringComparer.OrdinalIgnoreCase);
        var revoked = s.Revoked.ToDictionary(p => p.Key, p => new Dictionary<string, ControlEntry>(p.Value, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        var all = s.KillAll;
        switch (action)
        {
            case "kill" when project is null:
                all = entry;
                break;
            case "kill":
                kills[project] = entry;
                break;
            case "resume" when project is null:
                all = null;
                kills.Clear();
                break;
            case "resume":
                kills.Remove(project);
                break;
            case "revoke":
                if (!revoked.TryGetValue(project!, out var r))
                {
                    revoked[project!] = r = new Dictionary<string, ControlEntry>(StringComparer.OrdinalIgnoreCase);
                }

                r[integration!] = entry;
                break;
            case "restore":
                if (revoked.TryGetValue(project!, out var q))
                {
                    q.Remove(integration!);
                }

                break;
            default:
                throw new ArgumentException($"unknown control action {action}");
        }

        return new ControlState(all, kills,
            revoked.Where(p => p.Value.Count > 0).ToDictionary(p => p.Key, p => (IReadOnlyDictionary<string, ControlEntry>)p.Value, StringComparer.OrdinalIgnoreCase),
            s.Version + 1);
    }

    // Creates a file of a lift when it is missing, and gives it its owner; false when it did not, the caller
    // then opens the file that is there. Created under its final name and never through a link (CreateNew), so
    // the handle is of a new file. One that cannot be given its owner is removed: the next lift would find it
    // there and take it for the service's.
    private bool CreateOwned(string path, string action)
    {
        if (own is null)
        {
            return false;
        }

        Directory.CreateDirectory(dataRoot);
        FileStream created;
        try
        {
            created = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        }
        catch (IOException)
        {
            return false;
        }

        using (created)
        {
            try
            {
                Own(path, created.SafeFileHandle, action);
                return true;
            }
            catch (ControlStateException)
            {
                File.Delete(path);
                throw;
            }
        }
    }

    // Opens the lock or the log of a lift run as root, never through a link: the service account owns the
    // folder and could put one there to make root write, or create, any file. Null: another holder has it.
    [UnsupportedOSPlatform("windows")]
    private static FileStream? OpenThere(string path, bool exclusive, string action)
    {
        try
        {
            return NoFollow.Open(path, exclusive);
        }
        catch (IOException e)
        {
            throw new ControlStateException($"{Path.GetFileName(path)} could not be opened ({e.Message}), {action} stopped: the control state is unchanged.", e);
        }
    }

    // Gives a file of a lift its owner, or stops the lift. Not an UnauthorizedAccessException: the caller
    // reads that one as "not elevated", and would hide which file and why.
    private void Own(string path, SafeFileHandle? created, string action)
    {
        try
        {
            own?.Invoke(path, created);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            var name = path.EndsWith(".tmp", StringComparison.Ordinal) ? Path.GetFileName(StatePath) : Path.GetFileName(path);
            throw new ControlStateException($"the owner of {name} could not be set ({e.Message}), {action} stopped: the control state is unchanged.", e);
        }
    }

    // Writes a temp file and replaces the state with it. The state read for the change is checked
    // again right before each attempt (stillCurrent): a replace that waited out a reader must not
    // land a stale state over a kill; false when the state changed since it was read. The replace is
    // retried with a growing pause for up to wait: a reader holding the file makes it fail with a
    // sharing violation. When the temp file could be written the folder is writable, so a failure
    // that stays is the file being in use.
    private bool Replace(ControlState next, Func<bool> stillCurrent, TimeSpan wait, Action<string, SafeFileHandle>? prepare = null)
    {
        Directory.CreateDirectory(dataRoot);
        var temp = StatePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            {
                file.Write(new UTF8Encoding(false).GetBytes(Serialise(next)));
                prepare?.Invoke(temp, file.SafeFileHandle);
            }

            var end = DateTime.UtcNow + wait;
            var pause = 10;
            while (true)
            {
                try
                {
                    if (!stillCurrent())
                    {
                        return false;
                    }

                    File.Move(temp, StatePath, overwrite: true);
                    return true;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    if (DateTime.UtcNow >= end)
                    {
                        throw new ControlStateException(AsRoot
                            ? $"control.json could not be replaced ({e.Message}): the control state is unchanged."
                            : "the control state is in use by another process (a program has control.json open); close it and try again.", e);
                    }

                    Thread.Sleep(pause);
                    pause = Math.Min(pause * 2, 200);
                }
            }
        }
        finally
        {
            // Gone after a successful move; after a refused one (no rights), not left behind.
            try
            {
                File.Delete(temp);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>The state as control.json holds it (what the service's <c>GET /control</c> answers).</summary>
    public static string ToJson(ControlState state) => Serialise(state);

    /// <summary>
    /// One Project's view, for a local caller: whether it is killed (itself or everything) and the
    /// integrations revoked for it. No Project id, no who, when or why: those are the full state's.
    /// </summary>
    public static string ToJson(ControlState state, string project)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteBoolean("killed", state.KillFor(project) is not null);
            w.WriteStartArray("revoked");
            foreach (var integration in state.RevokedFor(project).Keys.Order(StringComparer.Ordinal))
            {
                w.WriteStringValue(integration);
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Reads the JSON of <see cref="ToJson(ControlState)"/>.</summary>
    public static ControlState FromJson(string json) => Parse(json);

    // Valid JSON of the wrong shape (an array, a number where an object stands) is a corrupt state like
    // text that is no JSON (final review fix wave): the readers and a kill's rewrite treat both alike.
    private static ControlState Parse(string json)
    {
        try
        {
            return ParseShape(json);
        }
        catch (InvalidOperationException e)
        {
            throw new JsonException("the control state does not have the shape of one", e);
        }
    }

    private static ControlState ParseShape(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        ControlEntry? Entry(JsonElement e) => e.ValueKind == JsonValueKind.Object
            ? new ControlEntry(Str(e, "set_by"), DateTimeOffset.TryParse(Str(e, "set_at"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) ? t : DateTimeOffset.MinValue, Str(e, "reason"))
            : null;
        var killAll = r.TryGetProperty("kill_all", out var ka) ? Entry(ka) : null;
        var kills = new Dictionary<string, ControlEntry>(StringComparer.OrdinalIgnoreCase);
        if (r.TryGetProperty("kill_projects", out var kp) && kp.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in kp.EnumerateObject())
            {
                if (Entry(p.Value) is { } e)
                {
                    kills[p.Name] = e;
                }
            }
        }

        var revoked = new Dictionary<string, IReadOnlyDictionary<string, ControlEntry>>(StringComparer.OrdinalIgnoreCase);
        if (r.TryGetProperty("revoked", out var rv) && rv.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in rv.EnumerateObject())
            {
                var list = new Dictionary<string, ControlEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (var i in p.Value.EnumerateObject())
                {
                    if (Entry(i.Value) is { } e)
                    {
                        list[i.Name] = e;
                    }
                }

                revoked[p.Name] = list;
            }
        }

        return new ControlState(killAll, kills, revoked, r.TryGetProperty("version", out var ver) && ver.ValueKind == JsonValueKind.Number && ver.TryGetInt64(out var n) ? n : 0);
    }

    private static string Str(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static void WriteEntry(Utf8JsonWriter w, ControlEntry e)
    {
        w.WriteStartObject();
        w.WriteString("set_by", e.SetBy);
        w.WriteString("set_at", e.SetAt.ToString("o", CultureInfo.InvariantCulture));
        w.WriteString("reason", e.Reason);
        w.WriteEndObject();
    }

    private static string Serialise(ControlState s)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteNumber("version", s.Version);
            w.WritePropertyName("kill_all");
            if (s.KillAll is { } all)
            {
                WriteEntry(w, all);
            }
            else
            {
                w.WriteNullValue();
            }

            w.WriteStartObject("kill_projects");
            foreach (var (k, e) in s.KillProjects)
            {
                w.WritePropertyName(k);
                WriteEntry(w, e);
            }

            w.WriteEndObject();
            w.WriteStartObject("revoked");
            foreach (var (p, list) in s.Revoked)
            {
                w.WriteStartObject(p);
                foreach (var (i, e) in list)
                {
                    w.WritePropertyName(i);
                    WriteEntry(w, e);
                }

                w.WriteEndObject();
            }

            w.WriteEndObject();
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }

    private static string LogLine(string action, string? project, string? integration, ControlEntry e)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("at", e.SetAt.ToString("o", CultureInfo.InvariantCulture));
            w.WriteString("action", action);
            w.WriteString("project", project ?? "*");
            if (integration is not null)
            {
                w.WriteString("integration", integration);
            }

            w.WriteString("by", e.SetBy);
            w.WriteString("reason", e.Reason);
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }
}

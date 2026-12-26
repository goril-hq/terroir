using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Terroir.Core.Platform;

namespace Terroir.Core.Shell;

/// <summary>
/// PowerShell's string operators, for code ported from PowerShell by parity: <c>-match</c>,
/// <c>-replace</c> and <c>-split</c> ignore case, <c>-cmatch</c> does not, and
/// <c>[regex]::Match</c> does not either. Keeping the port's calls named after the operator they
/// replace makes a case-flag slip visible in review.
/// </summary>
internal static class Ps
{
    private static readonly ConcurrentDictionary<(string, bool), Regex> Cache = new();

    // First level, by the pattern string's identity: a constant pattern is the same string object on
    // every call, so it is found without hashing its text (a long pattern hashed per match cost more
    // than the match itself on a 1 MB command). Keys are weak: a pattern built at run time is
    // collected with its string. The second level, by content, builds each regex once.
    private static readonly ConditionalWeakTable<string, Regex?[]> ByReference = new();

    public static Regex Rx(string pattern, bool ignoreCase)
    {
        // Every match goes through here: past the evaluation's deadline, the reading stops (task 5b).
        // A single match is bounded by its own time limit.
        Deadline.ThrowIfExpired();
        var slot = ByReference.GetValue(pattern, static _ => new Regex?[2]);
        var i = ignoreCase ? 1 : 0;
        return slot[i] ??= Cache.GetOrAdd((pattern, ignoreCase), k =>
            new Regex(k.Item1, RegexOptions.CultureInvariant | (k.Item2 ? RegexOptions.IgnoreCase : RegexOptions.None), RegexTimeout.Value));
    }

    /// <summary>
    /// Test seam: the pattern runs with another time limit (a tick stands for a busy machine) until
    /// the result is disposed, which puts back what was there. Process-wide: a test using it must not
    /// run beside others.
    /// </summary>
    internal static IDisposable WithTimeout(string pattern, bool ignoreCase, TimeSpan timeout)
    {
        var slot = ByReference.GetValue(pattern, static _ => new Regex?[2]);
        var i = ignoreCase ? 1 : 0;
        var key = (pattern, ignoreCase);
        var before = slot[i];
        var cached = Cache.TryGetValue(key, out var was) ? was : null;
        var forced = new Regex(pattern, RegexOptions.CultureInvariant | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None), timeout);
        slot[i] = forced;
        Cache[key] = forced;
        return new Restore(() =>
        {
            slot[i] = before;
            if (cached is null)
            {
                Cache.TryRemove(key, out _);
            }
            else
            {
                Cache[key] = cached;
            }
        });
    }

    private sealed class Restore(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    /// <summary><c>-match</c>.</summary>
    public static bool Match(string? input, string pattern) => Rx(pattern, true).IsMatch(input ?? "");

    /// <summary>Words searched for at once, ignoring case.</summary>
    public static System.Buffers.SearchValues<string> Words(params string[] words) =>
        System.Buffers.SearchValues.Create(words, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when the text holds one of the words: a vectorized test before a pattern over a whole
    /// command that can only match where one of them stands. The words must be every literal the
    /// pattern requires, so a false here means the pattern cannot match.
    /// </summary>
    public static bool HoldsAny(string text, System.Buffers.SearchValues<string> words) => text.AsSpan().IndexOfAny(words) >= 0;

    /// <summary><c>-match</c>, keeping the match (PowerShell's $Matches).</summary>
    public static Match Matches(string? input, string pattern) => Rx(pattern, true).Match(input ?? "");

    /// <summary><c>-cmatch</c>.</summary>
    public static bool CMatch(string? input, string pattern) => Rx(pattern, false).IsMatch(input ?? "");

    /// <summary><c>-cmatch</c>, keeping the match.</summary>
    public static Match CMatches(string? input, string pattern) => Rx(pattern, false).Match(input ?? "");

    /// <summary><c>[regex]::Match</c> (case-sensitive unless the pattern says otherwise).</summary>
    public static Match RxMatch(string input, string pattern) => Rx(pattern, false).Match(input);

    /// <summary><c>[regex]::Matches</c>.</summary>
    public static MatchCollection RxMatches(string input, string pattern) => Rx(pattern, false).Matches(input);

    /// <summary>
    /// <c>[regex]::Matches</c> for a pattern each match of which starts with one of
    /// <paramref name="starts"/> (a verb first, what stands before it in a lookbehind), found in place:
    /// the text is searched for those words (vectorized) and the pattern is tried only where one
    /// starts, against the whole text (a lookbehind still sees what comes before). A long command
    /// that holds none costs one fast pass, not the pattern tried at every position (task 3b). The
    /// same matches as a scan: a match can start nowhere else, and each search resumes where the
    /// last match ended. A text that is not ASCII is scanned whole, as before: there (?i) may fold a
    /// letter the word search does not (a Kelvin sign for k).
    /// </summary>
    public static IEnumerable<Match> MatchesFrom(string input, string pattern, System.Buffers.SearchValues<string> starts)
    {
        if (!System.Text.Ascii.IsValid(input))
        {
            foreach (Match m in RxMatches(input, pattern))
            {
                yield return m;
            }

            yield break;
        }

        var anchored = Rx(Anchored.GetValue(pattern, static p => @"\G(?:" + p + ")"), false);
        var at = 0;
        while (at < input.Length)
        {
            var i = input.AsSpan(at).IndexOfAny(starts);
            if (i < 0)
            {
                yield break;
            }

            Deadline.ThrowIfExpired();
            var m = anchored.Match(input, at + i);
            if (m.Success)
            {
                yield return m;
                at = m.Index + Math.Max(m.Length, 1);
            }
            else
            {
                at += i + 1;
            }
        }
    }

    // Each verb-first pattern with \G in front, built once per pattern string.
    private static readonly ConditionalWeakTable<string, string> Anchored = new();

    /// <summary><c>[regex]::Replace</c>.</summary>
    public static string RxReplace(string input, string pattern, string replacement) => Rx(pattern, false).Replace(input, replacement);

    /// <summary><c>-replace</c>.</summary>
    public static string Replace(string? input, string pattern, string replacement) => Rx(pattern, true).Replace(input ?? "", replacement);

    /// <summary><c>-split</c>.</summary>
    public static string[] Split(string? input, string pattern) => Rx(pattern, true).Split(input ?? "");

    /// <summary>The last piece of <c>-split</c>, as <c>(... -split p)[-1]</c>.</summary>
    public static string LastPiece(string? input, string pattern) => Split(input, pattern)[^1];

    /// <summary><c>-contains</c> / <c>-in</c> on strings (case-insensitive).</summary>
    public static bool In(string? value, IEnumerable<string> set) => set.Contains(value ?? "", StringComparer.OrdinalIgnoreCase);

    /// <summary><c>-eq</c> on strings (case-insensitive).</summary>
    public static bool Eq(string? a, string? b) => string.Equals(a ?? "", b ?? "", StringComparison.OrdinalIgnoreCase);

    /// <summary><c>.Trim('"', "'")</c>.</summary>
    public static string Unquote(string s) => s.Trim('"', '\'');

    /// <summary>The first line of a stage, <c>($s -split "`n", 2)[0]</c>.</summary>
    public static string FirstLine(string s)
    {
        var i = s.IndexOf('\n');
        return i < 0 ? s : s[..i];
    }
}

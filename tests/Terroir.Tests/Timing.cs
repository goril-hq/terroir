using System.Diagnostics;

namespace Terroir.Tests;

/// <summary>
/// Timing budgets are judged on the median of several runs: a real regression is slow every time, a
/// loaded machine only some of the time, and the median ignores the slow outliers a best-of-N or a
/// single run would not. Callers belong to the non-parallel <c>GuardPerformanceTests</c> collection.
/// </summary>
internal static class Timing
{
    public const int Runs = 5;

    /// <summary>Runs <paramref name="act"/> once untimed (warm-up), then <paramref name="runs"/> timed runs; returns the middle value.</summary>
    public static TimeSpan Median(Action act, int runs = Runs) => Median(() => act, a => a(), runs);

    /// <summary>
    /// The same with a fresh input per run, built outside the timed part (a context whose memo would
    /// otherwise keep the parsed command from one run to the next).
    /// </summary>
    public static TimeSpan Median<T>(Func<T> prepare, Action<T> act, int runs = Runs)
    {
        act(prepare());
        var times = new List<TimeSpan>(runs);
        for (var run = 0; run < runs; run++)
        {
            var input = prepare();
            var watch = Stopwatch.StartNew();
            act(input);
            watch.Stop();
            times.Add(watch.Elapsed);
        }

        times.Sort();
        return times[times.Count / 2];
    }
}

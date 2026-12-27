using System.Diagnostics;

namespace Terroir.Core.Platform;

/// <summary>
/// The time one evaluation may take, ambient on the thread that runs it (task 5b). The hook shim
/// gives up after 5 seconds and the call is refused, but the service thread would keep reading:
/// a burst of slow commands could hold every thread. The dispatcher starts a deadline per
/// evaluation; the readers and every pattern match (<see cref="Shell.Ps"/>) check it, and past it
/// throw <see cref="DeadlineExceededException"/>, which the rules let through to the dispatcher.
/// Cooperative: native AOT has no thread abort. Without a deadline started, a check costs a field
/// read and never throws (tests and tools that call the readers directly).
/// </summary>
public static class Deadline
{
    // Stopwatch timestamp past which the thread's evaluation stops; 0 when none runs.
    [ThreadStatic]
    private static long _end;

    /// <summary>
    /// Starts a deadline <paramref name="budget"/> from now on this thread, or keeps the one already
    /// running when it ends sooner. Disposing the result puts back the one before.
    /// </summary>
    public static Scope Start(TimeSpan budget)
    {
        var before = _end;
        var end = EndAfter(budget);
        _end = before != 0 && before < end ? before : end;
        return new Scope(before, true);
    }

    /// <summary>
    /// A deadline <paramref name="budget"/> from now on this thread, whatever ran before (a grace after
    /// the evaluation's own passed). Disposing the result puts back the one before.
    /// </summary>
    public static Scope Replace(TimeSpan budget)
    {
        var before = _end;
        _end = EndAfter(budget);
        return new Scope(before, true);
    }

    private static long EndAfter(TimeSpan budget) => Stopwatch.GetTimestamp() + (long)(budget.TotalSeconds * Stopwatch.Frequency);

    /// <summary>True when a deadline runs on this thread and has passed.</summary>
    public static bool Expired => _end != 0 && Stopwatch.GetTimestamp() > _end;

    /// <summary>
    /// What a wait may last: <paramref name="most"/>, or what is left of this thread's deadline when
    /// that is less (zero once it has passed). Without a deadline started, <paramref name="most"/>.
    /// </summary>
    public static TimeSpan Left(TimeSpan most)
    {
        if (_end == 0)
        {
            return most;
        }

        var left = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), _end);
        return left < TimeSpan.Zero ? TimeSpan.Zero : left < most ? left : most;
    }

    /// <summary>Throws <see cref="DeadlineExceededException"/> when this thread's deadline has passed.</summary>
    public static void ThrowIfExpired()
    {
        if (_end != 0 && Stopwatch.GetTimestamp() > _end)
        {
            throw new DeadlineExceededException();
        }
    }

    /// <summary>Puts back the deadline that ran before <see cref="Start"/>; the default one changes nothing.</summary>
    public readonly struct Scope(long before, bool set) : IDisposable
    {
        public void Dispose()
        {
            if (set)
            {
                _end = before;
            }
        }
    }
}

/// <summary>The evaluation ran past its <see cref="Deadline"/>: its work stops and the call is judged unread.</summary>
public sealed class DeadlineExceededException() : OperationCanceledException("the evaluation ran past its deadline")
{
}

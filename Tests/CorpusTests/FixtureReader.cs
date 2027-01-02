using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace CorpusTests;

/// <summary>How long a reader may take.</summary>
/// <param name="Idle">How long it may go without getting on. Reading content counts per MiB, and listing a folder per name.</param>
/// <param name="Total">How long a test may read a disk.</param>
internal sealed record ReaderLimits(TimeSpan Idle, TimeSpan Total)
{
    /// <summary>A larger listing has more time: a second for this many bytes.</summary>
    private const double BytesPerSecond = 20_000_000;

    public static readonly ReaderLimits Default = new(TimeSpan.FromSeconds(15), TimeSpan.FromMinutes(5));

    /// <summary>The time that a listing of this size adds.</summary>
    public static TimeSpan TimeFor(long listingBytes) => TimeSpan.FromSeconds(listingBytes / BytesPerSecond);
}

/// <summary>A reader that did not end. Once DiscUtils is known to hang there, the object belongs in <see cref="KnownHangs" />.</summary>
public sealed class TookTooLongException(string message) : Exception(message);

/// <summary>Opens the disks of a fixture and reads them, with a time limit.</summary>
internal static class FixtureReader
{
    /// <summary>A stuck thread keeps a processor and what it has in memory. With this many at the same time nothing more is read.</summary>
    private const int MostStuck = 4;

    private static int _stuck;

    private static readonly TimeSpan Look = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// Runs <paramref name="work" /> on the opened disks of a fixture. It has a thread of its own, as a test cannot leave a call that hangs. That thread
    /// is then left behind: it does not keep the process alive, and it closes the disks itself if it ever ends. Under a debugger there is no limit.
    /// </summary>
    /// <returns>What the reader gave.</returns>
    public static Observation Read(ICorpusFormat format, Fixture fixture, IReadOnlyList<KnownHang> hangs, Action<FixtureDisks, Observation> work, ReaderLimits? limits = null)
    {
        limits ??= ReaderLimits.Default;
        if (Volatile.Read(ref _stuck) >= MostStuck)
        {
            throw new TookTooLongException($"{fixture.Name} was not read, stopped: too many stuck readings. The rows before it that took too long say where.");
        }

        var more = ReaderLimits.TimeFor(fixture.ListingBytes);
        limits = new(limits.Idle + more, limits.Total + more);
        var into = new Observation(format, fixture, hangs);
        ExceptionDispatchInfo? failure = null;
        var ended = new ManualResetEventSlim();

        // The stack has the default size: a larger one would hide that a reader goes too deep.
        new Thread(() =>
        {
            try
            {
                using var now = ReadingNow.Of(fixture);
                var images = FixtureDisks.Load(fixture);
                into.Start(now);
                using var disks = FixtureDisks.Open(images, into.Check, fixture.IsIntercepted);
                try
                {
                    work(disks, into);
                    into.End();
                }
                finally
                {
                    into.Asked = disks.Finder?.Asked;
                }
            }
            catch (Exception e)
            {
                failure = ExceptionDispatchInfo.Capture(e);
            }
            finally
            {
                var isAwaited = into.Finish();
                ended.Set();
                if (!isAwaited)
                {
                    Interlocked.Decrement(ref _stuck);
                }
            }
        })
        { IsBackground = true, Name = fixture.Name }.Start();

        while (!ended.Wait(Look))
        {
            var (idle, all) = into.Waiting;
            if ((idle > limits.Idle || all > limits.Total) && !Debugger.IsAttached && into.Abandon())
            {
                Interlocked.Increment(ref _stuck);
                var why = idle > limits.Idle ? string.Create(CultureInfo.InvariantCulture, $"it did not get on for {limits.Idle.TotalSeconds:0} s")
                    : string.Create(CultureInfo.InvariantCulture, $"it still read after {limits.Total.TotalSeconds:0} s");
                throw new TookTooLongException(HalfSurrogates.Escape(
                    $"{fixture.Name} took too long in {into.Place}: {why}. If DiscUtils hangs there, add a line to {KnownHangs.FileName}."));
            }
        }

        failure?.Throw();
        return into.RanOut && !Alone.IsAlone ? throw new AgainException() : into;
    }
}

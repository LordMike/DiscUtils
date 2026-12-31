using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CorpusTests;

/// <summary>
/// One run of a format's reader over its set. xunit runs the rows of a theory one after the other, so the first row starts the reading of
/// all fixtures, a few at a time, and each row waits for its own. At the end it writes the report, and the known failures when asked.
/// </summary>
/// <typeparam name="TFormat">The format.</typeparam>
public sealed class CorpusRun<TFormat> : IDisposable
    where TFormat : ICorpusFormat, new()
{
    private static readonly TFormat Format = new();

    private static readonly Lazy<CorpusSet?> LocatedSet = new(() => CorpusSet.Locate(Format.Name));

    private readonly Lazy<Dictionary<string, TaskCompletionSource<FixtureResult>>> _results;
    private readonly CancellationTokenSource _cancel = new();
    private readonly Lazy<OrderBaseline> _orderBaseline;
    private readonly string? _baselineFile;
    private readonly FileStream? _baselineLock;
    private Task _reading = Task.CompletedTask;

    /// <summary>Made by xunit for the class of a format's tests.</summary>
    public CorpusRun() : this(CorpusTests.Baseline.FileOf(typeof(TFormat).Assembly))
    {
    }

    internal CorpusRun(string? baselineFile)
    {
        _baselineFile = baselineFile;
        _baselineLock = WritesBaseline ? Baseline.LockForWriting(_baselineFile) : null;
        Baseline = Baseline.Load(_baselineFile);
        _orderBaseline = new(() => OrderBaseline.Load(OrderFile));
        _results = new(Start);
    }

    /// <summary>The set of the format. The tests are skipped where there is none.</summary>
    internal static CorpusSet Set => LocatedSet.Value ?? throw new InvalidOperationException(CorpusSet.SkipReason(Format.Name));

    /// <summary>The names of the fixtures as theory data. Empty when there is no set.</summary>
    public static IEnumerable<object[]> Fixtures => LocatedSet.Value?.Fixtures.Select(fixture => new object[] { fixture }) ?? [];

    internal Baseline Baseline { get; }

    /// <summary>Read when it is asked for: one that cannot be read fails the test of the other orders alone.</summary>
    internal OrderBaseline OrderBaseline => _orderBaseline.Value;

    private string? OrderFile => _baselineFile is null ? null : Path.Combine(Path.GetDirectoryName(_baselineFile)!, OrderBaseline.FileName);

    /// <summary>Whether the known failures are written from this run, and not compared with it.</summary>
    internal static bool WritesBaseline => Environment.GetEnvironmentVariable("DISCUTILS_CORPUS_BASELINE") == "write";

    /// <summary>Waits for what the reader did with a fixture. The first call starts the reading of all.</summary>
    public Task<FixtureResult> Result(string fixture) => _results.Value[fixture].Task;

    /// <summary>Stops the reading, and writes the report and the known failures.</summary>
    public void Dispose()
    {
        using var locked = _baselineLock;
        _cancel.Cancel();
        _reading.Wait();
        _cancel.Dispose();
        var results = _results.IsValueCreated
            ? Set.Fixtures.Select(f => _results.Value[f].Task).Where(t => t.IsCompletedSuccessfully).Select(t => t.Result).ToList()
            : [];
        if (results.Count == 0)
        {
            return;
        }

        OrderBaseline orders;
        var isReadable = true;
        try
        {
            orders = OrderBaseline;
        }
        catch (Exception e) when (e is IOException or InvalidDataException)
        {
            // Each row of its test has told it. The list stays as it is.
            (orders, isReadable) = (OrderBaseline.Load(null), false);
        }

        // A narrowed run says nothing about the other fixtures; a full one drops those that are gone.
        var isKept = (CorpusSet.IsNarrowed ? Baseline.Fixtures.Concat(orders.Fixtures) : Set.Fixtures).ToHashSet(StringComparer.Ordinal);
        var after = Baseline.With(results, isKept);
        var ordersAfter = orders.With(results, isKept);
        if (Environment.GetEnvironmentVariable("DISCUTILS_CORPUS_REPORT") is { Length: > 0 } folder)
        {
            // Two frameworks can run at the same time.
            CorpusReport.Write(Path.Combine(folder, Format.Name, $"net{Environment.Version.ToString(2)}"), Format, results, Baseline, after, orders, ordersAfter);
        }

        if (WritesBaseline)
        {
            after.Write(_baselineFile!);
            if (isReadable)
            {
                ordersAfter.Write(OrderFile!);
            }
        }
    }

    private Dictionary<string, TaskCompletionSource<FixtureResult>> Start()
    {
        var results = Set.Fixtures.ToDictionary(f => f, _ => new TaskCompletionSource<FixtureResult>(TaskCreationOptions.RunContinuationsAsynchronously));
        var here = Environment.GetEnvironmentVariable("DISCUTILS_CORPUS_INPROCESS") == "1";
        var waiting = new Queue<string>(Set.Fixtures);

        async Task ReadOnes()
        {
            while (true)
            {
                string? fixture;
                lock (waiting)
                {
                    if (_cancel.IsCancellationRequested || !waiting.TryDequeue(out fixture))
                    {
                        return;
                    }
                }

                try
                {
                    var loaded = Set.Load(fixture);
                    using var room = await Room.For(loaded, _cancel.Token).ConfigureAwait(false);
                    var answer = here
                        ? FixtureReader.ReadHere(Format, Set, fixture)
                        : await FixtureReader.Read(Format, Set, fixture, ReaderLimits.Default, _cancel.Token).ConfigureAwait(false);
                    results[fixture].SetResult(Judge.Of(Format, loaded, answer));
                }
                catch (Exception e)
                {
                    results[fixture].SetException(e);
                }
            }
        }

        _reading = Task.WhenAll(Enumerable.Range(0, here ? 1 : Room.Parallel).Select(_ => Task.Run(ReadOnes)));
        return results;
    }
}

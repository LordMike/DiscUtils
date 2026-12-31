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
    private readonly Lazy<StageBaseline> _orderBaseline;
    private readonly Lazy<StageBaseline> _spaceBaseline;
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
        _orderBaseline = Listed(StageBaseline.OrdersFile);
        _spaceBaseline = Listed(StageBaseline.SpaceFile);
        _results = new(Start);
    }

    /// <summary>The set of the format. The tests are skipped where there is none.</summary>
    internal static CorpusSet Set => LocatedSet.Value ?? throw new InvalidOperationException(CorpusSet.SkipReason(Format.Name));

    /// <summary>The names of the fixtures as theory data. Empty when there is no set.</summary>
    public static IEnumerable<object[]> Fixtures => LocatedSet.Value?.Fixtures.Select(fixture => new object[] { fixture }) ?? [];

    internal Baseline Baseline { get; }

    /// <summary>Read when it is asked for: one that cannot be read fails the test of the other orders alone.</summary>
    internal StageBaseline OrderBaseline => _orderBaseline.Value;

    /// <summary>As <see cref="OrderBaseline" />, for the used and free space.</summary>
    internal StageBaseline SpaceBaseline => _spaceBaseline.Value;

    private Lazy<StageBaseline> Listed(string name) => new(() => FileOf(name) is { } file ? StageBaseline.Load(file) : StageBaseline.Empty(name));

    private string? FileOf(string name) => _baselineFile is null ? null : Path.Combine(Path.GetDirectoryName(_baselineFile)!, name);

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

        // Each row of its test has told of a list that cannot be read. That list stays as it is.
        var (orders, writesOrders) = ReadOr(_orderBaseline, StageBaseline.OrdersFile);
        var (space, writesSpace) = ReadOr(_spaceBaseline, StageBaseline.SpaceFile);

        // A narrowed run says nothing about the other fixtures; a full one drops those that are gone.
        var isKept = (CorpusSet.IsNarrowed ? Baseline.Fixtures.Concat(orders.Fixtures).Concat(space.Fixtures) : Set.Fixtures).ToHashSet(StringComparer.Ordinal);
        var after = Baseline.With(results, isKept);
        var ordersAfter = orders.With(results, r => r.Orders, isKept);
        var spaceAfter = space.With(results, r => r.Space, isKept);
        if (Environment.GetEnvironmentVariable("DISCUTILS_CORPUS_REPORT") is { Length: > 0 } folder)
        {
            // Two frameworks can run at the same time.
            CorpusReport.Write(Path.Combine(folder, Format.Name, $"net{Environment.Version.ToString(2)}"), Format, results, (Baseline, after), (orders, ordersAfter), (space, spaceAfter));
        }

        if (WritesBaseline)
        {
            after.Write(_baselineFile!);
            if (writesOrders)
            {
                ordersAfter.Write(FileOf(StageBaseline.OrdersFile)!);
            }

            if (writesSpace)
            {
                spaceAfter.Write(FileOf(StageBaseline.SpaceFile)!);
            }
        }
    }

    private static (StageBaseline List, bool IsReadable) ReadOr(Lazy<StageBaseline> list, string name)
    {
        try
        {
            return (list.Value, true);
        }
        catch (Exception e) when (e is IOException or InvalidDataException)
        {
            return (StageBaseline.Empty(name), false);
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

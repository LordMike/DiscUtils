using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace CorpusTests;

/// <summary>What a reader gave of a fixture.</summary>
/// <param name="Opened">Whether the reader opened the volume.</param>
/// <param name="OpenError">Why it did not.</param>
/// <param name="Lines">The volume's line, then the objects.</param>
/// <param name="Events">What went wrong beside the errors of objects.</param>
/// <param name="IsComplete">False when the reading ended before the last object.</param>
/// <param name="Attempts">How many child processes it took.</param>
/// <param name="Stages">The stages by name. The ordinary reading has only its time and memory there. One that the reading did not come to is not in it.</param>
internal sealed record Answer(bool Opened, string? OpenError, IReadOnlyList<JsonObject> Lines, IReadOnlyList<ReadEvent> Events, bool IsComplete, int Attempts,
    IReadOnlyDictionary<string, StageReading> Stages);

/// <summary>The limits of a reader.</summary>
/// <param name="Idle">How long it may go without getting on. Reading content counts per MiB, and listing a folder per name.</param>
/// <param name="Budget">How long all attempts at a fixture may read. An attempt begins with the first line of its child.</param>
/// <param name="Start">How long a child may take to its first line, which it writes when it has read the listing.</param>
/// <param name="HeapBytes">The size of the managed heap.</param>
internal sealed record ReaderLimits(TimeSpan Idle, TimeSpan Budget, TimeSpan Start, long HeapBytes)
{
    /// <summary>A larger listing has more time: a second for this many bytes.</summary>
    private const double BytesPerSecond = 20_000_000;

    /// <summary>A larger listing has more heap, for the listing itself and for a reader's names of as many objects.</summary>
    private const int HeapPerListingByte = 4;

    public static readonly ReaderLimits Default = new(TimeSpan.FromSeconds(15), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(1), 2L << 30);

    /// <summary>
    /// These limits for a fixture with a listing of this size. The memory of a broken disk's limit takes the place of the heap, and the
    /// listing, which the child holds too, still adds to it. Its time does not end the reading: see <see cref="TimeFor" />.
    /// </summary>
    public ReaderLimits For(long listingBytes, DiskLimit? disk = null)
    {
        if (disk is not null)
        {
            return (this with { HeapBytes = disk.MemoryBytes }).For(listingBytes);
        }

        var more = TimeFor(listingBytes);
        return this with { Budget = Budget + more, Start = Start + more, HeapBytes = HeapBytes + HeapPerListingByte * listingBytes };
    }

    /// <summary>The time that a listing of this size adds: to the budget, and to the time of a broken disk's limit.</summary>
    public static TimeSpan TimeFor(long listingBytes) => TimeSpan.FromSeconds(listingBytes / BytesPerSecond);
}

/// <summary>Has a fixture read by child processes (<see cref="CorpusWorker" />).</summary>
/// <remarks>
/// LibraryTests' ChildProcessRunner is not used: it gives the output when the child has ended. Here it is read as it comes, for the time
/// limit and because it can be very large, the child is told on its standard input what to leave out, and a run can be cancelled.
/// </remarks>
internal static class FixtureReader
{
    private const int MaxAttempts = 3;

    private const int ErrorTextKept = 4000;

    /// <summary>What .NET says where even the exception for it finds no memory. Which of the two comes is chance.</summary>
    private const string NoMemory = "Out of memory.";

    /// <summary>How much later than the stage itself the child is ended, beside the time after which it says itself that it hangs.</summary>
    private static readonly TimeSpan StageGrace = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Reads a fixture. When the child hangs or dies, another one leaves out the operation that did it, and reads the rest, while there is time.
    /// </summary>
    public static async Task<Answer> Read(ICorpusFormat format, CorpusSet set, string fixture, ReaderLimits limits, CancellationToken cancel)
    {
        var loaded = set.Load(fixture);
        limits = limits.For(loaded.ListingBytes, loaded.Limit);
        var ends = new List<ReadEvent>();
        var clock = new Stopwatch();
        for (var attempt = 1; ; attempt++)
        {
            var (output, end) = await RunChild(format, set, fixture, ends, limits, clock, cancel).ConfigureAwait(false);
            if (end is null || output.IsRead)
            {
                var skip = ends.ToList();

                // A reader that hung or died has failed already. One that ended by itself has to have been in time.
                if (ends.Count == 0 && loaded.Limit is { } limit && output.ReadTime > limit.Time + ReaderLimits.TimeFor(loaded.ListingBytes))
                {
                    ends.Add(Late(loaded, "read", string.Create(CultureInfo.InvariantCulture, $"took {output.ReadTime.TotalSeconds:0.0} s, and the disk's limit is {limit.Time.TotalSeconds:0.0} s")));
                }

                // What ends a later stage is of that stage alone. Another child goes on without the file, or after the stage. It walks
                // the volume again, but does not read again what this one read, but for large files.
                var losses = new List<List<ReadEvent>>();
                List<ReadContent>? read = null;
                for (var last = output; ;)
                {
                    var lost = end is null ? [] : last.Lose(end);
                    output.TakeStages(last);
                    if (lost.Count == 0)
                    {
                        break;
                    }

                    losses.Add(lost);
                    var stages = last.Left.ToList();
                    var stage = lost[0].Operation;
                    if (lost[0].Kind != Stage.TimeUp && lost[0].Path != Observation.VolumePath && losses.Count(l => l[0].Operation == stage) < MaxAttempts)
                    {
                        stages.Insert(0, stage);
                    }

                    if (stages.Count == 0)
                    {
                        break;
                    }

                    read ??= [.. output.Lines.Skip(1).Where(line => line["content"] is not null).GroupBy(Judge.PathOf).Where(lines => lines.Count() == 1)
                        .Select(lines => new ReadContent(lines.Key, lines.First()["content"]!.ToJsonString()))];
                    try
                    {
                        (last, end) = await RunChild(format, set, fixture, [.. skip, .. losses.SelectMany(l => l)], limits, new(), cancel, stages, read).ConfigureAwait(false);
                    }
                    catch (InvalidOperationException e)
                    {
                        // It did not start, or the test itself failed in it. The ordinary reading has ended all the same, and each stage that is left fails.
                        output.FailStages(stages, e.Message);
                        break;
                    }
                }

                return ToAnswer(output, ends, true, attempt);
            }

            // Where the disk has a limit, a reader that is still at it when the time is up has missed it, and that is a failure of it.
            var isLate = end.Kind == Judge.Timeout;
            ends.Add(isLate && loaded.Limit is not null && end.Operation != Observation.Mount ? end with { Kind = Judge.Limit } : end);
            if (end.Operation == Observation.Mount || isLate || clock.Elapsed >= limits.Budget || attempt == MaxAttempts)
            {
                return ToAnswer(output, ends, false, attempt);
            }
        }
    }

    // It is the case's failure: at its first object, or at the volume.
    private static ReadEvent Late(Fixture fixture, string operation, string what) =>
        new(Judge.Limit, operation,
            fixture.Cases.SelectMany(known => known.Paths).FirstOrDefault() ?? Observation.VolumePath, what);

    /// <summary>Reads a fixture in this process, for a debugger. A hang hangs, and a crash ends the test run.</summary>
    public static Answer ReadHere(ICorpusFormat format, CorpusSet set, string fixture)
    {
        using var writer = new StringWriter();
        CorpusWorker.Read(format, set.Load(fixture), [], writer);
        var output = new Output(new(), null);
        foreach (var line in writer.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            output.Take(line);
        }

        return ToAnswer(output, [], true, 1);
    }

    private static Answer ToAnswer(Output output, IReadOnlyList<ReadEvent> ends, bool isComplete, int attempts)
    {
        var events = ends.Concat(output.Events).ToList();
        var refusal = events.FirstOrDefault(e => e.Operation == Observation.Mount);
        return new(refusal is null, refusal?.What, output.Lines, [.. events.Where(e => e.Kind != "refused")], isComplete, attempts,
            output.Stages.ToDictionary(stage => stage.Key, stage => stage.Value.ToReading()));
    }

    /// <summary>What a child wrote.</summary>
    /// <param name="clock">Runs while the child reads.</param>
    /// <param name="stageBegins">Is told the time that a later stage has.</param>
    private sealed class Output(Stopwatch clock, Action<TimeSpan>? stageBegins)
    {
        private StageOutput _stage = new(TimeSpan.Zero);
        private string _name = Stage.Read;
        private bool _isPlaced;
        private string? _with;

        public List<JsonObject> Lines { get; } = [];

        public List<ReadEvent> Events { get; } = [];

        /// <summary>The stages that began. The ordinary reading is there when it ended.</summary>
        public Dictionary<string, StageOutput> Stages { get; } = new(StringComparer.Ordinal);

        /// <summary>The later stages that did not begin yet.</summary>
        public List<string> Left { get; } = [];

        /// <summary>The line of the last operation.</summary>
        public string? Place { get; private set; }

        public bool IsDone { get; private set; }

        /// <summary>Whether the ordinary reading came to its end.</summary>
        public bool IsRead => Stages.ContainsKey(Stage.Read);

        /// <summary>How long the ordinary reading took, with the attempts before this one.</summary>
        public TimeSpan ReadTime => Stages[Stage.Read].Time;

        /// <summary>Notes what ended the child in a later stage, and gives it: for each of the files that were read then. Empty: it was in none.</summary>
        public List<ReadEvent> Lose(ReadEvent end)
        {
            if (!IsRead || (_stage.IsWhole && Left.Count == 0))
            {
                return [];
            }

            if (_stage.IsWhole)
            {
                // Between two stages it is the next one's.
                BeginStage(Left[0]);
            }

            // The last operation can be of the stage before, and one in this stage can have another name.
            end = end with { Operation = _name, Path = _isPlaced ? end.Path : Observation.VolumePath };

            if (end.Kind == Judge.Timeout)
            {
                end = end with { Kind = Stage.TimeUp, What = "the time was up" };
            }

            List<ReadEvent> lost = _with is null ? [end]
                : [end with { What = $"in turns with {_with}: {end.What}" }, end with { Path = _with, What = $"in turns with {end.Path}: {end.What}" }];
            _stage.Time = clock.Elapsed - _stage.Start;
            _stage.Events.AddRange(lost);
            return lost;
        }

        /// <summary>Takes the later stages of another child. Of one that ran again the time of both counts, and what was found before in files that are not judged now.</summary>
        public void TakeStages(Output other)
        {
            if (other == this)
            {
                return;
            }

            foreach (var (name, stage) in other.Stages.Where(stage => stage.Key != Stage.Read))
            {
                if (Stages.GetValueOrDefault(name) is { } before)
                {
                    var judged = stage.Said.ToHashSet(StringComparer.Ordinal);
                    stage.Time += before.Time;
                    stage.Events.InsertRange(0, before.Events.Where(e => !judged.Contains(HalfPairs.ToJson(e.Path))).Except(stage.Events).ToList());
                }

                Stages[name] = stage;
            }
        }

        /// <summary>Has stages fail that could not go on.</summary>
        public void FailStages(IEnumerable<string> stages, string what)
        {
            foreach (var name in stages)
            {
                if (!Stages.TryGetValue(name, out var stage))
                {
                    Stages[name] = stage = new(TimeSpan.Zero);
                }

                stage.IsWhole = false;
                stage.Events.Add(new(Stage.NoChild, name, Observation.VolumePath, what));
            }
        }

        private void BeginStage(string name)
        {
            Left.Remove(name);
            (_name, _isPlaced, _with) = (name, false, null);
            Stages[name] = _stage = new(clock.Elapsed);
        }

        public void Take(string line)
        {
            // Without the tab it is not whole: the process ended while it wrote.
            if (!line.EndsWith('\t'))
            {
                return;
            }

            switch (line[0])
            {
                case '@':
                    Place = line;
                    (_isPlaced, _with) = (true, null);
                    break;
                case '&':
                    _with = HalfPairs.FromJson<string>(line.AsSpan(2));
                    break;
                case '{':
                    Lines.Add(JsonNode.Parse(line)!.AsObject());
                    break;
                case '!':
                    (IsRead ? _stage.Events : Events).Add(HalfPairs.FromJson<ReadEvent>(line.AsSpan(2)));
                    break;
                case '=':
                    _stage.Said.Add(line[2..].TrimEnd());
                    break;
                case '#' when line.StartsWith(Observation.StageEnds, StringComparison.Ordinal):
                    Stages.TryAdd(Stage.Read, _stage);
                    _stage.Time = clock.Elapsed - _stage.Start;
                    _stage.PeakBytes = long.Parse(line.AsSpan(Observation.StageEnds.Length).TrimEnd(), CultureInfo.InvariantCulture);
                    _stage.IsWhole = true;
                    break;
                case '#' when line.StartsWith(Observation.Stages, StringComparison.Ordinal):
                    Left.AddRange(line[Observation.Stages.Length..].TrimEnd().Split(' ', StringSplitOptions.RemoveEmptyEntries));
                    break;
                case '#' when line.StartsWith(Observation.StageBegins, StringComparison.Ordinal):
                    var parts = line.TrimEnd().Split(' ');
                    BeginStage(parts[2]);
                    stageBegins?.Invoke(TimeSpan.FromMilliseconds(long.Parse(parts[3], CultureInfo.InvariantCulture)));
                    break;
                default:
                    IsDone |= line.TrimEnd() == Observation.Done;
                    break;
            }
        }
    }

    private sealed class StageOutput(TimeSpan start)
    {
        public TimeSpan Start => start;

        public List<string> Said { get; } = [];

        public List<ReadEvent> Events { get; } = [];

        public bool IsWhole { get; set; }

        public TimeSpan Time { get; set; }

        public long PeakBytes { get; set; }

        public StageReading ToReading() => new(Said, Events, IsWhole && !Events.Any(e => Stage.Ends(e.Kind)), Time, PeakBytes);
    }

    /// <summary>Runs one child. End is what ended it before it was done, or null.</summary>
    private static async Task<(Output Output, ReadEvent? End)> RunChild(
        ICorpusFormat format, CorpusSet set, string fixture, IReadOnlyList<ReadEvent> skip, ReaderLimits limits, Stopwatch clock, CancellationToken cancel,
        IReadOnlyList<string>? stages = null, IReadOnlyList<ReadContent>? read = null)
    {
        using var process = new Process { StartInfo = StartInfo(format, set, fixture, limits) };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        process.Start();
        timeout.CancelAfter(limits.Start);
        var reading = ReadOutput(process.StandardOutput, new(clock, time => timeout.CancelAfter(time + limits.Idle + StageGrace)), () =>
        {
            clock.Start();
            timeout.CancelAfter(Later(limits.Budget - clock.Elapsed));
        });
        var errors = ReadErrors(process.StandardError);
        var timedOut = false;
        try
        {
            await WriteOrder(process, new(limits.Idle, limits.Budget + TimeSpan.FromSeconds(30), skip, stages, read)).ConfigureAwait(false);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            timedOut = !cancel.IsCancellationRequested;
        }
        finally
        {
            // A cancelled test run leaves no child behind either.
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }

            clock.Stop();
        }

        cancel.ThrowIfCancellationRequested();
        var output = await reading.ConfigureAwait(false);
        var said = await errors.ConfigureAwait(false);
        if (output.IsDone)
        {
            return (output, null);
        }

        if (process.ExitCode == CorpusWorker.Failed || output.Place is null)
        {
            var how = timedOut ? string.Create(CultureInfo.InvariantCulture, $"did not start in {limits.Start.TotalSeconds:0} s") : $"failed (exit code {process.ExitCode})";
            throw new InvalidOperationException($"{fixture}: the child process {how}.\n{said}");
        }

        var parts = output.Place.Split(' ', 3);
        var (kind, what) = timedOut || process.ExitCode == CorpusWorker.TimedOut
            ? (Judge.Timeout, string.Create(CultureInfo.InvariantCulture, $"still reading after {limits.Budget.TotalSeconds:0} s"))
            : process.ExitCode == CorpusWorker.Hung
            ? ("hang", string.Create(CultureInfo.InvariantCulture, $"did not get on for {limits.Idle.TotalSeconds:0} s"))
            : (said.StartsWith(NoMemory, StringComparison.Ordinal) ? "memory" : "crash", $"the process died with exit code 0x{process.ExitCode:X8}. {said.Split('\n')[0].Trim()}");
        return (output, new(kind, parts[1], HalfPairs.FromJson<string>(parts[2]), what));
    }

    private static TimeSpan Later(TimeSpan time) => time > TimeSpan.Zero ? time : TimeSpan.Zero;

    private static async Task WriteOrder(Process process, WorkerOrder order)
    {
        try
        {
            await process.StandardInput.WriteAsync(HalfPairs.ToJson(order)).ConfigureAwait(false);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // The child died before it read it. Its exit code tells.
        }
    }

    private static async Task<Output> ReadOutput(StreamReader reader, Output output, Action onFirstLine)
    {
        var isFirst = true;
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (isFirst)
            {
                onFirstLine();
                isFirst = false;
            }

            if (line.Length > 0)
            {
                output.Take(line);
            }
        }

        return output;
    }

    // The text of a stack overflow can be very long.
    private static async Task<string> ReadErrors(StreamReader reader)
    {
        var kept = new StringBuilder();
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (kept.Length < ErrorTextKept)
            {
                kept.Append(line).Append('\n');
            }
        }

        return kept.ToString();
    }

    private static ProcessStartInfo StartInfo(ICorpusFormat format, CorpusSet set, string fixture, ReaderLimits limits)
    {
        var info = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };

        // The host is found as LibraryTests' ChildProcessRunner finds it.
        var host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (string.IsNullOrEmpty(host) || !File.Exists(host))
        {
            host = Path.GetFileNameWithoutExtension(Environment.ProcessPath) is { } name && name.Equals("dotnet", StringComparison.OrdinalIgnoreCase)
                ? Environment.ProcessPath!
                : "dotnet";
        }

        if (OperatingSystem.IsWindows())
        {
            info.FileName = host;
        }
        else
        {
            // The shell turns core files off, and becomes the host.
            info.FileName = "/bin/sh";
            info.ArgumentList.Add("-c");
            info.ArgumentList.Add("ulimit -c 0 && exec \"$0\" \"$@\"");
            info.ArgumentList.Add(host);
        }

        foreach (var argument in new[] { "exec", format.GetType().Assembly.Location, CorpusWorker.Switch, format.Name, fixture })
        {
            info.ArgumentList.Add(argument);
        }

        info.Environment["DOTNET_DbgEnableMiniDump"] = "0";
        info.Environment["DOTNET_GCHeapHardLimit"] = $"0x{limits.HeapBytes:X}";
        info.Environment.Remove("DOTNET_STARTUP_HOOKS");
        info.Environment[CorpusSet.Variable(format.Name)] = set.ManifestFolder;
        info.Environment[CorpusSet.Variable(format.Name) + "_IMAGES"] = set.ImagesFolder;
        return info;
    }
}

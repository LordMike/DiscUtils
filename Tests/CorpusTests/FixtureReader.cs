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
internal sealed record Answer(bool Opened, string? OpenError, IReadOnlyList<JsonObject> Lines, IReadOnlyList<ReadEvent> Events, bool IsComplete, int Attempts);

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
            if (end is null || output.OnceAt is not null)
            {
                // A reader that hung or died has failed already. One that ended by itself has to have been in time.
                if (ends.Count == 0 && loaded.Limit is { } limit && output.OnceAt > limit.Time + ReaderLimits.TimeFor(loaded.ListingBytes))
                {
                    ends.Add(Late(loaded, "read", string.Create(CultureInfo.InvariantCulture, $"took {output.OnceAt.Value.TotalSeconds:0.0} s, and the disk's limit is {limit.Time.TotalSeconds:0.0} s")));
                }

                // All is read once: another child would only do that again. That the time is up is no fault then.
                if (end is not null)
                {
                    ends.Add(end.Kind == Judge.Timeout ? end with { Kind = OtherOrders.Slow } : end);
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
        var output = new Output();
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
        return new(refusal is null, refusal?.What, output.Lines, [.. events.Where(e => e.Kind != "refused")], isComplete, attempts);
    }

    /// <summary>What a child wrote.</summary>
    private sealed class Output
    {
        public List<JsonObject> Lines { get; } = [];

        public List<ReadEvent> Events { get; } = [];

        /// <summary>The line of the last operation.</summary>
        public string? Place { get; private set; }

        public bool IsDone { get; private set; }

        /// <summary>How long the reading had taken when each file was read once, or null.</summary>
        public TimeSpan? OnceAt { get; private set; }

        public void Take(string line, Stopwatch? clock = null)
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
                    break;
                case '{':
                    Lines.Add(JsonNode.Parse(line)!.AsObject());
                    break;
                case '!':
                    Events.Add(HalfPairs.FromJson<ReadEvent>(line.AsSpan(2)));
                    break;
                default:
                    IsDone |= line.TrimEnd() == Observation.Done;
                    if (line.TrimEnd() == Observation.Once)
                    {
                        OnceAt = clock?.Elapsed;
                    }

                    break;
            }
        }
    }

    /// <summary>Runs one child. End is what ended it before it was done, or null.</summary>
    private static async Task<(Output Output, ReadEvent? End)> RunChild(
        ICorpusFormat format, CorpusSet set, string fixture, IReadOnlyList<ReadEvent> skip, ReaderLimits limits, Stopwatch clock, CancellationToken cancel)
    {
        using var process = new Process { StartInfo = StartInfo(format, set, fixture, limits) };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        process.Start();
        timeout.CancelAfter(limits.Start);
        var reading = ReadOutput(process.StandardOutput, clock, () =>
        {
            clock.Start();
            timeout.CancelAfter(Later(limits.Budget - clock.Elapsed));
        });
        var errors = ReadErrors(process.StandardError);
        var timedOut = false;
        try
        {
            await WriteOrder(process, new(limits.Idle, limits.Budget + TimeSpan.FromSeconds(30), skip)).ConfigureAwait(false);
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
            : ("crash", $"the process died with exit code 0x{process.ExitCode:X8}. {said.Split('\n')[0].Trim()}");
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

    private static async Task<Output> ReadOutput(StreamReader reader, Stopwatch clock, Action onFirstLine)
    {
        var output = new Output();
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
                output.Take(line, clock);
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

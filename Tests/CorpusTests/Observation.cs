using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;

namespace CorpusTests;

/// <summary>The content that an earlier process read of a file, so that the next need not read it again.</summary>
/// <param name="Path">The path of the file.</param>
/// <param name="Content">The content as that process gave it, in JSON.</param>
internal sealed record ReadContent(string Path, string Content);

/// <summary>Something that went wrong beside the plain errors of objects: hang, crash, timeout, loop or memory, and the operation and object it happened at.</summary>
/// <param name="Kind">One of these words, one of <see cref="OtherOrders" />, or "refused" for the exception of a reader that does not open the volume.</param>
/// <param name="Operation">mount, reread, or one of <see cref="Observation.Step" />.</param>
/// <param name="Path">The path of the object, or "volume".</param>
/// <param name="What">What happened, for the report.</param>
public sealed record ReadEvent(string Kind, string Operation, string Path, string What);

/// <summary>An object of a listing, or of a change to it.</summary>
/// <param name="Path">Its path. More than one can have it.</param>
/// <param name="Type">Its type, or null where a change does not say it.</param>
/// <param name="Size">Its size, or null.</param>
/// <param name="Content">The hash and the holes, or null.</param>
/// <param name="VolumeId">The ID of a logical volume.</param>
public sealed record ExpectedObject(string Path, string? Type, long? Size, JsonObject? Content, string? VolumeId);

/// <summary>
/// What a reader gives of a volume, in the form of the listing: the volume's fields, then a line for each object. It is written out as it
/// grows, with the name of each operation before it runs, so that a reader that hangs or dies leaves all that it gave and the place.
/// </summary>
public sealed class Observation
{
    /// <summary>The operation that opens the volume, whose path is <see cref="VolumePath" />.</summary>
    internal const string Mount = "mount";

    internal const string VolumePath = "volume";

    /// <summary>Goes before the names of the later stages, when the ordinary reading has ended.</summary>
    internal const string Stages = "# stages ";

    /// <summary>Goes before the name of a stage that begins, and its time in milliseconds.</summary>
    internal const string StageBegins = "# begin ";

    /// <summary>Goes before the peak memory of the stage that ends.</summary>
    internal const string StageEnds = "# end ";

    internal const string Done = "# done";

    /// <summary>How much is read of a file or volume for which no answer has a content: enough to see that it can be read.</summary>
    private const long UnknownContentLimit = 2L << 30;

    private const string EndsEarly = "the content ends early";

    private const int HoleSample = 64 << 10;

    private const int HolesSampled = 64;

    /// <summary>Of the holes after those, this many are looked at, spread evenly and with the last one.</summary>
    private const int LaterHolesSampled = 32;

    /// <summary>What is read of such a hole at each edge, and on the other side of the edge.</summary>
    private const int LaterHoleSample = 512;

    private readonly TextWriter _output;
    private readonly Dictionary<(string, string), ReadEvent> _skip;
    private readonly ILookup<string, ExpectedObject> _expectedByPath;
    private readonly Lazy<ILookup<string, ExpectedObject>> _expectedByFolder;
    private readonly int _limit;
    private readonly List<Stage> _stages;
    private readonly Dictionary<string, JsonObject> _read;
    private JsonObject? _current;
    private int _count;
    private long _progress = Environment.TickCount64;
    private long _stageStart = Environment.TickCount64;
    private long _peak;

    internal Observation(ICorpusFormat format, Fixture fixture, IEnumerable<ReadEvent> skip, TextWriter output, IEnumerable<ReadContent>? read = null)
    {
        _output = output;
        _skip = skip.DistinctBy(e => (e.Operation, e.Path)).ToDictionary(e => (e.Operation, e.Path));
        Expected = ExpectedObjects(format, fixture);
        _read = (read ?? []).ToDictionary(content => content.Path, content => JsonNode.Parse(content.Content)!.AsObject(), StringComparer.Ordinal);
        _expectedByPath = Expected.ToLookup(e => e.Path);
        _expectedByFolder = new(() => Expected.ToLookup(e => FolderOf(e.Path)));
        _limit = 4 * Expected.Count + 10_000;
        _current = Volume;
        OtherOrders = new(this);
        _stages = [new(OtherOrders.Operation, OtherOrders.Run)];
    }

    /// <summary>The volume's fields.</summary>
    public JsonObject Volume { get; } = [];

    /// <summary>
    /// The objects of the listing that the reader may give, and those that the expect block gives a line or a value. A hint for a shim: which parts of a file are
    /// holes, or what the path of an object is that the reader names only in part. What the reader gives must not be taken from it.
    /// </summary>
    public IReadOnlyList<ExpectedObject> Expected { get; }

    /// <summary>What reads the files again.</summary>
    internal OtherOrders OtherOrders { get; }

    /// <summary>Whether the reader has given far more objects than there are.</summary>
    internal bool IsFull => _count > _limit;

    internal int Limit => _limit;

    /// <summary>What runs, or ran last.</summary>
    internal (string Operation, string Path) Place { get; private set; } = (Mount, VolumePath);

    /// <summary>When the reader last got on, in the time of <see cref="Environment.TickCount64" />.</summary>
    internal long LastProgress => Volatile.Read(ref _progress);

    /// <summary>Adds an object. The one before it is complete then. A path may be added more than once.</summary>
    public JsonObject Add(string path)
    {
        WriteCurrent();
        _count++;
        return _current = new JsonObject { ["path"] = path };
    }

    /// <summary>
    /// Runs one operation on the reader. An exception becomes an error of the object, and false is returned. The operation is one of those
    /// that the guide counts: lstat for the type and the metadata, readdir, open, read, readlink.
    /// </summary>
    public bool Step(string operation, JsonObject line, Action action)
    {
        var path = line == Volume ? VolumePath : Judge.PathOf(line);
        if (SkipOf(operation, path) is { } end)
        {
            Fail(line, operation, $"{end.Kind}: {end.What}");
            return false;
        }

        Begin(operation, path);
        try
        {
            action();
            return true;
        }
        catch (Exception e)
        {
            Fail(line, operation, Text(e));
            if (e is OutOfMemoryException)
            {
                Report("memory", operation, path, e.Message);
            }

            return false;
        }
        finally
        {
            Progress();
        }
    }

    /// <summary>Gives the object an error at an operation.</summary>
    public void Fail(JsonObject line, string operation, string what)
    {
        if (line["errors"] is not JsonObject errors)
        {
            line["errors"] = errors = [];
        }

        errors[operation] = what;
    }

    /// <summary>Reports that the reader goes round in circles at a folder.</summary>
    public void Loop(string path, string what) => Report("loop", "readdir", path, what);

    /// <summary>
    /// Reads the object and sets its content: the SHA-256 of what is outside the holes that the listing has for it. The holes may be
    /// enormous, so of them only samples are read, which have to be zero.
    /// </summary>
    /// <param name="line">The object.</param>
    /// <param name="reader">What the format opened.</param>
    /// <param name="open">Opens the object with that reader, or with another one of the same volume: a later <see cref="Stage" /> has its own. It must not hold the reader.</param>
    public void Content<TReader>(JsonObject line, TReader reader, Func<TReader, Stream> open)
        where TReader : notnull
    {
        Stream? stream = null;
        var again = ForAnyReader(open);
        if (Step("open", line, () => stream = open(reader)))
        {
            using (stream)
            {
                Step("read", line, () => line["content"] = Hash(line, stream!, again));
            }
        }
    }

    // Apart from Content, whose lambdas hold the first reader: that one can be too large to be there beside the next.
    private static Func<object, Stream> ForAnyReader<TReader>(Func<TReader, Stream> open) => reader => open((TReader)reader);

    /// <summary>Behind the name of a time: what the reader gives where the zone of the time is not recorded. See <see cref="LocalTime" />.</summary>
    public const string Local = ":local";

    /// <summary>Behind the name of a text: its bytes in hex, where they are not valid UTF-8. The text itself is for display then.</summary>
    public const string Raw = "_raw";

    /// <summary>
    /// A text of the reader as the listing has it. The listing gives the bytes of a text that is not valid UTF-8. A reader's string shows
    /// them where it goes back to them in the encoding that the reader decoded them with. One with U+FFFD does not, and stays as it is.
    /// </summary>
    /// <param name="text">The string that the reader gives.</param>
    /// <param name="encoding">What the reader was told to decode with, or does so by default.</param>
    /// <returns>The text to show, and the bytes in hex if they are not valid UTF-8.</returns>
    public static (string Text, string? Raw) Stored(string text, Encoding encoding)
    {
        var bytes = encoding.GetBytes(text);
        var shown = Encoding.UTF8.GetString(bytes);
        return encoding.GetString(bytes) == text && !Encoding.UTF8.GetBytes(shown).AsSpan().SequenceEqual(bytes)
            ? (shown, Convert.ToHexStringLower(bytes))
            : (text, null);
    }

    /// <summary>A time in the form of the listing.</summary>
    public static string Time(DateTime utc) => Clock(utc) + "Z";

    /// <summary>
    /// What a reader gives where the disk has a local time and no zone, which the listing writes without a Z. Right is the clock reading as
    /// stored, as an Unspecified or a Local time. A reader that takes it for UTC gives it with a Z here, or shifted by this machine's offset.
    /// </summary>
    /// <param name="utc">The time that the reader gives as UTC.</param>
    /// <param name="local">The time that it gives as local.</param>
    public static string LocalTime(DateTime utc, DateTime local) =>
        utc.Kind != DateTimeKind.Utc ? Clock(utc)
        // On a machine without an offset a Local time looks the same either way: then the reader's UTC time counts.
        : local.Kind == DateTimeKind.Unspecified || local.Ticks != utc.Ticks ? Clock(local)
        : Time(utc);

    private static string Clock(DateTime time) => time.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff", CultureInfo.InvariantCulture) + "00";

    /// <summary>Opens the volume. False: the reader refuses it.</summary>
    internal bool TryOpen<T>(Func<T> open, [MaybeNullWhen(false)] out T reader)
    {
        Begin(Mount, VolumePath);
        try
        {
            reader = open();
            return true;
        }
        catch (Exception e)
        {
            Report(e is OutOfMemoryException ? "memory" : "refused", Mount, VolumePath, Text(e));
            reader = default;
            return false;
        }
        finally
        {
            Progress();
        }
    }

    /// <summary>When the stage began, in the time of <see cref="Environment.TickCount64" />.</summary>
    internal long StageStart => Volatile.Read(ref _stageStart);

    /// <summary>Opens the volume anew. Null: it did not open the first time, and then there are no later stages.</summary>
    internal Func<object>? OpenAgain { get; set; }

    /// <summary>The reader of the ordinary reading, until the first stage that does not ask for it.</summary>
    internal object? First { get; set; }

    /// <summary>Adds a stage before those that are there: the other orders are the last, and the slowest.</summary>
    internal void AddStage(Stage stage) => _stages.Insert(_stages.Count - 1, stage);

    /// <summary>Hands the test of a stage a value.</summary>
    internal void Say<T>(T value) => Write($"= {HalfPairs.ToJson(value)}");

    /// <summary>Ends the ordinary reading, and runs the later stages one after the other, or those of them that are asked for.</summary>
    internal void RunStages(TimeSpan time, IReadOnlyList<string>? only)
    {
        WriteCurrent();
        EndStage();
        var stages = _stages.Where(stage => OpenAgain is not null && (only is null || only.Contains(stage.Name))).ToList();
        Write(Stages + string.Join(' ', stages.Select(stage => stage.Name)));
        foreach (var stage in stages)
        {
            Volatile.Write(ref _stageStart, Environment.TickCount64);
            Write(string.Create(CultureInfo.InvariantCulture, $"{StageBegins}{stage.Name} {time.TotalMilliseconds:0}"));
            Begin(stage.Name, VolumePath);

            if (!stage.OnFirst)
            {
                First = null;
            }

            // The reader of the stage before can hold much, and until its finalizer has run.
            GC.Collect();
            GC.WaitForPendingFinalizers();
            RunStage(stage, time);
            EndStage();
        }
    }

    // Apart from the loop, which would hold the reader while the next stage opens another.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void RunStage(Stage stage, TimeSpan time)
    {
        object? reader = null;
        try
        {
            (reader, First) = ((stage.OnFirst ? First : null) ?? OpenAgain!(), null);
        }
        catch (Exception e)
        {
            Report(Stage.Open, stage.Name, VolumePath, Text(e));
        }

        Progress();
        if (reader is not null)
        {
            try
            {
                stage.Run(reader, time);
            }
            catch (Exception e)
            {
                // The reader threw where nothing expects it. It is of this stage alone.
                Report(Stage.Throws, stage.Name, Place.Path, Text(e));
            }
        }
    }

    private void EndStage()
    {
        SampleMemory();
        Write(string.Create(CultureInfo.InvariantCulture, $"{StageEnds}{Interlocked.Exchange(ref _peak, 0)}"));
    }

    /// <summary>Looks how much memory the process uses. The watchdog does that all the time.</summary>
    internal void SampleMemory()
    {
        var now = Environment.WorkingSet;
        if (now > Volatile.Read(ref _peak))
        {
            Volatile.Write(ref _peak, now);
        }
    }

    internal void WriteCurrent()
    {
        if (_current is { } line)
        {
            _current = null;
            Write(line == Volume ? new JsonObject { ["volume"] = line.DeepClone() }.ToJsonString() : WithPath(line));
        }
    }

    // The path is written apart: it can have half pairs.
    private static string WithPath(JsonObject line)
    {
        var rest = line.DeepClone().AsObject();
        rest.Remove("path");
        var text = rest.ToJsonString();
        return $"{{\"path\":{HalfPairs.ToJson(Judge.PathOf(line))}{(rest.Count > 0 ? "," : "")}{text[1..]}";
    }

    internal void Report(string kind, string operation, string path, string what) =>
        Write($"! {HalfPairs.ToJson(new ReadEvent(kind, operation, path, what))}");

    internal void Write(string line)
    {
        // The watchdog writes too.
        lock (_output)
        {
            // The tab is the sign of a whole line: the process can end while it writes. In JSON a tab is escaped.
            _output.Write(line + "\t\n");
            _output.Flush();
        }
    }

    internal static string Text(Exception e) => $"{e.GetType().Name}: {e.Message}";

    private static List<ExpectedObject> ExpectedObjects(ICorpusFormat format, Fixture fixture)
    {
        // A value for an object of the listing becomes an object of its own, with the size that goes with it when it says one.
        var changes = Guide.ChangesOf(fixture.Expect).SelectMany(list => list).Select(change => change!.AsObject());

        // A listing can have a great many objects, and most of them share their content with others.
        var contents = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        ExpectedObject ObjectOf(string path, JsonObject line)
        {
            JsonObject? content = null;
            if (line["content"] is JsonObject given && given.ToJsonString() is var text && !contents.TryGetValue(text, out content))
            {
                contents[text] = content = given.DeepClone().AsObject();
            }

            return new(path, (string?)line["type"], SizeOf(line["size"]), content, (string?)line["lvm:lv_uuid"]);
        }

        var objects = new List<ExpectedObject>();
        var others = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in fixture.Listing().Skip(1))
        {
            if (format.MayGive(line))
            {
                objects.Add(ObjectOf(Judge.PathOf(line), line));
            }
            else
            {
                others.Add(Judge.PathOf(line));
            }
        }

        foreach (var change in changes)
        {
            if ((change["line"] ?? (change["field"] is { } field ? new JsonObject { [Guide.Str(field)] = change["value"]?.DeepClone() } : null)) is JsonObject line
                && Guide.Str(change["path"]) is var path && !others.Contains(path))
            {
                var whole = line.DeepClone().AsObject();
                whole["path"] = path;
                if (format.MayGive(whole))
                {
                    objects.Add(ObjectOf(path, line));
                }
            }
        }

        return objects;
    }

    // A damaged table can say a size beyond a long, and no reader has a hint of it.
    private static long? SizeOf(JsonNode? size) => size is JsonValue value && value.TryGetValue(out long bytes) ? bytes : null;

    private static string FolderOf(string path) => path[..(path.LastIndexOf('/') + 1)];

    internal void Begin(string operation, string path)
    {
        Progress();
        Place = (operation, path);
        Write($"@ {operation} {HalfPairs.ToJson(path)}");
    }

    /// <summary>What ended an earlier process in an operation, or null. The operation is left out then.</summary>
    internal ReadEvent? SkipOf(string operation, string path) => _skip.GetValueOrDefault((operation, path));

    /// <summary>Tells that the operation that runs has a second object from here on.</summary>
    internal void BeginWith(string path) => Write($"& {HalfPairs.ToJson(path)}");

    /// <summary>Tells the watchdog that the reader got on.</summary>
    internal void Progress() => Volatile.Write(ref _progress, Environment.TickCount64);

    private JsonObject Hash(JsonObject line, Stream stream, Func<object, Stream> open)
    {
        var size = (long)line["size"]!;
        var contents = ContentsOf(line, size);
        if (contents.Count == 0)
        {
            return new() { ["sha256"] = HashOutside(stream, Math.Min(size, UnknownContentLimit), []) };
        }

        // A reader that gives a size beyond every answer is wrong already, and the size may be anything.
        var path = Judge.PathOf(line);
        size = Math.Min(size, _expectedByPath[path].Max(e => e.Size) ?? size);

        // The answers for one object can have different holes, and each hash is compared with the answer of the same holes.
        var hashes = new JsonArray();
        var isKnown = false;

        // Of a large file the samples have to be taken again.
        var before = size <= OtherOrders.WholeLimit ? _read.GetValueOrDefault(path) : null;
        foreach (var sameHoles in contents.GroupBy(content => content["holes"]?.ToJsonString() ?? "[]"))
        {
            // Two answers with the same holes can leave different ranges undefined. The hash of the one that is right stands for both.
            var found = sameHoles.Select(content =>
            {
                var samples = OtherOrders.SamplesOf(path, size, content);
                var start = Stopwatch.GetTimestamp();
                var hash = before is null ? HashOf(stream, size, content, samples) : HashIn(before, sameHoles.Key);
                return (Content: content, Hash: hash, Samples: samples, Time: before is null ? Stopwatch.GetElapsedTime(start) : (TimeSpan?)null);
            }).ToList();
            var right = found.Find(f => f.Hash == (string?)f.Content["sha256"]);
            var (first, hash, taken, time) = right.Content is not null ? right : found[0];
            if (right.Content is not null && !isKnown)
            {
                isKnown = true;
                OtherOrders.Add(path, size, first, hash, open, taken, time, (long)line["size"]! == size);
            }

            hashes.Add(new JsonObject { ["holes"] = first["holes"]?.DeepClone(), ["sha256"] = hash });
        }

        var result = new JsonObject { ["sha256"] = hashes[0]!["sha256"]!.DeepClone() };
        if (hashes.Count > 1)
        {
            result["by_holes"] = hashes;
        }

        return result;
    }

    // What Hash made in an earlier process.
    private static string HashIn(JsonObject content, string holes) =>
        (string)((content["by_holes"] as JsonArray)?.First(part => (part!["holes"]?.ToJsonString() ?? "[]") == holes) ?? content)["sha256"]!;

    /// <summary>The contents that the answers give the object, one for each set of holes and undefined ranges.</summary>
    private List<JsonObject> ContentsOf(JsonObject line, long size)
    {
        // Where names cannot be compared the object is none of the listing's by name: then it can be any of its folder with the same size.
        var path = Judge.PathOf(line);
        var objects = _expectedByPath.Contains(path)
            ? _expectedByPath[path]
            : _expectedByFolder.Value[FolderOf(path)].Where(e => e.Size == size);
        return [.. objects.Select(e => e.Content).OfType<JsonObject>().DistinctBy(content => (content["holes"]?.ToJsonString() ?? "[]", string.Join(',', Undefined(content))))];
    }

    internal string HashOf(Stream stream, long size, JsonObject content, OtherOrders.Samples? samples = null)
    {
        var holes = HolesOf(content);
        var hash = HashOutside(stream, size, [.. holes.Concat(Undefined(content)).Order()], samples);
        return FaultInHoles(stream, size, content) ?? hash;
    }

    internal static IEnumerable<(long Offset, long Length)> Undefined(JsonObject content) => (content["ranges"] as JsonArray ?? [])
        .Where(range => (string?)range!["kind"] == "undefined")
        .Select(range => ((long)range!["offset"]!, (long)range["length"]!));

    internal static List<(long Offset, long Length)> HolesOf(JsonObject content) =>
        [.. (content["holes"] as JsonArray ?? []).Select(hole => ((long)hole![0]!, (long)hole[1]!))];

    /// <summary>What <see cref="HashOf" /> does not read: the undefined ranges, and the holes but for the samples of <see cref="FaultInHoles" />.</summary>
    internal static IEnumerable<(long Offset, long Length)> NotRead(JsonObject content, long size)
    {
        var holes = SamplesOf(content, size).Select(hole => (Offset: hole.Offset + hole.Sample, Length: hole.End - hole.Offset - 2 * hole.Sample));
        return Undefined(content).Concat(holes.Where(hole => hole.Length > 0));
    }

    /// <summary>The holes in the file, and how much is read at each edge of one. A file can have a great many.</summary>
    private static IEnumerable<(long Offset, long End, int Sample)> SamplesOf(JsonObject content, long size)
    {
        var holes = HolesOf(content).Where(hole => hole.Offset < size)
            .Select(hole => (hole.Offset, End: hole.Length > size - hole.Offset ? size : hole.Offset + hole.Length)).ToList();
        var later = holes.Count - HolesSampled;
        var taken = Math.Min(later, LaterHolesSampled);
        var chosen = Enumerable.Range(1, Math.Max(taken, 0)).Select(i => HolesSampled - 1 + (int)((long)i * later / taken)).ToHashSet();
        return holes.Select((hole, i) => (hole.Offset, hole.End, i < HolesSampled ? HoleSample : chosen.Contains(i) ? LaterHoleSample : 0));
    }

    /// <summary>The guide's content_sha256().</summary>
    private string HashOutside(Stream stream, long size, List<(long Offset, long Length)> leftOut, OtherOrders.Samples? samples = null)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 20];
        long at = 0;
        foreach (var (offset, length) in leftOut.Append((size, 0)))
        {
            var end = Math.Min(offset, size);
            if (at < end)
            {
                stream.Position = at;
            }

            while (at < end)
            {
                var read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, end - at));
                Progress();
                if (read <= 0)
                {
                    return EndsEarly;
                }

                digest.AppendData(buffer, 0, read);
                samples?.Take(at, buffer.AsSpan(0, read));
                at += read;
            }

            // The end of a hole can lie beyond the largest offset.
            at = Math.Max(at, offset > long.MaxValue - length ? long.MaxValue : offset + length);
        }

        return Convert.ToHexStringLower(digest.GetHashAndReset());
    }

    /// <summary>What is wrong at the start or the end of a hole, or null: a byte that is not zero, or no byte.</summary>
    private string? FaultInHoles(Stream stream, long size, JsonObject content)
    {
        var buffer = new byte[HoleSample];
        var undefined = Undefined(content).ToList();
        foreach (var (offset, end, most) in SamplesOf(content, size).Where(hole => hole.Sample > 0))
        {
            foreach (var start in new[] { offset, Math.Max(offset, end - most) }.Distinct())
            {
                if (FaultAt(start, Math.Min(start + most, end), start, end) is { } fault)
                {
                    return fault;
                }
            }

            if (most == LaterHoleSample)
            {
                // Across each edge, with data on the other side. That was hashed already.
                foreach (var edge in new[] { offset, end })
                {
                    var (from, to) = (Math.Max(0, edge - most), Math.Min(size, edge + most));
                    if (!undefined.Any(range => range.Offset < to && range.Length > from - range.Offset) && FaultAt(from, to, offset, end) is { } fault)
                    {
                        return fault;
                    }
                }
            }
        }

        return null;

        // Reads a part, of which what is in the hole has to be zero.
        string? FaultAt(long from, long to, long hole, long holeEnd)
        {
            stream.Position = from;
            var sample = buffer.AsSpan(0, (int)(to - from));
            var read = stream.ReadAtLeast(sample, sample.Length, throwOnEndOfStream: false);
            Progress();
            var first = (int)Math.Max(0, hole - from);
            var last = (int)Math.Min(read, holeEnd - from);
            if (first < last && sample[first..last].IndexOfAnyExcept((byte)0) is >= 0 and var index)
            {
                return string.Create(CultureInfo.InvariantCulture, $"the byte at {from + first + index} in a hole is not zero");
            }

            return read < sample.Length ? EndsEarly : null;
        }
    }
}

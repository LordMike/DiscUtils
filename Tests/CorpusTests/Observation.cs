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

/// <summary>Something that went wrong beside the plain errors of objects: loop, memory or limit, and the operation and object it happened at.</summary>
/// <param name="Kind">One of these words, one of <see cref="OtherOrders" />, or of <see cref="Space" />.</param>
/// <param name="Operation">mount, reread, space, or one of <see cref="Observation.Step" />.</param>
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
/// What a reader gives of a volume, in the form of the listing: the volume's fields, then a line for each object. It also knows the operation that
/// runs, for a reader that hangs, and when it last got on.
/// </summary>
public sealed class Observation
{
    /// <summary>The operation that opens the volume, whose path is <see cref="VolumePath" />.</summary>
    internal const string Mount = "mount";

    internal const string VolumePath = "volume";

    /// <summary>How much is read of a file or volume for which no answer has a content: enough to see that it can be read.</summary>
    private const long UnknownContentLimit = 2L << 30;

    private const string EndsEarly = "the content ends early";

    private const int Abandoned = 1;

    private const int Finished = 2;

    private const int HoleSample = 64 << 10;

    /// <summary>How deep a folder is that may be gone through, and which depths are asked for all the same.</summary>
    private const int ChainDepth = 64;

    private const int ChainStep = 256;

    private const int HolesSampled = 64;

    /// <summary>Of the holes after those, this many are looked at, spread evenly and with the last one.</summary>
    private const int LaterHolesSampled = 32;

    /// <summary>What is read of such a hole at each edge, and on the other side of the edge.</summary>
    private const int LaterHoleSample = 512;

    /// <summary>What a reader of a sound disk may allocate between two signs that it gets on. No file is read in larger parts than a MiB.</summary>
    private const long DefaultMemory = 2L << 30;

    private readonly IReadOnlyList<KnownHang> _hangs;
    private readonly Lazy<List<ExpectedObject>> _expected;
    private readonly Lazy<ILookup<string, ExpectedObject>> _expectedByPath;
    private readonly Lazy<ILookup<string, ExpectedObject>> _expectedByFolder;
    private readonly long _memory;
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly Stopwatch _clock = new();

    // One for all files. A new one for each of a great many small files costs far more than reading them, and that would count as the reader's time.
    private readonly byte[] _buffer = new byte[1 << 20];
    private ReadingNow? _now;
    private long _start;
    private long _progress;
    private long _steps;
    private long _lastSteps = -1;
    private ProcessorTime? _processor;
    private TimeSpan? _usedAtLast;
    private TimeSpan _usedAtStart;
    private TimeSpan _usedAside;
    private TimeSpan? _used;
    private TimeSpan _mostIdle;
    private long _mostAllocated;
    private long _allocated;
    private long _most;
    private int _given;
    private int _end;

    internal Observation(ICorpusFormat format, Fixture fixture, IReadOnlyList<KnownHang> hangs)
    {
        _hangs = hangs;
        _memory = fixture.Limit?.MemoryBytes ?? DefaultMemory;
        Lines = [new() { ["volume"] = Volume }];
        _expected = new(() => Aside(() => ExpectedObjects(format, fixture)));
        _expectedByPath = new(() => Aside(() => Expected.ToLookup(e => e.Path)));
        _expectedByFolder = new(() => Aside(() => Expected.ToLookup(e => FolderOf(e.Path))));
        OtherOrders = new(this);
    }

    /// <summary>The volume's fields.</summary>
    public JsonObject Volume { get; } = [];

    /// <summary>
    /// The objects of the listing that the reader may give, and those that the expect block gives a line or a value. A hint for a shim: which parts of a file are
    /// holes, or what the path of an object is that the reader names only in part. What the reader gives must not be taken from it.
    /// </summary>
    public IReadOnlyList<ExpectedObject> Expected => _expected.Value;

    /// <summary>What reads the files again.</summary>
    internal OtherOrders OtherOrders { get; }

    /// <summary>Whether the reader has given far more objects than there are.</summary>
    internal bool IsFull => _given > Limit;

    internal int Limit => 4 * Expected.Count + 10_000;

    /// <summary>
    /// Whether the files are read for <see cref="OtherOrders" />. Then only those are read that it wants, and <see cref="Lines" /> has no objects, as they
    /// take much memory and nobody looks at them.
    /// </summary>
    internal bool IsForOtherOrders { get; set; }

    /// <summary>The volume's line, then the objects.</summary>
    internal List<JsonObject> Lines { get; }

    /// <summary>What went wrong beside the errors of objects.</summary>
    internal List<ReadEvent> Events { get; } = [];

    /// <summary>The known hangs that the reader came to, and was not let on.</summary>
    internal HashSet<string> LeftOut { get; } = new(StringComparer.Ordinal);

    /// <summary>The folders that were not asked for, as the path of one below them goes through them.</summary>
    internal HashSet<string> GoneThrough { get; } = new(StringComparer.Ordinal);

    /// <summary>Whether the process had no more memory to give. That can be the doing of other disks: see <see cref="Alone" />.</summary>
    internal bool RanOut { get; private set; }

    /// <summary>Whether the reader opened the volume.</summary>
    internal bool IsOpen { get; private set; }

    /// <summary>Why it did not.</summary>
    internal string? OpenError { get; private set; }

    /// <summary>The paths that the reader asked a <see cref="Finder" /> for, for a failure message.</summary>
    internal string? Asked { get; set; }

    /// <summary>The operation that runs, or ran last, with its object.</summary>
    internal string Place { get; private set; } = $"{Mount} {VolumePath}";

    /// <summary>Whether the reader has not got on for longer than this. Asked from another thread, again and again, as it compares with the last time.</summary>
    internal bool IsIdleFor(TimeSpan limit)
    {
        if (Volatile.Read(ref _start) == 0)
        {
            return false;
        }

        var (got, steps, used) = (Volatile.Read(ref _progress), Volatile.Read(ref _steps), _processor?.Now);
        if (steps != _lastSteps)
        {
            (_lastSteps, _usedAtLast) = (steps, used);
        }

        var passed = TimeSpan.FromMilliseconds(Environment.TickCount64 - got);
        var idle = used - _usedAtLast ?? passed;
        _mostIdle = idle > _mostIdle ? idle : _mostIdle;
        return ReaderLimits.IsOver(limit, idle, passed);
    }

    /// <summary>Whether the reader reads for longer than this. Asked from another thread.</summary>
    internal bool IsReadingFor(TimeSpan limit)
    {
        var start = Volatile.Read(ref _start);
        var passed = TimeSpan.FromMilliseconds(Environment.TickCount64 - start);
        return start != 0 && ReaderLimits.IsOver(limit, _processor?.Now - _usedAtStart ?? passed, passed);
    }

    /// <summary>What the reading took, once it has ended.</summary>
    internal Measures Measures => new(_clock.Elapsed, _used ?? _clock.Elapsed, _mostIdle, _mostAllocated);

    /// <summary>Adds an object. A path may be added more than once.</summary>
    public JsonObject Add(string path)
    {
        var line = new JsonObject { ["path"] = path };
        _given++;
        if (!IsForOtherOrders)
        {
            Lines.Add(line);
        }

        return line;
    }

    /// <summary>Whether the object is a known hang, which must not be touched. The answer then counts as if the reader could not be asked for it.</summary>
    public bool LeavesOut(string path)
    {
        var isListed = !KnownHangs.AreRun && _hangs.Any(hang => hang.Path == path);
        if (isListed)
        {
            LeftOut.Add(path);
        }

        return isListed;
    }

    /// <summary>
    /// The object to ask for next in the place of a folder that is alone in its own. In a long chain of folders a reader looks up each path from the
    /// root, so that asking for all of them takes time by the square of their number. Far down only some are asked for: their paths go through the others.
    /// </summary>
    internal string NextBelow(string path)
    {
        while (path.Count(c => c == '/') is > ChainDepth and var depth && depth % ChainStep != 0
            && IsAloneAsFolder(path) && _expectedByFolder.Value[path + "/"].ToList() is [{ Type: "dir" } below])
        {
            GoneThrough.Add(path);
            path = below.Path;
        }

        return path;
    }

    private bool IsAloneAsFolder(string path) => _expectedByFolder.Value[FolderOf(path)].ToList() is [{ Type: "dir" }];

    /// <summary>
    /// Runs one operation on the reader. An exception becomes an error of the object, and false is returned. The operation is one of those
    /// that the guide counts: lstat for the type and the metadata, readdir, open, read, readlink.
    /// </summary>
    public bool Step(string operation, JsonObject line, Action action)
    {
        var path = line == Volume ? VolumePath : Judge.PathOf(line);
        Begin(operation, path);
        try
        {
            action();
            if (TooMuch() is not { } what)
            {
                return true;
            }

            Fail(line, operation, what);
            Report("memory", operation, path, what);
            return false;
        }
        catch (Exception e)
        {
            Fail(line, operation, Text(e));
            if (TooMuch(e) is { } tooMuch)
            {
                Report("memory", operation, path, tooMuch);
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
    /// <param name="open">Opens the object with that reader, or with another one of the same volume, as <see cref="OtherOrders" /> has. It must not hold the reader.</param>
    public void Content<TReader>(JsonObject line, TReader reader, Func<TReader, Stream> open)
        where TReader : notnull
    {
        if (LeavesOut(Judge.PathOf(line)))
        {
            Lines.Remove(line);
            return;
        }

        if (IsForOtherOrders && !OtherOrders.Wants(Judge.PathOf(line), _expectedByPath.Value[Judge.PathOf(line)].FirstOrDefault()?.Content))
        {
            return;
        }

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

    /// <summary>
    /// Reads a content that is no object's own, such as a named stream, for <see cref="OtherOrders" />. One that is not right from front to back is
    /// left out, as the format compares it.
    /// </summary>
    internal void Again<TReader>(string path, long size, JsonObject content, TReader reader, Func<TReader, Stream> open)
        where TReader : notnull
    {
        Step("read", new() { ["path"] = path }, () =>
        {
            using var stream = open(reader);
            var samples = OtherOrders.SamplesOf(path, size, content);
            var start = Stopwatch.GetTimestamp();
            var hash = HashOf(stream, size, content, samples);
            if (stream.Length == size && hash == (string?)content["sha256"])
            {
                OtherOrders.Add(path, size, content, hash, ForAnyReader(open), samples, Stopwatch.GetElapsedTime(start), hasEnd: true);
            }
        });
    }

    // Apart from Content, whose lambdas hold the first reader.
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
            OpenError = TooMuch();
        }
        catch (Exception e)
        {
            reader = default;
            var tooMuch = TooMuch(e);
            OpenError = tooMuch ?? Text(e);
            if (tooMuch is null)
            {
                return false;
            }
        }

        IsOpen = OpenError is null;
        if (!IsOpen)
        {
            Report("memory", Mount, VolumePath, OpenError!);
        }

        return IsOpen;
    }

    /// <summary>Opens the volume anew. Null: it did not open the first time.</summary>
    internal Func<object>? OpenAgain { get; set; }

    internal void Report(string kind, string operation, string path, string what) => Events.Add(new(kind, operation, path, what));

    internal static string Text(Exception e) => $"{e.GetType().Name}: {e.Message}";

    private List<ExpectedObject> ExpectedObjects(ICorpusFormat format, Fixture fixture)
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

        void See(JsonObject line)
        {
            if (format.CanSee(line))
            {
                _seen.Add(Judge.PathOf(line));
            }
        }

        var objects = new List<ExpectedObject>();
        var others = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in fixture.Listing().Skip(1))
        {
            if (line.ContainsKey("range"))
            {
                foreach (var range in DiskRange.Of(line).Where(range => range.Hash is not null))
                {
                    _seen.Add(range.Path);
                    objects.Add(new(range.Path, null, range.Length, new() { ["sha256"] = range.Hash }, null));
                }
            }
            else if (format.MayGive(line))
            {
                See(line);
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
                    See(whole);
                    objects.Add(ObjectOf(path, line));
                }
            }
        }

        return objects;
    }

    // A damaged table can say a size beyond a long, and no reader has a hint of it.
    private static long? SizeOf(JsonNode? size) => size is JsonValue value && value.TryGetValue(out long bytes) ? bytes : null;

    internal static string FolderOf(string path) => path[..(path.LastIndexOf('/') + 1)];

    /// <summary>The reading begins, on the thread that does it.</summary>
    internal void Start(ReadingNow? now)
    {
        _now = now;
        _allocated = GC.GetAllocatedBytesForCurrentThread();
        _processor = ProcessorTime.OfThisThread();
        _usedAtStart = _processor?.Now ?? default;
        Progress();
        Volatile.Write(ref _start, Environment.TickCount64);
        _clock.Start();
    }

    /// <summary>What the reader gave, for <see cref="Judge" />.</summary>
    internal Answer ToAnswer() => new(IsOpen, OpenError, Lines, Events, LeftOut) { GoneThrough = GoneThrough };

    /// <summary>Reports a reader that took longer than the limit of a broken disk. It is the case's failure: at its first object, or at the volume.</summary>
    internal void CheckTime(Fixture fixture)
    {
        var (took, used) = (Measures.Took, Measures.Used);
        if (fixture.Limit is { } limit && ReaderLimits.IsOver(limit.Time + ReaderLimits.TimeFor(fixture.ListingBytes), used, took))
        {
            if (!Alone.IsAlone)
            {
                throw new AgainException();
            }

            Report(Judge.Limit, "read", fixture.Cases.SelectMany(known => known.Paths).FirstOrDefault() ?? VolumePath,
                string.Create(CultureInfo.InvariantCulture, $"took {used.TotalSeconds:0.0} s of processor time and {took.TotalSeconds:0.0} s by the clock, and the disk's limit is {limit.Time.TotalSeconds:0.0} s"));
        }
    }

    /// <summary>Does work of the test itself on the reader's thread. Neither its time nor its memory counts for the reader.</summary>
    private T Aside<T>(Func<T> work)
    {
        var (runs, before, used) = (_clock.IsRunning, GC.GetAllocatedBytesForCurrentThread(), _processor?.Now);
        _clock.Stop();
        var result = work();
        _allocated += GC.GetAllocatedBytesForCurrentThread() - before;
        GotOn();
        if (runs)
        {
            _usedAside += _processor?.Now - used ?? default;
            _clock.Start();
        }

        return result;
    }

    /// <summary>The reading has ended.</summary>
    internal void End()
    {
        _clock.Stop();
        _used = _processor?.Now - _usedAtStart - _usedAside;
    }

    /// <summary>Nobody waits for the reader any more. If it ever gets on, it ends at the next operation.</summary>
    /// <returns>False when it has ended meanwhile.</returns>
    internal bool Abandon() => Interlocked.CompareExchange(ref _end, Abandoned, 0) == 0;

    /// <summary>The thread of the reader ends.</summary>
    /// <returns>False when nobody waits for it any more.</returns>
    internal bool Finish() => Interlocked.CompareExchange(ref _end, Finished, 0) == 0;

    internal void Begin(string operation, string path)
    {
        Progress();
        if (Volatile.Read(ref _end) == Abandoned)
        {
            throw new TookTooLongException("nobody waits for it any more");
        }

        _most = 0;
        Place = $"{operation} {path}";
        _now?.Is(operation, path);
    }

    /// <summary>Tells that the reader got on. Called on its own thread alone.</summary>
    internal void Progress()
    {
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        _most = Math.Max(_most, allocated - _allocated);
        _mostAllocated = Math.Max(_most, _mostAllocated);
        _allocated = allocated;
        GotOn();
    }

    private void GotOn()
    {
        Volatile.Write(ref _progress, Environment.TickCount64);
        Volatile.Write(ref _steps, _steps + 1);
    }

    /// <summary>
    /// What to say where the operation allocated more at once than the disk allows, else null. Several disks are read at the same time, so the memory
    /// of the process says nothing of one. What the thread of a reader allocates is its own, and a count of it does not fall when memory is freed:
    /// it is taken between two signs that the reader gets on, where reading a file takes little and a buffer with a length from a broken disk much.
    /// </summary>
    internal string? TooMuch()
    {
        Progress();
        return _most > _memory ? string.Create(CultureInfo.InvariantCulture, $"it allocated {_most >> 20} MiB at once, and the limit is {_memory >> 20} MiB") : null;
    }

    /// <summary>What to say where the operation threw for want of memory, also when it was the process that had no more, or null.</summary>
    internal string? TooMuch(Exception e)
    {
        if (TooMuch() is { } tooMuch)
        {
            return tooMuch;
        }

        if (!Alone.IsNoMemory(e))
        {
            return null;
        }

        RanOut = true;
        return Text(e);
    }

    /// <summary>Called when the reader reads the disk. Ends one that has allocated too much already, and one that nobody waits for.</summary>
    internal void Check()
    {
        if (Volatile.Read(ref _end) == Abandoned)
        {
            throw new TookTooLongException("nobody waits for it any more");
        }

        if (GC.GetAllocatedBytesForCurrentThread() - _allocated > _memory && _clock.IsRunning)
        {
            throw new OutOfMemoryException("the reader allocates too much");
        }
    }

    /// <summary>Whether the reader's API gives the object. If not it may still give it, and that counts neither way.</summary>
    internal bool IsSeen(string path) => !_expectedByPath.Value.Contains(path) || _seen.Contains(path);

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
        size = Math.Min(size, _expectedByPath.Value[path].Max(e => e.Size) ?? size);

        // The answers for one object can have different holes, and each hash is compared with the answer of the same holes.
        var hashes = new JsonArray();
        var isKnown = false;

        foreach (var sameHoles in contents.GroupBy(content => content["holes"]?.ToJsonString() ?? "[]"))
        {
            // Two answers with the same holes can leave different ranges undefined. The hash of the one that is right stands for both.
            var found = sameHoles.Select(content =>
            {
                var samples = OtherOrders.SamplesOf(path, size, content);
                var start = Stopwatch.GetTimestamp();
                var hash = HashOf(stream, size, content, samples);
                return (Content: content, Hash: hash, Samples: samples, Time: Stopwatch.GetElapsedTime(start));
            }).ToList();
            var right = found.Find(f => f.Hash == (string?)f.Content["sha256"]);
            var (first, hash, taken, time) = right.Content is not null ? right : found[0];
            if (IsForOtherOrders && right.Content is not null && !isKnown)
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

    /// <summary>The contents that the answers give the object, one for each set of holes and undefined ranges.</summary>
    private List<JsonObject> ContentsOf(JsonObject line, long size)
    {
        // Where names cannot be compared the object is none of the listing's by name: then it can be any of its folder with the same size.
        var path = Judge.PathOf(line);
        var objects = _expectedByPath.Value.Contains(path)
            ? _expectedByPath.Value[path]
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
                var read = stream.Read(_buffer, 0, (int)Math.Min(_buffer.Length, end - at));
                Progress();
                if (read <= 0)
                {
                    return EndsEarly;
                }

                digest.AppendData(_buffer, 0, read);
                samples?.Take(at, _buffer.AsSpan(0, read));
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
            var sample = _buffer.AsSpan(0, (int)(to - from));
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

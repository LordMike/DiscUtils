using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace CorpusTests;

/// <summary>
/// Reads the files again whose content was right from front to back: backwards, shuffled, and two in turns. The bytes are put back in their
/// places and hashed by the same rules, so a difference is one of the order alone.
/// </summary>
/// <param name="into">What the reader gave.</param>
internal sealed class OtherOrders(Observation into)
{
    /// <summary>The operation of all that is found here.</summary>
    internal const string Operation = "reread";

    /// <summary>The kind of an event where the content differs in another order.</summary>
    internal const string Order = "order";

    /// <summary>The kind of an event where a read at the end gives something or fails.</summary>
    internal const string End = "end";

    /// <summary>The kind of an event where a read that begins after the end gives something or fails. A <see cref="Gap" /> can name it.</summary>
    internal const string PastEnd = "past-end";

    /// <summary>The kind of an event where the other orders took far longer. It is told and not judged: it depends on the machine.</summary>
    internal const string Slow = "slow";

    /// <summary>The largest file that is read whole. It holds several of the largest compression units. Of a larger one only <see cref="Samples" /> are read.</summary>
    internal const int WholeLimit = 8 << 20;

    /// <summary>The kind of an event where the time was up. The files that are left are not judged.</summary>
    internal const string TimeUp = "time-up";

    /// <summary>The kind of an event where the volume did not open again.</summary>
    internal const string Open = "open";

    /// <summary>How long it may take where the disk has no limit of its own.</summary>
    private static readonly TimeSpan DefaultTime = TimeSpan.FromSeconds(30);

    /// <summary>How many files with the same content are read again: a folder can have a great many.</summary>
    private const int Alike = 100;

    /// <summary>About this many files of a folder are read again at most, spread evenly: the choice is the same in each run, and not the clock's.</summary>
    private const int Most = 5000;

    /// <summary>A pattern has at most this many pieces, unless the largest blocks are too small for that.</summary>
    private const int Pieces = 256;

    private const int SlowFactor = 10;

    private static readonly TimeSpan SlowAtLeast = TimeSpan.FromSeconds(2);

    private static readonly int[] EvenBlocks = [64, 512, 4096, 65536];

    // These lie across the borders of sectors, clusters and compression units.
    private static readonly int[] OddBlocks = [61, 509, 4097, 65521];

    /// <summary>How much is read at a time of files that are parts of one stream.</summary>
    private const int SpanBlock = 65521;

    private readonly List<Known> _files = [];
    private readonly Dictionary<string, int> _alike = new(StringComparer.Ordinal);
    private readonly Stopwatch _clock = new();
    private object _reader = "";
    private TimeSpan _time;
    private readonly Dictionary<string, int> _asked = new(StringComparer.Ordinal);
    private Dictionary<string, int>? _inFolder;

    /// <summary>A file that was right from front to back.</summary>
    private sealed record Known(string Path, long Size, JsonObject Content, string Hash, Func<object, Stream> Open, Samples? Samples, TimeSpan Front, bool HasEnd);

    /// <summary>A stream that the files are parts of, and where each begins in it.</summary>
    internal sealed record PartsOf(Func<object, Stream> Open, IReadOnlyDictionary<string, long> Offsets);

    /// <summary>Set where the files are the ranges of a disk. They are then read across their borders too.</summary>
    internal PartsOf? Places { get; set; }

    /// <summary>The files that were read again.</summary>
    internal HashSet<string> Judged { get; } = new(StringComparer.Ordinal);

    /// <summary>What differed, and what is only told.</summary>
    internal List<ReadEvent> Events { get; } = [];

    /// <summary>How long the other orders may take on a disk.</summary>
    public static TimeSpan TimeOf(Fixture fixture) => fixture.Limit?.Time ?? DefaultTime;


    /// <summary>The samples to take while a file is read from front to back, or null for one that is read whole again.</summary>
    public static Samples? SamplesOf(string path, long size, JsonObject content) => size > WholeLimit ? new(path, size, content) : null;

    /// <summary>What came of it, without the kinds that are a gap.</summary>
    public PathResult ResultOf(IReadOnlyList<Gap> gaps)
    {
        if (!into.IsOpen)
        {
            return PathResult.Nothing($"the reader did not open it: {into.OpenError}");
        }

        var events = Events.Where(e => !gaps.Any(gap => gap.Field == e.Kind && (gap.Path is null || gap.Path == e.Path))).ToList();
        var faults = events.Where(e => e.Kind is not (Slow or TimeUp)).GroupBy(e => e.Path, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => string.Join(',', g.Select(e => e.Kind).Distinct().Order(StringComparer.Ordinal)), StringComparer.Ordinal);
        var end = events.FirstOrDefault(e => e.Kind == TimeUp);
        var why = end is not null ? $"at {end.Path} {end.What}"
            : Judged.Count == 0 && faults.Count == 0 ? "no file is right from front to back"
            : null;
        return new(why, Judged, faults, end is null, events) { Title = "other orders than front to back" };
    }

    /// <summary>Adds a file whose content was right.</summary>
    /// <param name="path">Its path.</param>
    /// <param name="size">The size in the listing.</param>
    /// <param name="content">The content in the listing.</param>
    /// <param name="hash">The hash that it has to have.</param>
    /// <param name="open">Opens it.</param>
    /// <param name="samples">What was taken of a large file.</param>
    /// <param name="front">How long the reading from front to back took.</param>
    /// <param name="hasEnd">Whether the reader has the same size. If not, that is told already, and its end is another one.</param>
    public void Add(string path, long size, JsonObject content, string hash, Func<object, Stream> open, Samples? samples, TimeSpan front, bool hasEnd)
    {
        if (!into.IsSeen(path))
        {
            return;
        }

        _alike[hash] = _alike.GetValueOrDefault(hash) + 1;
        samples?.Seal();
        _files.Add(new(path, size, content, hash, open, samples, front, hasEnd));
    }

    /// <summary>Whether the next file of a folder is to be read, of which the listing has this content: not all are, where there are a great many.</summary>
    public bool Wants(string path, JsonObject? content)
    {
        _inFolder ??= into.Expected.Where(e => e.Content is not null).CountBy(e => Observation.FolderOf(e.Path)).ToDictionary(StringComparer.Ordinal);
        if (_alike.GetValueOrDefault((string?)content?["sha256"] ?? "") == Alike)
        {
            return false;
        }

        var folder = Observation.FolderOf(path);
        var asked = _asked[folder] = _asked.GetValueOrDefault(folder) + 1;
        return (asked - 1) % (1 + _inFolder.GetValueOrDefault(folder) / Most) == 0;
    }

    /// <summary>
    /// Opens the volume anew, so that nothing counts that the first reader kept, and reads all files that were right, as long as there is time.
    /// </summary>
    public void Run(TimeSpan time)
    {
        if (into.OpenAgain is not { } open)
        {
            return;
        }

        into.Begin(Operation, Observation.VolumePath);
        try
        {
            _reader = open();
        }
        catch (Exception e)
        {
            Report(into.TooMuch(e) is null ? Open : "memory", Observation.VolumePath, Observation.Text(e));
            return;
        }

        _time = time;
        _clock.Start();
        Known? waiting = null;
        for (var i = 0; i < _files.Count; i++)
        {
            var file = _files[i];
            try
            {
                into.Begin(Operation, file.Path);
                if (!Alone(file) || file.Samples is not null || file.Size == 0)
                {
                    IsJudged(file);
                    continue;
                }

                if (waiting is null)
                {
                    waiting = file;
                    continue;
                }

                into.Begin(Operation, $"{file.Path} in turns with {waiting.Path}");
                InTurns(waiting, file);
                IsJudged(waiting);
                IsJudged(file);
                waiting = null;
            }
            catch (TimeUpException)
            {
                Report(TimeUp, file.Path, string.Create(CultureInfo.InvariantCulture,
                    $"the time was up after {_clock.Elapsed.TotalSeconds:0.0} s, with {_files.Count - i} of {_files.Count} files left; front to back this one took {file.Front.TotalSeconds:0.0} s"));
                return;
            }
        }

        if (waiting is not null)
        {
            IsJudged(waiting);
        }

        if (Places is not null)
        {
            try
            {
                AcrossBorders(Places);
            }
            catch (TimeUpException)
            {
                Report(TimeUp, Observation.VolumePath, string.Create(CultureInfo.InvariantCulture, $"the time was up after {_clock.Elapsed.TotalSeconds:0.0} s, while ranges were read across their borders"));
            }
        }
    }

    /// <summary>
    /// Reads neighbours that were right as one piece of their stream, in shuffled blocks that do not heed where one ends, and then each by its
    /// own hash. Where there are more than go into one piece, the last of it is the first of the next.
    /// </summary>
    private void AcrossBorders(PartsOf parts)
    {
        var files = _files.Where(file => file.Samples is null).OrderBy(file => parts.Offsets[file.Path]).ToList();
        for (var first = 0; first < files.Count - 1;)
        {
            var start = parts.Offsets[files[first].Path];
            var end = start + files[first].Size;
            var last = first;
            while (last + 1 < files.Count && parts.Offsets[files[last + 1].Path] == end && end - start + files[last + 1].Size <= 2 * WholeLimit)
            {
                end += files[++last].Size;
            }

            if (last == first)
            {
                first++;
                continue;
            }

            var group = files[first..(last + 1)];
            into.Begin(Operation, $"{group[0].Path} and {group.Count - 1} ranges behind it");
            var whole = new byte[end - start];
            var pieces = new List<Piece>();
            for (var at = start; at < end; at += SpanBlock)
            {
                pieces.Add(new(at, Math.Min(SpanBlock, end - at), true));
            }

            var order = pieces.ToArray();
            RandomOf(group[0].Path).Shuffle(order);
            var pattern = string.Create(CultureInfo.InvariantCulture, $"across the borders of {group.Count} ranges");
            if (Try(group[0], Order, pattern, () =>
            {
                using var stream = parts.Open(_reader);
                foreach (var piece in order)
                {
                    Fill(stream, piece, whole, start);
                }

                return null;
            }))
            {
                foreach (var file in group)
                {
                    var own = whole.AsMemory((int)(parts.Offsets[file.Path] - start), (int)file.Size).ToArray();
                    Try(file, Order, pattern, () => Compare(file, own));
                }
            }

            first = last;
        }
    }

    private void IsJudged(Known file) => Judged.Add(file.Path);

    private void Report(string kind, string path, string what) => Events.Add(new(kind, Operation, path, what));

    /// <summary>Reads one file backwards on a new stream, then shuffled on the same one, then at its end.</summary>
    private bool Alone(Known file)
    {
        var start = _clock.Elapsed;
        var isRight = true;
        Stream? stream = null;
        try
        {
            isRight = Try(file, Order, "opened again", () =>
            {
                stream = file.Open(_reader);
                return null;
            });
            if (stream is null)
            {
                return false;
            }

            if (file.Size > 0)
            {
                isRight &= Try(file, Order, "backwards", () => Read(file, stream, Backwards(file)));
                isRight &= Try(file, Order, "shuffled", () => Read(file, stream, Shuffled(file)));
            }

            if (file.HasEnd)
            {
                isRight &= Try(file, End, "at the end", () => ReadAt(file, stream, file.Size));
                if (file.Size < long.MaxValue)
                {
                    // That it fails there says nothing of the file in turns with another.
                    Try(file, PastEnd, "after the end", () => ReadAt(file, stream, file.Size + 1));
                }
            }
        }
        finally
        {
            isRight &= Close(file, stream, "closed");
        }

        var took = _clock.Elapsed - start;
        if (took > SlowAtLeast && took > SlowFactor * file.Front)
        {
            Report(Slow, file.Path, string.Create(CultureInfo.InvariantCulture,
                $"other orders took {took.TotalSeconds:0.0} s, and front to back {file.Front.TotalSeconds:0.0} s"));
        }

        return isRight;
    }

    // Each was right alone, so what differs is because of the other.
    private void InTurns(Known a, Known b)
    {
        Turn[] turns = [new(a, Shuffled(a), $"in turns with {b.Path}"), new(b, Backwards(b), $"in turns with {a.Path}")];
        try
        {
            foreach (var turn in turns)
            {
                turn.Goes = Try(turn.File, Order, turn.Pattern, () =>
                {
                    turn.Whole = new byte[turn.File.Size];
                    turn.Stream = turn.File.Open(_reader);
                    return null;
                });
            }

            for (var i = 0; i < turns.Max(turn => turn.Pieces.Count); i++)
            {
                foreach (var turn in turns.Where(turn => turn.Goes && i < turn.Pieces.Count))
                {
                    turn.Goes = Try(turn.File, Order, turn.Pattern, () =>
                    {
                        Fill(turn.Stream!, turn.Pieces[i], turn.Whole);
                        return null;
                    });
                }
            }
        }
        finally
        {
            foreach (var turn in turns)
            {
                turn.Goes &= Close(turn.File, turn.Stream, $"{turn.Pattern}, closed");
            }
        }

        foreach (var turn in turns.Where(turn => turn.Goes))
        {
            Try(turn.File, Order, turn.Pattern, () => Compare(turn.File, turn.Whole));
        }
    }

    private sealed class Turn(Known file, List<Piece> pieces, string pattern)
    {
        public Known File => file;

        public List<Piece> Pieces => pieces;

        public string Pattern => pattern;

        public Stream? Stream { get; set; }

        public byte[] Whole { get; set; } = [];

        /// <summary>Whether nothing failed so far.</summary>
        public bool Goes { get; set; }
    }

    // It can throw too, and that is of this file alone.
    private bool Close(Known file, Stream? stream, string pattern) => Try(file, Order, pattern, () =>
    {
        stream?.Dispose();
        return null;
    });

    /// <summary>Runs one pattern, and reports what differs or what the reader throws.</summary>
    private bool Try(Known file, string kind, string pattern, Func<string?> read)
    {
        string? what;
        try
        {
            what = read();
            if (into.TooMuch() is { } tooMuch)
            {
                (kind, what) = ("memory", tooMuch);
            }
        }
        catch (Exception e) when (CorpusTests.Alone.IsNoMemory(e))
        {
            (kind, what) = ("memory", into.TooMuch(e));
        }
        catch (Exception e) when (e is not TimeUpException)
        {
            what = Observation.Text(e);
        }

        into.Progress();
        if (what is not null)
        {
            Report(kind, file.Path, $"{pattern}: {what}");
        }

        return what is null;
    }

    private string? Read(Known file, Stream stream, List<Piece> pieces)
    {
        if (file.Samples is { } samples)
        {
            if (Differing(samples, stream, pieces) is not { } what)
            {
                return null;
            }

            // As in Compare: the reader can be wrong in every order by now.
            using var again = file.Open(_reader);
            return Differing(samples, again, samples.Pieces) is null ? what : what + "; from front to back too";
        }

        var whole = new byte[file.Size];
        foreach (var piece in pieces)
        {
            Fill(stream, piece, whole);
        }

        return Compare(file, whole);
    }

    private string? Differing(Samples samples, Stream stream, List<Piece> pieces)
    {
        var buffer = new byte[Samples.Block];
        foreach (var piece in pieces)
        {
            var part = buffer.AsSpan(0, (int)piece.Length);
            Fill(stream, piece, buffer, piece.Offset);
            if (!samples.IsRight(piece, part))
            {
                return string.Create(CultureInfo.InvariantCulture, $"the {piece.Length} bytes at {piece.Offset} differ, and begin with {Start(part)}");
            }
        }

        return null;
    }

    private void Fill(Stream stream, Piece piece, byte[] buffer, long bufferAt = 0)
    {
        // Both ways to move are used.
        if (piece.Seeks)
        {
            stream.Seek(piece.Offset, SeekOrigin.Begin);
        }
        else
        {
            stream.Position = piece.Offset;
        }

        for (var at = piece.Offset; at < piece.End;)
        {
            var read = stream.Read(buffer, (int)(at - bufferAt), (int)(piece.End - at));
            into.Progress();
            if (read <= 0)
            {
                throw new EndOfStreamException(string.Create(CultureInfo.InvariantCulture, $"the content ends at {at}"));
            }

            at += read;
            if (_clock.Elapsed > _time)
            {
                throw new TimeUpException();
            }
        }
    }

    /// <summary>What differs, or null. The hash is the one of the reading from front to back, with its rules for holes and undefined ranges.</summary>
    private string? Compare(Known file, byte[] whole)
    {
        var hash = into.HashOf(new MemoryStream(whole), file.Size, file.Content);
        if (hash == file.Hash)
        {
            return null;
        }

        var front = new byte[file.Size];
        using (var stream = file.Open(_reader))
        {
            foreach (var piece in Blocks(file, EvenBlocks, seeks: false))
            {
                Fill(stream, piece, front);
            }
        }

        if (into.HashOf(new MemoryStream(front), file.Size, file.Content) != file.Hash)
        {
            return "the content differs, and now from front to back too";
        }

        var first = front.AsSpan().CommonPrefixLength(whole);
        var count = front.Zip(whole).Count(pair => pair.First != pair.Second);
        return string.Create(CultureInfo.InvariantCulture,
            $"{count} of {file.Size} bytes differ, the first at {first}: {Start(whole.AsSpan(first))}, and has to be {Start(front.AsSpan(first))}");
    }

    private static string? ReadAt(Known file, Stream stream, long at)
    {
        var buffer = new byte[16];
        stream.Position = at;
        return stream.Read(buffer, 0, buffer.Length) is not 0 and var read
            ? string.Create(CultureInfo.InvariantCulture, $"a read at {at} of {file.Size} bytes gives {read}")
            : null;
    }

    private static string Start(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(bytes[..Math.Min(8, bytes.Length)]);

    private static List<Piece> Backwards(Known file)
    {
        var pieces = file.Samples?.Pieces.ToList() ?? Blocks(file, EvenBlocks, seeks: false);
        pieces.Reverse();
        return pieces;
    }

    private static List<Piece> Shuffled(Known file)
    {
        var pieces = file.Samples is { } samples ? [.. samples.Pieces.Select(piece => piece with { Seeks = true })] : Blocks(file, OddBlocks, seeks: true);
        var order = pieces.ToArray();
        RandomOf(file.Path).Shuffle(order);
        return [.. order];
    }

    /// <summary>The whole file in blocks of the smallest size that does not make too many, without what was not read from front to back.</summary>
    private static List<Piece> Blocks(Known file, int[] sizes, bool seeks)
    {
        var block = sizes.FirstOrDefault(size => file.Size <= (long)size * Pieces, sizes[^1]);
        var pieces = new List<Piece>();
        for (long at = 0; at < file.Size; at += block)
        {
            pieces.Add(new(at, Math.Min(block, file.Size - at), seeks));
        }

        return AsRead(pieces, file.Content, file.Size);
    }

    /// <summary>The pieces without what the reading from front to back left out: a fault there is none of the order. They are in the order of the file.</summary>
    private static List<Piece> AsRead(List<Piece> pieces, JsonObject content, long size)
    {
        var leftOut = Observation.NotRead(content, size).Order().ToList();
        var read = new List<Piece>();
        var next = 0;
        foreach (var piece in pieces)
        {
            var at = piece.Offset;
            while (next < leftOut.Count && EndOf(leftOut[next]) <= at)
            {
                next++;
            }

            for (var i = next; i < leftOut.Count && leftOut[i].Offset < piece.End; i++)
            {
                if (at < leftOut[i].Offset)
                {
                    read.Add(piece with { Offset = at, Length = leftOut[i].Offset - at });
                }

                at = Math.Max(at, EndOf(leftOut[i]));
            }

            if (at < piece.End)
            {
                read.Add(piece with { Offset = at, Length = piece.End - at });
            }
        }

        return read;

        static long EndOf((long Offset, long Length) range) => range.Offset > long.MaxValue - range.Length ? long.MaxValue : range.Offset + range.Length;
    }

    // The same for a path in every run: string.GetHashCode is not.
    private static Random RandomOf(string path) => new(path.Aggregate(17, (hash, c) => unchecked(hash * 31 + c)));

    /// <summary>A part of a file.</summary>
    /// <param name="Offset">Where it begins.</param>
    /// <param name="Length">Its length.</param>
    /// <param name="Seeks">Whether it is gone to with Seek, and not with Position.</param>
    internal readonly record struct Piece(long Offset, long Length, bool Seeks)
    {
        public long End => Offset + Length;
    }

    private sealed class TimeUpException : Exception;

    /// <summary>
    /// Pieces of a file too large to read whole again: at its start and end, around the edges of its holes, and some anywhere in its data. The
    /// reading from front to back gives what is in them. It leaves the holes out, which are zero.
    /// </summary>
    internal sealed class Samples
    {
        internal const int Block = 4097;

        private const int EdgesTaken = 32;

        private const int InData = 32;

        private readonly byte[][] _hashes;
        private byte[][]? _data;

        public Samples(string path, long size, JsonObject content)
        {
            var holes = Observation.HolesOf(content).Where(hole => hole.Offset < size)
                .Select(hole => (hole.Offset, End: hole.Length > size - hole.Offset ? size : hole.Offset + hole.Length)).Order().ToList();
            var edges = holes.SelectMany(hole => new[] { hole.Offset, hole.End }).Distinct().ToList();
            var places = edges.Count <= EdgesTaken ? edges : [.. Enumerable.Range(0, EdgesTaken).Select(i => edges[(int)((long)i * (edges.Count - 1) / (EdgesTaken - 1))])];
            places.AddRange([0, size]);
            var random = RandomOf(path);
            var data = size - holes.Sum(hole => hole.End - hole.Offset);
            for (var i = 0; i < InData && data > 0; i++)
            {
                var at = random.NextInt64(data);
                foreach (var hole in holes.TakeWhile(hole => hole.Offset <= at))
                {
                    at += hole.End - hole.Offset;
                }

                places.Add(at);
            }

            var pieces = new List<Piece>();
            foreach (var place in places.Order())
            {
                var start = Math.Max(place - Block / 2, pieces.Count > 0 ? pieces[^1].End : 0);
                var end = place > size - (Block - Block / 2) ? size : place + (Block - Block / 2);
                if (start < end)
                {
                    pieces.Add(new(start, end - start, false));
                }
            }

            Pieces = AsRead(pieces, content, size);
            _data = [.. Pieces.Select(piece => new byte[piece.Length])];
            _hashes = new byte[Pieces.Count][];
        }

        /// <summary>In the order of the file.</summary>
        public List<Piece> Pieces { get; }

        /// <summary>Keeps what the reading from front to back gave at an offset.</summary>
        public void Take(long at, ReadOnlySpan<byte> read)
        {
            for (var i = 0; i < Pieces.Count; i++)
            {
                var start = Math.Max(at, Pieces[i].Offset);
                var end = Math.Min(at + read.Length, Pieces[i].End);
                if (start < end)
                {
                    read[(int)(start - at)..(int)(end - at)].CopyTo(_data![i].AsSpan((int)(start - Pieces[i].Offset)));
                }
            }
        }

        /// <summary>Lets the bytes go, and keeps their hashes: a volume can have many large files.</summary>
        public void Seal()
        {
            for (var i = 0; i < Pieces.Count; i++)
            {
                _hashes[i] = SHA256.HashData(_data![i]);
            }

            _data = null;
        }

        public bool IsRight(Piece piece, ReadOnlySpan<byte> read) =>
            SHA256.HashData(read).AsSpan().SequenceEqual(_hashes[Pieces.FindIndex(known => known.Offset == piece.Offset)]);
    }
}

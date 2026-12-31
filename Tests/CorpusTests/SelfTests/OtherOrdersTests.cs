using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace CorpusTests.SelfTests;

/// <summary>Files that are right from front to back, read in other orders.</summary>
public sealed class OtherOrdersTests : IDisposable
{
    private const int Large = OtherOrders.WholeLimit + 12_345;

    private static readonly TimeSpan Time = TimeSpan.FromSeconds(30);

    private readonly TemporarySet _made = new();
    private string _written = "";

    public void Dispose() => _made.Dispose();

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(5_000)]
    [InlineData(300_000)]
    [InlineData(Large)]
    public void ARightReaderIsRight(int size) => Assert.Empty(Events(Bytes(size), data => new MemoryStream(data)));

    [Theory]
    [InlineData(5_000)]
    [InlineData(300_000)]
    [InlineData(Large)]
    public void ASeekThatIsIgnoredIsFound(int size) =>
        Assert.Equal(["order backwards", "order shuffled", "end at the end", "past-end after the end"], Events(Bytes(size), data => new SeekIgnoringStream(data)).Select(Kind));

    [Theory]
    [InlineData(300_000)]
    [InlineData(Large)]
    public void AStaleBufferIsFound(int size)
    {
        var events = Events(Bytes(size), data => new StaleStream(data));
        Assert.Equal(["order backwards", "order shuffled"], events.Select(Kind));
        Assert.Contains("differ", events[0].What, StringComparison.Ordinal);
    }

    [Fact]
    public void ABufferThatTwoFilesShareIsFound()
    {
        var shared = new SharedBuffer();
        var events = Run([("/a", Bytes(300_000), ""), ("/b", Bytes(200_000, 2), "")], (_, data) => new SharingStream(data, shared));
        Assert.All(events, e => Assert.Contains("in turns with", e.What, StringComparison.Ordinal));
        Assert.NotEmpty(events);
    }

    [Fact]
    public void WhatFailsInTurnsIsToldOfItsOwnFile()
    {
        var opened = 0;
        var events = Run([("/a", Bytes(5_000), ""), ("/b", Bytes(5_000, 2), "")],
            (path, data) => path == "/a" && ++opened == 3 ? throw new IOException("too many") : new MemoryStream(data));
        Assert.Equal(["/a in turns with /b: IOException: too many"], events.Select(e => $"{e.Path} {e.What}"));
    }

    [Fact]
    public void AReadAfterTheEndIsFound()
    {
        Assert.Equal(["end at the end: a read at 100 of 100 bytes gives 16", "past-end after the end: a read at 101 of 100 bytes gives 16"],
            Events(Bytes(100), data => new PaddedStream(data)).Select(e => $"{e.Kind} {e.What}"));
    }

    [Theory]
    [InlineData(5_000)]
    [InlineData(Large)]
    public void WhatIsUndefinedIsNotReadAgain(int size) =>
        Assert.Empty(Events(Bytes(size), data => new ThrowingStream(data, 100, 50), "'ranges':[{'offset':100,'length':50,'kind':'undefined'}]", without: (100, 50)));

    [Fact]
    public void AFileThatIsWrongFromFrontToBackIsNotReadAgain()
    {
        var opened = 0;
        var fixture = _made.Add("a", "{'open':'ok','cases':[]}", [TemporarySet.Volume, "{'path':'/a','type':'file','size':3,'content':{'sha256':'?','holes':[]}}"]);
        var (into, output) = Observe(fixture);
        var line = into.Add("/a");
        line["size"] = 3L;
        into.Content(line, "", _ =>
        {
            opened++;
            return new MemoryStream([1, 2, 3]);
        });
        into.OtherOrders.Run("", Time);

        Assert.Equal(1, opened);
        Assert.Empty(EventsOf(output));
    }

    [Fact]
    public void TheEdgesOfHolesInALargeFileAreReadAndItsMiddleIsNot()
    {
        const long size = 1L << 40;
        const long hole = 1L << 20;
        var stream = new SparseStream(size, hole);
        var fixture = _made.Add("a", "{'open':'ok','cases':[]}",
            [TemporarySet.Volume, $"{{'path':'/a','type':'file','size':{size},'content':{{'sha256':'{Sha(SparseStream.Data(hole))}','holes':[[{hole},{size - hole}]]}}}}"]);
        var (into, output) = Observe(fixture);
        var line = into.Add("/a");
        line["size"] = size;
        into.Content(line, "", _ => stream);
        stream.Wrong = true;
        into.OtherOrders.Run("", Time);

        // Now the hole begins too late.
        Assert.Equal(["order backwards", "order shuffled"], EventsOf(output).Select(Kind));
        Assert.True(stream.BytesRead < 8 * hole);
    }

    [Fact]
    public void WhenTheTimeIsUpItIsToldAndNotJudged()
    {
        var found = Assert.Single(Events(Bytes(5_000), data => new MemoryStream(data), time: TimeSpan.FromTicks(-1)));
        Assert.Equal("time-up", found.Kind);
        Assert.Contains("1 of 1 files left", found.What, StringComparison.Ordinal);
    }

    [Fact]
    public void WhatWasNotReadFromFrontToBackIsNotReadAgain()
    {
        const int hole = 400_000;
        byte[] data = [1, .. new byte[hole], 2];
        foreach (var size in new[] { data.Length, Large })
        {
            var all = new byte[size];
            data.CopyTo(all, 0);
            all.AsSpan(data.Length).Fill(3);
            Assert.Empty(Events(all, bytes => new ThrowingStream(bytes, hole / 2, 10), without: (1, hole), holes: $"[[1,{hole}]]"));
            Assert.Contains("= \"/a\"", _written, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AStreamThatDoesNotCloseIsOfItsFileAlone()
    {
        var opened = 0;
        var events = Run([("/a", Bytes(100), ""), ("/b", Bytes(100, 2), "")], (path, data) => path == "/a" && ++opened == 2 ? new NotClosingStream(data) : new MemoryStream(data));
        Assert.Equal(["order /a closed: IOException: it does not close"], events.Select(e => $"{e.Kind} {e.Path} {e.What}"));
    }

    [Theory]
    [InlineData("hang-again", new[] { "/b" }, new[] { "/a", "/c" })]
    [InlineData("differ-and-hang", new[] { "/b", "/b" }, new[] { "/a", "/c" })]
    [InlineData("hang-in-turns", new[] { "/a", "/b" }, new[] { "/c" })]
    public async Task AfterAHangTheOtherFilesAreRead(string what, string[] hung, string[] judged)
    {
        _made.Add("a", "{'open':'ok','cases':[]}",
            [TemporarySet.Volume, .. "abc".Select(c => $"{{'path':'/{c}','type':'file','size':1,'content':{{'sha256':'{Sha([(byte)c])}','holes':[]}}}}")], $"'do={what}'");
        var limits = new ReaderLimits(TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(1), 256L << 20);

        var answer = await FixtureReader.Read(new SelfTestFormat(), _made.Set(), "a", limits, CancellationToken.None);

        Assert.True(answer.IsComplete);
        Assert.Equal(1, answer.Attempts);
        Assert.Empty(answer.Events);
        var orders = answer.Stages["reread"];
        Assert.True(orders.IsWhole);
        Assert.Equal(hung, orders.Events.Select(e => e.Path).Order(StringComparer.Ordinal));
        Assert.Equal(what == "differ-and-hang" ? ["order", "hang"] : hung.Select(_ => "hang"), orders.Events.Select(e => e.Kind));
        Assert.Equal(judged, orders.Said.Select(said => HalfPairs.FromJson<string>(said)).Order(StringComparer.Ordinal));
        Assert.All(answer.Lines.Skip(1), line => Assert.NotNull(line["content"]));
    }

    [Fact]
    public async Task AProcessThatDoesNotGoOnIsAFailure()
    {
        _made.Add("a", "{'open':'ok','cases':[]}",
            [TemporarySet.Volume, .. "abc".Select(c => $"{{'path':'/{c}','type':'file','size':1,'content':{{'sha256':'{Sha([(byte)c])}','holes':[]}}}}")], "'do=no-second-child'");
        var limits = new ReaderLimits(TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(1), 256L << 20);

        var format = new SelfTestFormat();
        var answer = await FixtureReader.Read(format, _made.Set(), "a", limits, CancellationToken.None);
        var orders = OtherOrders.ResultOf(format.Gaps, new HashSet<string>(), true, answer);

        Assert.True(answer.IsComplete);
        Assert.Equal("no-child", orders.Faults["volume"]);
        Assert.Equal("hang", orders.Faults["/b"]);
    }

    [Theory]
    [InlineData("stage-hangs", "hang")]
    [InlineData("stage-is-late", "time-up")]
    [InlineData("stage-dies", "crash")]
    [InlineData("stage-throws", "throws")]
    [InlineData("stage-spoils-its-reader", null)]
    public async Task AStageThatFailsTouchesNoOther(string what, string? kind)
    {
        _made.Add("a", "{'open':'ok','cases':[{'id':'A','paths':['/a'],'result':'reads-as-valid','class':'DMG','limit':{'seconds':8,'memory_mb':256}}]}",
            [TemporarySet.Volume, .. "abc".Select(c => $"{{'path':'/{c}','type':'file','size':1,'content':{{'sha256':'{Sha([(byte)c])}','holes':[]}}}}")], $"'do={what}'");
        var limits = new ReaderLimits(TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(1), 256L << 20);

        var answer = await FixtureReader.Read(new SelfTestFormat(), _made.Set(), "a", limits, CancellationToken.None);

        Assert.True(answer.IsComplete);
        Assert.Empty(answer.Events);
        Assert.All(answer.Lines.Skip(1), line => Assert.NotNull(line["content"]));
        Assert.Equal(kind is null ? [] : [$"{kind} extra volume"], answer.Stages["extra"].Events.Select(e => $"{e.Kind} {e.Operation} {e.Path}"));
        Assert.Equal(kind is null, answer.Stages["extra"].IsWhole);
        Assert.Equal(["\"/a\"", "\"/b\"", "\"/c\""], answer.Stages["reread"].Said.Order(StringComparer.Ordinal));
        Assert.Empty(answer.Stages["reread"].Events);
        Assert.True(answer.Stages["reread"].IsWhole);
        Assert.True(answer.Stages["read"].PeakBytes > 0);
    }

    [Fact]
    public void TheFirstReaderIsNotHeldForLaterStages()
    {
        var fixture = _made.Add("a", "{'open':'ok','cases':[]}", [TemporarySet.Volume, $"{{'path':'/a','type':'file','size':1,'content':{{'sha256':'{Sha([1])}','holes':[]}}}}"]);
        var (into, _) = Observe(fixture);
        var held = ReadOnce(into);
        GC.Collect();
        Assert.False(held.IsAlive);
        GC.KeepAlive(into);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference ReadOnce(Observation into)
    {
        var reader = new object();
        var line = into.Add("/a");
        line["size"] = 1L;
        into.Content(line, reader, static _ => new MemoryStream([1]));
        return new(reader);
    }

    private static string Kind(ReadEvent e) => $"{e.Kind} {e.What.Split(':')[0]}";

    private List<ReadEvent> Events(byte[] data, Func<byte[], Stream> open, string more = "", (int Offset, int Length) without = default, TimeSpan? time = null, string holes = "[]") =>
        Run([("/a", data, more)], (_, bytes) => open(bytes), without, time, holes);

    private List<ReadEvent> Run((string Path, byte[] Data, string More)[] files, Func<string, byte[], Stream> open, (int Offset, int Length) without = default, TimeSpan? time = null, string holes = "[]")
    {
        var fixture = _made.Add("a", "{'open':'ok','cases':[]}", [TemporarySet.Volume, .. files.Select(file =>
        {
            byte[] hashed = [.. file.Data[..without.Offset], .. file.Data[(without.Offset + without.Length)..]];
            return $"{{'path':'{file.Path}','type':'file','size':{file.Data.Length},'content':{{'sha256':'{Sha(hashed)}','holes':{holes}{(file.More.Length > 0 ? "," : "")}{file.More}}}}}";
        })]);
        var (into, output) = Observe(fixture);
        foreach (var (path, data, _) in files)
        {
            var line = into.Add(path);
            line["size"] = (long)data.Length;
            into.Content(line, "", _ => open(path, data));
        }

        into.OtherOrders.Run("", time ?? Time);
        _written = output.ToString();
        return EventsOf(output);
    }

    private static (Observation Into, StringWriter Output) Observe(Fixture fixture)
    {
        var output = new StringWriter();
        return (new(new SelfTestFormat(), fixture, [], output), output);
    }

    private static List<ReadEvent> EventsOf(StringWriter output) =>
        [.. output.ToString().Split('\n').Where(line => line.StartsWith('!')).Select(line => HalfPairs.FromJson<ReadEvent>(line.AsSpan(2)))];

    private static byte[] Bytes(int size, int seed = 1)
    {
        var data = new byte[size];
        new Random(seed).NextBytes(data);
        return data;
    }

    private static string Sha(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    /// <summary>Goes on where it is.</summary>
    private sealed class SeekIgnoringStream(byte[] data) : MemoryStream(data)
    {
        public override long Position
        {
            get => base.Position;
            set { }
        }

        public override long Seek(long offset, SeekOrigin loc) => base.Position;

        // It begins again after the end, so that it always gives something.
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (base.Position == Length)
            {
                base.Position = 0;
            }

            return base.Read(buffer, offset, count);
        }
    }

    /// <summary>Keeps one unit, and loads another only when it goes forward.</summary>
    private sealed class StaleStream(byte[] data) : MemoryStream(data)
    {
        private const int Unit = 100_000;

        private readonly byte[] _data = data;
        private long _unit = -1;

        public override int Read(byte[] buffer, int offset, int count)
        {
            var unit = Position / Unit;
            _unit = Math.Max(_unit, unit);
            var read = (int)Math.Min(Math.Min(count, Length - Position), Unit - Position % Unit);
            for (var i = 0; i < read; i++)
            {
                buffer[offset + i] = _data[(_unit * Unit + (Position + i) % Unit) % _data.Length];
            }

            Position += Math.Max(read, 0);
            return Math.Max(read, 0);
        }
    }

    private sealed class SharedBuffer
    {
        public long Unit { get; set; } = -1;

        public byte[] Data { get; set; } = [];
    }

    /// <summary>Keeps one unit for all files of the volume, and forgets it only when a file is opened.</summary>
    private sealed class SharingStream : MemoryStream
    {
        private const int Unit = 100_000;

        private readonly byte[] _data;
        private readonly SharedBuffer _shared;

        public SharingStream(byte[] data, SharedBuffer shared) : base(data)
        {
            (_data, _shared) = (data, shared);
            _shared.Unit = -1;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (Position >= Length)
            {
                return 0;
            }

            var unit = Position / Unit;
            if (_shared.Unit != unit)
            {
                (_shared.Unit, _shared.Data) = (unit, _data[(int)(unit * Unit)..(int)Math.Min(Length, (unit + 1) * Unit)]);
            }

            var at = (int)(Position % Unit);
            var read = Math.Min(count, _shared.Data.Length - at);
            if (read <= 0)
            {
                return 0;
            }

            _shared.Data.AsSpan(at, read).CopyTo(buffer.AsSpan(offset));
            Position += read;
            return read;
        }
    }

    private sealed class NotClosingStream(byte[] data) : MemoryStream(data)
    {
        protected override void Dispose(bool disposing) => throw new IOException("it does not close");
    }

    /// <summary>Gives the rest of its last sector too.</summary>
    private sealed class PaddedStream(byte[] data) : MemoryStream(data)
    {
        public override int Read(byte[] buffer, int offset, int count) => Position >= Length ? count : base.Read(buffer, offset, count);
    }

    /// <summary>A file of ones and then a hole, without memory for it.</summary>
    private sealed class SparseStream(long size, long hole) : MemoryStream
    {
        public bool Wrong { get; set; }

        public long BytesRead { get; private set; }

        public override long Length => size;

        public override long Position { get; set; }

        public static byte[] Data(long hole)
        {
            var data = new byte[hole];
            data.AsSpan().Fill(1);
            return data;
        }

        public override long Seek(long offset, SeekOrigin loc) => Position = offset;

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = (int)Math.Clamp(size - Position, 0, count);
            for (var i = 0; i < read; i++)
            {
                buffer[offset + i] = Position + i < hole + (Wrong ? 1 : 0) ? (byte)1 : (byte)0;
            }

            Position += read;
            BytesRead += read;
            return read;
        }

        protected override void Dispose(bool disposing)
        {
        }
    }
}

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
    private IReadOnlySet<string> _judged = new HashSet<string>();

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
        var into = Observe(fixture);
        var line = into.Add("/a");
        line["size"] = 3L;
        into.Content(line, "", _ =>
        {
            opened++;
            return new MemoryStream([1, 2, 3]);
        });
        into.OtherOrders.Run(Time);

        Assert.Equal(1, opened);
        Assert.Empty(into.OtherOrders.Events);
    }

    [Fact]
    public void TheEdgesOfHolesInALargeFileAreReadAndItsMiddleIsNot()
    {
        const long size = 1L << 40;
        const long hole = 1L << 20;
        var stream = new SparseStream(size, hole);
        var fixture = _made.Add("a", "{'open':'ok','cases':[]}",
            [TemporarySet.Volume, $"{{'path':'/a','type':'file','size':{size},'content':{{'sha256':'{Sha(SparseStream.Data(hole))}','holes':[[{hole},{size - hole}]]}}}}"]);
        var into = Observe(fixture);
        var line = into.Add("/a");
        line["size"] = size;
        into.Content(line, "", _ => stream);
        stream.Wrong = true;
        into.OtherOrders.Run(Time);

        // Now the hole begins too late.
        Assert.Equal(["order backwards", "order shuffled"], into.OtherOrders.Events.Select(Kind));
        Assert.True(stream.BytesRead < 8 * hole);
    }

    /// <summary>A named stream is read again as a file is, and one that is wrong from front to back is not.</summary>
    [Fact]
    public void ANamedStreamIsReadAgain()
    {
        var into = Observe(_made.Add("a", "{'open':'ok','cases':[]}", [TemporarySet.Volume, "{'path':'/a','type':'dir'}"]));
        var data = Bytes(5_000);
        var content = TemporarySet.Json($"{{'sha256':'{Sha(data)}','holes':[]}}");
        into.Again("/a:right", data.Length, content, "", _ => new SeekIgnoringStream(data));
        into.Again("/a:wrong", data.Length, content, "", _ => new MemoryStream(Bytes(5_000, 2)));
        into.Again("/a:throws", data.Length, content, "", _ => throw new IOException("no"));
        into.OtherOrders.Run(Time);

        Assert.Equal(["/a:right"], into.OtherOrders.Judged);
        Assert.Equal(["/a:right"], into.OtherOrders.Events.Select(e => e.Path).Distinct());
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
            Assert.Contains("/a", _judged);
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
    [InlineData("hang-again", "took too long in reread /b:")]
    [InlineData("hang-in-turns", "took too long in reread /b in turns with /a:")]
    public void AHangNamesItsFile(string what, string told)
    {
        var fixture = _made.Add("a", "{'open':'ok','cases':[]}",
            [TemporarySet.Volume, .. "abc".Select(c => $"{{'path':'/{c}','type':'file','size':1,'content':{{'sha256':'{Sha([(byte)c])}','holes':[]}}}}")], $"'do={what}'");
        var format = new SelfTestFormat();

        var e = Assert.Throws<TookTooLongException>(() => FixtureReader.Read(format, fixture, [], (disks, into) =>
        {
            into.IsForOtherOrders = true;
            format.Read(fixture, disks, into);
            into.OtherOrders.Run(Time);
        }, new(TimeSpan.FromSeconds(3), TimeSpan.FromMinutes(1))));

        Assert.Contains(told, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheFirstReaderIsNotHeld()
    {
        var fixture = _made.Add("a", "{'open':'ok','cases':[]}", [TemporarySet.Volume, $"{{'path':'/a','type':'file','size':1,'content':{{'sha256':'{Sha([1])}','holes':[]}}}}"]);
        var into = Observe(fixture);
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
        var into = Observe(fixture);
        foreach (var (path, data, _) in files)
        {
            var line = into.Add(path);
            line["size"] = (long)data.Length;
            into.Content(line, "", _ => open(path, data));
        }

        into.OtherOrders.Run(time ?? Time);
        _judged = into.OtherOrders.Judged;
        return into.OtherOrders.Events;
    }

    private static Observation Observe(Fixture fixture) => new(new SelfTestFormat(), fixture, []) { OpenAgain = () => "", IsForOtherOrders = true };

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

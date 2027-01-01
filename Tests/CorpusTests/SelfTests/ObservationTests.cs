using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DiscUtils.Streams;
using Xunit;

namespace CorpusTests.SelfTests;

public sealed class ObservationTests : IDisposable
{
    private readonly TemporarySet _made = new();

    public void Dispose() => _made.Dispose();

    [Fact]
    public void WhatIsUndefinedIsNotReadAndHolesHaveToBeZero()
    {
        var disk = new ThrowingStream("abc\0\0\0\0defXXghi"u8.ToArray(), 10, 2);

        var line = Hash(disk, "{'sha256':'?','holes':[[3,4]],'ranges':[{'offset':10,'length':2,'kind':'undefined'}]}");

        Assert.Null(line["errors"]);
        Assert.Equal(Sha("abcdefghi"), (string?)line["content"]!["sha256"]);
    }

    [Fact]
    public void AByteInAHoleThatIsNotZeroIsTold()
    {
        var line = Hash(new MemoryStream("abc\0\0x\0def"u8.ToArray()), "{'sha256':'?','holes':[[3,4]]}");
        Assert.Equal("the byte at 5 in a hole is not zero", (string?)line["content"]!["sha256"]);
    }

    [Fact]
    public void ContentThatEndsEarlyIsTold()
    {
        var line = Hash(new MemoryStream("abc"u8.ToArray()), "{'sha256':'?','holes':[]}", size: 5);
        Assert.Equal("the content ends early", (string?)line["content"]!["sha256"]);
    }

    [Fact]
    public void ContentThatEndsInAHoleIsTold()
    {
        var line = Hash(new MemoryStream("abc"u8.ToArray()), "{'sha256':'?','holes':[[3,4]]}", size: 7);
        Assert.Equal("the content ends early", (string?)line["content"]!["sha256"]);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(65, true)]     // of the later holes every second one is looked at
    [InlineData(66, false)]
    [InlineData(127, true)]
    public void OfManyHolesTheLastIsLookedAtToo(int hole, bool isSeen)
    {
        const int length = 4096;
        var data = new byte[128 * 2 * length];
        for (var i = 0; i < 128; i++)
        {
            data.AsSpan(2 * i * length, length).Fill(1);
        }

        data[(2 * hole + 1) * length + 5] = 1;
        var line = Hash(new MemoryStream(data), $"{{'sha256':'?','holes':[{string.Join(',', Enumerable.Range(0, 128).Select(i => $"[{(2 * i + 1) * length},{length}]"))}]}}");
        Assert.Equal(isSeen, ((string)line["content"]!["sha256"]!).Contains("is not zero", StringComparison.Ordinal));
    }

    [Fact]
    public void AReadAcrossTheEdgeOfALaterHoleIsMade()
    {
        var content = $"{{'sha256':'?','holes':[{string.Join(',', Enumerable.Range(0, 65).Select(i => $"[{2 * i * 4096},4096]"))}]}}";
        var line = Hash(new EdgeStream(new byte[130 * 4096], 129 * 4096), content);
        Assert.StartsWith("IOException", (string?)line["errors"]!["read"], StringComparison.Ordinal);
    }

    [Fact]
    public void ASizeBeyondEveryNumberIsNoHint()
    {
        var fixture = _made.Add("a", "{'open':'ok','cases':[]}", [TemporarySet.Volume, "{'path':'/a','type':'file','size':99999999999999999999}"]);
        Assert.Null(new Observation(new SelfTestFormat(), fixture, [], new StringWriter()).Expected.Single().Size);
    }

    [Fact]
    public void EachSetOfHolesHasItsHash()
    {
        var line = Hash(new MemoryStream("\0bc"u8.ToArray()), "{'sha256':'?','holes':[]}",
            right: "{'path':'/a','field':'content','value':{'sha256':'?','holes':[[0,1]]}}");
        Assert.Equal([Sha("\0bc"), Sha("bc")], line["content"]!["by_holes"]!.AsArray().Select(h => (string)h!["sha256"]!));
    }

    [Fact]
    public void OfTwoAnswersWithTheSameHolesTheHashOfTheRightOneIsGiven()
    {
        var line = Hash(new MemoryStream("abc"u8.ToArray()), $"{{'sha256':'{Sha("xbc")}','holes':[]}}",
            right: $"{{'path':'/a','field':'content','value':{{'sha256':'{Sha("bc")}','holes':[],'ranges':[{{'offset':0,'length':1,'kind':'undefined'}}]}}}}");
        Assert.Equal(Sha("bc"), (string?)line["content"]!["sha256"]);
    }

    [Fact]
    public void AReadThatThrowsIsAnErrorOfTheObject()
    {
        var line = Hash(new ThrowingStream("abcdef"u8.ToArray(), 2, 1), "{'sha256':'?','holes':[]}");
        Assert.Null(line["content"]);
        Assert.StartsWith("IOException", (string?)line["errors"]!["read"], StringComparison.Ordinal);
    }

    [Fact]
    public void TimesAreCutToWhatTheReaderCanGive()
    {
        const string line = "{'path':'/a','mtime':'2001-02-03T04:05:06.123456789Z','atime':'2001-02-03T04:05:06.123456789Z','btime':'@-99999999999.000000000'}";
        var fixture = _made.Add("a", $"{{'open':'ok','cases':[],'right':[{{'path':'/a','field':'mtime','value':'2001-02-03T04:05:06.123456799Z'}}]}}",
            [TemporarySet.Volume, line]);

        var (expect, listing, _, _) = Judge.Prepare(new SelfTestFormat(), new SelfTestFormat().Gaps, fixture.Expect, fixture.ReadListing());

        Assert.Equal("2001-02-03T04:05:06.123456700Z", (string?)listing[1]["mtime"]);
        Assert.Equal("2001-02-03T04:05:06.123456700Z", (string?)expect["right"]![0]!["value"]);
        Assert.Equal("2001-02-03T04:05:06.000000000Z", (string?)listing[1]["atime"]);
        Assert.Equal("@-99999999999.000000000", (string?)listing[1]["btime"]);
        Assert.Equal("2001-02-03T04:05:06.123456700Z", Observation.Time(new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc).AddTicks(1234567)));
    }

    [Fact]
    public void ALocalTimeWithoutAZoneIsTheClockReading()
    {
        var stored = new DateTime(2001, 2, 3, 4, 5, 6);
        var utc = DateTime.SpecifyKind(stored, DateTimeKind.Utc);
        const string right = "2001-02-03T04:05:06.000000000";
        Assert.Equal(right, Observation.LocalTime(stored, stored));
        Assert.Equal(right, Observation.LocalTime(utc, stored));
        Assert.Equal(right, Observation.LocalTime(utc.AddHours(-1), DateTime.SpecifyKind(stored, DateTimeKind.Local)));

        // Taken for UTC, on a machine with an offset and on one without.
        Assert.Equal("2001-02-03T05:05:06.000000000", Observation.LocalTime(utc, DateTime.SpecifyKind(stored.AddHours(1), DateTimeKind.Local)));
        Assert.Equal(right + "Z", Observation.LocalTime(utc, DateTime.SpecifyKind(stored, DateTimeKind.Local)));
    }

    private JsonObject Hash(Stream stream, string content, long? size = null, string right = "")
    {
        var fixture = _made.Add("a", $"{{'open':'ok','cases':[],'right':[{right}]}}",
            [TemporarySet.Volume, $"{{'path':'/a','type':'file','size':{size ?? stream.Length},'content':{content}}}"]);
        var into = new Observation(new SelfTestFormat(), fixture, [], new StringWriter());
        var line = into.Add("/a");
        line["size"] = size ?? stream.Length;
        into.Content(line, stream, opened => opened);
        return line;
    }

    [Theory]
    [InlineData("caf\u00e9", "iso-8859-1", "caf\ufffd", "636166e9")]
    [InlineData("caf\u00e9", "utf-8", "caf\u00e9", null)]
    [InlineData("caf\u00c3\u00a9", "iso-8859-1", "caf\u00c3\u00a9", null)]    // the bytes are UTF-8, so the listing has the text that they are
    [InlineData("caf\ufffd", "iso-8859-1", "caf\ufffd", null)]
    [InlineData("caf\ufffd", "utf-8", "caf\ufffd", null)]
    [InlineData("\u4e00\u00e9", "iso-8859-1", "\u4e00\u00e9", null)]
    [InlineData("plain", "iso-8859-1", "plain", null)]
    public void AStringShowsTheStoredBytesInTheEncodingOfTheReader(string given, string encoding, string text, string? raw) =>
        Assert.Equal((text, raw), Observation.Stored(given, Encoding.GetEncoding(encoding)));

    private static string Sha(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}

/// <summary>A disk with a bad part.</summary>
internal sealed class ThrowingStream(byte[] data, long bad, long length) : MemoryStream(data)
{
    // The other ways to read come here.
    public override int Read(byte[] buffer, int offset, int count) =>
        Position < bad + length && Position + count > bad ? throw new IOException("a bad sector") : base.Read(buffer, offset, count);
}

/// <summary>Fails when one read goes over an edge.</summary>
internal sealed class EdgeStream(byte[] data, long edge) : MemoryStream(data)
{
    // The other ways to read come here.
    public override int Read(byte[] buffer, int offset, int count) =>
        Position < edge && Position + count > edge ? throw new IOException("over the edge") : base.Read(buffer, offset, count);

    public override int Read(Span<byte> buffer) =>
        Position < edge && Position + buffer.Length > edge ? throw new IOException("over the edge") : base.Read(buffer);
}

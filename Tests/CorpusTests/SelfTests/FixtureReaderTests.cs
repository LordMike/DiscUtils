using System;
using System.IO;
using System.Linq;
using Xunit;

namespace CorpusTests.SelfTests;

/// <summary>Readers that go wrong in each way, and the limits on them.</summary>
public sealed class FixtureReaderTests : IDisposable
{
    private static readonly ReaderLimits Limits = new(TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1));

    private readonly TemporarySet _made = new();

    public void Dispose() => _made.Dispose();

    [Fact]
    public void ReadsAll()
    {
        var into = Read("nothing");

        Assert.True(into.IsOpen);
        Assert.Empty(into.Events);
        Assert.Equal(["/a", "/b", "/c"], into.Lines.Skip(1).Select(Judge.PathOf));
        Assert.All(into.Lines.Skip(1), line => Assert.Null(line["errors"]));
    }

    [Fact]
    public void AnOpenThatThrowsIsARefusal()
    {
        var into = Read("refuse");

        Assert.False(into.IsOpen);
        Assert.Equal("InvalidDataException: no volume", into.OpenError);
        Assert.Empty(into.Events);
    }

    [Theory]
    [InlineData("hang", "read /b")]
    [InlineData("hang-busy", "read /b")]
    [InlineData("hang-open", "mount volume")]
    public void AHangFailsWithItsPlace(string what, string place)
    {
        var e = Assert.Throws<TookTooLongException>(() => Read(what));
        Assert.Contains($"a took too long in {place}: it did not get on for 1 s", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AReaderThatGetsOnForeverFailsToo()
    {
        var e = Assert.Throws<TookTooLongException>(() => Read("slow", Limits with { Total = TimeSpan.FromSeconds(1) }));
        Assert.Contains("took too long in lstat /b: it still read after 1 s", e.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("memory", "memory read /b")]
    [InlineData("much-memory", "memory read /b")]
    [InlineData("much-in-parts", null)]
    public void TooMuchMemoryAtOnceIsAnErrorOfTheObject(string what, string? found)
    {
        const string limited = "{'open':'ok','cases':[{'id':'A','paths':['/a'],'result':'reads-as-valid','class':'DMG','limit':{'seconds':60,'memory_mb':256}}]}";
        var into = Read(what, expect: limited);

        Assert.Equal(found is null ? [] : [found], into.Events.Select(e => $"{e.Kind} {e.Operation} {e.Path}"));
        Assert.Equal(["/a", "/b", "/c"], into.Lines.Skip(1).Select(Judge.PathOf));
    }

    [Fact]
    public void TimeCountsOfTheProcessorAndFourTimesAsMuchOfTheClock()
    {
        var limit = TimeSpan.FromSeconds(10);
        Assert.True(ReaderLimits.IsOver(limit, TimeSpan.FromSeconds(11), TimeSpan.FromSeconds(11)));
        Assert.False(ReaderLimits.IsOver(limit, TimeSpan.FromSeconds(9), TimeSpan.FromSeconds(39)));
        Assert.True(ReaderLimits.IsOver(limit, TimeSpan.Zero, TimeSpan.FromSeconds(41)));
    }

    [Fact]
    public void AReaderThatWaitsUsesNoProcessorTime()
    {
        var measures = Read("waits").Measures;
        Assert.True(measures.Took > TimeSpan.FromSeconds(1));
        Assert.True(!OperatingSystem.IsWindows() || measures.Used < TimeSpan.FromSeconds(0.9), measures.ToString());
    }

    [Fact]
    public void WhatTheFormatItselfThrowsIsNoRefusal()
    {
        var fixture = _made.Add("a", "{'open':'ok','cases':[]}", [TemporarySet.Volume]);
        var e = Assert.Throws<InvalidDataException>(() => Read(fixture, Limits));
        Assert.Contains("no mount option do", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePlaceIsInAFileWhileItIsRead()
    {
        using var now = ReadingNow.Of(_made.Add("some-disk", "{'open':'ok','cases':[]}", []));
        now.Is("lstat", "/\udc00");
        using var file = new StreamReader(new FileStream(ReadingNow.FileOf("selftest"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        Assert.Contains("some-disk lstat /\\udc00", file.ReadToEnd().Split('\n').Select(line => line.TrimEnd()));
    }

    [Fact]
    public void AListOfKnownHangsIsRead()
    {
        var file = Path.Combine(_made.Folder, KnownHangs.FileName);
        File.WriteAllLines(file, ["# a comment", "a\t\"/x\"\thang\tit waits", "a\t\"volume\"\tcrash\tit falls"]);
        Assert.Equal(["DiscUtils hangs on /x: it waits", "DiscUtils crashes on the volume itself: it falls"], KnownHangs.Load(file).Of("a").Select(hang => hang.ToString()));

        File.WriteAllLines(file, ["a\t\"/x\"\tslow\tit waits"]);
        Assert.Throws<InvalidDataException>(() => KnownHangs.Load(file));
    }

    private Observation Read(string what, ReaderLimits? limits = null, string expect = "{'open':'ok','cases':[]}") =>
        Read(_made.Add("a", expect, [TemporarySet.Volume], $"'do={what}'"), limits ?? Limits);

    private static Observation Read(Fixture fixture, ReaderLimits limits)
    {
        var format = new SelfTestFormat();
        Observation? into = null;
        Alone.IfNeeded(() => into = FixtureReader.Read(format, fixture, [], (disks, into) => format.Read(fixture, disks, into), limits));
        return into!;
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Xunit;
using Xunit.Sdk;

namespace CorpusTests.SelfTests;

/// <summary>The test of the used and free space, apart from the others.</summary>
public sealed class SpaceTests : IDisposable
{
    private const string Volume = "{'volume':{'format':'self','self:statfs_blocks':100,'self:statfs_bfree':40,'self:statfs_bavail':30,'self:statfs_frsize':512}}";
    private const string Root = "{'path':'/','type':'dir'}";
    private const string Sound = "{'open':'ok','cases':[{'id':'A','class':'VAL','paths':['/'],'result':'reads-as-valid'}]}";

    private readonly TemporarySet _made = new();

    public void Dispose() => _made.Dispose();

    [Theory]
    [InlineData(60 * 512, 40 * 512, "all that is free")]
    [InlineData(60 * 512, 30 * 512, "without the reserve")]
    public void BothFreeNumbersAreRightAndToldApart(long used, long free, string told)
    {
        var space = Result(Sound, Volume, used, free).Space;

        space.AssertMatches(StageBaseline.Empty(StageBaseline.SpaceFile), "a");
        Assert.Equal(["free", "used", "volume"], space.Judged.Order(StringComparer.Ordinal));
        Assert.EndsWith(told, space.Told, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(60 * 512 + 1, 40 * 512, "used", "too-high by 1")]
    [InlineData(60 * 512, 0, "free", "too-low by 15360")]
    [InlineData(60 * 512, 35 * 512, "free", "wrong: 17920")]
    public void AWrongNumberFailsOnlyThisTest(long used, long free, string name, string kind)
    {
        var result = Result(Sound, Volume, used, free);

        result.AssertMatchesBaseline(Baseline.Empty);
        Assert.Equal(kind, Assert.Single(result.Space.Faults, fault => fault.Key == name).Value);
        var message = Assert.ThrowsAny<XunitException>(() => result.Space.AssertMatches(StageBaseline.Empty(StageBaseline.SpaceFile), "a")).Message;
        Assert.Contains($"the {name} space is", message, StringComparison.Ordinal);
        Assert.Contains(StageBaseline.SpaceFile, message, StringComparison.Ordinal);

        var file = Path.Combine(_made.Folder, StageBaseline.SpaceFile);
        File.WriteAllText(file, $"a\t\"{name}\"\t{kind}\n");
        result.Space.AssertMatches(StageBaseline.Load(file), "a");
        Assert.ThrowsAny<XunitException>(() => Result(Sound, Volume, 60 * 512, 40 * 512).Space.AssertMatches(StageBaseline.Load(file), "a"));
    }

    [Theory]
    [InlineData("{'open':'ok','cases':[{'id':'A','class':'DMG','paths':['/'],'result':'reads-as-valid'}]}", Volume, Root, "broken")]
    [InlineData("{'open':'unlisted','cases':[]}", Volume, Root, "broken")]
    [InlineData(Sound, TemporarySet.Volume, Root, "listing does not have")]
    [InlineData(Sound, Volume, "{'path':'/','type':'dir','errors':{'readdir':'EIO'}}", "Linux did not read")]
    public void WhatSaysNothingIsSkipped(string expect, string volume, string root, string why)
    {
        var skipped = Assert.Throws<NotJudgedException>(() =>
            Result(expect, volume, 1, 1, root).Space.AssertMatches(StageBaseline.Empty(StageBaseline.SpaceFile), "a"));
        Assert.Contains(why, skipped.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheFieldOfTheVolumeComesBeforeTheBlocks()
    {
        var volume = Volume.Replace("'format'", "'space':{'size':1000,'free':300,'by':'windows'},'format'", StringComparison.Ordinal);
        Assert.Empty(Result(Sound, volume, 700, 300).Space.Faults);
        Assert.Contains("by windows", Result(Sound, volume, 701, 299).Space.Told, StringComparison.Ordinal);
    }

    [Fact]
    public void ACorrectionOfTheBlockCounts()
    {
        var corrected = Sound[..^1] + ",'right':[{'path':'volume','field':'self:statfs_bfree','value':50}]}";
        Result(corrected, Volume, 50 * 512, 50 * 512).Space.AssertMatches(StageBaseline.Empty(StageBaseline.SpaceFile), "a");
    }

    [Theory]
    [InlineData("hang")]
    [InlineData("throws")]
    public void AStageThatEndsEarlyFailsWithItsKind(string kind)
    {
        var stage = new StageReading([], [new(kind, "space", "volume", "?")], false, default, 0);
        Assert.Equal(new Dictionary<string, string> { ["volume"] = kind }, Result(Sound, Volume, stage).Space.Faults);
    }

    [Fact]
    public void AFaultOfTheJournalIsNamedSo()
    {
        var journal = Volume.Replace("'format'", "'self:pending':true,'format'", StringComparison.Ordinal);
        var space = Result(Sound, journal, 60 * 512 + 1, 40 * 512).Space;
        Assert.Equal(("journal: too-high by 1", "journal"), (space.Faults["used"], space.Pending));
        Assert.Null(Result(Sound, journal, 60 * 512, 40 * 512).Space.Pending);
    }

    [Theory]
    [InlineData(60, 40, 100, false)]
    [InlineData(60, 40, 99, true)]
    [InlineData(-1, 40, 100, true)]
    public void TheTwoGoIntoTheSize(long used, long free, long size, bool isFault) => Assert.Equal(isFault, Result(Sound, Volume,
        new StageReading([$"{{\"Name\":\"used\",\"Bytes\":{used * 512}}}", $"{{\"Name\":\"free\",\"Bytes\":{free * 512}}}", $"{{\"Name\":\"size\",\"Bytes\":{size * 512}}}"],
            [], true, default, 0)).Space.Faults.ContainsKey("size"));

    [Fact]
    public void AKnownThrowThatIsGoneIsToldAsFixed()
    {
        var file = Path.Combine(_made.Folder, StageBaseline.SpaceFile);
        File.WriteAllText(file, "a\t\"volume\"\tthrows\n");
        Assert.ThrowsAny<XunitException>(() => Result(Sound, Volume, 60 * 512, 40 * 512).Space.AssertMatches(StageBaseline.Load(file), "a"));
    }

    [Theory]
    [InlineData(59, null)]
    [InlineData(60, null)]
    [InlineData(61, "too-high by 512")]
    [InlineData(57, "too-low by 512")]
    public void ARangeHasBothItsEnds(long used, string? kind)
    {
        var space = Result(Sound, Volume.Replace("'format'", "'self:held':2,'format'", StringComparison.Ordinal), used * 512, 0).Space;
        Assert.Equal(kind, space.Faults.GetValueOrDefault("used"));
        Assert.DoesNotContain("free", space.Judged);
    }

    [Fact]
    public void AListingWithoutWhatTheFormatNeedsFailsOnlyThisTest()
    {
        var result = Result(Sound, Volume.Replace("'format'", "'self:held':'?','format'", StringComparison.Ordinal), 1, 1);
        result.AssertMatchesBaseline(Baseline.Empty);
        Assert.Equal("no-rule", result.Space.Faults["volume"]);
    }

    private FixtureResult Result(string expect, string volume, long used, long free, string root = Root) => Result(expect, volume,
        new StageReading([$"{{\"Name\":\"used\",\"Bytes\":{used}}}", $"{{\"Name\":\"free\",\"Bytes\":{free}}}"], [], true, default, 0), root);

    private FixtureResult Result(string expect, string volume, StageReading stage, string root = Root) => Judge.Of(new SpaceFormat(),
        _made.Add("a", expect, [volume, root]),
        new(true, null, [TemporarySet.Json("{'volume':{}}"), TemporarySet.Json(Root)], [], true, 1, new Dictionary<string, StageReading> { ["space"] = stage }));

    private sealed class SpaceFormat : CorpusFormat<object>
    {
        public override string Name => "self";

        public override SpaceRule SpaceOf(Fixture fixture, GivenSpace given, Func<string, JsonNode?> field) =>
            field("held") is { } held ? new([new(given.Used - (long)held * 512, given.Used, "in use")], [])
            : SpaceRule.Exact(given) with { Free = [new(given.Free, "all that is free"), new(given.Available, "without the reserve")], Pending = field("pending") is null ? null : SpaceRule.Journal };

        protected override Func<object> Opening(Fixture fixture, FixtureDisks disks) => throw new NotSupportedException();

        protected override void Observe(object reader, Fixture fixture, Observation into)
        {
        }
    }
}

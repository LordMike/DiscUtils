using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using DiscUtils;
using DiscUtils.Fat;
using Xunit;

namespace CorpusTests.SelfTests;

/// <summary>The walk of <see cref="FileSystemFormat{T}" />, over a floppy made in memory.</summary>
public sealed class WalkerTests : IDisposable
{
    private readonly TemporarySet _made = new();
    private readonly MemoryStream _floppy = new();
    private KnownHang[] _hangs = [];

    public WalkerTests()
    {
        using var fs = FatFileSystem.FormatFloppy(_floppy, FloppyDiskType.HighDensity, "LABEL");
        fs.CreateDirectory("DIR");
        fs.CreateDirectory(@"DIR\SUB");
        Write(fs, "FIRST.TXT", "first");
        Write(fs, @"DIR\SECOND.TXT", "second");
    }

    public void Dispose() => _made.Dispose();

    [Fact]
    public void GivesAllObjects()
    {
        var lines = Walk(new MemoryStream(_floppy.ToArray()));

        Assert.Equal("LABEL", ((string)lines[0]["volume"]!["label"]!).TrimEnd());
        Assert.Equal(["/ dir", "/DIR dir", "/DIR/SECOND.TXT file 6", "/DIR/SUB dir", "/FIRST.TXT file 5"],
            lines.Skip(1).Select(line => $"{line["path"]} {line["type"]} {line["size"]}".TrimEnd()).Order(StringComparer.Ordinal));
        Assert.All(lines.Skip(1), line => Assert.Null(line["errors"]));
        Assert.NotNull(lines.Single(line => (string?)line["path"] == "/FIRST.TXT")["content"]!["sha256"]);
    }

    [Fact]
    public void GoesOnAfterAnError()
    {
        var bytes = _floppy.ToArray();

        var lines = Walk(new ThrowingStream(bytes, bytes.AsSpan().IndexOf("first"u8), 1));

        Assert.Equal(6, lines.Count);
        Assert.Equal(["/FIRST.TXT"], lines.Skip(1).Where(line => line["errors"]?["read"] is not null).Select(Judge.PathOf));
        Assert.NotNull(lines.Single(line => (string?)line["path"] == "/DIR/SECOND.TXT")["content"]);
    }

    [Fact]
    public void DoesNotTouchAKnownHang()
    {
        _hangs = [new("/DIR", "hang", "?")];
        Assert.Equal(["/", "/FIRST.TXT"], Walk(new MemoryStream(_floppy.ToArray())).Skip(1).Select(Judge.PathOf).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void GoesThroughALongChainOfFolders()
    {
        var chain = Enumerable.Range(1, 90).Select(depth => string.Concat(Enumerable.Repeat("/D", depth))).ToList();
        using (var fs = new FatFileSystem(_floppy))
        {
            fs.CreateDirectory(chain[^1][1..].Replace('/', '\\'));
            Write(fs, (chain[^1] + "/IN")[1..].Replace('/', '\\'), "deep");
        }

        string[] listing = [.. chain.Select(path => $"{{'path':'{path}','type':'dir'}}"), $"{{'path':'{chain[^1]}/IN','type':'file'}}"];
        var floppy = _floppy.ToArray();
        var into = Walked(new FloppyFormat { Floppy = new MemoryStream(floppy) }, listing);

        var given = into.Lines.Skip(1).Select(Judge.PathOf).ToHashSet();
        Assert.Contains(chain[^1] + "/IN", given);
        Assert.NotEmpty(into.GoneThrough);
        Assert.Equal(chain.Order(StringComparer.Ordinal), chain.Where(given.Contains).Concat(into.GoneThrough).Order(StringComparer.Ordinal));

        // A reader whose folders are others than in the listing is asked for each.
        Assert.Empty(Walked(new FloppyFormat { Floppy = new MemoryStream(floppy) }, [.. listing.Select(line => line.Replace("/D", "/E"))]).GoneThrough);
    }

    [Fact]
    public void DoesNotEnterALink()
    {
        var lines = Walk(new MemoryStream(_floppy.ToArray()), "{'path':'/DIR','type':'symlink'}");
        Assert.Equal(["/", "/DIR", "/FIRST.TXT"], lines.Skip(1).Select(Judge.PathOf).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void NamesThatAreNotUtf8HaveTheirBytes()
    {
        using (var fs = new FatFileSystem(_floppy))
        {
            Write(fs, "f\u00ff", "ff");
            Write(fs, "f\u00fe", "fe");
            Write(fs, "\u00c3\u00a9", "UTF-8");
            foreach (var folder in new[] { "d\u00ff", "d\u00fe" })
            {
                fs.CreateDirectory(folder + "\\sub");
                Write(fs, folder + "\\sub\\in", "both are entered");
            }
        }

        var lines = Walk(new FloppyFormat { Floppy = new MemoryStream(_floppy.ToArray()), Names = Encoding.Latin1 });

        Assert.Equal(["/d\ufffd 64fe", "/d\ufffd 64ff", "/f\ufffd 66fe", "/f\ufffd 66ff"],
            lines.Where(line => line["name_raw"] is not null).Select(line => $"{line["path"]} {line["name_raw"]}").Order(StringComparer.Ordinal));
        Assert.Contains("/\u00c3\u00a9", lines.Skip(1).Select(Judge.PathOf));
        Assert.Equal(2, lines.Skip(1).Count(line => Judge.PathOf(line) == "/d\ufffd/sub/in"));
        Assert.All(lines.Skip(1), line => Assert.Null(line["errors"]));
    }

    private List<JsonObject> Walk(Stream floppy, params string[] listing) => Walk(new FloppyFormat { Floppy = floppy }, listing);

    private List<JsonObject> Walk(FloppyFormat format, params string[] listing) => Walked(format, listing).Lines;

    private Observation Walked(FloppyFormat format, params string[] listing)
    {
        var fixture = _made.Add("a", "{'open':'ok','cases':[]}", [TemporarySet.Volume, .. listing]);
        return FixtureReader.Read(format, fixture, _hangs, (disks, into) => format.Read(fixture, disks, into));
    }

    private static void Write(FatFileSystem fs, string path, string text)
    {
        using var file = fs.OpenFile(path, FileMode.Create);
        file.Write(Encoding.ASCII.GetBytes(text));
    }

    private sealed class FloppyFormat : FileSystemFormat<FatFileSystem>
    {
        public Stream? Floppy { get; init; }

        public Encoding Names { get; init; } = Encoding.UTF8;

        public override string Name => "floppy";

        protected override Encoding NameEncoding(FatFileSystem fs) => Names;

        protected override Func<FatFileSystem> Opening(Fixture fixture, FixtureDisks disks) => () => new(Floppy!);
    }
}

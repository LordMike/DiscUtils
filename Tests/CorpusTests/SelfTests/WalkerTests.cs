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
    public void DoesNotEnterALink()
    {
        var lines = Walk(new MemoryStream(_floppy.ToArray()), "{'path':'/DIR','type':'symlink'}");
        Assert.Equal(["/", "/DIR", "/FIRST.TXT"], lines.Skip(1).Select(Judge.PathOf).Order(StringComparer.Ordinal));
    }

    private List<JsonObject> Walk(Stream floppy, params string[] listing)
    {
        var fixture = _made.Add("a", "{'open':'ok','cases':[]}", [TemporarySet.Volume, .. listing]);
        using var output = new StringWriter();
        CorpusWorker.Read(new FloppyFormat { Floppy = floppy }, fixture, [], output);
        return [.. output.ToString().Split('\n').Where(line => line.StartsWith('{')).Select(line => JsonNode.Parse(line)!.AsObject())];
    }

    private static void Write(FatFileSystem fs, string path, string text)
    {
        using var file = fs.OpenFile(path, FileMode.Create);
        file.Write(Encoding.ASCII.GetBytes(text));
    }

    private sealed class FloppyFormat : FileSystemFormat<FatFileSystem>
    {
        public Stream? Floppy { get; init; }

        public override string Name => "floppy";

        protected override Func<FatFileSystem> Opening(Fixture fixture, FixtureDisks disks) => () => new(Floppy!);
    }
}

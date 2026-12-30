using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace CorpusTests.SelfTests;

public sealed class CorpusSetTests : IDisposable
{
    private const string NoFormat = "no-such-format";

    private readonly TemporarySet _made = new();

    public void Dispose() => _made.Dispose();

    [Fact]
    public void WithoutASetTheTestsAreSkipped()
    {
        Assert.Contains("DISCUTILS_CORPUS_NO-SUCH-FORMAT", CorpusSet.SkipReason(NoFormat), StringComparison.Ordinal);
        Assert.Null(CorpusSet.Locate(NoFormat));
    }

    [Fact]
    public void TheVariableOfAFormatNamesItsFolder()
    {
        const string format = "located";
        _made.Manifest("a", images: "a.vhdx");
        var variable = CorpusSet.Variable(format);
        Environment.SetEnvironmentVariable(variable, _made.Folder);
        try
        {
            Assert.Null(CorpusSet.SkipReason(format));
            Assert.Equal(_made.Folder, CorpusSet.Locate(format)!.ManifestFolder);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }
    }

    [Fact]
    public void FilesAreBesideTheManifestsOrInTheImagesFolderPlainOrCompressed()
    {
        using var images = new TemporarySet();
        _made.Manifest("a", images: "a.vhdx");
        _made.Manifest("b", images: "a.vhdx");
        Write(_made.Folder, "a.jsonl", "plain");
        Write(images.Folder, "b.jsonl.zst", "packed");
        Write(images.Folder, "a.vhdx.zst", "image");

        var set = _made.Set(images: images.Folder);

        Assert.Equal(["a", "b"], set.Fixtures);
        Assert.Empty(set.Missing);
        Assert.Equal("plain", Read(set, "a.jsonl"));
        Assert.Equal("packed", Read(set, "b.jsonl"));
        Assert.Equal("image", Read(set, set.Load("b").Images.Single().File));
    }

    [Fact]
    public void AFixtureWithoutAFileIsMissing()
    {
        _made.Manifest("a", images: "a.vhdx");
        Write(_made.Folder, "a.jsonl", "");
        _made.Add("b", "{'open':'ok','cases':[]}", [TemporarySet.Volume]);

        var set = _made.Set();

        Assert.Equal(["b"], set.Fixtures);
        Assert.Equal([("a", "a.vhdx")], set.Missing);
    }

    [Fact]
    public void OnlySomeFixtures()
    {
        foreach (var name in new[] { "a", "b", "c" })
        {
            _made.Add(name, "{'open':'ok','cases':[]}", [TemporarySet.Volume]);
        }

        Assert.Equal(["a", "c"], _made.Set(only: ["c", "a"]).Fixtures);
    }

    [Fact]
    public void OnlyABrokenDiskHasALimit()
    {
        _made.Manifest("sound", "{'open':'ok','cases':[{'id':'X-VAL-A-001','class':'VAL','volume':true,'result':'reads-as-valid'}]}");
        _made.Manifest("broken", "{'open':'ok','cases':[{'id':'X-CHK-A-002','class':'CHK','volume':true,'result':'refuses','limit':{'seconds':20,'memory_mb':64}}]}");
        _made.Manifest("unmeasured", "{'open':'ok','cases':[{'id':'X-DMG-A-003','class':'DMG','volume':true,'result':'refuses'}]}");
        var set = _made.Set();
        Assert.Null(set.Load("sound").Limit);
        Assert.Equal(new DiskLimit(TimeSpan.FromSeconds(20), 64 << 20), set.Load("broken").Limit);
        Assert.Equal(new DiskLimit(TimeSpan.FromSeconds(10), 256 << 20), set.Load("unmeasured").Limit);
    }

    [Fact]
    public void AFatManifest()
    {
        var fixture = Embedded("fat-inv-sfn-003-b0");

        Assert.Equal(ExpectOpen.Ok, fixture.Open);
        Assert.Equal("437", fixture.MountOption("codepage"));
        Assert.Null(fixture.MountOption("code"));
        var image = Assert.Single(fixture.Images);
        Assert.Equal("image", image.Role);
        var known = Assert.Single(fixture.Cases);
        Assert.Equal("FAT-INV-SFN-003", known.Id);
        Assert.True(known.HasLenient);
        Assert.False(known.WholeVolume);
        Assert.NotEmpty(known.Paths);
        Assert.NotNull(known.Mistake);
        Assert.NotNull(fixture.Expect["right"]);
        Assert.Contains(fixture.Expect["not_compared"]!.AsArray(), row => row is JsonObject);
    }

    [Fact]
    public void AnLvmManifestWithTwoDisks()
    {
        var fixture = Embedded("lvm-names-twice");

        Assert.Equal(2, fixture.Images.Count);
        Assert.All(fixture.Images, image => Assert.EndsWith(".vhdx", image.File, StringComparison.Ordinal));
        Assert.NotEmpty(fixture.Cases);
    }

    [Theory]
    [InlineData("{'open':'perhaps','cases':[]}")]
    [InlineData("{'open':'ok','linux':'perhaps','cases':[]}")]
    [InlineData("{'open':'ok','cases':[{'id':'X','volume':true,'result':'perhaps'}]}")]
    public void AWordThatIsNotKnownThrows(string expect)
    {
        _made.Manifest("a", expect);
        Assert.Throws<InvalidDataException>(() => _made.Set().Load("a"));
    }

    private Fixture Embedded(string name)
    {
        var assembly = typeof(CorpusSetTests).Assembly;
        using var stream = assembly.GetManifestResourceStream(assembly.GetManifestResourceNames().Single(n => n.Contains(name, StringComparison.Ordinal)))!;
        return new(_made.Set(), name, JsonNode.Parse(stream)!.AsObject());
    }

    private static void Write(string folder, string file, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        File.WriteAllBytes(Path.Combine(folder, file), file.EndsWith(".zst", StringComparison.Ordinal) ? SeekableZstdStreamTests.Seekable(bytes) : bytes);
    }

    private static string Read(CorpusSet set, string file)
    {
        using var reader = new StreamReader(set.OpenFile(file));
        return reader.ReadToEnd();
    }
}

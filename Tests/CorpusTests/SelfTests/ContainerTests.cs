using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DiscUtils;
using DiscUtils.Streams;
using DiscUtils.Vhdx;
using Xunit;

namespace CorpusTests.SelfTests;

/// <summary>A disk image whose container is under test: a VHDX with a parent, read as the sets of VHD and VHDX are.</summary>
public sealed class ContainerTests : IDisposable
{
    private const int MiB = 1 << 20;

    private const string Open = "{'open':'ok','cases':[{'id':'A','volume':true,'result':'reads-as-valid','class':'VAL'}]}";

    private static readonly TimeSpan Time = TimeSpan.FromSeconds(30);

    private readonly TemporarySet _made = new();

    public void Dispose() => _made.Dispose();

    [Fact]
    public void ARightDiskIsRightAlsoInOtherOrders()
    {
        var (fixture, lines) = Add("a", 1);

        Assert.Equal((Verdict.Right, ""), Of(fixture));
        Assert.Equal(["a-img1.vhdx"], Read(fixture).Volume["parent_chain"]!.AsArray().Select(name => (string)name!));
        var orders = Read(fixture, orders: true).OtherOrders;
        Assert.Empty(orders.Events);
        Assert.Equal(lines.Skip(1).Select(line => line["range"]!.ToJsonString().Replace(",", ", ")).Order(), orders.Judged.Order());
    }

    /// <summary>The comparison finds each kind of difference.</summary>
    [Theory]
    [InlineData(0, "{'disk':{'bytes':4194816,'sector_size':512,'parent_chain':['a-img1.vhdx']}}", "bytes")]
    [InlineData(0, "{'disk':{'bytes':4194304,'sector_size':4096,'parent_chain':['a-img1.vhdx']}}", "sector_size")]
    [InlineData(0, "{'disk':{'bytes':4194304,'sector_size':512,'parent_chain':['other.vhdx']}}", "parent_chain")]
    [InlineData(0, "{'disk':{'bytes':4194304,'sector_size':512,'parent_chain':[]}}", "parent_chain")]
    [InlineData(0, "{'disk':{'bytes':4194304,'sector_size':512}}", "parent_chain")]
    [InlineData(1, "{'range':[0,1048576],'sha256':'00'}", "content")]
    [InlineData(1, "{'range':[0,1048576],'zeros':true}", "content")]
    [InlineData(1, "{'range':[512,1048064],'sha256':'='}", "content")]
    [InlineData(1, "{'range':[0,1048576],'errors':{'read':'EIO'}}", "errors")]
    [InlineData(3, "{'range':[2097152,2097152],'errors':{'read':'EIO'}}", "errors")]
    [InlineData(3, "{'range':[2097152,2097664],'zeros':true}", "content")]
    public void AWrongDiskIsWrong(int line, string wrong, string kind)
    {
        var (fixture, lines) = Add("a", 1);
        var changed = TemporarySet.Json(wrong);
        if ((string?)changed["sha256"] == "=")
        {
            changed["sha256"] = (string)lines[line]["sha256"]!;
        }

        lines[line] = changed;
        Write("a", lines);

        Assert.Equal((Verdict.Wrong, kind), Of(fixture));
    }

    /// <summary>A range that has to fail, and for which a case lets a lenient reader give data: what it gives is compared with that.</summary>
    [Theory]
    [InlineData("=", Verdict.Right, "lenient")]
    [InlineData("00", Verdict.Wrong, "strict")]
    public void LenientRangesAreReadAndCompared(string hash, Verdict verdict, string answer)
    {
        var (_, lines) = Add("a", 1);
        var data = hash == "=" ? (string)lines[2]["sha256"]! : hash;
        lines[2] = TemporarySet.Json("{'range':[1048576,1048576],'errors':{'read':'EIO'}}");
        Write("a", lines);
        Manifest("a", "{'open':'ok','cases':[{'id':'A','volume':true,'result':'error-on-access','class':'CHK','lenient':[{'path':'volume','field':'ranges',"
            + $"'value':[{{'range':[1048576,1048576],'sha256':'{data}'}}]}}]}}]}}", ("a-img0.vhdx", "image", "disk.vhdx"), ("a-img1.vhdx", "parent", "parent.vhdx"));
        var fixture = _made.Set().Load("a");

        var said = Assert.Single(Judge.Of(new Format(), fixture, Read(fixture).ToAnswer()).Cases);

        Assert.Equal((verdict, answer), (said.Verdict, said.Answer));
    }

    [Fact]
    public void ARangeThatIsNotReadIsMissing()
    {
        var (fixture, _) = Add("a", 1);
        var answer = Read(fixture).ToAnswer();
        var cut = answer with { Lines = [.. answer.Lines.SkipLast(1)] };

        Assert.Equal(["missing"], Assert.Single(Judge.Of(new Format(), fixture, cut).Cases).Kinds);
    }

    [Fact]
    public void ADiskThatHasToBeRefusedIsWrongWhenItOpens()
    {
        var (fixture, _) = Add("a", 1, "{'open':'refuses','cases':[{'id':'A','volume':true,'result':'refuses','class':'CHK'}]}");
        Assert.Equal((Verdict.Wrong, "open"), Of(fixture));
    }

    [Fact]
    public void ADiskThatDoesNotFindItsParentIsWrong()
    {
        Add("a", 1);
        Manifest("a", Open, ("a-img0.vhdx", "image", "disk.vhdx"), ("a-img1.vhdx", "decoy", "elsewhere.vhdx"));
        Assert.Equal((Verdict.Wrong, "open"), Of(_made.Set().Load("a")));
    }

    [Fact]
    public void AKnownHangIsNotReadAndNotJudged()
    {
        var (fixture, _) = Add("a", 1);
        KnownHang[] hangs = [new("[0, 1048576]", "hang", "it waits")];
        var into = Read(fixture, hangs: hangs);

        Assert.Equal(["[0, 1048576]"], into.LeftOut);
        Assert.Equal(Verdict.NotTested, Assert.Single(Judge.Of(new Format(), fixture, into.ToAnswer()).Cases).Verdict);
    }

    /// <summary>All have their files at the same places, each in its own folder.</summary>
    [Fact]
    public void DisksAtTheSameTimeDoNotSeeEachOther()
    {
        var all = Enumerable.Range(1, 12).Select(seed => Add($"disk{seed}", seed).Fixture).ToList();
        var found = new (Verdict, string)[all.Count * 4];
        Parallel.For(0, found.Length, i => found[i] = Of(all[i % all.Count]));
        Assert.All(found, verdict => Assert.Equal((Verdict.Right, ""), verdict));
    }

    /// <summary>Each range is right alone in every order. Only a read from one into the next is wrong.</summary>
    [Fact]
    public void ReadsAcrossTheBordersOfRangesAreCompared()
    {
        var (fixture, lines) = Add("a", 1);
        var bytes = Parent(1);
        Child(1).CopyTo(bytes, MiB);
        var into = new Observation(new Format(), fixture, []) { OpenAgain = () => "", IsForOtherOrders = true };
        var offsets = new Dictionary<string, long>();
        foreach (var range in lines.Skip(1).SelectMany(DiskRange.Of))
        {
            var line = into.Add(range.Path);
            line["size"] = range.Length;
            offsets[range.Path] = range.At;
            into.Content(line, "", _ => new MemoryStream(bytes, (int)range.At, (int)range.Length));
        }

        into.OtherOrders.Places = new(_ => new BorderStream(bytes), offsets);
        into.OtherOrders.Run(Time);

        var found = Assert.Single(into.OtherOrders.Events);
        Assert.Equal(("order", "[1048576, 1048576]"), (found.Kind, found.Path));
        Assert.StartsWith("across the borders of 3 ranges", found.What, StringComparison.Ordinal);
    }

    private static (Verdict, string) Of(Fixture fixture)
    {
        var verdict = Assert.Single(Judge.Of(new Format(), fixture, Read(fixture).ToAnswer()).Cases);
        return (verdict.Verdict, string.Join(',', verdict.Kinds));
    }

    private static Observation Read(Fixture fixture, bool orders = false, KnownHang[]? hangs = null)
    {
        var format = new Format();
        Observation? into = null;
        Alone.IfNeeded(() => into = FixtureReader.Read(format, fixture, hangs ?? [], (disks, into) =>
        {
            into.IsForOtherOrders = orders;
            format.Read(fixture, disks, into);
            if (orders)
            {
                into.OtherOrders.Run(Time);
            }
        }));
        return into!;
    }

    /// <summary>Makes a disk of 4 MiB: the first from the parent, the second from the child, and the rest zeros.</summary>
    private (Fixture Fixture, List<JsonObject> Listing) Add(string name, int seed, string expect = Open)
    {
        var (parent, child) = (new MemoryStream(), new MemoryStream());
        using (var file = DiskImageFile.InitializeDynamic(parent, Ownership.None, 4 * MiB, null, MiB))
        {
            using (var disk = new Disk([file], Ownership.None))
            {
                disk.Content.Write(Parent(seed).AsSpan(0, MiB));
            }

            using var own = DiskImageFile.InitializeDifferencing(child, Ownership.None, file, "C:\\nowhere\\parent.vhdx", "parent.vhdx", DateTime.UtcNow);
            using var both = new Disk([own, file], Ownership.None);
            both.Content.Position = MiB;
            both.Content.Write(Child(seed));
        }

        File.WriteAllBytes(Path.Combine(_made.Folder, name + "-img0.vhdx"), child.ToArray());
        File.WriteAllBytes(Path.Combine(_made.Folder, name + "-img1.vhdx"), parent.ToArray());
        Manifest(name, expect, (name + "-img0.vhdx", "image", "disk.vhdx"), (name + "-img1.vhdx", "parent", "parent.vhdx"));
        List<JsonObject> lines =
        [
            TemporarySet.Json($"{{'disk':{{'bytes':4194304,'sector_size':512,'parent_chain':['{name}-img1.vhdx']}}}}"),
            TemporarySet.Json($"{{'range':[0,1048576],'sha256':'{Sha(Parent(seed).AsSpan(0, MiB))}'}}"),
            TemporarySet.Json($"{{'range':[1048576,1048576],'sha256':'{Sha(Child(seed))}'}}"),
            TemporarySet.Json("{'range':[2097152,2097152],'zeros':true}"),
        ];
        Write(name, lines);
        return (_made.Set().Load(name), lines);
    }

    private void Write(string name, List<JsonObject> lines) => File.WriteAllLines(Path.Combine(_made.Folder, name + ".jsonl"), lines.Select(line => line.ToJsonString()));

    private void Manifest(string name, string expect, params (string File, string Role, string Place)[] images) =>
        File.WriteAllText(Path.Combine(_made.Folder, name + ".manifest.json"),
            $"{{'images':[{string.Join(',', images.Select(i => $"{{'file':'{i.File}','role':'{i.Role}','container':'none','place':'{i.Place}'}}"))}],'views':[{{'file':'{name}.jsonl'}}],'expect':{expect}}}".Replace('\'', '"'));

    private static byte[] Parent(int seed)
    {
        var disk = new byte[4 * MiB];
        new Random(seed).NextBytes(disk.AsSpan(0, MiB));
        return disk;
    }

    private static byte[] Child(int seed)
    {
        var block = new byte[MiB];
        new Random(seed + 1000).NextBytes(block);
        return block;
    }

    private static string Sha(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private sealed class Format : ContainerFormat
    {
        public override string Name => "selftest";

        // The disk throws there.
        public override IReadOnlyList<Gap> Gaps => [new("past-end", "always", Defect: true)];

        protected override VirtualDisk Open(string path) => new Disk(path, FileAccess.Read);

        protected override VirtualDisk Open(DiscFileSystem files, string path) => new Disk(files, path, FileAccess.Read);
    }

    /// <summary>Gives zeros for what is behind a MiB where the read began before it.</summary>
    private sealed class BorderStream(byte[] data) : MemoryStream(data)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            var start = Position;
            var read = base.Read(buffer, offset, count);
            var right = (int)(MiB - start % MiB);
            if (read > right)
            {
                buffer.AsSpan(offset + right, read - right).Clear();
            }

            return read;
        }
    }
}

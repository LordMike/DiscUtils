using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DiscUtils;
using DiscUtils.Setup;
using DiscUtils.Streams;
using DiscUtils.Vhdx;
using Xunit;

namespace CorpusTests.SelfTests;

/// <summary>A disk that names its parent by nothing but a full path: a VHDX, with a path of either form.</summary>
public sealed class FullPathTests : IDisposable
{
    private const int MiB = 1 << 20;

    private const int PathLength = 200;

    private const string Expect = "{'open':'ok','cases':[{'id':'A','volume':true,'result':'reads-as-valid','class':'VAL'}]}";

    private readonly TemporarySet _made = new();

    public void Dispose() => _made.Dispose();

    /// <summary>How the reader looks for the parent.</summary>
    public enum Lookup
    {
        Right,

        /// <summary>It puts the child's folder before the full path.</summary>
        Joins,

        /// <summary>It looks for a file of the path's name in the child's folder.</summary>
        KnowsTheName,
    }

    [Theory]
    [InlineData("windows")]
    [InlineData("native")]
    public void ARightReaderPassesBothRows(string form)
    {
        var placeholder = Add("a", form);
        var set = _made.Set();

        Assert.Equal(["a", "a+finder"], set.Fixtures);
        var (result, asked) = Read(set.Load("a+finder"), Lookup.Right);
        Assert.Equal((Verdict.Right, ""), Of(result));
        Assert.Contains(Finder.Normalized(placeholder), Finder.Normalized(asked!), StringComparison.Ordinal);
        if (form == "windows" && !OperatingSystem.IsWindows())
        {
            Assert.Throws<NotJudgedException>(() => Read(set.Load("a"), Lookup.Right));
            return;
        }

        var replaced = Read(set.Load("a"), Lookup.Right);
        Assert.Equal((Verdict.Right, ""), Of(replaced.Result));
        Assert.Null(replaced.Asked);
    }

    /// <summary>
    /// With a child at the root there is no folder to put before a path, so the file system does not show a reader that joins: a path of Windows
    /// is no full path to DiscUtils' file systems, and a right reader would ask for it below the folder of a child that has one.
    /// </summary>
    [Theory]
    [InlineData("native", Lookup.Joins, "a", Verdict.Wrong)]
    [InlineData("native", Lookup.Joins, "a+finder", Verdict.Wrong)]
    [InlineData("native", Lookup.KnowsTheName, "a", Verdict.Wrong)]
    [InlineData("native", Lookup.KnowsTheName, "a+finder", Verdict.Wrong)]
    [InlineData("windows", Lookup.Joins, "a", Verdict.Wrong)]
    [InlineData("windows", Lookup.Joins, "a+finder", Verdict.Right)]
    [InlineData("windows", Lookup.KnowsTheName, "a", Verdict.Wrong)]
    [InlineData("windows", Lookup.KnowsTheName, "a+finder", Verdict.Wrong)]
    public void AWrongReaderFails(string form, Lookup lookup, string row, Verdict verdict)
    {
        if (form == "windows" && row == "a" && !OperatingSystem.IsWindows())
        {
            return;
        }

        Add("a", form);

        var (result, _) = Read(_made.Set().Load(row), lookup);

        Assert.Equal(verdict, Assert.Single(result.Cases).Verdict);
    }

    /// <summary>A path of Windows below the child's folder is what DiscUtils itself asks for, which is why such a child lies at the root.</summary>
    [Fact]
    public void BelowAFolderAPathOfWindowsIsTakenForARelativeOne()
    {
        Add("a", "windows", "child/disk.vhdx");

        var (result, asked) = Read(_made.Set().Load("a+finder"), Lookup.Right);

        Assert.Equal(Verdict.Wrong, Assert.Single(result.Cases).Verdict);
        Assert.Contains("child/X:/", Finder.Normalized(asked!), StringComparison.Ordinal);
    }

    /// <summary>VirtualDisk.OpenDisk() puts a separator before a path of Windows, also for a child at the root, so the rows do not open through it.</summary>
    [Fact]
    public void OpenDiskAsksForAPathOfWindowsBehindASeparator()
    {
        Add("a", "windows");
        SetupHelper.RegisterAssembly(typeof(Disk).Assembly);
        var fixture = _made.Set().Load("a+finder");
        using var files = new Finder(FixtureDisks.Load(fixture), () => { });

        Assert.Throws<IOException>(() => VirtualDisk.OpenDisk(files, files.Image, FileAccess.Read));

        Assert.Contains("/X:/corpus-full-path/", Finder.Normalized(files.Asked), StringComparison.Ordinal);
    }

    [Fact]
    public void TheRowsAreListedApartAndAFailureSaysWhatWasAskedFor()
    {
        Add("a", "native");
        var (result, _) = Read(_made.Set().Load("a+finder"), Lookup.KnowsTheName);

        var known = Baseline.Empty.With([result], new[] { "a", "a+finder" }.ToHashSet());

        Assert.True(known.Has("a+finder", "A"));
        Assert.False(known.Has("a", "A"));
        var failure = Assert.ThrowsAny<Exception>(() => result.AssertMatchesBaseline(Baseline.Empty));
        Assert.Contains("the reader asked for: child/disk.vhdx; child/parent.vhdx (not there)", failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("a")]
    [InlineData("a+finder")]
    public void AnImageWithoutThePathAtItsOffsetIsAFaultOfTheSet(string row)
    {
        Add("a", "native", shift: 2);

        Assert.Throws<InvalidDataException>(() => Read(_made.Set().Load(row), Lookup.Right));
    }

    [Fact]
    public void ATemporaryFolderThatIsTooLongIsSaid()
    {
        Add("a", "native", length: 40);

        var failure = Assert.Throws<InvalidOperationException>(() => Read(_made.Set().Load("a"), Lookup.Right));

        Assert.Contains("is too long", failure.Message, StringComparison.Ordinal);
    }

    private static (Verdict, string) Of(FixtureResult result)
    {
        var verdict = Assert.Single(result.Cases);
        return (verdict.Verdict, string.Join(',', verdict.Kinds));
    }

    private static (FixtureResult Result, string? Asked) Read(Fixture fixture, Lookup lookup)
    {
        var format = new Format(lookup);
        Observation? into = null;
        Alone.IfNeeded(() => into = FixtureReader.Read(format, fixture, [], (disks, into) => format.Read(fixture, disks, into)));
        return (Judge.Of(format, fixture, into!.ToAnswer()) with { Asked = into.Asked }, into.Asked);
    }

    /// <summary>A child that has the second MiB, and a parent that has the first, with the path of the parent in the child as its only true one.</summary>
    private string Add(string name, string form, string? child = null, int shift = 0, int length = PathLength)
    {
        var (start, separator) = form == "windows" ? ("X:\\corpus-full-path\\", "\\") : ("/corpus-full-path/", "/");
        var end = $"{separator}base{separator}parent.vhdx";
        var placeholder = start + new string('f', length - start.Length - end.Length) + end;
        var place = child ?? (form == "windows" ? "disk.vhdx" : "child/disk.vhdx");

        var (parentBytes, childBytes) = (new byte[MiB], new byte[MiB]);
        new Random(1).NextBytes(parentBytes);
        new Random(2).NextBytes(childBytes);
        var (parent, own) = (new MemoryStream(), new MemoryStream());
        using (var file = DiskImageFile.InitializeDynamic(parent, Ownership.None, 4 * MiB, null, MiB))
        {
            using (var disk = new Disk([file], Ownership.None))
            {
                disk.Content.Write(parentBytes);
            }

            using var differencing = DiskImageFile.InitializeDifferencing(own, Ownership.None, file, placeholder, "nowhere.vhdx", DateTime.UtcNow);
            using var both = new Disk([differencing, file], Ownership.None);
            both.Content.Position = MiB;
            both.Content.Write(childBytes);
        }

        var image = own.ToArray();
        var offset = image.AsSpan().IndexOf(Encoding.Unicode.GetBytes(placeholder));
        Assert.True(offset >= 0);
        File.WriteAllBytes(Path.Combine(_made.Folder, name + "-img0.vhdx"), image);
        File.WriteAllBytes(Path.Combine(_made.Folder, name + "-img1.vhdx"), parent.ToArray());

        var link = $"{{'placeholder':'{placeholder.Replace("\\", "\\\\")}','encoding':'utf-16-le','offsets':[{offset + shift}],'names':'base/parent.vhdx','form':'{form}'}}";
        File.WriteAllText(Path.Combine(_made.Folder, name + ".manifest.json"),
            ($"{{'images':[{{'file':'{name}-img0.vhdx','role':'image','container':'none','place':'{place}','full_path':{link}}},"
                + $"{{'file':'{name}-img1.vhdx','role':'parent','container':'none','place':'base/parent.vhdx'}}],"
                + $"'views':[{{'file':'{name}.jsonl'}}],'expect':{Expect}}}").Replace('\'', '"'));
        File.WriteAllLines(Path.Combine(_made.Folder, name + ".jsonl"), new[]
        {
            $"{{'disk':{{'bytes':4194304,'sector_size':512,'parent_chain':['{name}-img1.vhdx']}}}}",
            $"{{'range':[0,1048576],'sha256':'{Convert.ToHexStringLower(SHA256.HashData(parentBytes))}'}}",
            $"{{'range':[1048576,1048576],'sha256':'{Convert.ToHexStringLower(SHA256.HashData(childBytes))}'}}",
            "{'range':[2097152,2097152],'zeros':true}",
        }.Select(line => line.Replace('\'', '"')));
        return placeholder;
    }

    /// <summary>The real reader, which a wrong one is made of by what it looks for before it opens the disk.</summary>
    private sealed class Format(Lookup lookup) : ContainerFormat
    {
        public override string Name => "selftest";

        // The disk throws there.
        public override System.Collections.Generic.IReadOnlyList<Gap> Gaps => [new("past-end", "always", Defect: true)];

        protected override VirtualDisk Open(string path)
        {
            if (lookup != Lookup.Right)
            {
                using var child = new DiskImageFile(path, FileAccess.Read);
                Find(Path.GetDirectoryName(path)!, child, File.Exists);
            }

            return new Disk(path, FileAccess.Read);
        }

        protected override VirtualDisk Open(DiscFileSystem files, string path)
        {
            if (lookup != Lookup.Right)
            {
                using var child = new DiskImageFile(files.OpenFile(path, FileMode.Open, FileAccess.Read), Ownership.Dispose);
                Find(path[..Math.Max(0, path.LastIndexOf('/'))], child, files.FileExists);
            }

            return new Disk(files, path, FileAccess.Read);
        }

        private void Find(string folder, DiskImageFile child, Func<string, bool> exists)
        {
            // The last location is that of the full path.
            var stored = child.GetParentLocations().Last();
            var name = stored.Split('/', '\\')[^1];
            var wanted = lookup == Lookup.KnowsTheName ? folder.Length == 0 ? name : $"{folder}/{name}"
                : folder.Length == 0 ? stored : $"{folder}/{stored}";
            if (!exists(wanted))
            {
                throw new IOException("Parent disk not found");
            }
        }
    }
}

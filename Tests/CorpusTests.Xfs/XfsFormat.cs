using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text;
using DiscUtils.Xfs;

namespace CorpusTests.Xfs;

/// <summary>XFS.</summary>
public sealed class XfsFormat : FileSystemFormat<XfsFileSystem>
{
    private const string BigTime = "the reader does not know the bigtime form of times (volumes with that feature only)";
    private const string NoCreationTime = "version 4 of the format has no creation time, and the reader gives the change time as one (volumes of that version only)";

    // Of the superblock.
    private const int VersionOffset = 100;
    private const int IncompatibleFeaturesOffset = 216;
    private const uint BigTimeFeature = 1 << 3;

    /// <inheritdoc />
    public override string Name => "xfs";

    /// <inheritdoc />
    // The format has several counts of free blocks. The most is the sum of the groups' free blocks, those in the free lists and those of the free
    // space trees. A superblock that is up to date says the same. The least is the free blocks alone, or what Linux says, which holds some back for
    // its own work. All between is right, and the used space is the rest.
    public override SpaceRule SpaceOf(Fixture fixture, GivenSpace given, Func<string, JsonNode?> field)
    {
        var geometry = field("geometry")!;
        var log = (long)geometry["logstart"]! == 0 ? 0 : (long)geometry["logblocks"]!;
        var block = (long)geometry["blocksize"]!;
        if (((long)geometry["datablocks"]! - log) * block != given.Size)
        {
            return SpaceRule.None("Linux gives the space of the realtime device, or of a quota");
        }

        // Linux' number for a group is the sum of its three.
        var most = field("ag_geometry")!.AsArray().Sum(group => (long)group!["freeblks"]!) * block;
        var isPending = field("log_recovery") is not null;
        var apart = InListsAndTrees(fixture, isPending);
        var least = Math.Max(0, Math.Min(given.Free, most - apart));
        return new([new(given.Size - most, given.Size - least, "in use")], [new(least, most, "free")], Pending: isPending ? SpaceRule.Journal : null);
    }

    /// <summary>
    /// The space in the free lists and free space trees. After the log is applied it can be another one: then each list
    /// is taken for full.
    /// </summary>
    private static long InListsAndTrees(Fixture fixture, bool isPending)
    {
        using var disks = FixtureDisks.Open(fixture);
        var volume = disks.Image.Content;
        var superblock = new byte[512];
        volume.ReadExactly(superblock);
        var block = (long)BinaryPrimitives.ReadUInt32BigEndian(superblock.AsSpan(4));
        var groupBlocks = (long)BinaryPrimitives.ReadUInt32BigEndian(superblock.AsSpan(84));
        var groups = BinaryPrimitives.ReadUInt32BigEndian(superblock.AsSpan(88));
        var sector = BinaryPrimitives.ReadUInt16BigEndian(superblock.AsSpan(102));
        var apart = 0L;
        for (var i = 0L; i < groups; i++)
        {
            var header = new byte[64];
            volume.Position = i * groupBlocks * block + sector;
            volume.ReadExactly(header);
            apart += (isPending ? sector / sizeof(uint) : BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(48))) + BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(60));
        }

        return apart * block;
    }

    /// <inheritdoc />
    public override IReadOnlyList<Gap> Gaps =>
    [
        new("mtime", BigTime, Defect: true),
        new("atime", BigTime, Defect: true),
        new("btime", BigTime, Defect: true),
        new("btime", NoCreationTime, Defect: true),
        new("object", "the reader leaves the inode number of the Unix file information at 0", Defect: true),
        new("ctime", "no API returns the change time"),
        new("target", "no public member returns the target of a link"),
        new("xattrs", "extended attributes are not exposed"),
    ];

    /// <inheritdoc />
    public override IReadOnlyList<Gap> GapsOf(Fixture fixture)
    {
        var (hasCreationTime, hasBigTime) = TimesOf(fixture);
        return [.. Gaps.Where(gap => gap.Reason switch { BigTime => hasBigTime, NoCreationTime => !hasCreationTime, _ => true })];
    }

    /// <inheritdoc />
    protected override Encoding LabelEncoding => Encoding.Latin1;

    /// <inheritdoc />
    // The API takes one disk: a realtime device or an external log is left aside.
    protected override Func<XfsFileSystem> Opening(Fixture fixture, FixtureDisks disks)
    {
        var volume = disks.Image.Content;
        return () => new(volume);
    }

    // The disk tells it: the listing of a volume that Linux refuses does not.
    private static (bool HasCreationTime, bool HasBigTime) TimesOf(Fixture fixture)
    {
        using var disks = FixtureDisks.Open(fixture);
        var superblock = new byte[IncompatibleFeaturesOffset + sizeof(uint)];
        disks.Image.Content.ReadExactly(superblock);
        var isVersion5 = (BinaryPrimitives.ReadUInt16BigEndian(superblock.AsSpan(VersionOffset)) & 0xf) == 5;
        return (isVersion5, isVersion5 && (BinaryPrimitives.ReadUInt32BigEndian(superblock.AsSpan(IncompatibleFeaturesOffset)) & BigTimeFeature) != 0);
    }
}

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DiscUtils.Xfs;

namespace CorpusTests.Xfs;

/// <summary>XFS.</summary>
public sealed class XfsFormat : FileSystemFormat<XfsFileSystem>
{
    private const string BigTime = "the reader does not know the bigtime form of times (volumes with that feature only)";

    // Of the superblock.
    private const int VersionOffset = 100;
    private const int IncompatibleFeaturesOffset = 216;
    private const uint BigTimeFeature = 1 << 3;

    /// <inheritdoc />
    public override string Name => "xfs";

    /// <inheritdoc />
    public override IReadOnlyList<Gap> Gaps =>
    [
        new("mtime", BigTime, Defect: true),
        new("atime", BigTime, Defect: true),
        new("btime", BigTime, Defect: true),
        new("object", "the reader leaves the inode number of the Unix file information at 0", Defect: true),
        new("ctime", "no API returns the change time"),
        new("target", "no public member returns the target of a link"),
        new("xattrs", "extended attributes are not exposed"),
    ];

    /// <inheritdoc />
    public override IReadOnlyList<Gap> GapsOf(Fixture fixture) => HasBigTime(fixture) ? Gaps : [.. Gaps.Where(gap => gap.Reason != BigTime)];

    /// <inheritdoc />
    // The API takes one disk: a realtime device or an external log is left aside.
    protected override Func<XfsFileSystem> Opening(Fixture fixture, FixtureDisks disks)
    {
        var volume = disks.Image.Content;
        return () => new(volume);
    }

    // The disk tells it: the listing of a volume that Linux refuses does not.
    private static bool HasBigTime(Fixture fixture)
    {
        using var disks = FixtureDisks.Open(fixture);
        var superblock = new byte[IncompatibleFeaturesOffset + sizeof(uint)];
        disks.Image.Content.ReadExactly(superblock);
        return (BinaryPrimitives.ReadUInt16BigEndian(superblock.AsSpan(VersionOffset)) & 0xf) == 5
            && (BinaryPrimitives.ReadUInt32BigEndian(superblock.AsSpan(IncompatibleFeaturesOffset)) & BigTimeFeature) != 0;
    }
}

using System;
using System.Collections.Generic;
using System.Text;
using DiscUtils.SquashFs;

namespace CorpusTests.SquashFs;

/// <summary>squashfs.</summary>
public sealed class SquashFsFormat : FileSystemFormat<SquashFileSystemReader>
{
    /// <inheritdoc />
    public override string Name => "squashfs";

    /// <inheritdoc />
    public override IReadOnlyList<Gap> Gaps =>
    [
        new("btime", "the format has no creation time, and the reader gives the modification time as one", Defect: true),
        new("target", "no public member returns the target of a link"),
        new("xattrs", "extended attributes are not exposed"),
    ];

    /// <inheritdoc />
    protected override Encoding NameEncoding(SquashFileSystemReader fs) => Encoding.Latin1;

    /// <inheritdoc />
    // The volume can start inside the disk: the mount option says where.
    protected override Func<SquashFileSystemReader> Opening(Fixture fixture, FixtureDisks disks)
    {
        var volume = At(disks.Image.Content, fixture.MountOption("offset"));
        return () => new(volume);
    }
}

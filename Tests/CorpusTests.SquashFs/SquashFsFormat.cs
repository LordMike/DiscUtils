using System;
using System.Collections.Generic;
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
        new("target", "no public member returns the target of a link"),
        new("xattrs", "extended attributes are not exposed"),
    ];

    /// <inheritdoc />
    // One fixture has the volume 4096 bytes into the disk.
    protected override Func<SquashFileSystemReader> Opening(Fixture fixture, FixtureDisks disks)
    {
        var volume = At(disks.Image.Content, fixture.MountOption("offset"));
        return () => new(volume);
    }
}

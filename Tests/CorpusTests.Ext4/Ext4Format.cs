using System;
using System.Collections.Generic;
using DiscUtils;
using DiscUtils.Ext;

namespace CorpusTests.Ext4;

/// <summary>ext4.</summary>
public sealed class Ext4Format : FileSystemFormat<ExtFileSystem>
{
    /// <inheritdoc />
    public override string Name => "ext4";

    /// <inheritdoc />
    public override IReadOnlyList<Gap> Gaps =>
    [
        new("mtime", "the reader takes the 32-bit seconds alone", TimeSpan.FromSeconds(1), Defect: true),
        new("atime", "the reader takes the 32-bit seconds alone", TimeSpan.FromSeconds(1), Defect: true),
        new("btime", "the reader gives the inode's change time as the creation time", Defect: true),
        new("ctime", "no API returns the change time"),
        new("target", "no public member returns the target of a link"),
        new("xattrs", "extended attributes are not exposed"),
    ];

    /// <inheritdoc />
    // The API takes one disk: an external journal, or the volume behind an image of a journal, is left aside.
    protected override Func<ExtFileSystem> Opening(Fixture fixture, FixtureDisks disks)
    {
        var volume = disks.Image.Content;
        return () => new(volume, new FileSystemParameters());
    }
}

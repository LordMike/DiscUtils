using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text;
using DiscUtils;
using DiscUtils.Ext;

namespace CorpusTests.Ext4;

/// <summary>ext4.</summary>
public sealed class Ext4Format : FileSystemFormat<ExtFileSystem>
{
    // Features in the superblock.
    private const uint NeedsRecovery = 0x4;
    private const uint Wide = 0x80;
    private const uint HasOrphans = 0x10000;

    /// <inheritdoc />
    public override string Name => "ext4";

    /// <inheritdoc />
    // The free blocks are the sum of the groups' counts. A reader can leave out those that are for the superuser alone, and Linux leaves out a
    // few more. The used blocks are all others, with the metadata that Linux takes from the size or without it.
    public override SpaceRule SpaceOf(Fixture fixture, GivenSpace given, Func<string, JsonNode?> field)
    {
        using var disks = FixtureDisks.Open(fixture);
        var superblock = new byte[1024];
        disks.Image.Content.Position = 1024;
        disks.Image.Content.ReadExactly(superblock);
        uint At(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(superblock.AsSpan(offset));

        var incompatible = At(0x60);
        long Blocks(int low, int high) => (long)(At(low) + ((incompatible & Wide) != 0 ? (ulong)At(high) << 32 : 0)) * (1024L << (int)At(0x18));
        var reserve = Blocks(0x08, 0x154);

        // Mounted so, Linux leaves the journal alone, and its numbers are those on the disk.
        var isAsOnDisk = field("mount_options")!.AsArray().Any(option => (string?)option is "norecovery" or "noload");
        return new(
            [new(given.Used, "in use"), new(Blocks(0x04, 0x150) - given.Free, "in use, with the metadata")],
            [new(given.Free, "all that is free"), new(Math.Max(0, given.Free - reserve), "without the reserve"), new(given.Available, "what a user gets")],
            Pending: (incompatible & NeedsRecovery) != 0 && !isAsOnDisk ? SpaceRule.Journal
                : At(0xE8) != 0 || (At(0x64) & HasOrphans) != 0 ? "orphans"     // deleted or cut files, whose blocks Linux frees when it mounts
                : null);
    }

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
    protected override Encoding LabelEncoding => Encoding.Latin1;

    /// <inheritdoc />
    // The API takes one disk: an external journal, or the volume behind an image of a journal, is left aside.
    protected override Func<ExtFileSystem> Opening(Fixture fixture, FixtureDisks disks)
    {
        var volume = disks.Image.Content;
        return () => new(volume, new FileSystemParameters());
    }
}

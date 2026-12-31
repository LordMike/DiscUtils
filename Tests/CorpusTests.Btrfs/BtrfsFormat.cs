using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using DiscUtils.Btrfs;

namespace CorpusTests.Btrfs;

/// <summary>btrfs.</summary>
public sealed class BtrfsFormat : FileSystemFormat<BtrfsFileSystem>
{
    private const string RootReason = "the reader does not read the inode of the root folder: it makes up the mode, and gives the current time";

    // The free space tree and that it is valid, verity, and the block group tree.
    private const ulong KnownReadOnlyFeatures = 0xf;

    /// <inheritdoc />
    public override string Name => "btrfs";

    /// <inheritdoc />
    // The used space is the sum of the block groups' used bytes, with all copies, in units of the data's copies. Linux adds a reserve that
    // it estimates, but not when it is mounted to read alone and without the log. The free space has no one answer: how much fits depends on
    // the chunks that are still to be made.
    public override SpaceRule SpaceOf(Statfs given, Func<string, JsonNode?> field)
    {
        var features = Convert.ToUInt64((string?)field("features")!["compat_ro"], 16);
        return !field("mount_options")!.AsArray().Any(option => (string?)option == "rescue=nologreplay") ? SpaceRule.None("Linux counts a reserve as used that it estimates")
            : (features & ~KnownReadOnlyFeatures) != 0 ? SpaceRule.None("Linux takes all block groups as full where it does not know a feature")
            : new([new(given.Used, "in use")], []);
    }

    /// <inheritdoc />
    public override IReadOnlyList<Gap> Gaps =>
    [
        new("btime", "the reader gives the inode's change time as the creation time", Defect: true),
        new("object", "the reader gives the place of the folder's entry as the inode number", Defect: true),
        new("mode_octal", RootReason, Defect: true, Path: "/"),
        new("mtime", RootReason, Defect: true, Path: "/"),
        new("atime", RootReason, Defect: true, Path: "/"),
        new("ctime", "no API returns the change time"),
        new("target", "no public member returns the target of a link"),
        new("xattrs", "extended attributes are not exposed"),
    ];

    /// <inheritdoc />
    // The reader gets one disk of a volume of several. What it does wrong with that counts, but it is never right: it reads whole what the one
    // disk happens to hold, and it can refuse because the others are missing and not because of the fault.
    public override Aside? Beside(Fixture fixture, ExpectCase known, JsonObject? volume) =>
        fixture.Images.Count > 1 ? Aside.NotTested : null;

    /// <inheritdoc />
    // The API takes one disk: the others of a volume are left aside. Linux was told which subvolume to show, and always checks the checksums.
    protected override Func<BtrfsFileSystem> Opening(Fixture fixture, FixtureDisks disks)
    {
        var volume = disks.Image.Content;
        var options = new BtrfsFileSystemOptions
        {
            SubvolumeId = ulong.Parse(fixture.NeedMountOption("subvolid"), CultureInfo.InvariantCulture),
            VerifyChecksums = true,
        };
        return () => new(volume, options);
    }
}

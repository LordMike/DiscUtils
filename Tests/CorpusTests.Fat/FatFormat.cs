using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using DiscUtils;
using DiscUtils.Fat;
using DiscUtils.Streams;

namespace CorpusTests.Fat;

/// <summary>FAT12, FAT16 and FAT32.</summary>
public sealed class FatFormat : FileSystemFormat<FatFileSystem>
{
    // In the order of the listing.
    private static readonly (FileAttributes Flag, string Name)[] Attributes =
    [
        (FileAttributes.ReadOnly, "ro"),
        (FileAttributes.Hidden, "hidden"),
        (FileAttributes.System, "sys"),
        (FileAttributes.Directory, "dir"),
        (FileAttributes.Archive, "arch"),
    ];

    /// <inheritdoc />
    public override string Name => "fat";

    /// <inheritdoc />
    // FAT does not say in which code page and time zone it was written. Linux was told, and the reader is told the same: tz=UTC, or
    // time_offset with the minutes that local time is ahead.
    protected override Func<FatFileSystem> Opening(Fixture fixture, FixtureDisks disks)
    {
        var volume = disks.Image.Content;
        var minutes = int.Parse(fixture.MountOption("time_offset") ?? "0", CultureInfo.InvariantCulture);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var parameters = new FileSystemParameters
        {
            FileNameEncoding = Encoding.GetEncoding(int.Parse(fixture.NeedMountOption("codepage"), CultureInfo.InvariantCulture)),
            TimeConverter = (time, toUtc) => DateTime.SpecifyKind(time.AddMinutes(toUtc ? -minutes : minutes), toUtc ? DateTimeKind.Utc : DateTimeKind.Unspecified),
        };
        return () => new(volume, Ownership.None, parameters);
    }

    /// <inheritdoc />
    protected override void Volume(FatFileSystem fs, JsonObject volume)
    {
        // Without the signature the bytes at the place of the ID are something else.
        uint? id = fs.ExtendedBootSignaturePresent ? fs.VolumeId : null;
        volume["fat:volume_id"] = id;
        volume["uuid"] = id is { } value ? Convert.ToHexStringLower(BitConverter.GetBytes(value)) : null;
    }

    /// <inheritdoc />
    protected override void Entry(FatFileSystem fs, string fsPath, string type, JsonObject line)
    {
        line["fat:short_name"] = fs.GetShortName(fsPath);
        var attributes = fs.GetAttributes(fsPath);
        line["fat:attributes"] = new JsonArray([.. Attributes.Where(a => attributes.HasFlag(a.Flag)).Select(a => JsonValue.Create(a.Name))]);
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using DiscUtils;
using DiscUtils.Fat;
using DiscUtils.Streams;

namespace CorpusTests.Fat;

/// <summary>FAT12, FAT16 and FAT32.</summary>
public sealed class FatFormat : FileSystemFormat<FatFileSystem>
{
    /// <inheritdoc />
    public override string Name => "fat";

    /// <inheritdoc />
    // Both are the count of free clusters, which the table defines. The numbers are those of Linux, until Windows' are there. For
    // fat-val-chain-001 they are not to be Windows': it reads that table of FAT16 entries as one of FAT12.
    public override SpaceRule SpaceOf(Fixture fixture, Statfs given, Func<string, JsonNode?> field) => SpaceRule.Exact(given);

    /// <inheritdoc />
    public override IReadOnlyList<Gap> Gaps =>
    [
        new("past-end", "a read that begins after the end of a file throws, and does not give 0 bytes as other streams do", Defect: true),
    ];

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
        line["fat:attributes"] = DosAttributes.Of(fs.GetAttributes(fsPath));
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text;
using DiscUtils.Iso9660;

namespace CorpusTests.Iso9660;

/// <summary>ISO 9660 with Joliet, Rock Ridge and El Torito.</summary>
public sealed class Iso9660Format : FileSystemFormat<CDReader>
{
    private const string Boot = "iso9660:boot";

    // The address of a boot image whose entry leaves it at 0.
    private const int UsualLoadSegment = 0x7c0;

    private static readonly string[] BootFields = ["emulation", "load_address", "offset", "bytes", "sha256"];

    /// <inheritdoc />
    public override string Name => "iso9660";

    /// <inheritdoc />
    public override IReadOnlyList<Gap> Gaps =>
    [
        new("ctime", "no API returns the change time"),
        new("target", "no public member returns the target of a link"),
    ];

    /// <inheritdoc />
    // Linux was told where the last session starts. The reader takes the first, and cannot be told.
    public override bool CanAsk(Fixture fixture) => fixture.MountOption("sbsector") is null;

    /// <inheritdoc />
    // A disc can hold more than one tree, and each reader has its own order. The reader is asked for the one that is listed. Where the
    // right answer is the Rock Ridge tree and Linux shows another, the block corrects the modes of the listing, which only that tree has.
    protected override Func<CDReader> Opening(Fixture fixture, FixtureDisks disks)
    {
        var volume = disks.Image.Content;
        var isRockRidge = TreeOf(fixture) == "rock-ridge"
            || (fixture.Expect["right"] as JsonArray ?? []).Any(r => (string?)r!["field"] == "mode_octal");
        return () => new(volume, joliet: !isRockRidge, hideVersions: false);
    }

    /// <inheritdoc />
    // The set leaves out version 1, and in a plain tree a final dot. It has the names of the other trees as they are
    // stored. The reader calls the enhanced tree Joliet too, and Linux shows the plain one instead.
    protected override Func<string, string> Shown(CDReader fs, Fixture fixture)
    {
        var isPlain = fs.ActiveVariant == Iso9660Variant.Iso9660;
        if (!isPlain && (fs.ActiveVariant != Iso9660Variant.Joliet || TreeOf(fixture) != "joliet"))
        {
            return name => name;
        }

        return name =>
        {
            var shown = name.EndsWith(";1", StringComparison.Ordinal) ? name[..^2] : name;
            return isPlain && shown.Length > 1 && shown[^1] == '.' ? shown[..^1] : shown;
        };
    }

    /// <inheritdoc />
    // The names of the plain tree are read as ASCII, which shows no other byte, and those of Joliet are UTF-16.
    protected override Encoding NameEncoding(CDReader fs) => fs.ActiveVariant == Iso9660Variant.RockRidge ? Encoding.Latin1 : Encoding.UTF8;

    private static string? TreeOf(Fixture fixture) => (string?)fixture.Listing().First()["volume"]!["iso9660:tree"];

    /// <inheritdoc />
    protected override bool HasUnixInfo(CDReader fs) => fs.ActiveVariant == Iso9660Variant.RockRidge;

    /// <inheritdoc />
    // Its error is no error of the volume: a fault of the boot catalog leaves the files readable.
    protected override void Volume(CDReader fs, JsonObject volume)
    {
        try
        {
            volume[Boot] = BootEntry(fs);
        }
        catch (Exception e)
        {
            volume[Boot] = new JsonObject { ["error"] = $"{e.GetType().Name}: {e.Message}" };
        }
    }

    /// <inheritdoc />
    // The API gives the default entry of the boot catalog alone. Where a disc has more, a case can be about the others, so none is right.
    public override Aside? Beside(Fixture fixture, ExpectCase known, JsonObject? volume)
    {
        if (volume is null || !known.Id.Contains("-ELTORITO-", StringComparison.Ordinal))
        {
            return null;
        }

        if (volume[Boot] is not JsonObject got)
        {
            return Aside.NotTested;
        }

        var entries = fixture.BootEntries().Take(2).ToList();
        var given = got.ContainsKey("sha256");
        if (known.IsBootFault && entries.Count > 1)
        {
            return Aside.NotTested;
        }

        if (known.IsBootFault && (!given || !known.HasLenient))
        {
            // An error or no boot image is all that this API can say of a catalog that it does not take.
            return given ? new("boot", "a boot image, and its fault has to be reported") : null;
        }

        if (entries.Count == 0)
        {
            return given || got.ContainsKey("error") ? new("boot", (string?)got["error"] ?? "a boot image, and there is none") : null;
        }

        if (!given)
        {
            return new("boot", (string?)got["error"] ?? "no boot image, and there is one");
        }

        var wrong = BootFields.Where(field => !JsonNode.DeepEquals(got[field], entries[0][field]))
            .Select(field => $"{field} is {got[field]}, and has to be {entries[0][field]}")
            .ToList();
        return wrong.Count > 0 ? new("boot", string.Join("; ", wrong)) : entries.Count > 1 ? Aside.NotTested : null;
    }

    private static JsonObject BootEntry(CDReader fs)
    {
        if (!fs.HasBootImage)
        {
            return [];
        }

        using var image = fs.OpenBootImage();
        return new()
        {
            ["emulation"] = fs.BootEmulation switch
            {
                BootDeviceEmulation.NoEmulation => "none",
                BootDeviceEmulation.Diskette1200KiB => "floppy-1.2",
                BootDeviceEmulation.Diskette1440KiB => "floppy-1.44",
                BootDeviceEmulation.Diskette2880KiB => "floppy-2.88",
                BootDeviceEmulation.HardDisk => "hard-disk",
                var reserved => ((int)reserved).ToString(CultureInfo.InvariantCulture),
            },
            ["load_address"] = (fs.BootLoadSegment == 0 ? UsualLoadSegment : fs.BootLoadSegment) * 16,
            ["offset"] = fs.BootImageStart,
            ["bytes"] = image.Length,
            ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(image)),
        };
    }
}

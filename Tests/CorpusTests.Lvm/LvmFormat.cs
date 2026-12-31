using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DiscUtils;
using DiscUtils.Lvm;

namespace CorpusTests.Lvm;

/// <summary>LVM2: the objects are the logical volumes, /group/volume.</summary>
public sealed partial class LvmFormat : CorpusFormat<IReadOnlyList<LogicalVolumeInfo>>
{
    private const string TypePrefix = "Linux LVM ";

    private const string UnknownGroup = "/?/";

    /// <inheritdoc />
    public override string Name => "lvm";

    /// <inheritdoc />
    public override IReadOnlyList<Gap> Gaps =>
    [
        new("label", "no API returns the name of the volume group"),
        new("uuid", "no API returns the ID of the volume group"),
        new("past-end", "a read that begins after the end of a volume throws, and does not give 0 bytes as other streams do", Defect: true),
    ];

    /// <inheritdoc />
    // The API has no way to say that there is no volume group.
    public override bool EmptyMeansRefused => true;

    /// <inheritdoc />
    // The API gives no physical volume, no group, and of the logical volumes those that are not hidden.
    public override bool CanSee(JsonObject expectedLine) => IsLogicalVolume(expectedLine)
        && (expectedLine["lvm:lv_role"] is JsonArray roles
            ? roles.Any(role => (string?)role == "public")
            : !HiddenName().IsMatch((string)expectedLine["path"]!));

    /// <inheritdoc />
    // A pool is private, and shown by most versions of LVM. The parts of a volume have more roles, and are always hidden.
    public override bool MayGive(JsonObject expectedLine) => CanSee(expectedLine)
        || IsLogicalVolume(expectedLine) && expectedLine["lvm:lv_role"] is JsonArray { Count: 1 };

    /// <inheritdoc />
    // All disks of a fixture are physical volumes.
    protected override Func<IReadOnlyList<LogicalVolumeInfo>> Opening(Fixture fixture, FixtureDisks disks)
    {
        var volumes = disks.All;
        return () => [.. new LogicalVolumeManager(volumes).GetLogicalVolumes()];
    }

    /// <inheritdoc />
    protected override void Observe(IReadOnlyList<LogicalVolumeInfo> reader, Fixture fixture, Observation into)
    {
        var free = into.Expected.ToList();
        for (var i = 0; i < reader.Count; i++)
        {
            var volume = reader[i];
            var line = into.Add($"{UnknownGroup}{i}");
            if (into.Step("lstat", line, () => Describe(volume, line, free)))
            {
                into.Content(line, reader, Opening(i));
            }
        }
    }

    // A lambda in the loop would hold the volume.
    private static Func<IReadOnlyList<LogicalVolumeInfo>, Stream> Opening(int index) => volumes => volumes[index].Open();

    private static void Describe(LogicalVolumeInfo volume, JsonObject line, List<ExpectedObject> free)
    {
        // "Linux LVM <name>", and the reason in brackets when it cannot be opened.
        var type = volume.TypeAsString;
        if (type is null || !type.StartsWith(TypePrefix, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"The type of the volume is '{type}'.");
        }

        line["path"] = PathOf(type[TypePrefix.Length..].Split(' ')[0], volume, free);
        line["type"] = "blockdev";
        line["size"] = volume.Length;
    }

    private static bool IsLogicalVolume(JsonObject line) => ((string)line["path"]!).Count(c => c == '/') == 2;

    // The names that LVM keeps for the parts of volumes, for objects that are listed without their role.
    [GeneratedRegex(@"_(rimage|rmeta|mimage|mlog|cpool|cdata|cmeta|corig|cvol|tdata|tmeta|vdata|iorig|imeta|wcorig|pmspare)(_\d+)?$|/pvmove\d+$")]
    private static partial Regex HiddenName();

    // The API does not say which group a volume is of. It is the object of the listing with the name, and where two groups have the name
    // the one with the ID. Each object is taken once: a path can be listed twice.
    private static string PathOf(string name, LogicalVolumeInfo volume, List<ExpectedObject> free)
    {
        var found = free
            .Where(e => e.Path.EndsWith("/" + name, StringComparison.Ordinal))
            .OrderByDescending(e => IdentityOf(e.VolumeId) == volume.Identity)
            .ThenByDescending(e => e.Size == volume.Length)
            .FirstOrDefault();
        if (found is null)
        {
            return UnknownGroup + name;
        }

        free.Remove(found);
        return found.Path;
    }

    // The reader makes a GUID of the first 16 characters of the ID.
    private static string? IdentityOf(string? uuid)
    {
        if (uuid is null || uuid.Replace("-", "") is not { Length: >= 16 } id)
        {
            return null;
        }

        var bytes = Encoding.Latin1.GetBytes(id[..16]);
        bytes[7] = (byte)((bytes[7] | 0x40) & 0x4f);
        bytes[8] = (byte)((bytes[8] | 0x80) & 0xbf);
        return $"VLG{new Guid(bytes):B}";
    }
}

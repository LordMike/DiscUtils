using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using DiscUtils;
using DiscUtils.ApplePartitionMap;
using DiscUtils.Partitions;

namespace CorpusTests.Partitions;

/// <summary>Partition tables: the objects are the partitions, /number. The class of the table that the fixture is about reads it: nothing is detected.</summary>
public sealed class PartitionsFormat : CorpusFormat<PartitionsFormat.Partitioned>
{
    internal const string Gpt = "gpt";

    private const string Mbr = "mbr";

    private const string Apm = "apm";

    private const byte ProtectiveType = 0xEE;

    private const string VolumePath = "volume";

    private const string AppleMapType = "Apple_partition_map";

    /// <summary>The first partition in a logical drive of an MBR.</summary>
    private const int FirstLogical = 5;

    /// <summary>The place in the map of the first entry that <see cref="PartitionMap" /> gives: it takes the one before it to be the map's own.</summary>
    private const int FirstAppleEntry = 2;

    /// <summary>A table and its partitions. The list is read with the table: a chain of logical partitions is followed only then.</summary>
    /// <param name="Table">The table.</param>
    /// <param name="Partitions">Its partitions.</param>
    /// <param name="Disk">The disk it is on.</param>
    public sealed record Partitioned(PartitionTable Table, IReadOnlyList<PartitionInfo> Partitions, Stream Disk);

    /// <inheritdoc />
    public override string Name => "partitions";

    private static readonly Gap[] AppleGaps =
    [
        new("partitions:name", "of an Apple map no public API returns the name of an entry"),
        new("partitions:flags", "of an Apple map no public API returns the status of an entry"),
    ];

    private static readonly Gap[] AllGaps =
    [
        new("past-end", "a read that begins after the end of a partition throws, and does not give 0 bytes as other streams do", Defect: true),
    ];

    /// <inheritdoc />
    // The last three are of single objects or of a part of a value: they are here for the report, and no field is left out for them.
    public override IReadOnlyList<Gap> Gaps =>
    [
        .. AllGaps,
        .. AppleGaps,
        new("the entry of an Apple map for itself", "the API gives the partitions of users, and leaves the first entry out"),
        new("the number of a GPT entry", "the API gives the used entries in their order, and not which entries they are"),
        new("the boot byte of an MBR", "the API says only whether a partition is active"),
    ];

    /// <inheritdoc />
    public override IReadOnlyList<Gap> GapsOf(Fixture fixture) => TableOf(fixture) switch
    {
        Apm => [.. AllGaps, .. AppleGaps],
        _ => AllGaps,
    };

    /// <inheritdoc />
    // An Apple map lists itself, and the API gives the partitions of users.
    public override bool CanSee(JsonObject expectedLine) => (string?)expectedLine["partitions:type"] != AppleMapType;

    /// <inheritdoc />
    public override bool MayGive(JsonObject expectedLine) => true;

    /// <inheritdoc />
    // It is about nothing but the number of an entry.
    public override Aside? Beside(Fixture fixture, ExpectCase known, JsonObject? volume) =>
        known.Id is "PARTITIONS-VAL-GPT-014" ? Aside.NotTested : null;

    /// <summary>The kind of the table that a fixture is about. A disk can have several, so the test says which, as a user of the classes does.</summary>
    internal static string TableOf(Fixture fixture) => fixture.Name.Split('-') switch
    {
        // A broken disk can have no listing: its name says the kind. A valid one can be named for a table beside the one that is read.
        [_, not "val", var kind, ..] when kind != "mixed" => kind,
        // A disk without a table has none to tell. Its name says which one a reader could see there.
        [_, _, var kind, ..] => AnswersOf(fixture, VolumePath, "partitions:table").LastOrDefault() ?? (kind == "mixed" ? throw new InvalidDataException($"{fixture.Name} has no kind of table.") : kind),
        _ => throw new InvalidDataException($"The name of {fixture.Name} says no kind of table."),
    };

    /// <summary>The kind that a class of the library reads.</summary>
    internal static string KindOf(PartitionTable table) => table switch
    {
        BiosPartitionTable => Mbr,
        GuidPartitionTable => Gpt,
        _ => Apm,
    };

    /// <summary>Opens the table with the class of its kind.</summary>
    private static PartitionTable Open(string kind, Stream content, Geometry geometry) => kind switch
    {
        Mbr => new BiosPartitionTable(content, geometry),
        Gpt => new GuidPartitionTable(content, geometry),
        Apm => new PartitionMap(content),
        _ => throw new InvalidDataException($"Unknown kind of table '{kind}'."),
    };

    /// <inheritdoc />
    protected override Func<Partitioned> Opening(Fixture fixture, FixtureDisks disks)
    {
        var kind = TableOf(fixture);
        var content = disks.Image.Content;
        var geometry = Geometry.LbaAssistedBiosGeometry(content.Length, fixture.SectorSize);
        return () =>
        {
            var table = Open(kind, content, geometry);
            return new(table, table.Partitions, content);
        };
    }

    /// <inheritdoc />
    protected override void Observe(Partitioned reader, Fixture fixture, Observation into)
    {
        into.Step("lstat", into.Volume, () => Describe(reader.Table, into.Volume));
        var numbers = NumbersOf(reader, fixture);
        for (var i = 0; i < reader.Partitions.Count; i++)
        {
            var partition = reader.Partitions[i];
            if (partition is BiosPartitionInfo { BiosType: ProtectiveType } || partition.Table is PartitionMap && partition.SectorCount == 0)
            {
                continue;    // the listing has no line for it
            }

            var line = into.Add($"/{numbers[i]}");
            if (into.Step("lstat", line, () => Describe(partition, line, fixture)))
            {
                Content(reader, i, line, into);
            }
        }
    }

    private static void Content(Partitioned reader, int index, JsonObject line, Observation into)
    {
        var size = (long)line["size"]!;
        long? streamed = null;
        into.Content(line, reader, table =>
        {
            var stream = table.Partitions[index].Open();
            streamed = stream.Length;
            if (size < 0)
            {
                line["size"] = Math.Max(stream.Length, 0);    // what is hashed: the size is wrong, and the content need not be
            }

            return stream;
        });

        // Of a partition that goes past the end of the disk the stream can end there or where the table says. All else is one wrong size of two.
        var onDisk = Math.Max(0, Math.Min(size, reader.Disk.Length - (long)line["partitions:start"]!));
        if (streamed < onDisk || streamed > Math.Max(size, 0))
        {
            line["size"] = $"{size}, and {streamed} of its stream";
        }
    }

    private static void Describe(PartitionTable table, JsonObject volume)
    {
        volume["partitions:table"] = KindOf(table);
        volume["uuid"] = table switch
        {
            // The signature is the first four bytes of the GUID.
            BiosPartitionTable => table.DiskGuid.ToString("N")[..8],
            GuidPartitionTable => table.DiskGuid.ToString("D"),
            _ => null,
        };
    }

    private static void Describe(PartitionInfo partition, JsonObject line, Fixture fixture)
    {
        var sectorSize = fixture.SectorSize;
        line["type"] = "file";
        line["size"] = BytesOf(partition.SectorCount, sectorSize);
        line["partitions:start"] = BytesOf(partition.FirstSector, sectorSize);
        line["partitions:type"] = partition switch
        {
            BiosPartitionInfo => $"0x{partition.BiosType:x}",
            GuidPartitionInfo => partition.GuidType.ToString("D"),
            _ => partition.TypeAsString,
        };
        switch (partition)
        {
            case BiosPartitionInfo bios:
                // Active is 0x80 alone. A partition that is not has any other byte, which the API does not tell: it is the one of the answer.
                line["partitions:flags"] = bios.IsActive ? "0x80"
                    : AnswersOf(fixture, (string)line["path"]!, "partitions:flags").LastOrDefault(flags => flags != "0x80") ?? "0x0";
                break;
            case GuidPartitionInfo guid:
                line["partitions:id"] = guid.Identity.ToString("D");
                line["partitions:name"] = guid.Name;
                line["partitions:flags"] = $"0x{guid.Attributes:x}";
                break;
        }
    }

    // A damaged table can say any number of sectors.
    private static long BytesOf(long sectors, int sectorSize) => (long)Int128.Clamp((Int128)sectors * sectorSize, long.MinValue, long.MaxValue);

    private static string[] NumbersOf(Partitioned reader, Fixture fixture)
    {
        switch (reader.Table)
        {
            case BiosPartitionTable:
                var logical = FirstLogical;
                return [.. reader.Partitions.Cast<BiosPartitionInfo>().Select(p => $"{(p.IsPrimary ? p.PrimaryIndex + 1 : logical++)}")];
            case GuidPartitionTable:
                // The API leaves unused entries out and does not say which entry a partition is. It is the one of the listing with the ID.
                var free = fixture.Listing().Skip(1).Concat(ChangesOf(fixture).Where(change => change["line"] is JsonObject).Select(LineOf)).ToList();
                // The order of the entries is the reader's own: one that is out of order has no number.
                var last = 0;
                return [.. reader.Partitions.Cast<GuidPartitionInfo>().Select((p, i) =>
                    TakeNumber(free, p, fixture.SectorSize) is { } number && number > last ? $"{last = number}" : $"?{i}")];
            default:
                return [.. reader.Partitions.Select((_, i) => $"{i + FirstAppleEntry}")];
        }
    }

    // Each line is taken once: a table can have an ID twice.
    private static int? TakeNumber(List<JsonObject> free, GuidPartitionInfo partition, int sectorSize)
    {
        var line = free
            .Where(l => (string?)l["partitions:id"] == partition.Identity.ToString("D"))
            .OrderByDescending(l => (long?)l["partitions:start"] == BytesOf(partition.FirstSector, sectorSize))
            .FirstOrDefault();
        if (line is null)
        {
            return null;
        }

        free.Remove(line);
        return int.Parse(((string)line["path"]!)[1..], CultureInfo.InvariantCulture);
    }

    /// <summary>The values that the answers give a field: the listing's, then those of the changes to it.</summary>
    private static IEnumerable<string> AnswersOf(Fixture fixture, string path, string field)
    {
        var listed = path == VolumePath
            ? fixture.Listing().Take(1).Select(line => line["volume"]?[field])
            : fixture.Listing().Skip(1).Where(line => (string?)line["path"] == path).Select(line => line[field]);
        var changed = ChangesOf(fixture).Where(change => (string)change["path"]! == path)
            .Select(change => change["line"] is { } line ? line[field] : change["field"] is { } name && (string)name! == field ? change["value"] : null);
        return listed.Concat(changed).OfType<JsonValue>().Select(value => (string)value!);
    }

    private static JsonObject LineOf(JsonObject change)
    {
        var line = change["line"]!.DeepClone().AsObject();
        line["path"] = (string)change["path"]!;
        return line;
    }

    private static IEnumerable<JsonObject> ChangesOf(Fixture fixture) => (fixture.Expect["right"] as JsonArray ?? [])
        .Concat(fixture.Expect["cases"]!.AsArray().SelectMany(entry => entry!["lenient"] as JsonArray ?? []))
        .Select(change => change!.AsObject());
}

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DiscUtils.Ntfs;
using DiscUtils.Ntfs.Internals;
using DiscUtils.Streams;

namespace CorpusTests.Ntfs;

/// <summary>
/// NTFS. The times and attributes of an object are the file's own, from GetFileStandardInformation. Those of the common API are the folder
/// entry's, and are compared with that. The named streams are compared by name, size, content and clusters.
/// </summary>
public sealed class NtfsFormat : FileSystemFormat<NtfsFileSystem>
{
    private const string Runs = "ntfs:runs";

    private const string Security = "ntfs:security_descriptor";

    private const string Reparse = "ntfs:reparse";

    private const string ObjectId = "ntfs:object_id";

    private const string Streams = "ntfs:streams";

    private const string Index = "ntfs:index";

    /// <summary>What the common API gives of the folder's entry.</summary>
    private static readonly string[] IndexFields = ["mtime", "atime", "btime", "attributes"];

    private const uint SymbolicLink = 0xA000000C;

    /// <summary>The hex digits of the object ID itself, without the IDs of its birth.</summary>
    private const int ObjectIdDigits = 32;

    /// <summary>The length of a time of the listing, such as 2026-12-30T00:05:09.3015772Z.</summary>
    private const int SevenDigits = 28;

    private static readonly string[] TimeFields = ["mtime", "atime", "ctime", "btime"];

    private const string Extended = "it is about extended attributes, which no API gives";

    /// <summary>Cases about what no API gives. What their files have beside it is compared, and would make them right.</summary>
    private static readonly Dictionary<string, string> NoApi = new(StringComparer.Ordinal)
    {
        ["NTFS-VAL-EA-001"] = Extended,
        ["NTFS-VAL-EA-002"] = "it is about the size of the extended attributes in the folder's entry, which no API gives",
        ["NTFS-VAL-EA-003"] = Extended,
        ["NTFS-VAL-EA-004"] = Extended,
    };

    // By their bits, in the order of these. The set's own words.
    private static readonly (uint Bit, string Word)[] Attributes =
    [
        (0x1, "readonly"), (0x2, "hidden"), (0x4, "system"), (0x10, "directory"), (0x20, "archive"), (0x40, "device"), (0x80, "normal"),
        (0x100, "temporary"), (0x200, "sparse_file"), (0x400, "reparse_point"), (0x800, "compressed"), (0x1000, "offline"),
        (0x2000, "not_content_indexed"), (0x4000, "encrypted"), (0x8000, "integrity_stream"), (0x10000, "virtual"), (0x20000, "no_scrub_data"),
        (0x40000, "ea"), (0x80000, "pinned"), (0x100000, "unpinned"), (0x400000, "recall_on_data_access"),
    ];

    private static readonly Dictionary<uint, string> Tags = new()
    {
        [0xA0000003] = "mount_point",
        [SymbolicLink] = "symlink",
        [0x80000017] = "wof",
        [0x80000013] = "dedup",
        [0x8000001B] = "app_exec_link",
        [0xA000001D] = "lx_symlink",
        [0x80000023] = "af_unix",
    };

    /// <inheritdoc />
    public override string Name => "ntfs";

    /// <inheritdoc />
    public override IReadOnlyList<Gap> Gaps =>
    [
        new("xattrs", "no API gives the extended attributes"),
        new("owner", "it is the security descriptor in words; ntfs:security_descriptor is compared by its parts"),
        new("target", "no API gives the target of a link or junction; the raw data of the reparse point, which holds it, is compared"),
        new("ntfs:path_raw", "it is the path in UTF-16; the path and, where it is no valid UTF-16, name_raw are compared"),
        new("the birth IDs of ntfs:object_id", "only the ID itself is compared: the three IDs of its birth are in an index that no API gives"),
        new("the place of ntfs:runs in the file", "the runs are compared as clusters on the disk alone: the API gives no place in the file, and no runs of a folder or of a folder's streams"),
        new("the allocated size of ntfs:streams, and the content of a stream with holes", "name, size, clusters and all other content are compared: the reader's stream is hashed whole, holes and all"),
        new("ntfs:allocated", "no API gives the allocated size; the runs are compared"),
        new("ntfs:valid_length", "no API gives it for a path; the content behind it is compared"),
        new("ntfs:compression", "no API gives the algorithm; the attributes and the content are compared"),
        new("ntfs:case_sensitive", "no API gives the flag of a folder"),
        new("ntfs:content_through_reparse", "no API gives it apart from the content, which is compared"),
        new("times and attributes of the common API", "GetLastWriteTimeUtc, GetAttributes and the others give those of the folder's entry, which can be old, where Windows gives the file's own. They are compared with the entry, as ntfs:index, and the file's own with GetFileStandardInformation", Defect: true),
        new("ntfs:index size, allocated, ctime, ea_size and reparse_tag", "no API gives them of a folder's entry"),
        new("ntfs:index_after", "no API gives what a folder's entry says of a file"),
        new("ntfs:links", "no API gives all paths of a file; each path, the link count and the file's ID are compared"),
        new("ntfs:need_ea", "no API gives the extended attributes"),
        new("ntfs:record_size", "no API gives it"),
        new("ntfs:mft_cluster", "no API gives it"),
        new("ntfs:mft_mirror_cluster", "no API gives it"),
        new("ntfs:mft_valid_length", "no API gives it"),
        new("ntfs:log_version", "no API gives it"),
        new("ntfs:free_clusters", "the test of the used and free space compares it"),
        .. NoApi.Select(known => new Gap(known.Key, $"not tested: {known.Value}")),
    ];

    /// <inheritdoc />
    // Both are counts of the bitmap's bits, as Windows gives them.
    public override SpaceRule SpaceOf(Fixture fixture, GivenSpace given, Func<string, JsonNode?> field) => SpaceRule.Exact(given);

    /// <inheritdoc />
    public override Aside? Beside(Fixture fixture, ExpectCase known, JsonObject? volume) => NoApi.ContainsKey(known.Id) ? Aside.NotTested : null;

    /// <inheritdoc />
    // Windows does not open these to look, so that the listing has nothing of them.
    public override bool CanSee(JsonObject expectedLine) =>
        expectedLine["errors"] is not JsonObject errors || (string?)errors["open"] is not ("ERROR_INVALID_REPARSE_DATA" or "WIN32_4393");

    /// <inheritdoc />
    public override JsonObject AsAsked(JsonObject expectedLine)
    {
        var line = expectedLine.DeepClone().AsObject();
        if (line["volume"] is JsonObject volume)
        {
            // The reader gives the lower half of the serial number, as Windows does in its dialogs.
            if ((string?)volume["uuid"] is { Length: > 8 } serial)
            {
                volume["uuid"] = serial[^8..];
            }

            return line;
        }

        // The listing writes times to the 100 ns of NTFS, and the reader gives them with the digits of the other formats.
        foreach (var field in TimeFields.Where(line.ContainsKey))
        {
            line[field] = Padded(line[field]);
        }

        var isFolder = (string?)line["type"] == "dir";
        if (line.ContainsKey(Runs))
        {
            line[Runs] = isFolder ? null : OnDisk(line[Runs]);
        }

        if ((string?)line[Security] is { } descriptor)
        {
            line[Security] = PartsOf(Convert.FromHexString(descriptor));
        }

        if ((string?)line[ObjectId] is { Length: > ObjectIdDigits } ids)
        {
            line[ObjectId] = ids[..ObjectIdDigits];
        }

        (line[Reparse] as JsonObject)?.Remove("print_name");
        if (line[Index] is JsonObject index)
        {
            line[Index] = new JsonObject(IndexFields.Select(field => KeyValuePair.Create(field, Padded(index[field]?.DeepClone()))));
        }

        if (line[Streams] is JsonObject streams)
        {
            foreach (var (_, value) in streams)
            {
                if (value is JsonObject stream)
                {
                    stream.Remove("allocated");
                    stream["runs"] = isFolder ? null : OnDisk(stream["runs"]);
                    if (stream["content"] is JsonObject content)
                    {
                        stream["content"] = content["holes"] is JsonArray { Count: > 0 } ? null : content["sha256"]?.DeepClone();
                    }
                }
            }
        }

        return line;
    }

    private static JsonNode? Padded(JsonNode? time) =>
        time is JsonValue value && value.TryGetValue(out string? text) && text is { Length: SevenDigits } && text[^1] == 'Z' ? text[..^1] + "00Z" : time;

    /// <inheritdoc />
    protected override Func<NtfsFileSystem> Opening(Fixture fixture, FixtureDisks disks)
    {
        var volume = disks.Image.Content;
        return () =>
        {
            var fs = new NtfsFileSystem(volume);
            fs.NtfsOptions.HideHiddenFiles = false;
            fs.NtfsOptions.HideSystemFiles = false;
            return fs;
        };
    }

    /// <inheritdoc />
    protected override void Volume(NtfsFileSystem fs, JsonObject volume)
    {
        volume["uuid"] = fs.VolumeId.ToString("x8", CultureInfo.InvariantCulture);
        volume["bytes"] = fs.TotalSectors * fs.SectorSize;
        volume["sector_size"] = fs.SectorSize;
        volume["ntfs:version"] = string.Create(CultureInfo.InvariantCulture, $"{fs.VolumeInfo.Version >> 8}.{fs.VolumeInfo.Version & 0xff}");
        volume["ntfs:clusters"] = fs.TotalClusters;
        volume["ntfs:cluster_size"] = fs.ClusterSize;
        volume["ntfs:dirty"] = (fs.VolumeInfo.Flags & VolumeInformationFlags.Dirty) != 0;
    }

    /// <inheritdoc />
    protected override void Entry(NtfsFileSystem fs, string fsPath, string type, JsonObject line)
    {
        line[Index] = new JsonObject
        {
            ["mtime"] = line["mtime"]?.DeepClone(),
            ["atime"] = line["atime"]?.DeepClone(),
            ["btime"] = line["btime"]?.DeepClone(),
            ["attributes"] = WordsOf((uint)fs.GetAttributes(fsPath)),
        };
        var own = fs.GetFileStandardInformation(fsPath);
        line["mtime"] = Observation.Time(own.LastWriteTime);
        line["atime"] = Observation.Time(own.LastAccessTime);
        line["btime"] = Observation.Time(own.CreationTime);
        line["ctime"] = Observation.Time(own.ChangeTime);
        line["ntfs:attributes"] = WordsOf((uint)own.FileAttributes);
        line["nlink"] = fs.GetHardLinkCount(fsPath);
        var id = fs.GetFileId(fsPath);
        line["object"] = id;
        line["ntfs:short_name"] = fsPath.Length > 1 ? fs.GetShortName(fsPath) : null;
        line[Security] = null;
        if (fs.GetSecurity(fsPath) is { } descriptor)
        {
            var bytes = new byte[descriptor.BinaryLength];
            descriptor.GetBinaryForm(bytes, 0);
            line[Security] = PartsOf(bytes);
        }

        // Half a surrogate pair is allowed in a name.
        var name = fsPath[(fsPath.LastIndexOf(Path.DirectorySeparatorChar) + 1)..];
        if (!Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(name)).Equals(name, StringComparison.Ordinal))
        {
            line["name" + Observation.Raw] = Convert.ToHexStringLower(MemoryMarshal.AsBytes(name.AsSpan()));
        }

        line[Reparse] = null;
        if (fs.GetReparsePoint(fsPath) is { } reparse)
        {
            var tag = (uint)reparse.Tag;
            line[Reparse] = new JsonObject
            {
                ["tag"] = Tags.GetValueOrDefault(tag) ?? string.Create(CultureInfo.InvariantCulture, $"unknown_0x{tag:x8}"),
                ["data"] = Convert.ToHexStringLower(reparse.Content),
            };
            if (tag == SymbolicLink)
            {
                line["type"] = "symlink";
            }
        }

        if (type == "file")
        {
            line[Runs] = Joined(fs.PathToClusters(fsPath).Select(run => (run.Offset, run.Count)));
        }

        line[Streams] = StreamsOf(fs, fsPath, type);

        // The upper bits of the ID are how often the record was used.
        var record = fs.GetMasterFileTable()[id & 0xffff_ffff_ffff];
        line["ntfs:usn"] = record.Attributes.OfType<StandardInformationAttribute>().First().JournalSequenceNumber;
        line[ObjectId] = record.Attributes.FirstOrDefault(attribute => attribute.AttributeType == AttributeType.ObjectId) is { } objectId
            ? Convert.ToHexStringLower(ContentOf(record.GetRawBuffer(objectId)))[..ObjectIdDigits] : null;
    }

    /// <summary>The named streams by name: size, SHA-256 of the whole content and, of a file, the clusters. An error is the stream's value.</summary>
    private static JsonObject StreamsOf(NtfsFileSystem fs, string fsPath, string type)
    {
        var streams = new JsonObject();
        foreach (var name in fs.GetAlternateDataStreams(fsPath))
        {
            var path = $"{fsPath}:{name}";
            try
            {
                var stream = new JsonObject { ["size"] = fs.GetFileLength(path) };
                using (var content = fs.OpenFile(path, FileMode.Open, FileAccess.Read))
                {
                    stream["content"] = Convert.ToHexStringLower(SHA256.HashData(content));
                }

                stream["runs"] = type == "file" ? Joined(fs.PathToClusters(path).Select(run => (run.Offset, run.Count))) : null;
                streams[name] = stream;
            }
            catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException)
            {
                streams[name] = $"{e.GetType().Name}: {e.Message}";
            }
        }

        return streams;
    }

    /// <summary>The runs that are on the disk, as first cluster and count, neighbours as one. The reader does not say where in the file they are.</summary>
    private static JsonArray? OnDisk(JsonNode? runs) => runs is null ? null
        : Joined(runs.AsArray().Select(run => ((long)run![1]!, (long)run[2]!)).Where(run => run.Item1 >= 0));

    private static JsonArray? Joined(IEnumerable<(long Cluster, long Count)> runs)
    {
        var joined = new List<(long Cluster, long Count)>();
        foreach (var run in runs)
        {
            if (joined.Count > 0 && joined[^1] is var last && last.Cluster + last.Count == run.Cluster)
            {
                joined[^1] = last with { Count = last.Count + run.Count };
            }
            else
            {
                joined.Add(run);
            }
        }

        return joined.Count == 0 ? null : new([.. joined.Select(run => new JsonArray(run.Cluster, run.Count))]);
    }

    /// <summary>A security descriptor by its parts. They can lie in any order, and with room between them.</summary>
    private static string PartsOf(ReadOnlySpan<byte> descriptor)
    {
        var parts = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"control {BinaryPrimitives.ReadUInt16LittleEndian(descriptor[2..]):x4}"));
        foreach (var (name, place) in new[] { ("owner", 4), ("group", 8), ("sacl", 12), ("dacl", 16) })
        {
            var at = BinaryPrimitives.ReadInt32LittleEndian(descriptor[place..]);
            if (at != 0)
            {
                // The second byte of an SID counts its numbers, and the second word of a list is its size.
                var part = descriptor[at..];
                var size = name is "owner" or "group" ? 8 + 4 * part[1] : BinaryPrimitives.ReadUInt16LittleEndian(part[2..]);
                parts.Append(CultureInfo.InvariantCulture, $" {name} {Convert.ToHexStringLower(part[..size])}");
            }
        }

        return parts.ToString();
    }

    private static byte[] ContentOf(IBuffer buffer)
    {
        var content = new byte[buffer.Capacity];
        buffer.Read(0, content, 0, (int)buffer.Capacity);
        return content;
    }

    private static JsonArray WordsOf(uint attributes)
    {
        var words = Attributes.Where(attribute => (attributes & attribute.Bit) != 0).Select(attribute => (JsonNode)attribute.Word).ToList();
        var unknown = Attributes.Aggregate(attributes, (left, attribute) => left & ~attribute.Bit);
        if (unknown != 0)
        {
            words.Add(string.Create(CultureInfo.InvariantCulture, $"0x{unknown:x}"));
        }

        return new([.. words.DefaultIfEmpty("normal")]);
    }
}

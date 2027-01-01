using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DiscUtils.Ntfs;
using DiscUtils.Ntfs.Internals;
using DiscUtils.Streams;

namespace CorpusTests.Ntfs;

/// <summary>
/// NTFS. The times and attributes of an object are the file's own, from GetFileStandardInformation. Those of the common API are the folder
/// entry's, and are compared with that. The named streams are compared by name, size, content and clusters.
/// </summary>
public sealed partial class NtfsFormat : FileSystemFormat<NtfsFileSystem>
{
    private const string Runs = "ntfs:runs";

    private const string Security = "ntfs:security_descriptor";

    private const string Reparse = "ntfs:reparse";

    private const string ShortName = "ntfs:short_name";

    /// <summary>
    /// What stands for "there is none" in a field that the listing gives as null, on an object that Windows read: null alone is not compared.
    /// </summary>
    private const string None = "none";

    /// <summary>What a stream's content is where reading it has to fail, or failed.</summary>
    private const string Error = "an error";

    private const string StreamsField = "ntfs:streams";

    private const string Index = "ntfs:index";

    /// <summary>What the common API gives of the folder's entry.</summary>
    private static readonly string[] IndexFields = ["mtime", "atime", "btime", "attributes", "reparse_tag"];

    private const uint SymbolicLink = 0xA000000C;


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
        ["NTFS-VAL-ATTR-005"] = "it is about the object ID, which no API gives",
    };

    // By their bits, in the order of these. The set's own words.
    private static readonly (uint Bit, string Word)[] Attributes =
    [
        (0x1, "readonly"), (0x2, "hidden"), (0x4, "system"), (0x10, "directory"), (0x20, "archive"), (0x40, "device"), (0x80, "normal"),
        (0x100, "temporary"), (0x200, "sparse_file"), (0x400, "reparse_point"), (0x800, "compressed"), (0x1000, "offline"),
        (0x2000, "not_content_indexed"), (0x4000, "encrypted"), (0x8000, "integrity_stream"), (0x10000, "virtual"), (0x20000, "no_scrub_data"),
        (0x40000, "ea"), (0x80000, "pinned"), (0x100000, "unpinned"), (0x400000, "recall_on_data_access"),
    ];

    /// <summary>
    /// The holes of the named streams that have any, by path and name, as the listing has them: a hint, as for the content of a file, since the
    /// guide hashes a content without its holes.
    /// </summary>
    private static readonly ConditionalWeakTable<NtfsFileSystem, Dictionary<string, List<(long Offset, long Length)>>> HolesOfStreams = new();

    private static readonly ConditionalWeakTable<Fixture, Dictionary<string, JsonObject>> ListedStreams = new();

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
        new("target", "no API gives the target of a link or junction; the raw data of the reparse point, which holds it, is compared without print_name, which the listing takes from it. The type symlink is taken from the tag"),
        new("the upper half of uuid", "VolumeId has 32 bits: the reader gives the lower half of the serial number alone, which is compared", Defect: true),
        new("ntfs:path_raw", "it is the path in UTF-16; the path and, where it is no valid UTF-16, name_raw are compared"),
        new("ntfs:object_id", "no API gives the object ID"),
        new("the place of ntfs:runs in the file", "the runs are compared as clusters on the disk alone: the API gives no place in the file, and no runs of a folder or of a folder's streams"),
        new("the allocated size of ntfs:streams", "no API gives it; name, size, clusters and content are compared"),
        new("ntfs:allocated", "no API gives the allocated size; the runs are compared"),
        new("ntfs:valid_length", "no API gives it for a path; the content behind it is compared"),
        new("ntfs:compression", "no API gives the algorithm; the attributes and the content are compared"),
        new("ntfs:case_sensitive", "no API gives the flag of a folder"),
        new("ntfs:content_through_reparse", "no API gives it apart from the content, which is compared"),
        new("times and attributes of the common API", "GetLastWriteTimeUtc, GetAttributes and the others give those of the folder's entry, which can be old, where Windows gives the file's own. They are compared with the entry, as ntfs:index, and the file's own with GetFileStandardInformation. A case about the file's own times or attributes is judged by the common API as well", Defect: true),
        new("ntfs:index allocated, ctime and ea_size, and the size of a folder's entry", "no API gives them. The size of a file's entry is GetFileLength with FileLengthFromDirectoryEntries, and the tag of the entry is compared with the file's own"),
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
    // A case about the file's own times or attributes is judged by the common API too, which gives them for a path on Windows.
    public override Aside? Beside(Fixture fixture, ExpectCase known, JsonObject? volume)
    {
        if (NoApi.ContainsKey(known.Id))
        {
            return Aside.NotTested;
        }

        if (volume is null || !IsAboutOwnInformation(fixture, known.Id))
        {
            return null;
        }

        var listed = fixture.Listing().Skip(1)
            .Where(line => known.Paths.Any(path => Covers(path, (string)line["path"]!)))
            .Select(AsAsked)
            .ToList();
        using var disks = FixtureDisks.Open(fixture);
        using var fs = Opening(fixture, disks)();
        var wrong = new List<(string Field, string What)>();
        foreach (var line in listed)
        {
            var path = (string)line["path"]!;
            var fsPath = path.Replace('/', Path.DirectorySeparatorChar);
            try
            {
                var given = new JsonObject
                {
                    ["mtime"] = Observation.Time(fs.GetLastWriteTimeUtc(fsPath)),
                    ["atime"] = Observation.Time(fs.GetLastAccessTimeUtc(fsPath)),
                    ["btime"] = Observation.Time(fs.GetCreationTimeUtc(fsPath)),
                    ["ntfs:attributes"] = WordsOf((uint)fs.GetAttributes(fsPath)),
                };
                foreach (var (field, value) in given)
                {
                    if (line[field] is { } right && !JsonNode.DeepEquals(right, value))
                    {
                        wrong.Add((field, $"{path}: the common API gives {field} {value?.ToJsonString()}, and has to give {right.ToJsonString()}"));
                    }
                }
            }
            catch (Exception e) when (e is IOException or InvalidDataException)
            {
                wrong.Add(("errors", $"{path}: the common API throws {e.GetType().Name}: {e.Message}"));
            }
        }

        return wrong.Count == 0 ? null : new(wrong[0].Field, string.Join("; ", wrong.Select(w => w.What)));
    }

    /// <summary>Whether what the case holds is about the times or attributes of the file, which the common API takes from the folder's entry.</summary>
    private static bool IsAboutOwnInformation(Fixture fixture, string id) =>
        fixture.Expect["cases"]!.AsArray().FirstOrDefault(entry => (string?)entry!["id"] == id)?["holds"] is JsonValue holds
        && OwnInformation().Matches((string)holds!).Any(match => match.Groups[1].Value is not ("si.security_id" or "entry.ea_size"));

    [GeneratedRegex(@"ntfs:((?:si|entry)\.\w+)")]
    private static partial Regex OwnInformation();

    private static bool Covers(string path, string other) => other == path || other.StartsWith(path.TrimEnd('/') + "/", StringComparison.Ordinal);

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
        var errors = line["errors"] as JsonObject;
        var isRead = errors is null;

        if (line.ContainsKey(Runs))
        {
            line[Runs] = isFolder ? null : OrNone(OnDisk(line[Runs]), isRead);
        }

        foreach (var field in new[] { ShortName, Reparse }.Where(field => isRead && line.TryGetPropertyValue(field, out var value) && value is null))
        {
            line[field] = None;
        }

        if ((string?)line[Security] is { } descriptor)
        {
            line[Security] = PartsOf(Convert.FromHexString(descriptor));
        }

        (line[Reparse] as JsonObject)?.Remove("print_name");
        if (line[Index] is JsonObject index)
        {
            // The reader gives the size of a file's entry alone, and a link to a folder is a folder there.
            var isFile = !isFolder && !(line["ntfs:attributes"] as JsonArray ?? []).Any(word => (string?)word == "directory");
            line[Index] = new JsonObject(IndexFields.Append(isFile ? "size" : null).OfType<string>().Where(index.ContainsKey)
                .Select(field => KeyValuePair.Create(field, Padded(index[field]?.DeepClone()))));
        }

        if (line[StreamsField] is JsonObject streams)
        {
            foreach (var (name, value) in streams)
            {
                if (value is JsonObject stream)
                {
                    stream.Remove("allocated");
                    if (stream.ContainsKey("runs"))
                    {
                        stream["runs"] = isFolder ? null : OrNone(OnDisk(stream["runs"]), isRead);
                    }

                    if (stream["content"] is JsonObject content)
                    {
                        stream["content"] = content["sha256"]?.DeepClone();
                    }
                    else if (errors?.ContainsKey($"read::{name}:$DATA") == true)
                    {
                        stream["content"] = Error;
                    }
                }
            }
        }

        return line;
    }

    /// <summary>The value, or <see cref="None" /> for null where it is known that there is none.</summary>
    private static JsonNode? OrNone(JsonNode? value, bool isKnown = true) => value ?? (isKnown ? None : null);

    private static JsonNode? Padded(JsonNode? time) =>
        time is JsonValue value && value.TryGetValue(out string? text) && text is { Length: SevenDigits } && text[^1] == 'Z' ? text[..^1] + "00Z" : time;

    /// <inheritdoc />
    protected override Func<NtfsFileSystem> Opening(Fixture fixture, FixtureDisks disks)
    {
        var volume = disks.Image.Content;
        var holes = StreamHoles(fixture);
        return () =>
        {
            // The listing has the hidden and system files as Windows lists them. The metafiles stay hidden, as Windows hides them too.
            var fs = new NtfsFileSystem(volume);
            fs.NtfsOptions.HideHiddenFiles = false;
            fs.NtfsOptions.HideSystemFiles = false;
            HolesOfStreams.AddOrUpdate(fs, holes);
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
        if (type == "file")
        {
            line[Index]!["size"] = EntrySize(fs, fsPath);
        }

        var own = fs.GetFileStandardInformation(fsPath);
        line["mtime"] = Observation.Time(own.LastWriteTime);
        line["atime"] = Observation.Time(own.LastAccessTime);
        line["btime"] = Observation.Time(own.CreationTime);
        line["ctime"] = Observation.Time(own.ChangeTime);
        line["ntfs:attributes"] = WordsOf((uint)own.FileAttributes);
        line["nlink"] = fs.GetHardLinkCount(fsPath);
        var id = fs.GetFileId(fsPath);
        line["object"] = id;
        line[ShortName] = (fsPath.Length > 1 ? fs.GetShortName(fsPath) : null) ?? None;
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

        line[Reparse] = None;
        if (fs.GetReparsePoint(fsPath) is { } reparse)
        {
            var tag = (uint)reparse.Tag;
            var word = Tags.GetValueOrDefault(tag) ?? string.Create(CultureInfo.InvariantCulture, $"unknown_0x{tag:x8}");
            line[Reparse] = new JsonObject { ["tag"] = word, ["data"] = Convert.ToHexStringLower(reparse.Content) };
            line[Index]!["reparse_tag"] = word;
            if (tag == SymbolicLink)
            {
                line["type"] = "symlink";
            }
        }

        if (type == "file")
        {
            line[Runs] = OrNone(Joined(fs.PathToClusters(fsPath).Select(run => (run.Offset, run.Count))));
        }

        line[StreamsField] = StreamsOf(fs, fsPath, line, type);

        // The upper bits of the ID are how often the record was used.
        var record = fs.GetMasterFileTable()[id & 0xffff_ffff_ffff];
        line["ntfs:usn"] = record.Attributes.OfType<StandardInformationAttribute>().First().JournalSequenceNumber;
    }

    /// <summary>The size that the folder's entry gives of a file.</summary>
    private static long EntrySize(NtfsFileSystem fs, string fsPath)
    {
        fs.NtfsOptions.FileLengthFromDirectoryEntries = true;
        try
        {
            return fs.GetFileLength(fsPath);
        }
        finally
        {
            fs.NtfsOptions.FileLengthFromDirectoryEntries = false;
        }
    }

    /// <summary>
    /// The named streams by name: size, SHA-256 of the content and, of a file, the clusters. A content that cannot be read is <see cref="Error" />,
    /// and the error is the object's, as the listing has it; an error before it is the stream's value.
    /// </summary>
    private static JsonObject StreamsOf(NtfsFileSystem fs, string fsPath, JsonObject line, string type)
    {
        var path = (string)line["path"]!;
        var holes = HolesOfStreams.TryGetValue(fs, out var known) ? known : [];
        var streams = new JsonObject();
        foreach (var name in fs.GetAlternateDataStreams(fsPath))
        {
            var streamPath = $"{fsPath}:{name}";
            try
            {
                var stream = new JsonObject { ["size"] = fs.GetFileLength(streamPath) };
                try
                {
                    using var content = fs.OpenFile(streamPath, FileMode.Open, FileAccess.Read);
                    stream["content"] = holes.TryGetValue($"{path}:{name}", out var inStream) ? WithoutHoles(content, inStream) : Convert.ToHexStringLower(SHA256.HashData(content));
                }
                catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException)
                {
                    stream["content"] = Error;
                    if (line["errors"] is not JsonObject errors)
                    {
                        line["errors"] = errors = [];
                    }

                    errors[$"read::{name}:$DATA"] = $"{e.GetType().Name}: {e.Message}";
                }

                stream["runs"] = type == "file" ? OrNone(Joined(fs.PathToClusters(streamPath).Select(run => (run.Offset, run.Count)))) : null;
                streams[name] = stream;
            }
            catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException)
            {
                streams[name] = $"{e.GetType().Name}: {e.Message}";
            }
        }

        return streams;
    }

    /// <inheritdoc />
    protected override IEnumerable<(string Name, long Size, JsonObject Content, Func<NtfsFileSystem, Stream> Open)> Streams(Fixture fixture, string path, string fsPath)
    {
        foreach (var (name, stream) in ListedStreams.GetValue(fixture, StreamsByPath).GetValueOrDefault(path) ?? [])
        {
            if (stream is JsonObject && stream["content"] is JsonObject content && content.ContainsKey("sha256"))
            {
                var streamPath = $"{fsPath}:{name}";
                yield return ($":{name}", (long)stream["size"]!, content, fs => fs.OpenFile(streamPath, FileMode.Open, FileAccess.Read));
            }
        }
    }

    private static Dictionary<string, JsonObject> StreamsByPath(Fixture fixture) => fixture.Listing().Skip(1)
        .Where(line => line[StreamsField] is JsonObject { Count: > 0 })
        .GroupBy(line => (string)line["path"]!, StringComparer.Ordinal)
        .ToDictionary(lines => lines.Key, lines => lines.First()[StreamsField]!.AsObject(), StringComparer.Ordinal);

    /// <summary>The holes of the named streams in the listing, by path and name.</summary>
    private static Dictionary<string, List<(long Offset, long Length)>> StreamHoles(Fixture fixture)
    {
        var holes = new Dictionary<string, List<(long Offset, long Length)>>(StringComparer.Ordinal);
        foreach (var line in fixture.Listing().Skip(1))
        {
            foreach (var (name, stream) in line[StreamsField] as JsonObject ?? [])
            {
                if (stream?["content"]?["holes"] is JsonArray { Count: > 0 } listed)
                {
                    holes[$"{line["path"]}:{name}"] = [.. listed.Select(hole => ((long)hole![0]!, (long)hole[1]!))];
                }
            }
        }

        return holes;
    }

    /// <summary>The SHA-256 of what lies outside the holes, as the guide hashes a content. A hole has to read as zeros.</summary>
    private static string WithoutHoles(Stream content, List<(long Offset, long Length)> holes)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 16];
        var at = 0L;
        int read;
        while ((read = content.Read(buffer)) > 0)
        {
            for (var i = 0; i < read; i++, at++)
            {
                var place = at;
                if (!holes.Exists(hole => place >= hole.Offset && place < hole.Offset + hole.Length))
                {
                    hash.AppendData(buffer, i, 1);
                }
                else if (buffer[i] != 0)
                {
                    return $"not zero in a hole at {at}";
                }
            }
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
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

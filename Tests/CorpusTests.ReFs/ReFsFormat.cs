using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DiscUtils.ReFs;

namespace CorpusTests.ReFs;

/// <summary>
/// ReFS. A volume is opened with the option that applies the log, as Windows does it on every mount: without it the reader gives the state before
/// the log, and does not say that there is a newer one. Named streams and snapshots are compared by name, size and content.
/// </summary>
public sealed class ReFsFormat : FileSystemFormat<ReFsFileSystem>
{
    private const string Security = "refs:security_descriptor";

    private const string Reparse = "refs:reparse";

    private const string ShortName = "refs:short_name";

    private const string StreamsField = "refs:streams";

    private const string SnapshotsField = "refs:snapshots";

    private const string Integrity = "refs:integrity";

    /// <summary>
    /// What stands for "there is none" in a field that the listing gives as null, on an object that Windows read: null alone is not compared.
    /// </summary>
    private const string None = "none";

    /// <summary>That a file's data has sums. The reader does not say of which kind.</summary>
    private const string Some = "some";

    private const string CaseInsensitiveNames = "REFS-VAL-NAME-001";

    private const string NamesInOrder = "REFS-VAL-NAME-003";

    private const string Label = "REFS-VAL-NAME-009";

    private const string FarTimes = "REFS-VAL-INFO-003";

    /// <summary>Names in another case that Windows takes for the file, by the case that is about it. The listing has the names as they are stored.</summary>
    private static readonly Dictionary<string, (string Other, string Stored)[]> OtherCase = new(StringComparer.Ordinal)
    {
        [CaseInsensitiveNames] =
        [
            ("X\u00C9y", "x\u00E9Y"), ("X\u0392y", "x\u03B2Y"), ("X\u0416y", "x\u0436Y"), ("X\u04C0y", "x\u04CFY"), ("X\u019Ey", "x\u0220Y"),
        ],
        [NamesInOrder] = [("subject/_UNDER 7 LONG ENOUGH FOR A PAGE", "subject/_under 7 long enough for a page")],
    };

    /// <summary>
    /// The holes of the named streams and snapshots that have any, by path and name, as the listing has them: a hint, as for the content of a file,
    /// since the guide hashes a content without its holes.
    /// </summary>
    private static readonly ConditionalWeakTable<ReFsFileSystem, Dictionary<string, List<(long Offset, long Length)>>> HolesOfStreams = new();

    private static readonly ConditionalWeakTable<Fixture, Dictionary<string, JsonObject>> ListedStreams = new();

    /// <inheritdoc />
    public override string Name => "refs";

    /// <inheritdoc />
    public override IReadOnlyList<Gap> Gaps =>
    [
        new("times after the year 9999", "DateTime ends there, and the reader gives its last moment; what else the object has is compared"),
        new("owner", "it is the security descriptor in words; refs:security_descriptor is compared by its parts"),
        new("target", "no API gives the target of a link or junction; the raw data of the reparse point, which holds it, is compared without print_name, which the listing takes from it. The type symlink is taken from the tag"),
        new("sector_size", "no API gives it"),
        new("the kind of refs:integrity", "the API says only whether a file's data has sums, which is compared"),
        new("the allocated size and the runs of refs:streams and refs:snapshots", "no API gives them; name, size and content are compared"),
        new("refs:runs", "no API gives the clusters of a file"),
        new("refs:valid_length", "no API gives it; the content behind it is compared"),
        new("refs:allocated", "the reader gives it as the size of the content where a file has a snapshot, and for a name in another folder than the file's record as that name has it. No format compares the allocated size of single files", Defect: true),
        new("refs:index", "the API gives one set of times, sizes and attributes, which is compared with the file's own"),
        new("refs:links", "no API gives all paths of a file; each path, the link count and the file's ID are compared"),
        new("refs:path_raw", "it is the path in UTF-16; the path and, where it is no valid UTF-16, name_raw are compared"),
        new("refs:case_sensitive", "no API gives the flag of a folder; each of its files is opened by its name"),
        new("refs:dirty", "no API gives it"),
        new("refs:resident_limit", "no API gives it"),
        new("refs:physical_sector_size", "no API gives it"),
        new("refs:volume_features", "no API gives them"),
        new("refs:free_clusters", "the test of the used and free space compares it"),
        new("refs:reserved_clusters", "it is what the running driver keeps back"),
        new("refs:promised_clusters", "no API gives it apart from the free space"),
    ];

    /// <inheritdoc />
    // The numbers are those of Windows, which gives the free space with and without what the running driver keeps back.
    public override SpaceRule SpaceOf(Fixture fixture, GivenSpace given, Func<string, JsonNode?> field) =>
        new([new(given.Used, "in use")], [new(given.Free, "all that is free"), new(given.Available, "what a user can have")]);

    /// <inheritdoc />
    // The listing shows neither a name in another case nor, for the folder of a case, the label.
    public override Aside? Beside(Fixture fixture, ExpectCase known, JsonObject? volume)
    {
        if (volume is null)
        {
            return null;
        }

        if (known.Id == FarTimes)
        {
            return Aside.NotTested;
        }

        if (known.Id == Label)
        {
            var right = (string?)fixture.Listing().First()["volume"]!["label"];
            return (string?)volume["label"] == right ? null : new("label", $"the label is '{volume["label"]}', and has to be '{right}'");
        }

        if (!OtherCase.TryGetValue(known.Id, out var names))
        {
            return null;
        }

        using var disks = FixtureDisks.Open(fixture);
        using var fs = Opening(fixture, disks)();
        var wrong = new List<string>();
        foreach (var (other, stored) in names)
        {
            var folder = $"/cases/{known.Id}/";
            var right = (string)fixture.Listing().First(line => (string?)line["path"] == folder + stored)["content"]!["sha256"]!;
            try
            {
                using var content = fs.OpenFile((folder + other).Replace('/', Path.DirectorySeparatorChar), FileMode.Open, FileAccess.Read);
                if (Convert.ToHexStringLower(SHA256.HashData(content)) != right)
                {
                    wrong.Add($"{other} gives another content than {stored}");
                }
            }
            catch (Exception e) when (e is IOException or InvalidDataException)
            {
                wrong.Add($"{other} does not open {stored}: {e.GetType().Name}: {e.Message}");
            }
        }

        return wrong.Count == 0 ? null : new("name", string.Join("; ", wrong));
    }

    /// <inheritdoc />
    public override JsonObject AsAsked(JsonObject expectedLine)
    {
        var line = expectedLine.DeepClone().AsObject();
        if (line.ContainsKey("volume"))
        {
            return line;
        }

        foreach (var field in WindowsFields.TimeFields.Where(line.ContainsKey))
        {
            // A time that no DateTime can have begins with @, for the seconds since 1970. Null is not compared.
            line[field] = (string?)line[field] is ['@', ..] ? null : WindowsFields.Padded(line[field]);
        }

        var isRead = line["errors"] is null;
        foreach (var field in new[] { ShortName, Reparse }.Where(field => isRead && line.TryGetPropertyValue(field, out var value) && value is null))
        {
            line[field] = None;
        }

        if ((string?)line[Security] is { } descriptor)
        {
            line[Security] = WindowsFields.PartsOf(Convert.FromHexString(descriptor));
        }

        if ((string?)line[Integrity] is { } kind)
        {
            line[Integrity] = kind == None ? None : Some;
        }

        (line[Reparse] as JsonObject)?.Remove("print_name");
        foreach (var (_, value) in new[] { StreamsField, SnapshotsField }.SelectMany(field => line[field] as JsonObject ?? []))
        {
            if (value is JsonObject stream)
            {
                stream.Remove("allocated");
                stream.Remove("runs");
                if (stream["content"] is JsonObject content)
                {
                    stream["content"] = content["sha256"]?.DeepClone();
                }
            }
        }

        return line;
    }

    /// <inheritdoc />
    protected override Func<ReFsFileSystem> Opening(Fixture fixture, FixtureDisks disks)
    {
        var volume = disks.Image.Content;
        var holes = StreamHoles(fixture);
        return () =>
        {
            var fs = new ReFsFileSystem(volume, new ReFsFileSystemOptions { ReplayLog = true });
            HolesOfStreams.AddOrUpdate(fs, holes);
            return fs;
        };
    }

    /// <inheritdoc />
    protected override void Volume(ReFsFileSystem fs, JsonObject volume)
    {
        var details = fs.GetVolumeDetails();
        volume["uuid"] = details.Serial.ToString("x16", CultureInfo.InvariantCulture);
        volume["bytes"] = fs.Size;
        volume["refs:version"] = fs.FormatVersion.ToString(2);
        volume["refs:clusters"] = details.TotalClusters;
        volume["refs:cluster_size"] = details.ClusterSize;
        volume["refs:metadata_checksum"] = details.MetadataChecksum.ToString().ToLowerInvariant();
    }

    /// <inheritdoc />
    protected override void Entry(ReFsFileSystem fs, string fsPath, string type, JsonObject line)
    {
        var own = fs.GetFileStandardInformation(fsPath);
        line["ctime"] = Observation.Time(own.ChangeTime);
        line["refs:attributes"] = WindowsFields.WordsOf((uint)own.FileAttributes);
        line["nlink"] = fs.GetHardLinkCount(fsPath);
        line["object"] = fs.GetFileId(fsPath);
        var id = fs.GetFileId128(fsPath);
        line["refs:file_id"] = string.Create(CultureInfo.InvariantCulture, $"{id.Directory:x}:{id.Index:x}");
        line[ShortName] = fs.GetShortName(fsPath) ?? None;
        line[Security] = ValueOrError(() =>
        {
            if (fs.GetSecurity(fsPath) is not { } descriptor)
            {
                return null;
            }

            var bytes = new byte[descriptor.BinaryLength];
            descriptor.GetBinaryForm(bytes, 0);
            return WindowsFields.PartsOf(bytes);
        });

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
            line[Reparse] = new JsonObject { ["tag"] = WindowsFields.TagOf(tag), ["data"] = Convert.ToHexStringLower(reparse.Content) };
            if (tag == WindowsFields.SymbolicLink)
            {
                line["type"] = "symlink";
            }
        }

        line["xattrs"] = new JsonObject(fs.GetExtendedAttributes(fsPath).Select(attribute => KeyValuePair.Create(attribute.Name, (JsonNode?)new JsonObject
        {
            ["bytes"] = attribute.Value.Length,
            ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(attribute.Value)),
            ["refs:need_ea"] = attribute.NeedEa,
        })));

        var details = fs.GetEntryDetails(fsPath);
        line[Integrity] = details.IntegrityStream ? Some : None;

        var path = (string)line["path"]!;
        line[StreamsField] = Contents(fs, path, StreamsField, fs.GetAlternateDataStreams(fsPath),
            stream => fs.OpenFile($"{fsPath}:{stream}", FileMode.Open, FileAccess.Read));
        line[SnapshotsField] = Contents(fs, path, SnapshotsField, details.Streams.Where(stream => stream.IsSnapshot).Select(stream => stream.Name),
            stream => fs.OpenStream(fsPath, stream));
    }

    /// <summary>A value, or the error that it gives: the rest of the object can still be read, and what a folder has in it.</summary>
    private static JsonNode? ValueOrError(Func<JsonNode?> value)
    {
        try
        {
            return value();
        }
        catch (Exception e) when (IsOfReader(e))
        {
            return $"{e.GetType().Name}: {e.Message}";
        }
    }

    private static bool IsOfReader(Exception e) => e is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException;

    /// <summary>Size and SHA-256 of each content by its name, or the error that it gives.</summary>
    private static JsonObject Contents(ReFsFileSystem fs, string path, string field, IEnumerable<string> names, Func<string, Stream> open)
    {
        var holes = HolesOfStreams.TryGetValue(fs, out var known) ? known : [];
        var contents = new JsonObject();
        foreach (var name in names)
        {
            try
            {
                using var content = open(name);
                contents[name] = new JsonObject
                {
                    ["size"] = content.Length,
                    ["content"] = holes.TryGetValue(KeyOf(path, field, name), out var inStream)
                        ? WindowsFields.WithoutHoles(content, inStream)
                        : Convert.ToHexStringLower(SHA256.HashData(content)),
                };
            }
            catch (Exception e) when (IsOfReader(e))
            {
                contents[name] = $"{e.GetType().Name}: {e.Message}";
            }
        }

        return contents;
    }

    /// <inheritdoc />
    protected override IEnumerable<(string Name, long Size, JsonObject Content, Func<ReFsFileSystem, Stream> Open)> Streams(Fixture fixture, string path, string fsPath)
    {
        if (!ListedStreams.GetValue(fixture, StreamsByPath).TryGetValue(path, out var line))
        {
            yield break;
        }

        foreach (var field in new[] { StreamsField, SnapshotsField })
        {
            foreach (var (name, stream) in line[field] as JsonObject ?? [])
            {
                if (stream?["content"] is JsonObject content && content.ContainsKey("sha256"))
                {
                    yield return field == StreamsField
                        ? ($":{name}", (long)stream["size"]!, content, fs => fs.OpenFile($"{fsPath}:{name}", FileMode.Open, FileAccess.Read))
                        : ($":{name} (snapshot)", (long)stream["size"]!, content, fs => fs.OpenStream(fsPath, name));
                }
            }
        }
    }

    private static Dictionary<string, JsonObject> StreamsByPath(Fixture fixture) => fixture.Listing().Skip(1)
        .Where(line => line[StreamsField] is JsonObject { Count: > 0 } || line[SnapshotsField] is JsonObject { Count: > 0 })
        .GroupBy(line => (string)line["path"]!, StringComparer.Ordinal)
        .ToDictionary(lines => lines.Key, lines => lines.First(), StringComparer.Ordinal);

    private static Dictionary<string, List<(long Offset, long Length)>> StreamHoles(Fixture fixture)
    {
        var holes = new Dictionary<string, List<(long Offset, long Length)>>(StringComparer.Ordinal);
        foreach (var (path, line) in ListedStreams.GetValue(fixture, StreamsByPath))
        {
            foreach (var field in new[] { StreamsField, SnapshotsField })
            {
                foreach (var (name, stream) in line[field] as JsonObject ?? [])
                {
                    if (stream?["content"]?["holes"] is JsonArray { Count: > 0 } listed)
                    {
                        holes[KeyOf(path, field, name)] = [.. listed.Select(hole => ((long)hole![0]!, (long)hole[1]!))];
                    }
                }
            }
        }

        return holes;
    }

    private static string KeyOf(string path, string field, string name) => $"{field} {path}:{name}";
}

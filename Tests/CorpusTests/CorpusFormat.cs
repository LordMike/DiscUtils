using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using DiscUtils;
using DiscUtils.Streams;

namespace CorpusTests;

/// <summary>A format under test, as the runner sees it.</summary>
public interface ICorpusFormat
{
    /// <summary>The name of the set's folder ("squashfs"), and the end of the name of its variable.</summary>
    string Name { get; }

    /// <summary>What is not compared, or coarser. This is the only way for a format to have less compared.</summary>
    IReadOnlyList<Gap> Gaps { get; }

    /// <summary>Those of <see cref="Gaps" /> that a fixture has.</summary>
    IReadOnlyList<Gap> GapsOf(Fixture fixture);

    /// <summary>Whether the reader's API gives this object of the listing, so that a reader without it is wrong.</summary>
    bool CanSee(JsonObject expectedLine);

    /// <summary>
    /// A line of the listing, or of a change to it, in the form in which the reader's API gives its fields: a new line, or the same one where
    /// nothing changes. A field that is left out has to be a gap.
    /// </summary>
    JsonObject AsAsked(JsonObject expectedLine);

    /// <summary>Whether a reader can give this object without being wrong. When <see cref="CanSee" /> is false it counts neither way.</summary>
    bool MayGive(JsonObject expectedLine);

    /// <summary>Whether a reader that gives no object says with it that it refuses the volume.</summary>
    bool EmptyMeansRefused { get; }

    /// <summary>
    /// What the reader did with a case that the objects of the listing do not show, or not all of. Null: they do.
    /// </summary>
    /// <param name="fixture">The fixture.</param>
    /// <param name="known">The case.</param>
    /// <param name="volume">The volume's fields as the reader gave them, or null when it refused the volume.</param>
    Aside? Beside(Fixture fixture, ExpectCase known, JsonObject? volume);

    /// <summary>Whether the reader's API can be asked for what the fixture is about at all. If not, none of its cases is tested, but the reader still has to end.</summary>
    bool CanAsk(Fixture fixture);

    /// <summary>
    /// The used and free space that the reader has to give for the whole volume, or why it cannot be said. The set says what the original driver
    /// gave. Null: the format, or its reader, has no such numbers.
    /// </summary>
    /// <param name="fixture">The fixture, for what only its disk says.</param>
    /// <param name="given">What the original driver said, in bytes.</param>
    /// <param name="field">A field of the volume by its name without the format's, as the block corrects it.</param>
    SpaceRule? SpaceOf(Fixture fixture, GivenSpace given, Func<string, JsonNode?> field);

    /// <summary>
    /// Opens the volume and reads all of it. Only an exception of the reader is its refusal; one of the format's own code fails the test.
    /// </summary>
    void Read(Fixture fixture, FixtureDisks disks, Observation into);

    /// <summary>Opens the volume and asks the reader for its used and free space alone. Null: it did not open, or has no such numbers.</summary>
    GivenNumbers? ReadSpace(Fixture fixture, FixtureDisks disks, Observation into);
}

/// <summary>What a format says of a case beside the comparison with the listing.</summary>
/// <param name="Field">What differs, as a kind of the verdict. Null: nothing, but the reader's API does not come to what the case is about, so it is not right either.</param>
/// <param name="What">The difference, for the report.</param>
public sealed record Aside(string? Field, string What)
{
    /// <summary>The API does not come to it.</summary>
    public static readonly Aside NotTested = new(null, "");
}

/// <summary>A field that the reader's API cannot give, or gives coarser, or that the reader gives wrongly everywhere.</summary>
/// <param name="Field">Its name in the listing.</param>
/// <param name="Reason">For the report.</param>
/// <param name="Precision">How coarse the reader's times are. Null: the field is not compared.</param>
/// <param name="Defect">It is a defect of the reader and no limit of its API: left out so that it does not hide all else.</param>
/// <param name="Path">The one object that it is about. Null: every object, and the volume.</param>
public sealed record Gap(string Field, string Reason, TimeSpan? Precision = null, bool Defect = false, string? Path = null);

/// <summary>A format whose reader is a <typeparamref name="TReader" />.</summary>
/// <typeparam name="TReader">What the reader gives when it opened a volume.</typeparam>
public abstract class CorpusFormat<TReader> : ICorpusFormat
{
    /// <inheritdoc />
    public abstract string Name { get; }

    /// <inheritdoc />
    public virtual IReadOnlyList<Gap> Gaps => [];

    /// <inheritdoc />
    public virtual IReadOnlyList<Gap> GapsOf(Fixture fixture) => Gaps;

    /// <inheritdoc />
    public virtual bool CanSee(JsonObject expectedLine) => true;

    /// <inheritdoc />
    public virtual JsonObject AsAsked(JsonObject expectedLine) => expectedLine;

    /// <inheritdoc />
    public virtual bool MayGive(JsonObject expectedLine) => CanSee(expectedLine);

    /// <inheritdoc />
    public virtual bool EmptyMeansRefused => false;

    /// <inheritdoc />
    public virtual Aside? Beside(Fixture fixture, ExpectCase known, JsonObject? volume) => null;

    /// <inheritdoc />
    public virtual SpaceRule? SpaceOf(Fixture fixture, GivenSpace given, Func<string, JsonNode?> field) => null;

    /// <inheritdoc />
    public virtual bool CanAsk(Fixture fixture) => true;

    /// <inheritdoc />
    public void Read(Fixture fixture, FixtureDisks disks, Observation into)
    {
        if (into.TryOpen(Opening(fixture, disks), out var reader))
        {
            into.OpenAgain = () => Opening(fixture, disks)()!;
            Observe(reader, fixture, into);
        }
    }

    /// <inheritdoc />
    public virtual GivenNumbers? ReadSpace(Fixture fixture, FixtureDisks disks, Observation into) => null;

    /// <summary>
    /// Works out what the reader is given, and returns the call that opens the volume. An exception of that call alone is a refusal.
    /// </summary>
    protected abstract Func<TReader> Opening(Fixture fixture, FixtureDisks disks);

    /// <summary>Records what the reader gives of the volume.</summary>
    protected abstract void Observe(TReader reader, Fixture fixture, Observation into);
}

/// <summary>A format that is read through <see cref="DiscFileSystem" />: the walk is here, the format opens the volume and adds its own fields.</summary>
/// <typeparam name="T">The file system.</typeparam>
public abstract class FileSystemFormat<T> : CorpusFormat<T>
    where T : DiscFileSystem
{
    /// <summary>The deepest folder that is entered, unless the listing goes deeper: far from a stack overflow in the reader.</summary>
    private const int MaxDepth = 64;

    /// <summary>Adds the format's own fields to the volume. The label is there already.</summary>
    protected virtual void Volume(T fs, JsonObject volume)
    {
    }

    /// <summary>Adds the format's own fields to an object. The common ones are there already.</summary>
    protected virtual void Entry(T fs, string fsPath, string type, JsonObject line)
    {
    }

    /// <summary>
    /// The further contents that the listing has of an object, such as its named streams: what each is called behind the object's path, its size, and
    /// the content in the form of the listing. The theory of the other orders reads them again, as the files of a volume.
    /// </summary>
    protected virtual IEnumerable<(string Name, long Size, JsonObject Content, Func<T, Stream> Open)> Streams(Fixture fixture, string path, string fsPath) => [];

    /// <summary>Whether the volume has the Unix fields: some formats have them only as an extension.</summary>
    protected virtual bool HasUnixInfo(T fs) => fs is IUnixFileSystem;

    /// <summary>Whether the format can have a time without its zone.</summary>
    protected virtual bool HasLocalTimes => false;

    /// <summary>Turns a name of the reader into what the listing writes, for what the set itself changes in names.</summary>
    protected virtual Func<string, string> Shown(T fs, Fixture fixture) => name => name;

    /// <summary>What the reader decodes names with that are stored as bytes: what it was told to use, or its default.</summary>
    protected virtual Encoding NameEncoding(T fs) => Encoding.UTF8;

    /// <summary>The same for the label.</summary>
    protected virtual Encoding LabelEncoding => Encoding.UTF8;

    /// <summary>The device number of a device file. This is Linux' new_decode_dev().</summary>
    protected virtual (long Major, long Minor) Device(long deviceId) =>
        ((deviceId & 0xfff00) >> 8, (deviceId & 0xff) | ((deviceId >> 12) & 0xfff00));

    /// <summary>The volume that begins at the offset a mount option gives, if any.</summary>
    protected static Stream At(Stream volume, string? offset) =>
        offset is null ? volume : new SubStream(volume, long.Parse(offset, CultureInfo.InvariantCulture), volume.Length - long.Parse(offset, CultureInfo.InvariantCulture));

    /// <inheritdoc />
    public sealed override GivenNumbers? ReadSpace(Fixture fixture, FixtureDisks disks, Observation into)
    {
        if (!into.TryOpen(Opening(fixture, disks), out var fs) || !fs.SupportsUsedAvailableSpace)
        {
            return null;
        }

        into.Begin(Space.Operation, Observation.VolumePath);
        return new(fs.UsedSpace, fs.AvailableSpace, fs.Size);
    }

    /// <inheritdoc />
    protected sealed override void Observe(T fs, Fixture fixture, Observation into)
    {
        into.Step("lstat", into.Volume, () =>
        {
            into.Volume["label"] = fs.VolumeLabel;
            if (fs.VolumeLabel is { } label && Observation.Stored(label, LabelEncoding) is { Raw: { } raw } stored)
            {
                into.Volume["label"] = stored.Text;
                into.Volume["label" + Observation.Raw] = raw;
            }

            Volume(fs, into.Volume);
        });

        // The reader resolves links in every path, so a link to a folder looks like the folder. Only the listing says that it is
        // none to enter.
        var links = into.Expected.Where(e => e.Type == "symlink").Select(e => e.Path).ToHashSet(StringComparer.Ordinal);
        var deepest = into.Expected.Select(e => DepthOf(e.Path)).Append(MaxDepth).Max();
        var entered = new HashSet<string>(StringComparer.Ordinal);
        var shown = Shown(fs, fixture);
        var encoding = NameEncoding(fs);
        var pending = new Stack<(string FsPath, string Path, string? Raw)>([(Path.DirectorySeparatorChar.ToString(), "/", null)]);
        while (pending.TryPop(out var entry))
        {
            var (fsPath, path, raw) = entry;
            if (into.LeavesOut(path))
            {
                continue;
            }

            var line = into.Add(path);
            if (raw is not null)
            {
                line["name" + Observation.Raw] = raw;
            }

            if (!into.Step("lstat", line, () => Describe(fs, fsPath, line)))
            {
                continue;
            }

            if (into.IsForOtherOrders)
            {
                foreach (var (name, size, content, open) in Streams(fixture, path, fsPath))
                {
                    into.Again(path + name, size, content, fs, open);
                }
            }

            if ((string?)line["type"] == "file")
            {
                into.Content(line, fs, Opening(fsPath));
            }
            else if ((string?)line["type"] == "dir" && !links.Contains(path) && entered.Add(fsPath) && CanEnter(path, deepest, into))
            {
                var names = Names(fs, fsPath, line, into);
                if (names.Count == 1 && $"{path.TrimEnd('/')}/{names[0]}" is var only && into.NextBelow(only) is var next && next != only)
                {
                    pending.Push((Below(fsPath) + next[(path.TrimEnd('/').Length + 1)..].Replace('/', Path.DirectorySeparatorChar), next, null));
                    continue;
                }

                foreach (var name in names.AsEnumerable().Reverse())
                {
                    // A slash cannot be in a name. It is written so that the path is no other object's, and never right.
                    var (text, bytes) = Observation.Stored(shown(name), encoding);
                    pending.Push((Below(fsPath) + name, $"{path.TrimEnd('/')}/{text.Replace("/", "%2F", StringComparison.Ordinal)}", bytes));
                }
            }
        }
    }

    // A lambda in the walk would hold the file system.
    private static Func<T, Stream> Opening(string fsPath) => fs => fs.OpenFile(fsPath, FileMode.Open, FileAccess.Read);

    private static int DepthOf(string path) => path.Count(c => c == '/');

    private static bool CanEnter(string path, int deepest, Observation into)
    {
        var why = path[(path.LastIndexOf('/') + 1)..] is "." or ".." || path.Length > 1 && path[^1] == '/' ? "the folder lists itself"
            : DepthOf(path) > deepest ? $"deeper than {deepest} folders"
            : into.IsFull ? $"more than {into.Limit} objects"
            : null;
        if (why is not null)
        {
            into.Loop(path, why);
        }

        return why is null;
    }

    private static List<string> Names(T fs, string fsPath, JsonObject line, Observation into)
    {
        var names = new List<string>();
        var folder = Below(fsPath);
        into.Step("readdir", line, () =>
        {
            foreach (var entry in fs.GetFileSystemEntries(fsPath))
            {
                into.Progress();
                if (names.Count > into.Limit)
                {
                    into.Loop(Judge.PathOf(line), $"more than {into.Limit} names");
                    break;
                }

                // The reader puts the folder before the name.
                var name = entry.StartsWith(folder, StringComparison.Ordinal) ? entry[folder.Length..]
                    : entry == fsPath ? ""
                    : entry.StartsWith(folder[1..], StringComparison.Ordinal) ? entry[(folder.Length - 1)..]    // some leave the first separator out
                    : entry.TrimStart(Path.DirectorySeparatorChar);
                names.Add(name);
            }
        });
        return names;
    }

    private static string Below(string fsPath) => fsPath.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

    private void Describe(T fs, string fsPath, JsonObject line)
    {
        string type;
        if (HasUnixInfo(fs) && fs is IUnixFileSystem unix)
        {
            var info = unix.GetUnixFileInfo(fsPath);
            type = NameOf(info.FileType);
            line["type"] = type;
            line["mode_octal"] = "0" + Convert.ToString(((int)info.FileType << 12) | ((int)info.Permissions & 0xfff), 8);
            line["owner"] = new JsonObject { ["uid"] = (uint)info.UserId, ["gid"] = (uint)info.GroupId };
            line["nlink"] = info.LinkCount;
            line["object"] = info.Inode;
            if (type is "blockdev" or "chardev")
            {
                var (major, minor) = Device(info.DeviceId);
                line[Name + ":rdev"] = new JsonArray(major, minor);
            }
        }
        else
        {
            type = (fs.GetAttributes(fsPath) & FileAttributes.Directory) != 0 ? "dir" : "file";
            line["type"] = type;
        }

        line["mtime"] = Observation.Time(fs.GetLastWriteTimeUtc(fsPath));
        line["atime"] = Observation.Time(fs.GetLastAccessTimeUtc(fsPath));
        line["btime"] = Observation.Time(fs.GetCreationTimeUtc(fsPath));
        if (HasLocalTimes)
        {
            line["mtime" + Observation.Local] = Observation.LocalTime(fs.GetLastWriteTimeUtc(fsPath), fs.GetLastWriteTime(fsPath));
            line["atime" + Observation.Local] = Observation.LocalTime(fs.GetLastAccessTimeUtc(fsPath), fs.GetLastAccessTime(fsPath));
            line["btime" + Observation.Local] = Observation.LocalTime(fs.GetCreationTimeUtc(fsPath), fs.GetCreationTime(fsPath));
        }

        if (type == "file")
        {
            line["size"] = fs.GetFileLength(fsPath);
        }

        Entry(fs, fsPath, type, line);
    }

    private static string NameOf(UnixFileType type) => type switch
    {
        UnixFileType.Regular => "file",
        UnixFileType.Directory => "dir",
        UnixFileType.Link => "symlink",
        UnixFileType.Character => "chardev",
        UnixFileType.Block => "blockdev",
        UnixFileType.Fifo => "fifo",
        UnixFileType.Socket => "socket",
        _ => type.ToString(),
    };
}

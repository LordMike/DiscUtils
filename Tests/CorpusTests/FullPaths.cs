using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using DiscUtils;
using DiscUtils.Streams;

namespace CorpusTests;

// An image can name its parent by nothing but a full path, which is not that of any machine that reads it. Such a fixture is two rows: in one the
// path in the image is replaced by that of the temporary folder (PlacedFiles), in the other the image stays as it is and the reader gets a file
// system that has the file at that path (Finder).

/// <summary>The <c>full_path</c> of an image in a manifest.</summary>
/// <param name="Placeholder">The full path as the stored image has it.</param>
/// <param name="Encoding">How it is stored: utf-16-le or ascii.</param>
/// <param name="Offsets">Where it is stored in the image.</param>
/// <param name="Names">The place of the file that it stands for, at the end of the path.</param>
/// <param name="Form">windows: the format knows only paths of Windows. native: the paths of the system at hand.</param>
public sealed record FullPathLink(string Placeholder, string Encoding, IReadOnlyList<long> Offsets, string Names, string Form)
{
    internal static FullPathLink? Of(JsonNode? node) => node is null ? null : new(
        (string)node["placeholder"]!, (string)node["encoding"]!, [.. node["offsets"]!.AsArray().Select(offset => (long)offset!)], (string)node["names"]!,
        FormOf((string)node["form"]!));

    private static string FormOf(string form) => form is "windows" or "native" ? form : throw new InvalidDataException($"Unknown form of a full path: {form}.");

    /// <summary>A path as the image stores it.</summary>
    internal byte[] BytesOf(string path)
    {
        var encoding = Encoding switch
        {
            "utf-16-le" => System.Text.Encoding.Unicode,
            "ascii" => System.Text.Encoding.ASCII,
            _ => throw new InvalidDataException($"Unknown encoding of a full path: {Encoding}."),
        };
        var bytes = encoding.GetBytes(path);
        return encoding.GetString(bytes) == path ? bytes : throw new InvalidOperationException($"The path cannot be stored as {Encoding}: {path}");
    }

    /// <summary>The part of the placeholder before <see cref="Names" />, with / for each separator.</summary>
    internal string Root
    {
        get
        {
            var path = Finder.Normalized(Placeholder);
            return path.EndsWith("/" + Names, StringComparison.Ordinal) ? path[..^Names.Length]
                : throw new InvalidDataException($"The full path {Placeholder} does not end in {Names}.");
        }
    }

    /// <summary>Makes sure that the image has the placeholder where the manifest says.</summary>
    internal void Check(LoadedImage loaded)
    {
        var expected = BytesOf(Placeholder);
        var found = new byte[expected.Length];
        using var stream = loaded.Open();
        foreach (var offset in Offsets)
        {
            stream.Position = offset;
            if (stream.ReadAtLeast(found, found.Length, throwOnEndOfStream: false) != found.Length || !found.AsSpan().SequenceEqual(expected))
            {
                throw new InvalidDataException($"{loaded.Image.File} does not have the full path {Placeholder} at {offset}.");
            }
        }
    }
}

/// <summary>An image with other bytes at some places. The file stays as it is.</summary>
internal sealed class PatchedStream(Stream inner, byte[] patch, IReadOnlyList<long> offsets) : Stream
{
    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length => inner.Length;

    public override long Position
    {
        get => inner.Position;
        set => inner.Position = value;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var at = inner.Position;
        var read = inner.Read(buffer, offset, count);
        foreach (var place in offsets)
        {
            var from = Math.Max(at, place);
            var length = (int)Math.Min(at + read - from, place + patch.Length - from);
            if (length > 0)
            {
                Array.Copy(patch, from - place, buffer, offset + from - at, length);
            }
        }

        return read;
    }

    public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
        }

        base.Dispose(disposing);
    }
}

/// <summary>
/// The files of a fixture as a file system that a reader is given: each at its place, and those in the folder of a parent that is named by a full path
/// also at that path. Nothing else is there, and each path that is asked for is noted.
/// </summary>
public sealed class Finder : ReadOnlyDiscFileSystem
{
    private readonly Dictionary<string, LoadedImage> _places = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LoadedImage> _fullPaths = new(StringComparer.Ordinal);
    private readonly List<string> _asked = [];
    private readonly Action _onRead;

    internal Finder(IReadOnlyList<LoadedImage> images, Action onRead)
    {
        _onRead = onRead;
        foreach (var loaded in images)
        {
            _places.Add(loaded.Image.Place!, loaded);
        }

        Image = images.Single(loaded => loaded.Image.Role == "image").Image.Place!;
        foreach (var link in images.Select(loaded => loaded.Image.Link).OfType<FullPathLink>())
        {
            var folder = link.Names[..(link.Names.LastIndexOf('/') + 1)];
            foreach (var (place, loaded) in _places.Where(p => p.Value.Image.Role != "image" && p.Key.StartsWith(folder, StringComparison.Ordinal)))
            {
                _fullPaths[link.Root + place] = loaded;
            }
        }
    }

    /// <summary>The path of the file to open.</summary>
    public string Image { get; }

    /// <summary>The paths that were asked for, each once, and whether there is a file.</summary>
    public string Asked => string.Join("; ", _asked);

    /// <inheritdoc />
    public override string FriendlyName => "the files of a fixture";

    /// <inheritdoc />
    public override Stream? RawStream => null;

    /// <inheritdoc />
    public override long Size => throw new NotSupportedException();

    /// <inheritdoc />
    public override long UsedSpace => throw new NotSupportedException();

    /// <inheritdoc />
    public override long AvailableSpace => throw new NotSupportedException();

    internal static string Normalized(string path) => path.Replace('\\', '/');

    /// <summary>The name of the image that lies at a path, or the path where there is none.</summary>
    public string NameOf(string path) => At(path)?.Image.File ?? path;

    /// <inheritdoc />
    public override bool FileExists(string path) => Ask(path) is not null;

    /// <inheritdoc />
    public override bool DirectoryExists(string path)
    {
        Note(path + " (as a folder)");
        return false;
    }

    /// <inheritdoc />
    public override SparseStream OpenFile(string path, FileMode mode, FileAccess access)
    {
        var loaded = Ask(path) ?? throw new FileNotFoundException("It is no file of the fixture.", path);
        _onRead();
        return SparseStream.FromStream(new WatchedStream(loaded.Open(), _onRead), Ownership.Dispose);
    }

    /// <inheritdoc />
    public override DateTime GetLastWriteTimeUtc(string path) => Ask(path) is not null ? DateTime.UnixEpoch : throw new FileNotFoundException("It is no file of the fixture.", path);

    /// <inheritdoc />
    public override DateTime GetCreationTimeUtc(string path) => GetLastWriteTimeUtc(path);

    /// <inheritdoc />
    public override DateTime GetLastAccessTimeUtc(string path) => GetLastWriteTimeUtc(path);

    /// <inheritdoc />
    public override FileAttributes GetAttributes(string path) => Ask(path) is not null ? FileAttributes.ReadOnly : throw new FileNotFoundException("It is no file of the fixture.", path);

    /// <inheritdoc />
    public override long GetFileLength(string path)
    {
        using var stream = OpenFile(path, FileMode.Open, FileAccess.Read);
        return stream.Length;
    }

    /// <inheritdoc />
    public override IEnumerable<string> GetDirectories(string path, string searchPattern, SearchOption searchOption) => Nothing(path);

    /// <inheritdoc />
    public override IEnumerable<string> GetFiles(string path, string searchPattern, SearchOption searchOption) => Nothing(path);

    /// <inheritdoc />
    public override IEnumerable<string> GetFileSystemEntries(string path) => Nothing(path);

    /// <inheritdoc />
    public override IEnumerable<string> GetFileSystemEntries(string path, string searchPattern) => Nothing(path);

    /// <inheritdoc />
    public override IEnumerable<string> GetFileSystemEntries(string path, string searchPattern, SearchOption searchOption) => Nothing(path);

    private IEnumerable<string> Nothing(string path)
    {
        Note(path + " (listed)");
        return [];
    }

    // A place can be asked for with a separator before it. A full path has to be as it is.
    private LoadedImage? At(string path)
    {
        var normalized = Normalized(path);
        return _fullPaths.GetValueOrDefault(normalized) ?? _places.GetValueOrDefault(normalized.StartsWith('/') ? normalized[1..] : normalized);
    }

    private LoadedImage? Ask(string path)
    {
        var loaded = At(path);
        Note(loaded is null ? path + " (not there)" : path);
        return loaded;
    }

    private void Note(string what)
    {
        if (!_asked.Contains(what))
        {
            _asked.Add(what);
        }
    }
}

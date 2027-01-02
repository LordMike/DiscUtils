using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DiscUtils;
using DiscUtils.Setup;

namespace CorpusTests;

/// <summary>
/// The files of a VHD or VHDX fixture as a reader finds them in a folder of its own, each at the place that the others know it by. In the folder are
/// empty files, so that the reader's own search for a parent runs as it does for a user. What it opens there is the stored image: nothing is unpacked.
/// </summary>
public sealed class PlacedFiles : IDisposable
{
    /// <summary>The files of all disks that are open. DiscUtils has one event for the process, and each disk has its own folder.</summary>
    private static readonly ConcurrentDictionary<string, PlacedFiles> Placed = new(StringComparer.OrdinalIgnoreCase);

    private readonly string _folder;
    private readonly Dictionary<string, LoadedImage> _images = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Stream> _opened = [];
    private readonly Action _onRead;

    static PlacedFiles() => SetupHelper.OpeningFile += static (locator, e) =>
    {
        // A file system that a reader was given opens no file of this machine: see Finder.
        if (locator!.GetType().Name == "DiscFileLocator")
        {
            return;
        }

        var path = ((FileLocator)locator).GetFullPath(e.FileName);

        // A disk can name an absolute path, and on some machine there is a file. In a process that uses this class nothing else is opened by its path.
        e.Result = Placed.TryGetValue(path, out var files) ? files.Open(path) : throw new FileNotFoundException("It is no file of the fixture.", path);
    };

    /// <summary>Puts the files into a new folder.</summary>
    /// <param name="images">The files, each with its place.</param>
    /// <param name="onRead">Is called when one is opened and before each read, and can end the reader with an exception.</param>
    internal PlacedFiles(IReadOnlyList<LoadedImage> images, Action onRead)
    {
        _onRead = onRead;
        _folder = NewFolder(images);
        foreach (var loaded in images)
        {
            _images.Add(PathOf(loaded), loaded);
        }

        Image = PathOf(images.Single(loaded => loaded.Image.Role == "image"));
        foreach (var path in _images.Keys)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, []);
            Placed[path] = this;
        }
    }

    /// <summary>The path of the file to open.</summary>
    public string Image { get; }

    /// <summary>The name of the image that lies at a path, or the path where it is none of the fixture.</summary>
    public string NameOf(string path) => _images.TryGetValue(path, out var loaded) ? loaded.Image.File : path;

    /// <summary>Closes what was opened, and takes the folder away.</summary>
    public void Dispose()
    {
        foreach (var path in _images.Keys)
        {
            Placed.TryRemove(path, out _);
        }

        foreach (var stream in _opened)
        {
            stream.Dispose();
        }

        try
        {
            Directory.Delete(_folder, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Another program looks at the new files. They are empty, and that is no fault of the reader.
        }
    }

    private WatchedStream Open(string path)
    {
        _onRead();
        var loaded = _images[path];
        var image = loaded.Open();
        if (loaded.Image.Link is { } link)
        {
            image = new PatchedStream(image, link.BytesOf(FullPathOf(_folder, link)), link.Offsets);
        }

        var stream = new WatchedStream(image, _onRead);
        _opened.Add(stream);
        return stream;
    }

    private static string FullPathOf(string folder, FullPathLink link) => Path.Combine(folder, link.Names.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>
    /// A new temporary folder. Where an image names its parent by a full path, the folder's name is filled up so that the path of the parent in it
    /// is as long as the one in the image, which it replaces.
    /// </summary>
    private static string NewFolder(IReadOnlyList<LoadedImage> images)
    {
        const string prefix = "corpus-disk-";
        var links = images.Select(loaded => loaded.Image.Link).OfType<FullPathLink>().ToList();
        if (links.Count == 0)
        {
            return Directory.CreateTempSubdirectory(prefix).FullName;
        }

        if (!OperatingSystem.IsWindows() && links.Any(link => link.Form == "windows"))
        {
            throw new NotJudgedException($"the image can hold only a path of Windows; the row with {Fixture.Intercepted} reads it here");
        }

        var temporary = Path.TrimEndingDirectorySeparator(Path.GetTempPath());
        var unique = prefix + Guid.NewGuid().ToString("N")[..12];
        var length = links[0].Placeholder.Length - links[0].Names.Length - 1 - Path.Combine(temporary, "_").Length + 1;
        if (length < unique.Length || length > 255)
        {
            throw new InvalidOperationException(length < unique.Length
                ? $"The temporary folder {temporary} is too long to stand in for the full path {links[0].Placeholder}. Set a shorter one (TMP, or TMPDIR)."
                : $"The temporary folder {temporary} is too short to stand in for the full path {links[0].Placeholder}. Set a longer one (TMP, or TMPDIR).");
        }

        var folder = Path.Combine(temporary, unique.PadRight(length, '_'));
        foreach (var link in links)
        {
            if (link.BytesOf(FullPathOf(folder, link)).Length != link.BytesOf(link.Placeholder).Length)
            {
                throw new InvalidDataException($"The full paths of the images are of different lengths: {link.Placeholder}");
            }
        }

        return Directory.CreateDirectory(folder).FullName;
    }

    private string PathOf(LoadedImage loaded)
    {
        var path = Path.GetFullPath(Path.Combine(_folder, loaded.Image.Place!));
        return path.StartsWith(_folder + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? path
            : throw new InvalidDataException($"{loaded.Image.File} has a place outside of its folder: {loaded.Image.Place}");
    }
}

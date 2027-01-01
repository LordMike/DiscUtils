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

    private readonly string _folder = Directory.CreateTempSubdirectory("corpus-disk-").FullName;
    private readonly Dictionary<string, LoadedImage> _images = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Stream> _opened = [];
    private readonly Action _onRead;

    static PlacedFiles() => SetupHelper.OpeningFile += static (locator, e) =>
    {
        var path = ((FileLocator)locator!).GetFullPath(e.FileName);

        // A disk can name an absolute path, and on some machine there is a file. In a process that uses this class nothing else is opened by its path.
        e.Result = Placed.TryGetValue(path, out var files) ? files.Open(path) : throw new FileNotFoundException("It is no file of the fixture.", path);
    };

    /// <summary>Puts the files into a new folder.</summary>
    /// <param name="images">The files, each with its place.</param>
    /// <param name="onRead">Is called when one is opened and before each read, and can end the reader with an exception.</param>
    internal PlacedFiles(IReadOnlyList<LoadedImage> images, Action onRead)
    {
        _onRead = onRead;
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
        var stream = new WatchedStream(_images[path].Open(), _onRead);
        _opened.Add(stream);
        return stream;
    }

    private string PathOf(LoadedImage loaded)
    {
        var path = Path.GetFullPath(Path.Combine(_folder, loaded.Image.Place!));
        return path.StartsWith(_folder + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? path
            : throw new InvalidDataException($"{loaded.Image.File} has a place outside of its folder: {loaded.Image.Place}");
    }
}

using System.IO;

namespace CorpusTests;

/// <summary>An image of a fixture that can be opened more than once. This is taken before anything of DiscUtils runs.</summary>
public sealed class LoadedImage
{
    private const long SmallBytes = 64 << 20;

    private readonly CorpusSet _set;
    private readonly byte[]? _bytes;

    /// <summary>Takes a small image whole into memory. A large one is read through its file.</summary>
    internal LoadedImage(CorpusSet set, FixtureImage image)
    {
        (_set, Image) = (set, image);
        using var stream = set.OpenFile(image.File);
        if (stream.Length <= SmallBytes)
        {
            _bytes = new byte[stream.Length];
            stream.ReadExactly(_bytes);
        }
    }

    /// <summary>Which image it is.</summary>
    public FixtureImage Image { get; }

    /// <summary>A new stream of the image.</summary>
    internal Stream Open() => _bytes is null ? _set.OpenFile(Image.File) : new MemoryStream(_bytes, writable: false);
}

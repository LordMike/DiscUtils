using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DiscUtils;
using DiscUtils.Streams;

namespace CorpusTests;

/// <summary>The disks of a fixture, opened read-only. Each is the bare volume, except where the partition table is what the set is about.</summary>
public sealed class FixtureDisks : IDisposable
{
    private const long SmallBytes = 64 << 20;

    private readonly List<(string Role, VirtualDisk Disk)> _disks = [];

    /// <summary>All disks in the manifest's order: the one of role image first, then the others.</summary>
    public IReadOnlyList<VirtualDisk> All => [.. _disks.Select(d => d.Disk)];

    /// <summary>The disk to open.</summary>
    public VirtualDisk Image => Of("image").Single();

    /// <summary>The disks of a role: image, journal, volume, realtime, log or pv.</summary>
    public IReadOnlyList<VirtualDisk> Of(string role) => [.. _disks.Where(d => d.Role == role).Select(d => d.Disk)];

    /// <summary>Loads the images of a fixture. This is before anything of DiscUtils runs.</summary>
    public static IReadOnlyList<(string Role, Stream Image)> Load(Fixture fixture) => [.. fixture.Images.Select(image => (image.Role, Load(fixture.Set.OpenFile(image.File))))];

    /// <summary>Takes a small image whole into memory. A large one is read through its file.</summary>
    private static Stream Load(Stream image)
    {
        if (image.Length > SmallBytes)
        {
            return image;
        }

        using (image)
        {
            var bytes = new byte[image.Length];
            image.ReadExactly(bytes);
            return new MemoryStream(bytes, writable: false);
        }
    }

    /// <summary>Opens the disks of a fixture for the test itself.</summary>
    public static FixtureDisks Open(Fixture fixture) => Open(Load(fixture), () => { });

    /// <summary>Opens the disks in the images.</summary>
    /// <param name="images">The images with their roles.</param>
    /// <param name="onRead">Is called before each read of an image, and can end the reader with an exception.</param>
    public static FixtureDisks Open(IReadOnlyList<(string Role, Stream Image)> images, Action onRead)
    {
        var disks = new FixtureDisks();
        try
        {
            foreach (var (role, image) in images)
            {
                disks._disks.Add((role, new DiscUtils.Vhdx.Disk(new WatchedStream(image, onRead), Ownership.Dispose)));
            }

            return disks;
        }
        catch
        {
            disks.Dispose();
            throw;
        }
    }

    /// <summary>Closes the disks.</summary>
    public void Dispose()
    {
        foreach (var (_, disk) in _disks)
        {
            disk.Dispose();
        }
    }
}

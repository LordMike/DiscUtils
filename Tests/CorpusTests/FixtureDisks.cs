using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DiscUtils;
using DiscUtils.Streams;

namespace CorpusTests;

/// <summary>
/// The disks of a fixture, opened read-only. Each is the bare volume, except where the partition table is what the set is about. Where the
/// container is under test there are <see cref="Files" /> instead, which the format opens.
/// </summary>
public sealed class FixtureDisks : IDisposable
{
    private readonly List<(string Role, VirtualDisk Disk)> _disks = [];

    /// <summary>All disks in the manifest's order: the one of role image first, then the others.</summary>
    public IReadOnlyList<VirtualDisk> All => [.. _disks.Select(d => d.Disk)];

    /// <summary>The disk to open.</summary>
    public VirtualDisk Image => Of("image").Single();

    /// <summary>The disks of a role: image, journal, volume, realtime, log or pv.</summary>
    public IReadOnlyList<VirtualDisk> Of(string role) => [.. _disks.Where(d => d.Role == role).Select(d => d.Disk)];

    /// <summary>The files of a fixture whose container is under test, else null.</summary>
    public PlacedFiles? Files { get; private init; }

    /// <summary>Loads the images of a fixture. This is before anything of DiscUtils runs.</summary>
    public static IReadOnlyList<LoadedImage> Load(Fixture fixture) => [.. fixture.Images.Select(image => new LoadedImage(fixture.Set, image))];

    /// <summary>Opens the disks of a fixture for the test itself.</summary>
    public static FixtureDisks Open(Fixture fixture) => Open(Load(fixture), () => { });

    /// <summary>Opens the disks in the images.</summary>
    /// <param name="images">The images.</param>
    /// <param name="onRead">Is called before each read of an image, and can end the reader with an exception.</param>
    public static FixtureDisks Open(IReadOnlyList<LoadedImage> images, Action onRead)
    {
        var placed = images.Where(loaded => loaded.Image.Place is not null).ToList();
        var disks = new FixtureDisks { Files = placed.Count > 0 ? new PlacedFiles(placed, onRead) : null };
        try
        {
            foreach (var loaded in images.Except(placed))
            {
                disks._disks.Add((loaded.Image.Role, new DiscUtils.Vhdx.Disk(new WatchedStream(loaded.Open(), onRead), Ownership.Dispose)));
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

        Files?.Dispose();
    }
}

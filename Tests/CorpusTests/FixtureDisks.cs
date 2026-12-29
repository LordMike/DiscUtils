using System;
using System.Collections.Generic;
using System.Linq;
using DiscUtils;
using DiscUtils.Streams;

namespace CorpusTests;

/// <summary>The disks of a fixture, opened read-only. Each is the bare volume, except where the partition table is what the set is about.</summary>
public sealed class FixtureDisks : IDisposable
{
    private readonly List<(string Role, VirtualDisk Disk)> _disks = [];

    /// <summary>All disks in the manifest's order: the one of role image first, then the others.</summary>
    public IReadOnlyList<VirtualDisk> All => [.. _disks.Select(d => d.Disk)];

    /// <summary>The disk to open.</summary>
    public VirtualDisk Image => Of("image").Single();

    /// <summary>The disks of a role: image, journal, volume, realtime, log or pv.</summary>
    public IReadOnlyList<VirtualDisk> Of(string role) => [.. _disks.Where(d => d.Role == role).Select(d => d.Disk)];

    /// <summary>Opens the images of a fixture.</summary>
    public static FixtureDisks Open(Fixture fixture)
    {
        var disks = new FixtureDisks();
        try
        {
            foreach (var image in fixture.Images)
            {
                disks._disks.Add((image.Role, new DiscUtils.Vhdx.Disk(fixture.Set.OpenFile(image.File), Ownership.Dispose)));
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

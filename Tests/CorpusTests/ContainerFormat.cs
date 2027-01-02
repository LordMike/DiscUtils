using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using DiscUtils;

namespace CorpusTests;

/// <summary>A virtual disk that is open.</summary>
/// <param name="Disk">What the reader gives.</param>
/// <param name="NameOf">The name of the image that lies at a path.</param>
public sealed record PlacedDisk(VirtualDisk Disk, Func<string, string> NameOf);

/// <summary>
/// A format that holds a disk, as VHD and VHDX do: what is compared is the virtual disk, its size, its sectors, the files of its chain and the bytes of
/// each range of the listing. A range is read and reported as if it were a file, whose path is the range.
/// </summary>
public abstract class ContainerFormat : CorpusFormat<PlacedDisk>
{
    /// <summary>How many sectors are tried where each read has to fail.</summary>
    private const int SectorsTried = 64;

    /// <summary>Opens the disk in a file, with the parents that it names.</summary>
    protected abstract VirtualDisk Open(string path);

    /// <summary>
    /// The same for a file in a file system. This is the disk's constructor: VirtualDisk.OpenDisk() puts a separator before each path that it asks the
    /// file system for, also before a full path of Windows, which is then none that any file system has.
    /// </summary>
    protected abstract VirtualDisk Open(DiscFileSystem files, string path);

    /// <inheritdoc />
    protected sealed override Func<PlacedDisk> Opening(Fixture fixture, FixtureDisks disks)
    {
        var (files, finder) = (disks.Files, disks.Finder);
        return () =>
        {
            // The reader finds most of what is wrong with a disk only when its content is asked for: that refuses it too.
            var disk = finder is null ? Open(files!.Image) : Open(finder, finder.Image);
            try
            {
                _ = disk.Content;
                return new(disk, finder is null ? files!.NameOf : finder.NameOf);
            }
            catch
            {
                disk.Dispose();
                throw;
            }
        };
    }

    /// <inheritdoc />
    protected sealed override void Observe(PlacedDisk reader, Fixture fixture, Observation into)
    {
        var disk = reader.Disk;
        into.Step("lstat", into.Volume, () =>
        {
            into.Volume["bytes"] = disk.Capacity;
            into.Volume["sector_size"] = disk.BlockSize;
            into.Volume["parent_chain"] = new JsonArray([.. disk.Layers.Skip(1).Select(layer => (JsonNode)reader.NameOf(layer.FullPath))]);
        });

        var listing = fixture.ReadListing();
        var size = (long?)listing[0]["disk"]!["bytes"];
        var offsets = new Dictionary<string, long>(StringComparer.Ordinal);
        // Where a case lets a lenient reader give data for what has to fail, that reader is read as the lenient ranges say.
        var lenient = Guide.LenientDisks(fixture.Expect, listing).SelectMany(other => other.Listing.Skip(1)).SelectMany(DiskRange.Of).ToList();
        var ranges = new Queue<DiskRange>(listing.Skip(1).SelectMany(DiskRange.Of));
        while (ranges.TryDequeue(out var range))
        {
            var line = into.Add(range.Path);
            line["size"] = range.Length;
            if (range.Hash is null)
            {
                if (into.LeavesOut(range.Path))
                {
                    into.Lines.Remove(line);
                    continue;
                }

                into.Step("read", line, () => TrySectors(disk.Content, range, fixture.SectorSize, line, into));
                var inside = lenient.Where(other => other.At >= range.At && other.At + other.Length <= range.At + range.Length).Distinct().ToList();
                if (line["content"] is not null && inside.Any(other => other.Hash is not null))
                {
                    into.Lines.Remove(line);
                    inside.ForEach(ranges.Enqueue);
                }

                continue;
            }

            // The last range of the disk is open to what comes behind it, so that the end of the disk is tried too.
            offsets[range.Path] = range.At;
            into.Content(line, reader, RangeOf(range, range.At + range.Length == size));
        }

        into.OtherOrders.Places = new(with => new DiskPart(((PlacedDisk)with).Disk.Content, 0, long.MaxValue), offsets);
    }

    // A lambda in Observe would hold the disk.
    private static Func<PlacedDisk, Stream> RangeOf(DiskRange range, bool isLast) =>
        with => new DiskPart(with.Disk.Content, range.At, isLast ? long.MaxValue - range.At : range.Length);

    /// <summary>Reads sectors at the ends of a range and evenly between them. Each has to fail: one that gives anything makes the range one without an error.</summary>
    private static void TrySectors(Stream disk, DiskRange range, int sectorSize, JsonObject line, Observation into)
    {
        var last = range.Length / sectorSize - 1;
        var sectors = Enumerable.Range(0, SectorsTried).Select(i => last * i / (SectorsTried - 1)).Distinct().ToList();
        var buffer = new byte[sectorSize];
        var given = new List<string>();
        Exception? error = null;
        foreach (var sector in sectors)
        {
            var at = range.At + sector * sectorSize;
            try
            {
                disk.Position = at;
                var read = disk.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
                given.Add(string.Create(CultureInfo.InvariantCulture,
                    $"the sector at {at} gives {read} bytes{(buffer.AsSpan(0, read).IndexOfAnyExcept((byte)0) < 0 ? ", all zero" : "")}"));
            }
            catch (Exception e) when (!Alone.IsNoMemory(e) && e is not TookTooLongException)
            {
                error = e;
            }

            into.Progress();
        }

        if (given.Count == 0)
        {
            throw error!;
        }

        line["content"] = new JsonObject { ["sha256"] = string.Create(CultureInfo.InvariantCulture, $"{given.Count} of {sectors.Count} sectors tried give no error: {given[0]}") };
    }

    /// <summary>A part of the disk as a stream of its own, over the one stream that a disk has.</summary>
    private sealed class DiskPart(Stream disk, long start, long length) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => length;

        public override long Position { get; set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var most = (int)Math.Min(count, Math.Max(0, length - Position));
            if (most == 0)
            {
                return 0;
            }

            // Another part may have moved it.
            disk.Position = start + Position;
            var read = disk.Read(buffer, offset, most);
            Position += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin) => Position = offset + (origin == SeekOrigin.Begin ? 0 : origin == SeekOrigin.Current ? Position : Length);

        public override void Flush()
        {
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

using System;
using System.Linq;
using DiscUtils;
using DiscUtils.Partitions;
using DiscUtils.Streams;
using Xunit;

namespace CorpusTests.Partitions;

/// <summary>Reads the partition tables of the fixtures with DiscUtils.Core, each file from front to back.</summary>
public sealed class PartitionsReadingTest(ReadingRun<PartitionsFormat> run) : ReadingTest<PartitionsFormat>(run)
{
    [CorpusTheory("partitions"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void Fixture(string fixture) => Judge(fixture);
}

/// <summary>Reads the same files in other orders.</summary>
public sealed class PartitionsOtherOrdersTest(OtherOrdersRun<PartitionsFormat> run) : OtherOrdersTest<PartitionsFormat>(run)
{
    [CorpusTheory("partitions"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void ReadsInOtherOrders(string fixture) => Judge(fixture);
}

/// <summary>Checks the set and the lists of known failures.</summary>
public sealed class PartitionsSetTest : SetTest<PartitionsFormat>
{
    [CorpusFact("partitions")]
    public void SetIsComplete() => CheckSet();

    [CorpusFact("partitions")]
    public void KnownFailuresAreCurrent() => CheckLists();

    [CorpusFact("partitions")]
    public void ListingsPassAsTheirOwnReading() => CheckListings();

    // The known failures of detection. It takes partitions that overlap for no table, and else the class of the table fails too.
    private static readonly string[] Undetected =
    [
        "partitions-val-apm-block-2048",
        "partitions-val-apm-block-4096",
        "partitions-val-mbr-010",
        "partitions-val-mbr-038",
        "partitions-val-mbr-039",
        "partitions-val-mbr-043",
        "partitions-val-mixed-hybrid-ee-last",
    ];

    /// <summary>Without being told the kind of table, the library finds the one that Linux finds on a disk that has no fault.</summary>
    [CorpusFact("partitions")]
    public void DetectionFindsTheTable()
    {
        var set = CorpusSet.Locate("partitions")!;
        var missed = set.Fixtures.Select(set.Load)
            .Where(fixture => fixture.Open == ExpectOpen.Ok && fixture.Cases.All(c => c.Result == CaseResult.ReadsAsValid))
            .Select(fixture =>
            {
                string? problem = null;
                WithDisks(fixture, disks => problem = Detect(fixture, disks));
                return (fixture.Name, Problem: problem);
            })
            .Where(f => f.Problem is not null)
            .ToDictionary(f => f.Name, f => f.Problem);
        var changed = missed.Where(m => !Undetected.Contains(m.Key)).Select(m => $"{m.Key}: {m.Value}")
            .Concat(Undetected.Intersect(set.Fixtures).Where(name => !missed.ContainsKey(name)).Select(name => $"{name}: is detected now"));
        Assert.True(!changed.Any(), string.Join('\n', changed));
    }

    private static string? Detect(Fixture fixture, FixtureDisks disks)
    {
        var content = disks.Image.Content;
        using var disk = new DiscUtils.Raw.Disk(content, Ownership.None, Geometry.LbaAssistedBiosGeometry(content.Length, fixture.SectorSize));
        var kind = (string?)fixture.Listing().First()["volume"]?["partitions:table"] ?? PartitionsFormat.TableOf(fixture);
        try
        {
            var found = PartitionTable.GetPartitionTables(disk).Select(PartitionsFormat.KindOf).ToList();
            if (!found.Contains(kind) || !PartitionTable.IsPartitioned(disk))
            {
                return $"{kind} is not among [{string.Join(", ", found)}]";
            }

            // Of the tables only a GPT shows how large a sector is.
            var sectorSize = kind == PartitionsFormat.Gpt ? BiosPartitionTable.DetectGeometry(content).BytesPerSector : fixture.SectorSize;
            return sectorSize == fixture.SectorSize ? null : $"the sectors have {fixture.SectorSize} bytes, and not {sectorSize}";
        }
        catch (Exception e)
        {
            return $"{e.GetType().Name}: {e.Message}";
        }
    }
}

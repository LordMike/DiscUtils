using Xunit;

namespace CorpusTests.Btrfs;

/// <summary>Reads the btrfs fixtures with DiscUtils.Btrfs, each file from front to back.</summary>
public sealed class BtrfsReadingTest(ReadingRun<BtrfsFormat> run) : ReadingTest<BtrfsFormat>(run)
{
    [CorpusTheory("btrfs"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void Fixture(string fixture) => Judge(fixture);
}

/// <summary>Reads the same files in other orders.</summary>
public sealed class BtrfsOtherOrdersTest(OtherOrdersRun<BtrfsFormat> run) : OtherOrdersTest<BtrfsFormat>(run)
{
    [CorpusTheory("btrfs"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void ReadsInOtherOrders(string fixture) => Judge(fixture);
}

/// <summary>Asks DiscUtils.Btrfs for the space of each volume.</summary>
public sealed class BtrfsSpaceTest(SpaceRun<BtrfsFormat> run) : SpaceTest<BtrfsFormat>(run)
{
    [CorpusTheory("btrfs"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void GivesUsedAndFreeSpace(string fixture) => Judge(fixture);
}

/// <summary>Checks the set and the lists of known failures.</summary>
public sealed class BtrfsSetTest : SetTest<BtrfsFormat>
{
    [CorpusFact("btrfs")]
    public void SetIsComplete() => CheckSet();

    [CorpusFact("btrfs")]
    public void KnownFailuresAreCurrent() => CheckLists();

    [CorpusFact("btrfs")]
    public void ListingsPassAsTheirOwnReading() => CheckListings();
}

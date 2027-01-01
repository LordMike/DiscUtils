using Xunit;

namespace CorpusTests.Xfs;

/// <summary>Reads the xfs fixtures with DiscUtils.Xfs, each file from front to back.</summary>
public sealed class XfsReadingTest(ReadingRun<XfsFormat> run) : ReadingTest<XfsFormat>(run)
{
    [CorpusTheory("xfs"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void Fixture(string fixture) => Judge(fixture);
}

/// <summary>Reads the same files in other orders.</summary>
public sealed class XfsOtherOrdersTest(OtherOrdersRun<XfsFormat> run) : OtherOrdersTest<XfsFormat>(run)
{
    [CorpusTheory("xfs"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void ReadsInOtherOrders(string fixture) => Judge(fixture);
}

/// <summary>Asks DiscUtils.Xfs for the space of each volume.</summary>
public sealed class XfsSpaceTest(SpaceRun<XfsFormat> run) : SpaceTest<XfsFormat>(run)
{
    [CorpusTheory("xfs"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void GivesUsedAndFreeSpace(string fixture) => Judge(fixture);
}

/// <summary>Checks the set and the lists of known failures.</summary>
public sealed class XfsSetTest : SetTest<XfsFormat>
{
    [CorpusFact("xfs")]
    public void SetIsComplete() => CheckSet();

    [CorpusFact("xfs")]
    public void KnownFailuresAreCurrent() => CheckLists();

    [CorpusFact("xfs")]
    public void ListingsPassAsTheirOwnReading() => CheckListings();
}

using Xunit;

namespace CorpusTests.Vmdk;

/// <summary>Reads the vmdk fixtures with DiscUtils.Vmdk, each range of the disk from front to back.</summary>
public sealed class VmdkReadingTest(ReadingRun<VmdkFormat> run) : ReadingTest<VmdkFormat>(run)
{
    [CorpusTheory("vmdk"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void Fixture(string fixture) => Judge(fixture);
}

/// <summary>Reads the same ranges in other orders.</summary>
public sealed class VmdkOtherOrdersTest(OtherOrdersRun<VmdkFormat> run) : OtherOrdersTest<VmdkFormat>(run)
{
    [CorpusTheory("vmdk"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void ReadsInOtherOrders(string fixture) => Judge(fixture);
}

/// <summary>Checks the set and the lists of known failures.</summary>
public sealed class VmdkSetTest : SetTest<VmdkFormat>
{
    [CorpusFact("vmdk")]
    public void SetIsComplete() => CheckSet();

    [CorpusFact("vmdk")]
    public void KnownFailuresAreCurrent() => CheckLists();

    [CorpusFact("vmdk")]
    public void ListingsPassAsTheirOwnReading() => CheckListings();
}

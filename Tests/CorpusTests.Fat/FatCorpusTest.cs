using Xunit;

namespace CorpusTests.Fat;

/// <summary>Reads the fat fixtures with DiscUtils.Fat, each file from front to back.</summary>
public sealed class FatReadingTest(ReadingRun<FatFormat> run) : ReadingTest<FatFormat>(run)
{
    [CorpusTheory("fat"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void Fixture(string fixture) => Judge(fixture);
}

/// <summary>Reads the same files in other orders.</summary>
public sealed class FatOtherOrdersTest(OtherOrdersRun<FatFormat> run) : OtherOrdersTest<FatFormat>(run)
{
    [CorpusTheory("fat"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void ReadsInOtherOrders(string fixture) => Judge(fixture);
}

/// <summary>Asks DiscUtils.Fat for the space of each volume.</summary>
public sealed class FatSpaceTest(SpaceRun<FatFormat> run) : SpaceTest<FatFormat>(run)
{
    [CorpusTheory("fat"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void GivesUsedAndFreeSpace(string fixture) => Judge(fixture);
}

/// <summary>Checks the set and the lists of known failures.</summary>
public sealed class FatSetTest : SetTest<FatFormat>
{
    [CorpusFact("fat")]
    public void SetIsComplete() => CheckSet();

    [CorpusFact("fat")]
    public void KnownFailuresAreCurrent() => CheckLists();

    [CorpusFact("fat")]
    public void ListingsPassAsTheirOwnReading() => CheckListings();
}

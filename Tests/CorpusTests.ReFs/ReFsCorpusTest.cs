using Xunit;

namespace CorpusTests.ReFs;

/// <summary>Reads the refs fixtures with DiscUtils.ReFs, each file from front to back.</summary>
public sealed class ReFsReadingTest(ReadingRun<ReFsFormat> run) : ReadingTest<ReFsFormat>(run)
{
    [CorpusTheory("refs"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void Fixture(string fixture) => Judge(fixture);
}

/// <summary>Reads the same files in other orders.</summary>
public sealed class ReFsOtherOrdersTest(OtherOrdersRun<ReFsFormat> run) : OtherOrdersTest<ReFsFormat>(run)
{
    [CorpusTheory("refs"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void ReadsInOtherOrders(string fixture) => Judge(fixture);
}

/// <summary>Asks DiscUtils.ReFs for the space of each volume.</summary>
public sealed class ReFsSpaceTest(SpaceRun<ReFsFormat> run) : SpaceTest<ReFsFormat>(run)
{
    [CorpusTheory("refs"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void GivesUsedAndFreeSpace(string fixture) => Judge(fixture);
}

/// <summary>Checks the set and the lists of known failures.</summary>
public sealed class ReFsSetTest : SetTest<ReFsFormat>
{
    [CorpusFact("refs")]
    public void SetIsComplete() => CheckSet();

    [CorpusFact("refs")]
    public void KnownFailuresAreCurrent() => CheckLists();

    [CorpusFact("refs")]
    public void ListingsPassAsTheirOwnReading() => CheckListings();
}

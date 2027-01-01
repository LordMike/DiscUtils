using Xunit;

namespace CorpusTests.Ntfs;

/// <summary>Reads the ntfs fixtures with DiscUtils.Ntfs, each file from front to back.</summary>
public sealed class NtfsReadingTest(ReadingRun<NtfsFormat> run) : ReadingTest<NtfsFormat>(run)
{
    [CorpusTheory("ntfs"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void Fixture(string fixture) => Judge(fixture);
}

/// <summary>Reads the same files in other orders.</summary>
public sealed class NtfsOtherOrdersTest(OtherOrdersRun<NtfsFormat> run) : OtherOrdersTest<NtfsFormat>(run)
{
    [CorpusTheory("ntfs"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void ReadsInOtherOrders(string fixture) => Judge(fixture);
}

/// <summary>Asks DiscUtils.Ntfs for the space of each volume.</summary>
public sealed class NtfsSpaceTest(SpaceRun<NtfsFormat> run) : SpaceTest<NtfsFormat>(run)
{
    [CorpusTheory("ntfs"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void GivesUsedAndFreeSpace(string fixture) => Judge(fixture);
}

/// <summary>Checks the set and the lists of known failures.</summary>
public sealed class NtfsSetTest : SetTest<NtfsFormat>
{
    [CorpusFact("ntfs")]
    public void SetIsComplete() => CheckSet();

    [CorpusFact("ntfs")]
    public void KnownFailuresAreCurrent() => CheckLists();

    [CorpusFact("ntfs")]
    public void ListingsPassAsTheirOwnReading() => CheckListings();
}

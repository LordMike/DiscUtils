using Xunit;

namespace CorpusTests.ExFat;

/// <summary>Reads the exfat fixtures with DiscUtils.ExFat, each file from front to back.</summary>
public sealed class ExFatReadingTest(ReadingRun<ExFatFormat> run) : ReadingTest<ExFatFormat>(run)
{
    [CorpusTheory("exfat"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void Fixture(string fixture) => Judge(fixture);
}

/// <summary>Reads the same files in other orders.</summary>
public sealed class ExFatOtherOrdersTest(OtherOrdersRun<ExFatFormat> run) : OtherOrdersTest<ExFatFormat>(run)
{
    [CorpusTheory("exfat"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void ReadsInOtherOrders(string fixture) => Judge(fixture);
}

/// <summary>Asks DiscUtils.ExFat for the space of each volume.</summary>
public sealed class ExFatSpaceTest(SpaceRun<ExFatFormat> run) : SpaceTest<ExFatFormat>(run)
{
    [CorpusTheory("exfat"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void GivesUsedAndFreeSpace(string fixture) => Judge(fixture);
}

/// <summary>Checks the set and the lists of known failures.</summary>
public sealed class ExFatSetTest : SetTest<ExFatFormat>
{
    [CorpusFact("exfat")]
    public void SetIsComplete() => CheckSet();

    [CorpusFact("exfat")]
    public void KnownFailuresAreCurrent() => CheckLists();

    [CorpusFact("exfat")]
    public void ListingsPassAsTheirOwnReading() => CheckListings();
}

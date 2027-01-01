using Xunit;

namespace CorpusTests.Vhd;

/// <summary>Reads the vhd fixtures with DiscUtils.Vhd, each range of the disk from front to back.</summary>
public sealed class VhdReadingTest(ReadingRun<VhdFormat> run) : ReadingTest<VhdFormat>(run)
{
    [CorpusTheory("vhd"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void Fixture(string fixture) => Judge(fixture);
}

/// <summary>Reads the same ranges in other orders.</summary>
public sealed class VhdOtherOrdersTest(OtherOrdersRun<VhdFormat> run) : OtherOrdersTest<VhdFormat>(run)
{
    [CorpusTheory("vhd"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void ReadsInOtherOrders(string fixture) => Judge(fixture);
}

/// <summary>Checks the set and the lists of known failures.</summary>
public sealed class VhdSetTest : SetTest<VhdFormat>
{
    [CorpusFact("vhd")]
    public void SetIsComplete() => CheckSet();

    [CorpusFact("vhd")]
    public void KnownFailuresAreCurrent() => CheckLists();

    [CorpusFact("vhd")]
    public void ListingsPassAsTheirOwnReading() => CheckListings();
}

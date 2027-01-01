using Xunit;

namespace CorpusTests.Vhdx;

/// <summary>Reads the vhdx fixtures with DiscUtils.Vhdx, each range of the disk from front to back.</summary>
public sealed class VhdxReadingTest(ReadingRun<VhdxFormat> run) : ReadingTest<VhdxFormat>(run)
{
    [CorpusTheory("vhdx"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void Fixture(string fixture) => Judge(fixture);
}

/// <summary>Reads the same ranges in other orders.</summary>
public sealed class VhdxOtherOrdersTest(OtherOrdersRun<VhdxFormat> run) : OtherOrdersTest<VhdxFormat>(run)
{
    [CorpusTheory("vhdx"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void ReadsInOtherOrders(string fixture) => Judge(fixture);
}

/// <summary>Checks the set and the lists of known failures.</summary>
public sealed class VhdxSetTest : SetTest<VhdxFormat>
{
    [CorpusFact("vhdx")]
    public void SetIsComplete() => CheckSet();

    [CorpusFact("vhdx")]
    public void KnownFailuresAreCurrent() => CheckLists();

    [CorpusFact("vhdx")]
    public void ListingsPassAsTheirOwnReading() => CheckListings();
}

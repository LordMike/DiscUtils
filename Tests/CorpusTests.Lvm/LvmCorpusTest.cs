using Xunit;

namespace CorpusTests.Lvm;

/// <summary>Reads the lvm fixtures with DiscUtils.Lvm, each file from front to back.</summary>
public sealed class LvmReadingTest(ReadingRun<LvmFormat> run) : ReadingTest<LvmFormat>(run)
{
    [CorpusTheory("lvm"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void Fixture(string fixture) => Judge(fixture);
}

/// <summary>Reads the same files in other orders.</summary>
public sealed class LvmOtherOrdersTest(OtherOrdersRun<LvmFormat> run) : OtherOrdersTest<LvmFormat>(run)
{
    [CorpusTheory("lvm"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void ReadsInOtherOrders(string fixture) => Judge(fixture);
}

/// <summary>Checks the set and the lists of known failures.</summary>
public sealed class LvmSetTest : SetTest<LvmFormat>
{
    [CorpusFact("lvm")]
    public void SetIsComplete() => CheckSet();

    [CorpusFact("lvm")]
    public void KnownFailuresAreCurrent() => CheckLists();

    [CorpusFact("lvm")]
    public void ListingsPassAsTheirOwnReading() => CheckListings();
}

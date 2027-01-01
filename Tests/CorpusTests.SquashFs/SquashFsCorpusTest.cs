using Xunit;

namespace CorpusTests.SquashFs;

/// <summary>Reads the squashfs fixtures with DiscUtils.SquashFs, each file from front to back.</summary>
public sealed class SquashFsReadingTest(ReadingRun<SquashFsFormat> run) : ReadingTest<SquashFsFormat>(run)
{
    [CorpusTheory("squashfs"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void Fixture(string fixture) => Judge(fixture);
}

/// <summary>Reads the same files in other orders.</summary>
public sealed class SquashFsOtherOrdersTest(OtherOrdersRun<SquashFsFormat> run) : OtherOrdersTest<SquashFsFormat>(run)
{
    [CorpusTheory("squashfs"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void ReadsInOtherOrders(string fixture) => Judge(fixture);
}

/// <summary>Checks the set and the lists of known failures.</summary>
public sealed class SquashFsSetTest : SetTest<SquashFsFormat>
{
    [CorpusFact("squashfs")]
    public void SetIsComplete() => CheckSet();

    [CorpusFact("squashfs")]
    public void KnownFailuresAreCurrent() => CheckLists();

    [CorpusFact("squashfs")]
    public void ListingsPassAsTheirOwnReading() => CheckListings();
}

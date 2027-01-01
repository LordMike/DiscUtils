using Xunit;

namespace CorpusTests.Udf;

/// <summary>Reads the udf fixtures with DiscUtils.Udf, each file from front to back.</summary>
public sealed class UdfReadingTest(ReadingRun<UdfFormat> run) : ReadingTest<UdfFormat>(run)
{
    [CorpusTheory("udf"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void Fixture(string fixture) => Judge(fixture);
}

/// <summary>Reads the same files in other orders.</summary>
public sealed class UdfOtherOrdersTest(OtherOrdersRun<UdfFormat> run) : OtherOrdersTest<UdfFormat>(run)
{
    [CorpusTheory("udf"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void ReadsInOtherOrders(string fixture) => Judge(fixture);
}

/// <summary>Checks the set and the lists of known failures.</summary>
public sealed class UdfSetTest : SetTest<UdfFormat>
{
    [CorpusFact("udf")]
    public void SetIsComplete() => CheckSet();

    [CorpusFact("udf")]
    public void KnownFailuresAreCurrent() => CheckLists();

    [CorpusFact("udf")]
    public void ListingsPassAsTheirOwnReading() => CheckListings();
}

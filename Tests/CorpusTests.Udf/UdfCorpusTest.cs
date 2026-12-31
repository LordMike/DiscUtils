using System.Threading.Tasks;
using Xunit;

namespace CorpusTests.Udf;

/// <summary>Reads the udf fixtures with DiscUtils.Udf.</summary>
public sealed class UdfCorpusTest(CorpusRun<UdfFormat> run) : CorpusTest<UdfFormat>(run)
{
    [CorpusTheory("udf"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public Task Fixture(string fixture) => Judge(fixture);

    [CorpusTheory("udf"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public Task ReadsInOtherOrders(string fixture) => JudgeOrders(fixture);

    [CorpusFact("udf")]
    public void SetIsComplete() => CheckSet();

    [CorpusFact("udf")]
    public Task KnownFailuresAreCurrent() => CheckLists();

    [CorpusFact("udf")]
    public void ListingsPassAsTheirOwnReading() => CheckListings();
}

using System.Threading.Tasks;
using Xunit;

namespace CorpusTests.Fat;

/// <summary>Reads the fat fixtures with DiscUtils.Fat.</summary>
public sealed class FatCorpusTest(CorpusRun<FatFormat> run) : CorpusTest<FatFormat>(run)
{
    [CorpusTheory("fat"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public Task Fixture(string fixture) => Judge(fixture);

    [CorpusTheory("fat"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public Task ReadsInOtherOrders(string fixture) => JudgeOrders(fixture);

    [CorpusTheory("fat"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public Task GivesUsedAndFreeSpace(string fixture) => JudgeSpace(fixture);

    [CorpusFact("fat")]
    public void SetIsComplete() => CheckSet();

    [CorpusFact("fat")]
    public Task KnownFailuresAreCurrent() => CheckLists();

    [CorpusFact("fat")]
    public void ListingsPassAsTheirOwnReading() => CheckListings();
}

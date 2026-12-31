using System.Threading.Tasks;
using Xunit;

namespace CorpusTests.Xfs;

/// <summary>Reads the xfs fixtures with DiscUtils.Xfs.</summary>
public sealed class XfsCorpusTest(CorpusRun<XfsFormat> run) : CorpusTest<XfsFormat>(run)
{
    [CorpusTheory("xfs"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public Task Fixture(string fixture) => Judge(fixture);

    [CorpusTheory("xfs"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public Task ReadsInOtherOrders(string fixture) => JudgeOrders(fixture);

    [CorpusTheory("xfs"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public Task GivesUsedAndFreeSpace(string fixture) => JudgeSpace(fixture);

    [CorpusFact("xfs")]
    public void SetIsComplete() => CheckSet();

    [CorpusFact("xfs")]
    public Task KnownFailuresAreCurrent() => CheckLists();

    [CorpusFact("xfs")]
    public void ListingsPassAsTheirOwnReading() => CheckListings();
}

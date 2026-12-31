using System.Threading.Tasks;
using Xunit;

namespace CorpusTests.Lvm;

/// <summary>Reads the lvm fixtures with DiscUtils.Lvm.</summary>
public sealed class LvmCorpusTest(CorpusRun<LvmFormat> run) : CorpusTest<LvmFormat>(run)
{
    [CorpusTheory("lvm"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public Task Fixture(string fixture) => Judge(fixture);

    [CorpusTheory("lvm"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public Task ReadsInOtherOrders(string fixture) => JudgeOrders(fixture);

    [CorpusFact("lvm")]
    public void SetIsComplete() => CheckSet();

    [CorpusFact("lvm")]
    public Task KnownFailuresAreCurrent() => CheckLists();

    [CorpusFact("lvm")]
    public void ListingsPassAsTheirOwnReading() => CheckListings();
}

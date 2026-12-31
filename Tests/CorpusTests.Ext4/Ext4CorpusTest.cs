using System.Threading.Tasks;
using Xunit;

namespace CorpusTests.Ext4;

/// <summary>Reads the ext4 fixtures with DiscUtils.Ext.</summary>
public sealed class Ext4CorpusTest(CorpusRun<Ext4Format> run) : CorpusTest<Ext4Format>(run)
{
    [CorpusTheory("ext4"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public Task Fixture(string fixture) => Judge(fixture);

    [CorpusTheory("ext4"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public Task ReadsInOtherOrders(string fixture) => JudgeOrders(fixture);

    [CorpusTheory("ext4"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public Task GivesUsedAndFreeSpace(string fixture) => JudgeSpace(fixture);

    [CorpusFact("ext4")]
    public void SetIsComplete() => CheckSet();

    [CorpusFact("ext4")]
    public Task KnownFailuresAreCurrent() => CheckLists();

    [CorpusFact("ext4")]
    public void ListingsPassAsTheirOwnReading() => CheckListings();
}

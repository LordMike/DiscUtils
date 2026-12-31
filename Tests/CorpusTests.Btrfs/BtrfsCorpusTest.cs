using System.Threading.Tasks;
using Xunit;

namespace CorpusTests.Btrfs;

/// <summary>Reads the btrfs fixtures with DiscUtils.Btrfs.</summary>
public sealed class BtrfsCorpusTest(CorpusRun<BtrfsFormat> run) : CorpusTest<BtrfsFormat>(run)
{
    [CorpusTheory("btrfs"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public Task Fixture(string fixture) => Judge(fixture);

    [CorpusTheory("btrfs"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public Task ReadsInOtherOrders(string fixture) => JudgeOrders(fixture);

    [CorpusTheory("btrfs"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public Task GivesUsedAndFreeSpace(string fixture) => JudgeSpace(fixture);

    [CorpusFact("btrfs")]
    public void SetIsComplete() => CheckSet();

    [CorpusFact("btrfs")]
    public Task KnownFailuresAreCurrent() => CheckLists();

    [CorpusFact("btrfs")]
    public void ListingsPassAsTheirOwnReading() => CheckListings();
}

using System.Threading.Tasks;
using Xunit;

namespace CorpusTests.Btrfs;

/// <summary>Reads the btrfs fixtures with DiscUtils.Btrfs.</summary>
public sealed class BtrfsCorpusTest(CorpusRun<BtrfsFormat> run) : CorpusTest<BtrfsFormat>(run)
{
    [CorpusTheory("btrfs"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public Task Fixture(string fixture) => Judge(fixture);

    [CorpusFact("btrfs")]
    public void SetIsComplete() => CheckSet();

    [CorpusFact("btrfs")]
    public void ListingsPassAsTheirOwnReading() => CheckListings();
}

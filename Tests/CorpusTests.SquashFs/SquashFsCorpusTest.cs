using System.Threading.Tasks;
using Xunit;

namespace CorpusTests.SquashFs;

/// <summary>Reads the squashfs fixtures with DiscUtils.SquashFs.</summary>
public sealed class SquashFsCorpusTest(CorpusRun<SquashFsFormat> run) : CorpusTest<SquashFsFormat>(run)
{
    [CorpusTheory("squashfs"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public Task Fixture(string fixture) => Judge(fixture);

    [CorpusTheory("squashfs"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public Task ReadsInOtherOrders(string fixture) => JudgeOrders(fixture);

    [Fact(Skip = "DiscUtils.SquashFs does not give the space of a volume.")]
    public void GivesUsedAndFreeSpace()
    {
    }

    [CorpusFact("squashfs")]
    public void SetIsComplete() => CheckSet();

    [CorpusFact("squashfs")]
    public void ListingsPassAsTheirOwnReading() => CheckListings();
}

using System.Threading.Tasks;
using Xunit;

namespace CorpusTests.Iso9660;

/// <summary>Reads the iso9660 fixtures with DiscUtils.Iso9660.</summary>
public sealed class Iso9660CorpusTest(CorpusRun<Iso9660Format> run) : CorpusTest<Iso9660Format>(run)
{
    [CorpusTheory("iso9660"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public Task Fixture(string fixture) => Judge(fixture);

    [CorpusTheory("iso9660"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public Task ReadsInOtherOrders(string fixture) => JudgeOrders(fixture);

    [Fact(Skip = "DiscUtils.Iso9660 does not give the space of a volume.")]
    public void GivesUsedAndFreeSpace()
    {
    }

    [CorpusFact("iso9660")]
    public void SetIsComplete() => CheckSet();

    [CorpusFact("iso9660")]
    public void ListingsPassAsTheirOwnReading() => CheckListings();
}

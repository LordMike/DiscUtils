using System.Threading.Tasks;
using Xunit;

namespace CorpusTests.ExFat;

/// <summary>Reads the exfat fixtures with DiscUtils.ExFat.</summary>
public sealed class ExFatCorpusTest(CorpusRun<ExFatFormat> run) : CorpusTest<ExFatFormat>(run)
{
    [CorpusTheory("exfat"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public Task Fixture(string fixture) => Judge(fixture);

    [CorpusTheory("exfat"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public Task ReadsInOtherOrders(string fixture) => JudgeOrders(fixture);

    [CorpusTheory("exfat"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public Task GivesUsedAndFreeSpace(string fixture) => JudgeSpace(fixture);

    [CorpusFact("exfat")]
    public void SetIsComplete() => CheckSet();

    [CorpusFact("exfat")]
    public Task KnownFailuresAreCurrent() => CheckLists();

    [CorpusFact("exfat")]
    public void ListingsPassAsTheirOwnReading() => CheckListings();
}

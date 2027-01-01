using Xunit;

namespace CorpusTests.Iso9660;

/// <summary>Reads the iso9660 fixtures with DiscUtils.Iso9660, each file from front to back.</summary>
public sealed class Iso9660ReadingTest(ReadingRun<Iso9660Format> run) : ReadingTest<Iso9660Format>(run)
{
    [CorpusTheory("iso9660"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void Fixture(string fixture) => Judge(fixture);
}

/// <summary>Reads the same files in other orders.</summary>
public sealed class Iso9660OtherOrdersTest(OtherOrdersRun<Iso9660Format> run) : OtherOrdersTest<Iso9660Format>(run)
{
    [CorpusTheory("iso9660"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void ReadsInOtherOrders(string fixture) => Judge(fixture);
}

/// <summary>Checks the set and the lists of known failures.</summary>
public sealed class Iso9660SetTest : SetTest<Iso9660Format>
{
    [CorpusFact("iso9660")]
    public void SetIsComplete() => CheckSet();

    [CorpusFact("iso9660")]
    public void KnownFailuresAreCurrent() => CheckLists();

    [CorpusFact("iso9660")]
    public void ListingsPassAsTheirOwnReading() => CheckListings();
}

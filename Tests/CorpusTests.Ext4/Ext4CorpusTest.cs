using Xunit;

namespace CorpusTests.Ext4;

/// <summary>Reads the ext4 fixtures with DiscUtils.Ext, each file from front to back.</summary>
public sealed class Ext4ReadingTest(ReadingRun<Ext4Format> run) : ReadingTest<Ext4Format>(run)
{
    [CorpusTheory("ext4"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void Fixture(string fixture) => Judge(fixture);
}

/// <summary>Reads the same files in other orders.</summary>
public sealed class Ext4OtherOrdersTest(OtherOrdersRun<Ext4Format> run) : OtherOrdersTest<Ext4Format>(run)
{
    [CorpusTheory("ext4"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void ReadsInOtherOrders(string fixture) => Judge(fixture);
}

/// <summary>Asks DiscUtils.Ext for the space of each volume.</summary>
public sealed class Ext4SpaceTest(SpaceRun<Ext4Format> run) : SpaceTest<Ext4Format>(run)
{
    [CorpusTheory("ext4"), MemberData(nameof(Fixtures), DisableDiscoveryEnumeration = true)]
    public void GivesUsedAndFreeSpace(string fixture) => Judge(fixture);
}

/// <summary>Checks the set and the lists of known failures.</summary>
public sealed class Ext4SetTest : SetTest<Ext4Format>
{
    [CorpusFact("ext4")]
    public void SetIsComplete() => CheckSet();

    [CorpusFact("ext4")]
    public void KnownFailuresAreCurrent() => CheckLists();

    [CorpusFact("ext4")]
    public void ListingsPassAsTheirOwnReading() => CheckListings();
}

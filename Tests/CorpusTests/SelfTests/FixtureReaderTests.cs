using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace CorpusTests.SelfTests;

/// <summary>The child process, with readers that go wrong in each way.</summary>
public sealed class FixtureReaderTests : IDisposable
{
    // Much more than the readers need: the machine can be busy.
    private static readonly ReaderLimits Limits = new(TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(1), 256L << 20);

    private readonly TemporarySet _made = new();

    public void Dispose() => _made.Dispose();

    [Fact]
    public async Task ReadsAll()
    {
        var answer = await Read("nothing");

        Assert.True(answer.Opened);
        Assert.True(answer.IsComplete);
        Assert.Equal(1, answer.Attempts);
        Assert.Empty(answer.Events);
        Assert.Equal(["/a", "/b", "/c"], answer.Lines.Skip(1).Select(Judge.PathOf));
        Assert.All(answer.Lines.Skip(1), line => Assert.Null(line["errors"]));
    }

    [Fact]
    public async Task AnOpenThatThrowsIsARefusal()
    {
        var answer = await Read("refuse");

        Assert.False(answer.Opened);
        Assert.Equal("InvalidDataException: no volume", answer.OpenError);
        Assert.Empty(answer.Events);
    }

    [Fact]
    public async Task AHangIsEndedAndLeftOutTheSecondTime()
    {
        var answer = await Read("hang");

        Assert.True(answer.IsComplete);
        Assert.Equal(2, answer.Attempts);
        Assert.Equal(["hang read /b"], answer.Events.Select(e => $"{e.Kind} {e.Operation} {e.Path}"));
        Assert.Equal(["/a", "/b", "/c"], answer.Lines.Skip(1).Select(Judge.PathOf));
        Assert.NotNull(answer.Lines[2]["errors"]!["read"]);
    }

    [Fact]
    public async Task AHangOfTheOpeningIsNotTriedAgain()
    {
        var answer = await Read("hang-open");

        Assert.False(answer.IsComplete);
        Assert.Equal(1, answer.Attempts);
        Assert.Equal(["hang mount volume"], answer.Events.Select(e => $"{e.Kind} {e.Operation} {e.Path}"));
    }

    [Fact]
    public async Task AStackOverflowIsACrash()
    {
        var answer = await Read("overflow");

        Assert.True(answer.IsComplete);
        Assert.Equal(2, answer.Attempts);
        Assert.Equal(["crash read /b"], answer.Events.Select(e => $"{e.Kind} {e.Operation} {e.Path}"));
        Assert.Equal(["/a", "/b", "/c"], answer.Lines.Skip(1).Select(Judge.PathOf));
    }

    [Fact]
    public async Task TooMuchMemoryIsAnErrorOfTheObject()
    {
        var answer = await Read("memory");

        Assert.True(answer.IsComplete);
        Assert.Equal(1, answer.Attempts);
        Assert.Equal(["memory read /b"], answer.Events.Select(e => $"{e.Kind} {e.Operation} {e.Path}"));
        Assert.Equal(4, answer.Lines.Count);
    }

    [Fact]
    public async Task ADeathWithoutMemoryIsTheSameFailure()
    {
        var answer = await Read("memory-dies");

        Assert.True(answer.IsComplete);
        Assert.Equal(["memory read /b"], answer.Events.Select(e => $"{e.Kind} {e.Operation} {e.Path}"));
    }

    [Fact]
    public async Task AReaderThatGetsOnForeverIsNoHang()
    {
        var answer = await Read("slow", Limits with { Budget = TimeSpan.FromSeconds(12) });

        Assert.False(answer.IsComplete);
        Assert.Equal(1, answer.Attempts);
        var end = Assert.Single(answer.Events);
        Assert.Equal(("timeout", "/b"), (end.Kind, end.Path));
        Assert.Contains("/a", answer.Lines.Skip(1).Select(Judge.PathOf));
    }

    [Fact]
    public async Task AMistakeOfTheFormatIsNoRefusal()
    {
        _made.Add("a", "{'open':'ok','cases':[]}", [TemporarySet.Volume]);
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => FixtureReader.Read(new SelfTestFormat(), _made.Set(), "a", Limits, CancellationToken.None));
        Assert.Contains("no mount option do", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ALargerListingHasMoreTimeAndMemory()
    {
        Assert.Equal(Limits, Limits.For(0));
        var more = Limits.For(100_000_000);
        Assert.Equal(TimeSpan.FromSeconds(125), more.Budget);
        Assert.True(more.HeapBytes > Limits.HeapBytes);
    }

    private Task<Answer> Read(string what, ReaderLimits? limits = null)
    {
        _made.Add("a", "{'open':'ok','cases':[]}", [TemporarySet.Volume], $"'do={what}'");
        return FixtureReader.Read(new SelfTestFormat(), _made.Set(), "a", limits ?? Limits, CancellationToken.None);
    }
}

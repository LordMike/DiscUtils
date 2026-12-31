using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace CorpusTests.SelfTests;

/// <summary>The test of the other orders and the ordinary one fail apart from each other.</summary>
public sealed class OrderResultTests : IDisposable
{
    private const string A = "{'path':'/a','type':'file','size':3}";
    private const string WrongA = "{'path':'/a','type':'file','size':9}";

    private static readonly ReadEvent Fault = new("order", "reread", "/a", "backwards: it differs");
    private static readonly ReadEvent TimeUp = new("time-up", "reread", "/b", "the time was up");

    private readonly TemporarySet _made = new();

    public void Dispose() => _made.Dispose();

    [Theory]
    [InlineData("order")]
    [InlineData("hang")]
    [InlineData("crash")]
    [InlineData("memory")]
    public void AnOrderFaultAloneFailsOnlyItsOwnTest(string kind)
    {
        var result = Result(A, new(["/a"], [Fault with { Kind = kind }], kind == "order"));

        result.AssertMatchesBaseline(Baseline.Empty);
        Assert.Equal(["right"], result.Cases.Select(c => c.VerdictText));
        Assert.Contains("/a", Assert.ThrowsAny<XunitException>(() => result.Orders.AssertMatches(Known(), "a")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnOrdinaryFaultAloneFailsOnlyTheOrdinaryTest()
    {
        var result = Result(WrongA, new(["/a"], [], true));

        Assert.ThrowsAny<XunitException>(() => result.AssertMatchesBaseline(Baseline.Empty));
        result.Orders.AssertMatches(Known(), "a");
    }

    [Fact]
    public void AKnownFaultHasToStay()
    {
        var known = Known("a\t\"/a\"\torder");
        Orders(new(["/a"], [Fault], true)).AssertMatches(known, "a");
        Assert.Contains("right", Assert.ThrowsAny<XunitException>(() => Orders(new(["/a"], [], true)).AssertMatches(known, "a")).Message, StringComparison.Ordinal);
        Assert.ThrowsAny<XunitException>(() => Orders(new(["/a"], [Fault, Fault with { Kind = "end" }], true)).AssertMatches(known, "a"));
    }

    [Fact]
    public void WhenTheTimeIsUpAKnownFaultIsNotFixedAndNothingPasses()
    {
        var known = Known("a\t\"/b\"\tend,order");
        Assert.Equal("at /b the time was up", Assert.Throws<NotJudgedException>(() => Orders(new(["/a"], [TimeUp], false)).AssertMatches(known, "a")).Message);
        Assert.Throws<NotJudgedException>(() => Orders(new(["/a"], [Fault with { Path = "/b" }, TimeUp], false)).AssertMatches(known, "a"));
        Assert.ThrowsAny<XunitException>(() => Orders(new(["/a"], [Fault, TimeUp], false)).AssertMatches(known, "a"));
    }

    [Fact]
    public void WhatEndsEarlyDoesNotPass()
    {
        var known = Known("a\t\"/a\"\thang", "a\t\"/b\"\torder");
        var ended = Assert.Throws<NotJudgedException>(() => Orders(new([], [Fault with { Kind = "hang" }], false)).AssertMatches(known, "a"));
        Assert.Contains("after /a were not read: hang", ended.Message, StringComparison.Ordinal);
        Orders(new(["/b"], [Fault with { Kind = "hang" }, Fault with { Path = "/b" }], true)).AssertMatches(known, "a");
    }

    [Fact]
    public void ALineOfWhatIsNotReadAgainAnyMoreIsStale()
    {
        var file = Path.Combine(_made.Folder, StageBaseline.OrdersFile);
        var known = Known("a\t\"/a\"\torder", "a\t\"/gone\"\torder", "a\t\"volume\"\topen");
        var result = Result(A, new(["/a"], [Fault], true));

        result.Orders.AssertMatches(known, "a");
        Assert.Equal(["/gone", "volume"], known.Stale("a", result.Orders));
        Assert.Empty(known.Stale("a", Orders(new(["/a"], [Fault, TimeUp], false))));
        known.With([result], r => r.Orders, new HashSet<string> { "a" }).Write(file);
        Assert.Equal(["a\t\"/a\"\torder"], File.ReadLines(file).Skip(1));
    }

    [Fact]
    public void AListThatCannotBeReadIsNoFaultOfTheOrdinaryTest()
    {
        File.WriteAllText(Path.Combine(_made.Folder, StageBaseline.OrdersFile), "a\tnot JSON\n");
        using var run = new CorpusRun<SelfTestFormat>(Path.Combine(_made.Folder, Baseline.FileName));

        Result(A, null).AssertMatchesBaseline(run.Baseline);
        Assert.Contains(StageBaseline.OrdersFile, Assert.Throws<InvalidDataException>(() => run.OrderBaseline).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WithoutAFileItIsNotJudged()
    {
        Assert.Contains("no file", Assert.Throws<NotJudgedException>(() => Orders(new([], [], true)).AssertMatches(Known(), "a")).Message, StringComparison.Ordinal);
        Assert.Contains("did not come to it", Assert.Throws<NotJudgedException>(() => Orders(null).AssertMatches(Known(), "a")).Message, StringComparison.Ordinal);
        var refused = Judge.Of(new SelfTestFormat(), Fixture(), new(false, "no", [], [], true, 1, new Dictionary<string, StageReading>())).Orders;
        Assert.Contains("did not open", Assert.Throws<NotJudgedException>(() => refused.AssertMatches(Known(), "a")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WhatIsAGapOrOnlyToldIsNoFault() =>
        Orders(new(["/a"], [Fault with { Kind = "past-end" }, Fault with { Kind = "slow" }], true)).AssertMatches(Known(), "a");

    [Fact]
    public void AListIsWrittenAsItIsReadAndKeepsWhatWasNotJudged()
    {
        var file = Path.Combine(_made.Folder, StageBaseline.OrdersFile);
        var kept = new HashSet<string> { "a", "b" };
        var before = Known("a\t\"/b\"\torder", "b\t\"/x\\ty\"\tend", "gone\t\"/a\"\torder");

        before.With([Result(A, new(["/a"], [Fault, TimeUp], false))], r => r.Orders, kept).Write(file);
        Assert.Equal(["a\t\"/a\"\torder", "a\t\"/b\"\torder", "b\t\"/x\\ty\"\tend"], File.ReadLines(file).Skip(1));

        StageBaseline.Load(file).With([Result(A, new(["/a"], [], true))], r => r.Orders, new HashSet<string> { "a" }).Write(file);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void AListKeepsTheKnownKindsOfAFileThatHangsNow()
    {
        var file = Path.Combine(_made.Folder, StageBaseline.OrdersFile);
        var hang = Result(A, new([], [Fault with { Kind = "hang" }], false));

        Known("a\t\"/a\"\torder").With([hang], r => r.Orders, new HashSet<string> { "a" }).Write(file);

        Assert.Equal(["a\t\"/a\"\thang,order"], File.ReadLines(file).Skip(1));
        Assert.Empty(StageBaseline.Load(file).Compare("a", hang.Orders));
    }

    [Fact]
    public void WhatEndsAtAGapIsNotRight() =>
        Assert.Throws<NotJudgedException>(() => Orders(new(["/a"], [Fault with { Kind = "past-end" }], false)).AssertMatches(Known(), "a"));

    [Fact]
    public async Task ARowThatIsNotJudgedIsSkippedWithItsReason()
    {
        var method = Reflector.Wrap(typeof(Rows).GetMethod(nameof(Rows.Row))!);
        var type = new TestClass(new TestCollection(new TestAssembly(Reflector.Wrap(typeof(Rows).Assembly)), null, "rows"), Reflector.Wrap(typeof(Rows)));
        var theory = new SkippingTheory(new Xunit.Sdk.NullMessageSink(), TestMethodDisplay.Method, TestMethodDisplayOptions.None, new TestMethod(type, method));
        using var bus = new Kept();
        using var cancel = new CancellationTokenSource();

        var summary = await theory.RunAsync(new Xunit.Sdk.NullMessageSink(), bus, [], new ExceptionAggregator(), cancel);

        Assert.Equal((3, 1, 1), (summary.Total, summary.Failed, summary.Skipped));
        Assert.Equal("why", Assert.Single(bus.Messages.OfType<ITestSkipped>()).Reason);
        Assert.Single(bus.Messages.OfType<ITestFailed>());
    }

    private Fixture Fixture() => _made.Add("a", "{'open':'ok','cases':[{'id':'A','paths':['/a'],'result':'reads-as-valid'}]}", [TemporarySet.Volume, A]);

    private FixtureResult Result(string line, OrderReading? orders) => Judge.Of(new SelfTestFormat(), Fixture(),
        new(true, null, [TemporarySet.Json(TemporarySet.Volume), TemporarySet.Json(line)], [], true, 1,
            orders is null ? new() : new Dictionary<string, StageReading> { ["reread"] = new([.. orders.Judged.Select(HalfPairs.ToJson)], orders.Events, orders.IsWhole, default, 0) }));

    private StageResult Orders(OrderReading? orders) => Result(A, orders).Orders;

    private StageBaseline Known(params string[] lines)
    {
        var file = Path.Combine(_made.Folder, "known.tsv");
        File.WriteAllLines(file, lines);
        return StageBaseline.Load(file);
    }

    private sealed record OrderReading(string[] Judged, ReadEvent[] Events, bool IsWhole);

    private sealed class Kept : IMessageBus
    {
        public List<IMessageSinkMessage> Messages { get; } = [];

        public bool QueueMessage(IMessageSinkMessage message)
        {
            lock (Messages)
            {
                Messages.Add(message);
            }

            return true;
        }

        public void Dispose()
        {
        }
    }

    // Not public, so that xunit does not run it by itself.
#pragma warning disable xUnit1000
    private sealed class Rows
#pragma warning restore xUnit1000
    {
        [CorpusTheory("no-such-format", Skip = null), InlineData("right"), InlineData("wrong"), InlineData("not judged")]
        public void Row(string what)
        {
            if (what != "right")
            {
                throw what == "wrong" ? new InvalidOperationException() : new NotJudgedException("why");
            }
        }
    }
}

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

/// <summary>What the test of the other orders says of its results and its list.</summary>
public sealed class OrderResultTests : IDisposable
{
    private static readonly ReadEvent Fault = new("order", "reread", "/a", "backwards: it differs");
    private static readonly ReadEvent TimeUp = new("time-up", "reread", "/b", "the time was up");

    private readonly TemporarySet _made = new();

    public void Dispose() => _made.Dispose();

    [Fact]
    public void AFaultFails() =>
        Assert.Contains("/a", Assert.ThrowsAny<XunitException>(() => Orders(new(["/a"], [Fault])).AssertMatches(Known(), "a")).Message, StringComparison.Ordinal);

    [Fact]
    public void AKnownFaultHasToStay()
    {
        var known = Known("a\t\"/a\"\torder");
        Orders(new(["/a"], [Fault])).AssertMatches(known, "a");
        Assert.Contains("right", Assert.ThrowsAny<XunitException>(() => Orders(new(["/a"], [])).AssertMatches(known, "a")).Message, StringComparison.Ordinal);
        Assert.ThrowsAny<XunitException>(() => Orders(new(["/a"], [Fault, Fault with { Kind = "end" }])).AssertMatches(known, "a"));
    }

    [Fact]
    public void WhenTheTimeIsUpAKnownFaultIsNotFixedAndNothingPasses()
    {
        var known = Known("a\t\"/b\"\tend,order");
        Assert.Equal("at /b the time was up", Assert.Throws<NotJudgedException>(() => Orders(new(["/a"], [TimeUp])).AssertMatches(known, "a")).Message);
        Assert.Throws<NotJudgedException>(() => Orders(new(["/a"], [Fault with { Path = "/b" }, TimeUp])).AssertMatches(known, "a"));
        Assert.ThrowsAny<XunitException>(() => Orders(new(["/a"], [Fault, TimeUp])).AssertMatches(known, "a"));
    }

    [Fact]
    public void ALineOfWhatIsNotReadAgainAnyMoreFails()
    {
        var file = Path.Combine(_made.Folder, PathBaseline.OrdersFile);
        var known = Known("a\t\"/a\"\torder", "a\t\"/gone\"\torder", "a\t\"volume\"\topen");
        var result = Orders(new(["/a"], [Fault]));

        Assert.Equal(["/gone", "volume"], known.Compare("a", result).Select(change => change.Path));
        Assert.Empty(known.Compare("a", Orders(new(["/a"], [Fault, TimeUp]))));
        known.With([("a", result)], new HashSet<string> { "a" }).Write(file);
        Assert.Equal(["a\t\"/a\"\torder"], File.ReadLines(file).Skip(1));
    }

    [Fact]
    public void WithoutAFileItIsNotJudged()
    {
        Assert.Contains("no file", Assert.Throws<NotJudgedException>(() => Orders(new([], [])).AssertMatches(Known(), "a")).Message, StringComparison.Ordinal);
        Assert.Contains("did not open", Assert.Throws<NotJudgedException>(() => Orders(new([], []), "refuse").AssertMatches(Known(), "a")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WhatIsAGapOrOnlyToldIsNoFault() =>
        Orders(new(["/a"], [Fault with { Kind = "past-end" }, Fault with { Kind = "slow" }])).AssertMatches(Known(), "a");

    [Fact]
    public void AListIsWrittenAsItIsReadAndKeepsWhatWasNotJudged()
    {
        var file = Path.Combine(_made.Folder, PathBaseline.OrdersFile);
        var kept = new HashSet<string> { "a", "b" };
        var before = Known("a\t\"/b\"\torder", "b\t\"/x\\ty\"\tend", "gone\t\"/a\"\torder");

        before.With([("a", Orders(new(["/a"], [Fault, TimeUp])))], kept).Write(file);
        Assert.Equal(["a\t\"/a\"\torder", "a\t\"/b\"\torder", "b\t\"/x\\ty\"\tend"], File.ReadLines(file).Skip(1));

        PathBaseline.Load(file).With([("a", Orders(new(["/a"], [])))], new HashSet<string> { "a" }).Write(file);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void AWrittenListKeepsTheReasonsAndMarksThoseOfARowThatChanged()
    {
        var file = Path.Combine(_made.Folder, PathBaseline.OrdersFile);
        var kept = new HashSet<string> { "a", "b" };

        Known("a\t\"/a\"\tend\tof another kind", "b\t\"/b\"\torder\tit seeks wrongly", "b\t\"/c\"\torder").With([("a", Orders(new(["/a"], [Fault])))], kept).Write(file);
        Assert.Equal(["# fixture\tpath\tkinds\treason", "a\t\"/a\"\torder\tof another kind [before: end]", "b\t\"/b\"\torder\tit seeks wrongly", "b\t\"/c\"\torder"], File.ReadLines(file));

        File.WriteAllLines(file, ["a\tCASE-1\twrong\tsize\t1\tit cuts", "a\tCASE-2\twrong\tsize\t1"]);
        Baseline.Load(file).With([], kept).Write(file);
        Assert.Equal(["a\tCASE-1\twrong\tsize\t1\tit cuts", "a\tCASE-2\twrong\tsize\t1"], File.ReadLines(file).Skip(1));
    }

    [Fact]
    public void WhatEndsAtAGapIsNotRight() =>
        Assert.Throws<NotJudgedException>(() => Orders(new(["/a"], [Fault with { Kind = "past-end" }, TimeUp])).AssertMatches(Known(), "a"));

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

    private PathResult Orders(OrderReading found, string what = "nothing")
    {
        var fixture = _made.Add("a", "{'open':'ok','cases':[]}", [TemporarySet.Volume], $"'do={what}'");
        var format = new SelfTestFormat();
        var orders = FixtureReader.Read(format, fixture, [], (disks, into) =>
        {
            into.IsForOtherOrders = true;
            format.Read(fixture, disks, into);
        }).OtherOrders;
        orders.Judged.UnionWith(found.Judged);
        orders.Events.AddRange(found.Events);
        return orders.ResultOf(format.Gaps);
    }

    private PathBaseline Known(params string[] lines)
    {
        var file = Path.Combine(_made.Folder, "known.tsv");
        File.WriteAllLines(file, lines);
        return PathBaseline.Load(file);
    }

    private sealed record OrderReading(string[] Judged, ReadEvent[] Events);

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

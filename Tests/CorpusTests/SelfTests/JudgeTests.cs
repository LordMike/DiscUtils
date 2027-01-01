using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Xunit;

namespace CorpusTests.SelfTests;

/// <summary>What is decided outside Guide.Check: events, what was not read, what the API cannot give, and the case that a difference is counted for.</summary>
public sealed class JudgeTests : IDisposable
{
    private const string A = "{'path':'/a','type':'file','size':3}";
    private const string B = "{'path':'/b','type':'file','size':4}";
    private const string Bad = "{'path':'/a','type':'file','errors':{'read':'EIO'}}";
    private const string CaseA = "{'id':'A','paths':['/a'],'result':'reads-as-valid'}";
    private const string CaseB = "{'id':'B','paths':['/b'],'result':'reads-as-valid'}";
    private const string FaultA = "{'id':'A','paths':['/a'],'result':'error-on-access'}";

    private readonly TemporarySet _made = new();

    public void Dispose() => _made.Dispose();

    [Fact]
    public void TheReaderIsRight() =>
        Assert.Equal(["A right []", "B right []"], Verdicts($"'ok','cases':[{CaseA},{CaseB}]", [A, B], Gave([A, B])));

    [Fact]
    public void ADifferenceIsOfItsCase() =>
        Assert.Equal(["A wrong [size]", "B wrong [missing]"], Verdicts($"'ok','cases':[{CaseA},{CaseB}]", [A, B], Gave(["{'path':'/a','type':'file','size':9}"])));

    [Fact]
    public void ADifferenceOfNoCaseHasAVerdictOfItsOwn()
    {
        Assert.Equal(["A right []", "- wrong [extra,size]"],
            Verdicts($"'ok','cases':[{CaseA}]", [A, B], Gave([A, "{'path':'/b','type':'file','size':9}", "{'path':'/c','type':'file'}"])));
        Assert.Equal(["- right []"], Verdicts("'ok','cases':[]", [A], Gave([A])));
    }

    [Fact]
    public void TheFolderOfACaseThatIsGoneIsNotCompared()
    {
        const string gone = "{'path':'/cases/OLD/f','type':'file','size':1}";
        const string wrong = "{'path':'/cases/OLD/f','type':'file','size':9}";
        Assert.Equal(["A right []"], Verdicts($"'ok','no_case':[{{'path':'/cases/OLD','was':'OLD'}}],'cases':[{CaseA}]", [A, gone], Gave([A, wrong])));
        Assert.Equal(["V right []"], Verdicts("'ok','no_case':[{'path':'/cases/OLD','was':'OLD'}],'cases':[{'id':'V','volume':true,'result':'reads-as-valid'}]", [A, gone], Gave([A, wrong])));
        Assert.Equal(["A right []", "- wrong [size]"], Verdicts($"'ok','cases':[{CaseA}]", [A, gone], Gave([A, wrong])));
    }

    [Fact]
    public void AnOptionalObjectIsRightWhenItIsMissingAndWrongWhenItIsWrong()
    {
        const string expect = $"'refuses','linux':'ok','cases':[{{'id':'R','volume':true,'result':'refuses','lenient':[{{'path':'/b','optional':true}}]}}]";
        Assert.Equal(["R right []"], Verdicts(expect, [A, B], Gave([A, B])));
        Assert.Equal(["R right []"], Verdicts(expect, [A, B], Gave([A])));
        Assert.Equal(["R right []"], Verdicts(expect, [A, B], Refused()));
        Assert.Equal(["R wrong [size]"], Verdicts(expect, [A, B], Gave([A, "{'path':'/b','type':'file','size':9}"])));
        Assert.Equal(["R wrong [missing]"], Verdicts(expect, [A, B], Gave([B])));
    }

    [Fact]
    public void ARefusalOfAVolumeThatHasToOpen() =>
        Assert.Equal(["A wrong [open]"], Verdicts($"'ok','cases':[{CaseA}]", [A], Refused()));

    [Fact]
    public void WhereTheVolumeIsRefusedRightlyTheOtherCasesAreNotTested()
    {
        const string expect = $"'refuses','cases':[{{'id':'R','volume':true,'result':'refuses'}},{CaseA}]";
        Assert.Equal(["R right []", "A not-tested []"], Verdicts(expect, [A], Refused()));
        Assert.Equal(["R wrong [open]", "A wrong [open]"], Verdicts(expect, [A], Gave([A])));
    }

    [Fact]
    public void LoopsAndMemoryAreWrong() =>
        Assert.Equal(["A wrong [loop,memory]"], Verdicts($"'ok','cases':[{CaseA}]", [A],
            Gave([A], new ReadEvent("loop", "readdir", "/a", ""), new ReadEvent("memory", "read", "/a", ""))));

    [Fact]
    public void AKnownHangIsNotTestedWithAllBelowIt()
    {
        const string folder = "{'path':'/d','type':'dir'}";
        const string file = "{'path':'/d/a','type':'file','size':3}";
        const string expect = $"'ok','cases':[{{'id':'D','paths':['/d'],'result':'reads-as-valid'}},{{'id':'F','paths':['/d/a'],'result':'reads-as-valid'}},{CaseB}]";
        var without = new HashSet<string> { "/d" };
        Assert.Equal(["D not-tested []", "F not-tested []", "B right []"], Verdicts(expect, [folder, file, B], Gave([B]) with { LeftOut = without }));
        Assert.Equal(["D not-tested []", "F not-tested []", "B wrong [missing]"], Verdicts(expect, [folder, file, B], Gave([]) with { LeftOut = without }));
    }

    [Fact]
    public void ACaseOfTheWholeVolumeIsNotRightWithAKnownHangOfNoOtherCase()
    {
        const string expect = $"'ok','cases':[{{'id':'V','volume':true,'result':'reads-as-valid'}},{CaseB}]";
        Assert.Equal(["V not-tested []", "B right []"], Verdicts(expect, [A, B], Gave([B]) with { LeftOut = new HashSet<string> { "/a" } }));
        Assert.Equal(["V right []", "B not-tested []"], Verdicts(expect, [A, B], Gave([A]) with { LeftOut = new HashSet<string> { "/b" } }));
    }

    [Fact]
    public void WhereTheVolumeIsAKnownHangNothingIsTested() =>
        Assert.Equal(["A not-tested []", "B not-tested []"], Verdicts($"'ok','cases':[{CaseA},{CaseB}]", [A, B], Refused() with { LeftOut = new HashSet<string> { "volume" } }));

    [Fact]
    public void WhatIsBelowAFolderWithAWrongErrorIsNotTested()
    {
        const string expect = "'ok','cases':[{'id':'D','paths':['/d'],'result':'reads-as-valid'},{'id':'F','paths':['/d/a'],'result':'reads-as-valid'}]";
        Assert.Equal(["D wrong [errors]", "F not-tested []"],
            Verdicts(expect, ["{'path':'/d','type':'dir'}", "{'path':'/d/a','type':'file','size':3}"], Gave(["{'path':'/d','type':'dir','errors':{'readdir':'x'}}"])));
    }

    [Fact]
    public void GapsAreTakenFromTheReaderToo()
    {
        const string listed = "{'path':'/a','type':'file','nlink':1,'atime':'2001-02-03T04:05:06.123456789Z'}";
        const string given = "{'path':'/a','type':'file','nlink':0,'atime':'2001-02-03T04:05:06.123000000Z'}";
        Assert.Equal(["A right []"], Verdicts($"'ok','cases':[{CaseA}]", [listed], Gave([given])));
    }

    [Theory]
    [InlineData("2001-02-03T04:05:06.123456700", "right []")]
    [InlineData("2001-02-03T04:05:06.123456700Z", "wrong [mtime]")]
    [InlineData("2001-02-03T05:05:06.123456700", "wrong [mtime]")]
    public void WhereTheZoneIsNotRecordedTheLocalTimeCounts(string local, string verdict)
    {
        const string listed = "{'path':'/a','type':'file','mtime':'2001-02-03T04:05:06.123456789Z'}";
        const string expect = $"'ok','cases':[{CaseA}],'right':[{{'case':'A','path':'/a','field':'mtime','value':'2001-02-03T04:05:06.123456789'}}]";
        var given = $"{{'path':'/a','type':'file','mtime':'2001-02-03T04:05:06.123456700Z','mtime:local':'{local}'}}";
        Assert.Equal(["A " + verdict], Verdicts(expect, [listed], Gave([given])));
        Assert.Equal(["A right []"], Verdicts($"'ok','cases':[{CaseA}]", [listed], Gave([given])));
    }

    [Theory]
    [InlineData("''", "''", "right []")]
    [InlineData("null", "''", "right []")]
    [InlineData("''", "null", "wrong [label]")]
    [InlineData("'L'", "''", "wrong [label]")]
    public void AnEmptyLabelIsNoneUnlessTheRightOneIsEmpty(string right, string given, string verdict)
    {
        var expect = $"'ok','cases':[{{'id':'V','volume':true,'result':'reads-as-valid'}}],'right':[{{'case':'V','path':'volume','field':'label','value':{right}}}]";
        var answer = new Answer(true, null, [TemporarySet.Json($"{{'volume':{{'label':{given}}}}}"), TemporarySet.Json(A)], [], new HashSet<string>());
        Assert.Equal(["V " + verdict], Verdicts(expect, [A], answer));
    }

    [Fact]
    public void AGapIsOfTheVolumeToo()
    {
        const string expect = $"'ok','cases':[{{'id':'V','volume':true,'result':'reads-as-valid'}}],'right':[{{'case':'V','path':'volume','field':'serial','value':7}}]";
        var answer = new Answer(true, null, [new() { ["volume"] = new JsonObject { ["serial"] = 0 } }, TemporarySet.Json(A)], [], new HashSet<string>());
        Assert.Equal(["V right []"], Verdicts(expect, [A], answer));
    }

    [Fact]
    public void AGapWithAPathIsOfThatObjectAlone()
    {
        string[] Lines(string mode) => [$"{{'path':'/','type':'dir','mode_octal':'{mode}'}}", $"{{'path':'/a','type':'file','mode_octal':'{mode}'}}"];
        Assert.Equal(["A wrong [mode_octal]"], Verdicts($"'ok','cases':[{CaseA}]", Lines("0100644"), Gave(Lines("0100600"))));
    }

    [Fact]
    public void WhatTheApiCannotGiveCountsNeitherWay()
    {
        const string hidden = "{'path':'/b','type':'file','size':4,'hidden':true}";
        const string expect = $"'ok','cases':[{CaseA},{CaseB}]";
        Assert.Equal(["A right []", "B not-tested []"], Verdicts(expect, [A, hidden], Gave([A])));
        Assert.Equal(["A right []", "B not-tested []"], Verdicts(expect, [A, hidden], Gave([A, "{'path':'/b','type':'file','size':9}"])));
    }

    [Fact]
    public void ACorrectionCanSayThatTheApiCannotGiveAnObject()
    {
        const string expect = $"'ok','right':[{{'case':'B','path':'/b','field':'hidden','value':true}}],'cases':[{CaseA},{CaseB}]";
        Assert.Equal(["A right []", "B not-tested []"], Verdicts(expect, [A, B], Gave([A])));
    }

    [Theory]
    [InlineData("wrong", "V wrong [aside]")]
    [InlineData("not-tested", "V not-tested []")]
    [InlineData("right", "V right []")]
    public void AFormatCanSayWhatTheListingDoesNotShow(string says, string verdict)
    {
        const string expect = $"'ok','cases':[{{'id':'V','volume':true,'result':'reads-as-valid'}},{CaseA}]";
        var answer = new Answer(true, null, [new() { ["volume"] = new JsonObject { ["aside"] = says } }, TemporarySet.Json(A)], [], new HashSet<string>());
        Assert.Equal([verdict, "A right []"], Verdicts(expect, [A], answer));
    }

    [Fact]
    public void WhatTheApiCannotBeAskedForIsNotTested()
    {
        var fixture = _made.Add("n", $"{{'open':'ok','cases':[{CaseA}]}}", [TemporarySet.Volume, A], "'do=what-the-api-cannot'");
        Assert.Equal(["A not-tested []"], Judge.Of(new SelfTestFormat(), fixture, Gave([])).Cases.Select(c => $"{c.Case} {c.VerdictText} [{c.KindsText}]"));
        Assert.Equal(["A wrong [memory]"], Judge.Of(new SelfTestFormat(), fixture, Gave([A], new ReadEvent("memory", "read", "/a", ""))).Cases.Select(c => $"{c.Case} {c.VerdictText} [{c.KindsText}]"));
    }

    [Fact]
    public void BootEntriesAreNoObjects()
    {
        const string fault = "{'id':'B','volume':true,'boot':true,'edit':'e','result':'error-on-access'}";
        var fixture = _made.Add("b", $"{{'open':'ok','cases':[{fault}]}}", [TemporarySet.Volume, "{'boot':0}", A]);

        Assert.True(fixture.Cases.Single().IsBootFault);
        Assert.Single(fixture.BootEntries());
        Assert.Equal(["B right []"], Judge.Of(new SelfTestFormat(), fixture, Gave([A])).Cases.Select(c => $"{c.Case} {c.VerdictText} [{c.KindsText}]"));
        Assert.Equal(["B wrong [open]"], Judge.Of(new SelfTestFormat(), fixture, Refused()).Cases.Select(c => $"{c.Case} {c.VerdictText} [{c.KindsText}]"));
    }

    [Fact]
    public void TheAnswerOfTwoIsTold()
    {
        const string expect = "'ok','cases':[{'id':'A','paths':['/a'],'result':'error-on-access','lenient':[{'path':'/a','field':'errors','value':null},{'path':'/a','field':'size','value':3}]}]";
        Assert.Equal("strict", Result(expect, [Bad], Gave([Bad])).Cases.Single().Answer);
        Assert.Equal("lenient", Result(expect, [Bad], Gave([A])).Cases.Single().Answer);
    }

    [Fact]
    public void TheBaselineComesBackAsItWasWritten()
    {
        var file = System.IO.Path.Combine(_made.Folder, "known-failures.tsv");
        var result = Result($"'ok','cases':[{CaseA},{CaseB}]", [A, B], Gave(["{'path':'/a','type':'file','size':9}", B]));

        Baseline.Empty.With([result], new HashSet<string>()).Write(file);
        var baseline = Baseline.Load(file);

        Assert.Equal(["# fixture\tcase\tverdict\tkinds\tobjects", "a\tA\twrong\tsize\t1"], System.IO.File.ReadAllLines(file));
        Assert.Empty(baseline.Compare(result));
        result.AssertMatchesBaseline(baseline);
        Assert.Equal(["a"], baseline.Fixtures);
        Assert.Empty(baseline.With([], new HashSet<string>()).Fixtures);
        Assert.Equal(["a"], baseline.With([], new HashSet<string> { "a" }).Fixtures);
    }

    [Fact]
    public void TheBaselineTellsEachChange()
    {
        var file = System.IO.Path.Combine(_made.Folder, "known-failures.tsv");
        System.IO.File.WriteAllLines(file, ["a\tA\twrong\tsize\t1", "a\tGone\twrong\tsize\t1", "a\t-\twrong\textra\t2"]);
        var baseline = Baseline.Load(file);

        IEnumerable<string> Changes(string a, string b) => baseline
            .Compare(Result($"'ok','cases':[{CaseA},{CaseB}]", [A, B], Gave([a, b])))
            .Select(c => $"{c.Case}: {c.Before} -> {c.Now}{(c.IsFixed ? " fixed" : "")}");

        const string gone = "Gone: wrong [size] 1 -> no such case";
        const string none = "-: wrong [extra] 2 -> right fixed";
        Assert.Equal(["A: wrong [size] 1 -> right fixed", gone, none], Changes(A, B));
        Assert.Equal(["A: wrong [size] 1 -> wrong [type] 1", "B: right -> wrong [size] 1", gone, none],
            Changes("{'path':'/a','type':'dir','size':3}", "{'path':'/b','type':'file','size':9}"));
    }

    /// <summary>A defect of the reader is not compared, but for a field that a case says is absent.</summary>
    [Fact]
    public void AnAbsentFieldOfACaseIsComparedInSpiteOfADefect()
    {
        const string right = "'right':[{'case':'A','path':'/a','field':'nlink','value':null}],";
        const string given = "{'path':'/a','type':'file','size':3,'nlink':7}";
        Assert.Equal(["A right []"], Verdicts($"'ok','cases':[{CaseA}]", [A], Gave([given])));
        Assert.Equal(["A wrong [nlink]"], Verdicts($"'ok',{right}'cases':[{CaseA}]", [A], Gave([given])));
        Assert.Equal(["A right []"], Verdicts($"'ok',{right}'cases':[{CaseA}]", [A], Gave([A])));
    }

    /// <summary>A further object that differs in the same way is told, and one that no longer does.</summary>
    [Fact]
    public void TheBaselineTellsHowManyObjectsDiffer()
    {
        var file = System.IO.Path.Combine(_made.Folder, "known-failures.tsv");
        System.IO.File.WriteAllLines(file, ["a\t-\twrong\tsize\t2"]);
        IEnumerable<string> Changes(params string[] given) => Baseline.Load(file)
            .Compare(Result("'ok','cases':[]", [A, B, "{'path':'/c','type':'file','size':3}"], Gave(given)))
            .Select(c => $"{c.Case}: {c.Before} -> {c.Now}");

        const string wrongA = "{'path':'/a','type':'file','size':9}";
        const string wrongB = "{'path':'/b','type':'file','size':9}";
        Assert.Empty(Changes(wrongA, wrongB, "{'path':'/c','type':'file','size':3}"));
        Assert.Equal(["-: wrong [size] 2 -> wrong [size] 3"], Changes(wrongA, wrongB, "{'path':'/c','type':'file','size':9}"));
        Assert.Equal(["-: wrong [size] 2 -> wrong [size] 1"], Changes(wrongA, B, "{'path':'/c','type':'file','size':3}"));
    }

    [Fact]
    public void HalfASurrogatePairComesIntoAListAndAMessage()
    {
        const string half = "/\udc00 'x'\ud83d\ude00";
        Assert.Equal(half, HalfSurrogates.FromJson<string>(HalfSurrogates.ToJson(half)));
        Assert.Equal("/\\udc00 'x'\ud83d\ude00", HalfSurrogates.Escape(half));
    }

    [Theory]
    [InlineData("[{'path':'/a','field':'size','value':5}]", "{'path':'/a','type':'file','size':5}")]
    [InlineData("[{'path':'/a','field':'errors','value':{'read':'EIO'}}]", "{'path':'/a','type':'file','size':3,'errors':{'open':'x'}}")]
    [InlineData("[{'path':'/a','absent':true},{'path':'/c','line':{'type':'file','size':3}}]", "{'path':'/c','type':'file','size':3}")]
    [InlineData("[{'path':'/a','field':'mtime','value':null}],[{'path':'/a','field':'size','value':null}]", "{'path':'/a','type':'file'}")]
    public void EveryAnswerOfAlsoIsRight(string also, string given)
    {
        var expect = $"'ok','cases':[{CaseA[..^1]},'also':[{also}]}},{CaseB}]";
        Assert.Equal(["A right []", "B right []"], Verdicts(expect, [A, B], Gave([A, B])));
        Assert.Equal(["A right []", "B right []"], Verdicts(expect, [A, B], Gave([given, B])));
        Assert.Equal(["A right []", "B wrong [size]"], Verdicts(expect, [A, B], Gave([given, "{'path':'/b','type':'file','size':9}"])));
        Assert.Equal(["A wrong [size]", "B right []"], Verdicts(expect, [A, B], Gave(["{'path':'/a','type':'file','size':9}", B])));
    }

    [Fact]
    public void AnAnswerOfAlsoCountsWhole()
    {
        const string expect = $"'ok','cases':[{{'id':'A','paths':['/a','/b'],'result':'reads-as-valid','also':[[{{'path':'/a','field':'size','value':5}},{{'path':'/b','field':'size','value':6}}],[{{'path':'/a','field':'type','value':'dir'}}]]}}]";
        string[] Lines(string type, int a, int b) => [$"{{'path':'/a','type':'{type}','size':{a}}}", $"{{'path':'/b','type':'file','size':{b}}}"];
        Assert.Equal(["A right []"], Verdicts(expect, [A, B], Gave(Lines("file", 5, 6))));
        Assert.Equal(["A wrong [size]"], Verdicts(expect, [A, B], Gave(Lines("file", 5, 4))));
        Assert.Equal(["A wrong [type]"], Verdicts(expect, [A, B], Gave(Lines("dir", 5, 6))));
    }

    [Fact]
    public void ADiskThatMayBeRefusedIsRightEitherWay()
    {
        const string expect = $"'ok','cases':[{{'id':'A','class':'VAL','paths':['/a'],'result':'reads-as-valid','may_refuse':'the old form'}},{CaseB}]";
        var refused = Result(expect, [A, B], Refused());
        Assert.Equal(["A right", "B not-tested"], refused.Cases.Select(c => $"{c.Case} {c.VerdictText}"));
        Assert.Equal(["A right []", "B right []"], Verdicts(expect, [A, B], Gave([A, B])));
        Assert.Equal(["A wrong [size]", "B right []"], Verdicts(expect, [A, B], Gave(["{'path':'/a','type':'file','size':9}", B])));
        Assert.Equal(["A wrong [open]"], Verdicts($"'ok','cases':[{CaseA}]", [A], Refused()));
    }

    [Fact]
    public void RunningOutOfMemoryIsNoRefusalThatIsAllowed()
    {
        const string expect = "'ok','cases':[{'id':'A','paths':['/a'],'result':'reads-as-valid','may_refuse':'the old form'}]";
        Assert.All(Verdicts(expect, [A], Refused() with { Events = [new("memory", Observation.Mount, "volume", "?")] }), text => Assert.DoesNotContain("right", text, StringComparison.Ordinal));
    }

    private static Answer Gave(string[] lines, params ReadEvent[] events) =>
        new(true, null, [.. lines.Prepend(TemporarySet.Volume).Select(TemporarySet.Json)], events, new HashSet<string>());

    private static Answer Refused() => new(false, "no", [], [], new HashSet<string>());

    // Expect is the block from the word of 'open' on.
    private FixtureResult Result(string expect, string[] listing, Answer answer) =>
        Judge.Of(new SelfTestFormat(), _made.Add("a", $"{{'open':{expect}}}", [TemporarySet.Volume, .. listing]), answer);

    private IEnumerable<string> Verdicts(string expect, string[] listing, Answer answer) =>
        Result(expect, listing, answer).Cases.Select(c => $"{c.Case} {c.VerdictText} [{c.KindsText}]");
}

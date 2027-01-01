using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Xunit;

namespace CorpusTests;

/// <summary>The verdicts of an expect block that Guide.Check decides alone. JSON is written with ' for ".</summary>
public class GuideVerdictTests
{
    private const string Volume = "{'volume':{'format':'x','label':'L'}}";
    private const string Root = "{'path':'/','type':'dir'}";
    private const string A = "{'path':'/a','type':'file','size':3,'content':{'sha256':'aa','holes':[]},'errors':null}";
    private const string B = "{'path':'/b','type':'file','size':4,'content':{'sha256':'bb','holes':[]},'errors':null}";
    private const string Bad = "{'path':'/a','type':'file','size':null,'content':null,'errors':{'read':'EIO'}}";
    private const string Refused = "{'volume':{'state':'refused'}}";

    private static readonly string[] Plain = [Volume, Root, A, B];
    private static readonly string[] Damaged = [Volume, Root, Bad, B];

    private static JsonObject Json(string text) => (JsonObject)JsonNode.Parse(text.Replace('\'', '"'))!;

    private static string Case(string result = "reads-as-valid", string about = "'paths':['/a']", string id = "X-A-001", string more = "") =>
        $"{{'id':'{id}',{about},'result':'{result}'{(more.Length == 0 ? "" : "," + more)}}}";

    private static string Block(string open, string cases, string more = "") => $"{{'open':'{open}','cases':[{cases}]{(more.Length == 0 ? "" : "," + more)}}}";

    private static Guide.Checked Check(string block, string[] listing, string[]? mine, bool strict = false) =>
        Guide.Check(Json(block), listing.Select(Json).ToList(), mine?.Select(Json).ToList(), strict);

    private static void Right(string block, string[] listing, string[]? mine) => Assert.Empty(Check(block, listing, mine).Wrong);

    // "path field" of each difference, "path -" where an object is there or not
    private static void Wrong(string block, string[] listing, string[]? mine, params string[] want) =>
        Assert.Equal(want.Order(), Check(block, listing, mine).Wrong.Select(w => $"{w.Path} {w.Field ?? "-"}").Order());

    private static string With(string line, string field, string value)
    {
        var copy = Json(line);
        copy[field] = JsonNode.Parse(value.Replace('\'', '"'));
        return copy.ToJsonString().Replace('"', '\'');
    }

    [Fact]
    public void RefusesWithoutLenient()
    {
        var block = Block("refuses", Case("refuses") + "," + Case(id: "X-B-002"));
        Right(block, [Refused], null);
        var wrong = Assert.Single(Check(block, [Refused], Plain).Wrong);
        Assert.Equal(["X-A-001", "X-B-002"], wrong.Cases);
        Assert.Equal("volume", wrong.Path);
    }

    [Fact]
    public void RefusesWithLenientWhereLinuxOpens()
    {
        var block = Block("refuses", Case("refuses", more: "'lenient':[{'path':'/a','field':'size','value':5}]"), "'linux':'ok'");
        Right(block, Plain, null);
        Right(block, Plain, [Volume, Root, With(A, "size", "5"), B]);
        Wrong(block, Plain, Plain, "/a size");
        Assert.Equal(["X-A-001"], Check(block, Plain, [Volume, Root, With(A, "size", "5"), B]).Lenient);
        Assert.Empty(Check(block, Plain, null).Lenient);
        Assert.NotEmpty(Check(block, Plain, [Volume, Root, With(A, "size", "5"), B], strict: true).Wrong);
    }

    [Fact]
    public void AnOptionalObjectMayBeMissing()
    {
        var block = Block("refuses", Case("refuses", "'volume':true", more: "'lenient':[{'path':'/b','optional':true},{'path':'/b','field':'size','value':9}]"), "'linux':'ok'");
        Right(block, Plain, null);
        Right(block, Plain, [Volume, Root, A, With(B, "size", "9")]);
        Right(block, Plain, [Volume, Root, A]);
        Wrong(block, Plain, Plain, "/b size");
        Wrong(block, Plain, [Volume, Root, A, With(B, "content", "{'sha256':'cc'}")], "/b content", "/b size");
        Wrong(block, Plain, [Volume, Root, A, With(B, "size", "9"), With(B, "size", "9")], "/b -");
        Wrong(block, Plain, [Volume, Root], "/a -");
        Wrong(block, Plain, [Volume, Root, With(B, "size", "9")], "/a -");
        Assert.Equal(["X-A-001"], Check(block, Plain, [Volume, Root, A]).Lenient);
        Assert.NotEmpty(Check(block, Plain, [Volume, Root, A], strict: true).Wrong);
    }

    [Fact]
    public void AnOptionalFolderIsMissingWithWhatIsInIt()
    {
        const string folder = "{'path':'/d','type':'dir'}";
        const string file = "{'path':'/d/f','type':'file','size':3}";
        string[] listing = [.. Plain, folder, file];
        var block = Block("ok", Case(), "'right':[{'case':'X-A-001','path':'/d','optional':true}]");
        Right(block, listing, listing);
        Right(block, listing, Plain);
        Wrong(block, listing, [.. Plain, folder], "/d/f -");
        Wrong(block, listing, [Volume, Root, A], "/b -");
    }

    [Fact]
    public void RefusesWithLenientWhereLinuxRefusesToo()
    {
        var block = Block("refuses", Case("refuses", more: "'lenient':[{'path':'/','line':{'type':'dir'}},{'path':'/a','line':{'type':'file','size':3}}]"));
        Right(block, [Refused], null);
        Right(block, [Refused], [Volume, Root, A]);
        Wrong(block, [Refused], [Volume, Root, A, B], "/b -");
        Wrong(block, [Refused], [Volume, Root], "/a -");
    }

    [Fact]
    public void OkRefusedIsRightOnlyWhereAllCasesAreFaults()
    {
        Right(Block("ok", Case("error-on-access")), Damaged, null);
        Wrong(Block("ok", Case("error-on-access") + "," + Case(id: "X-B-002")), Damaged, null, "volume -");
        Wrong(Block("ok", ""), Plain, null, "volume -");
    }

    [Fact]
    public void OkOpenedIsComparedAfterRight()
    {
        var block = Block("ok", Case(), "'right':[{'path':'/a','field':'size','value':9}]");
        Right(block, Plain, [Volume, Root, With(A, "size", "9"), B]);
        Wrong(block, Plain, Plain, "/a size");
    }

    [Fact]
    public void OkBesideLinuxRefusesHasTheLinesOfRightAndNoMore()
    {
        var block = Block("ok", Case(), "'linux':'refuses','right':[{'path':'/a','line':{'type':'file','size':3}}]");
        Right(block, [Refused], [Volume, A]);
        Wrong(block, [Refused], [Volume, A, B], "/b -");
    }

    [Fact]
    public void UnlistedComparesOnlyWhatRightHas()
    {
        var block = Block("unlisted", Case(), "'linux':'refuses','right':[{'path':'/a','line':{'type':'file','size':3}}]");
        Right(block, [Refused], [Volume, A, B]);
        Wrong(block, [Refused], [Volume, B], "/a -");
        Wrong(block, [Refused], null, "volume -");
    }

    [Fact]
    public void ReadsAsValidIsAsListed()
    {
        var block = Block("ok", Case());
        Right(block, Plain, Plain);
        Wrong(block, Plain, [Volume, Root, B], "/a -");
        Wrong(block, Plain, [Volume, Root, A, A, B], "/a -");
        Wrong(block, Plain, [Volume, Root, With(A, "size", "4"), B], "/a size");
        Wrong(block, Plain, [Volume, Root, With(A, "errors", "{'read':'x'}"), B], "/a errors");
        Wrong(block, Plain, [With(Volume, "volume", "{'label':'M'}"), Root, A, B], "volume label");
        Right(block, Plain, [Volume, Root, "{'path':'/a'}", B]);
    }

    [Fact]
    public void ErrorOnAccessHasToFail()
    {
        var block = Block("ok", Case("error-on-access"));
        Right(block, Damaged, Damaged);
        Right(block, Damaged, [Volume, Root, With(Bad, "errors", "{'open':'other'}"), B]);
        Wrong(block, Damaged, [Volume, Root, With(Bad, "errors", "null"), B], "/a errors");
        Wrong(block, Damaged, [Volume, Root, With(With(Bad, "type", "'dir'"), "size", "3"), B], "/a type");
    }

    [Fact]
    public void NothingBelowAFailingFolderIsCompared()
    {
        string[] listing = [Volume, Root, "{'path':'/a','type':'dir','errors':{'readdir':'EIO'}}"];
        Right(Block("ok", Case("error-on-access")), listing, [.. listing, "{'path':'/a/x','type':'file'}"]);
    }

    [Fact]
    public void AFolderAboveMayFailOnlyWhereAllCasesAreFaults()
    {
        string[] listing = [Volume, Root, "{'path':'/d','type':'dir'}", "{'path':'/d/a','type':'file','errors':{'read':'EIO'}}"];
        string[] above = [Volume, Root, "{'path':'/d','type':'dir','errors':{'readdir':'x'}}"];
        var fault = Case("error-on-access", "'paths':['/d/a']");
        Right(Block("ok", fault), listing, above);
        Wrong(Block("ok", fault + "," + Case(about: "'paths':['/b']", id: "X-B-002")), listing, above, "/d errors");
    }

    [Fact]
    public void LenientIsStrictWithAnErrorElseInFull()
    {
        var block = Block("ok", Case("error-on-access", more: "'lenient':[{'path':'/a','field':'errors','value':null},{'path':'/a','field':'size','value':3}]"));
        var strict = Check(block, Damaged, Damaged);
        Assert.Empty(strict.Wrong);
        Assert.Empty(strict.Lenient);
        var lenient = Check(block, Damaged, [Volume, Root, A, B]);
        Assert.Empty(lenient.Wrong);
        Assert.Equal(["X-A-001"], lenient.Lenient);
        Wrong(block, Damaged, [Volume, Root, With(A, "size", "4"), B], "/a size");
    }

    [Fact]
    public void AnErrorThatLenientGivesFailsBoth()
    {
        var block = Block("ok", Case("error-on-access", more: "'lenient':[{'path':'/a','field':'errors','value':{'read':'EIO'}},{'path':'/a','field':'size','value':3}]"));
        Right(block, Damaged, Damaged);
        var lenient = Check(block, Damaged, [Volume, Root, With(Bad, "size", "3"), B]);
        Assert.Empty(lenient.Wrong);
        Assert.Equal(["X-A-001"], lenient.Lenient);
        Wrong(block, Damaged, [Volume, Root, With(Bad, "size", "4"), B], "/a size");
        Wrong(block, Damaged, [Volume, Root, With(A, "size", "3"), B], "/a errors");
    }

    [Fact]
    public void RightRemovesAddsAndSetsNull()
    {
        var block = Block("ok", Case(), "'right':[{'path':'/b','absent':true},{'path':'/c','line':{'type':'file'}},{'path':'/a','field':'size','value':null}]");
        const string c = "{'path':'/c','type':'file'}";
        Right(block, Plain, [Volume, Root, With(A, "size", "null"), c]);
        Right(block, Plain, [Volume, Root, "{'path':'/a'}", c]);
        Wrong(block, Plain, [Volume, Root, A, c], "/a size");
        Wrong(block, Plain, [Volume, Root, With(A, "size", "null"), B, c], "/b -");
    }

    [Fact]
    public void LinesWithOnePathPairInAnyOrderAndNthNamesOne()
    {
        string[] listing = [Volume, Root, A, With(A, "size", "7")];
        Right(Block("ok", Case()), listing, [Volume, Root, With(A, "size", "7"), A]);
        var block = Block("ok", Case(), "'right':[{'path':'/a','field':'size','value':8,'nth':2}]");
        Right(block, listing, [Volume, Root, With(A, "size", "8"), A]);
        Wrong(block, listing, listing, "/a size");
    }

    [Theory]
    [InlineData("'size'", true)]
    [InlineData("{'field':'size','path':'/a'}", true)]
    [InlineData("{'field':'size','path':'/b'}", false)]
    [InlineData("{'field':'size','type':'file'}", true)]
    [InlineData("{'field':'size','type':'dir'}", false)]
    [InlineData("{'field':'size','path':'/','below':true}", true)]
    [InlineData("{'field':'size','path':'/a','below':true}", false)]
    [InlineData("{'field':'size','path':'/a','nth':2}", false)]
    public void NotCompared(string row, bool leftOut)
    {
        var check = Check(Block("ok", Case(), $"'not_compared':[{row}]"), Plain, [Volume, Root, With(A, "size", "9"), B]);
        Assert.Equal(leftOut, check.Wrong.Count == 0);
    }

    [Fact]
    public void AFieldThatRightGivesIsComparedAllTheSame()
    {
        var block = Block("ok", Case(), "'not_compared':['size'],'right':[{'path':'/a','field':'size','value':9}]");
        Wrong(block, Plain, Plain, "/a size");
    }

    [Fact]
    public void AnyName()
    {
        var one = Block("ok", Case(), "'not_compared':[{'field':'name','path':'/a'}]");
        Right(one, Plain, [Volume, Root, With(A, "path", "'/zz'"), B]);
        Wrong(one, Plain, [Volume, Root, B], "/a -");

        string[] listing = [Volume, Root, "{'path':'/d','type':'dir'}", "{'path':'/d/e','type':'dir'}", "{'path':'/d/e/f','type':'file','size':1}", "{'path':'/d/g','type':'file','size':2}"];
        var below = Block("ok", Case(), "'not_compared':[{'field':'name','path':'/d','below':true}]");
        string[] mine = [.. listing[..3], "{'path':'/d/x','type':'file','size':2}", "{'path':'/d/y','type':'dir'}", "{'path':'/d/y/z','type':'file','size':1}"];
        Right(below, listing, mine);
        Assert.NotEmpty(Check(below, listing, mine[..^1]).Wrong);
    }

    [Fact]
    public void WhatLinuxDidNotSayIsNotCompared()
    {
        string[] listing = [Volume, Root, "{'path':'/a','type':'file','size':null,'content':null}"];
        string[] fails = [Volume, Root, "{'path':'/a','type':'file','size':7,'errors':{'read':'x'}}"];
        Right(Block("ok", Case()), listing, fails);
        Right(Block("ok", Case()), listing, [Volume, Root, "{'path':'/a','type':'file','size':7,'content':{'sha256':'aa'}}"]);
        Wrong(Block("ok", Case("error-on-access")), listing, listing, "/a errors");
    }

    [Fact]
    public void AnAccessListOfAnUnknownFormIsAFailure() =>
        Wrong(Block("ok", Case()), [Volume, Root, With(A, "errors", "{'getxattr:system.posix_acl_access':'ENOTSUP'}"), B], Plain, "/a errors");

    [Theory]
    [InlineData("{'read':'ENOTSUP'}")]
    [InlineData("{'FS_IOC_FIEMAP':'EUCLEAN'}")]
    [InlineData("{'getxattr:user.a':'E2BIG'}")]
    public void NoFailures(string errors)
    {
        Right(Block("ok", Case()), [Volume, Root, With(A, "errors", errors), B], Plain);
    }

    [Fact]
    public void DifferencesAreOfTheClosestCasesElseOfTheVolume()
    {
        var block = Block("ok", Case(about: "'volume':true", id: "X-V-001") + "," + Case(about: "'paths':['/']", id: "X-R-002") + "," + Case());
        var check = Check(block, Plain, [Volume, Root, With(A, "size", "9"), With(B, "size", "9")]);
        Assert.Equal(["X-A-001"], check.Wrong.Single(w => w.Path == "/a").Cases);
        Assert.Equal(["X-R-002"], check.Wrong.Single(w => w.Path == "/b").Cases);
        var cases = (JsonArray)Json(block)["cases"]!;
        Assert.Equal(["X-R-002"], Guide.Owners(cases, "volume"));    // the path / covers the volume too
        cases.RemoveAt(1);
        Assert.Equal(["X-V-001"], Guide.Owners(cases, "volume"));
        Assert.Equal(["X-V-001"], Guide.Owners(cases, "/b"));
    }

    [Fact]
    public void NumbersAreComparedExactly()
    {
        string[] listing = [Volume, "{'path':'/a','size':9223372036854775807}"];
        Right(Block("ok", Case()), listing, listing);
        Wrong(Block("ok", Case()), listing, [Volume, "{'path':'/a','size':9223372036854775806}"], "/a size");
        var mine = new List<JsonObject> { Json(Volume), new() { ["path"] = "/a", ["size"] = long.MaxValue } };
        Assert.Empty(Guide.Check(Json(Block("ok", Case())), listing.Select(Json).ToList(), mine).Wrong);
    }

    [Fact]
    public void ContentHashIsTheOneForTheHolesOfTheAnswer()
    {
        const string listed = "{'path':'/a','content':{'sha256':'aa','holes':[[0,1]]}}";
        var block = Block("ok", Case(), "'right':[{'path':'/a','field':'content','value':{'sha256':'cc','holes':[[1,1]]}}]");
        const string mine = "{'path':'/a','content':{'sha256':'aa','by_holes':[{'holes':[[0,1]],'sha256':'aa'},{'holes':[[1,1]],'sha256':'cc'}]}}";
        Right(block, [Volume, listed], [Volume, mine]);
        Right(Block("ok", Case()), [Volume, listed], [Volume, mine]);
        Wrong(block, [Volume, listed], [Volume, "{'path':'/a','content':{'sha256':'aa'}}"], "/a content");
    }

    [Fact]
    public void HalfASurrogatePairInAName()
    {
        const string line = "{'path':'/\\udc00','type':'file','size':1}";
        Right(Block("ok", Case(about: "'paths':['/\\udc00']")), [Volume, line], [Volume, line]);
        Wrong(Block("ok", Case()), [Volume, line], [Volume], "/\udc00 -");
    }

    [Theory]
    [InlineData("'label':'caf\\ufffd','label_raw':'636166e9'", true)]
    [InlineData("'label':'caf\u00e9','label_raw':'636166e9'", true)]
    [InlineData("'label':'caf\\ufffd'", false)]
    [InlineData("'label':'caf\u00e9'", false)]
    [InlineData("'label':'caf\\ufffd','label_raw':'636166e8'", false)]
    [InlineData("'label':null", false)]
    public void ALabelThatIsNotUtf8IsComparedByItsBytes(string given, bool right)
    {
        var block = Block("ok", Case(about: "'volume':true"));
        var said = Check(block, ["{'volume':{'label':'caf\\ufffd','label_raw':'636166e9'}}", Root], [$"{{'volume':{{{given}}}}}", Root]);
        Assert.Equal(right, said.Wrong.Count == 0);
        Assert.All(said.Wrong, w => Assert.StartsWith("label", w.Field));
    }

    [Theory]
    [InlineData("'target':'/\\ufffd','target_raw':'2fff'", true)]
    [InlineData("'target':'/\\ufffd'", false)]
    [InlineData("'target':'/\\ufffd','target_raw':'2ffe'", false)]
    [InlineData("'type':'symlink'", true)]    // it does not give the target
    public void ATargetThatIsNotUtf8IsComparedByItsBytes(string given, bool right)
    {
        var said = Check(Block("ok", Case()), [Volume, Root, "{'path':'/a','target':'/\\ufffd','target_raw':'2fff'}"], [Volume, Root, $"{{'path':'/a',{given}}}"]);
        Assert.Equal(right, said.Wrong.Count == 0);
        Assert.All(said.Wrong, w => Assert.StartsWith("target", w.Field));
    }

    [Fact]
    public void NamesThatAreNotUtf8AreComparedByTheirBytes()
    {
        const string ff = "{'path':'/f\\ufffd','name_raw':'66ff','size':1}";
        const string fe = "{'path':'/f\\ufffd','name_raw':'66fe','size':2}";
        const string text = "{'path':'/f\\ufffd','size':1}";
        var block = Block("ok", Case(about: "'paths':['/f\\ufffd']"));
        Right(block, [Volume, Root, ff, fe], [Volume, Root, fe, ff]);
        Wrong(block, [Volume, Root, ff], [Volume, Root, text], "/f\ufffd name");
        Wrong(block, [Volume, Root, ff], [Volume, Root, With(fe, "size", "1")], "/f\ufffd name_raw");
        Wrong(block, [Volume, Root, ff, fe], [Volume, Root, ff], "/f\ufffd -");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnObjectThatFailedStandsInForNoOtherWhereTheNamesAreFree(bool below)
    {
        const string link = "{'path':'/k','type':'symlink','size':3}";
        const string badLink = "{'path':'/k','type':'symlink','errors':{'lstat':'x'}}";
        const string noType = "{'path':'/k','errors':{'lstat':'x'}}";
        const string locked = "{'path':'/m','type':'file','size':3,'errors':{'read':'x'}}";
        const string read = "{'path':'/m','type':'file','size':3}";
        string[] listing = [Volume, Root, "{'path':'/a','type':'file','size':3,'errors':{'open':'ENOKEY'}}", "{'path':'/b','type':'symlink','size':3}"];
        var names = below ? "{'path':'/','field':'name','below':true}" : "{'path':'/a','field':'name'},{'path':'/b','field':'name'}";
        var block = Block("ok", Case("error-on-access"), $"'not_compared':[{names}]");

        bool CaseFails(params string[] mine) => Check(block, listing, [Volume, Root, .. mine]).Wrong.Any(w => w.Cases.Contains("X-A-001"));

        Right(block, listing, [Volume, Root, link, locked]);
        Right(block, listing, [Volume, Root, link, noType.Replace("/k", "/m")]);
        Assert.False(CaseFails(badLink, locked));
        Assert.True(CaseFails(noType, read));
        Assert.True(CaseFails(badLink, read));
        Assert.True(CaseFails(noType));
        Assert.True(CaseFails(link));
    }

    [Fact]
    public void ATextWithAReplacementCharacterThatIsStoredIsCompared()
    {
        const string stored = "{'volume':{'label':'\\ufffd'}}";
        Right(Block("ok", Case(about: "'volume':true")), [stored, Root], [stored, Root]);
        Wrong(Block("ok", Case(about: "'volume':true")), [stored, Root], ["{'volume':{'label':'x'}}", Root], "volume label");
    }
}

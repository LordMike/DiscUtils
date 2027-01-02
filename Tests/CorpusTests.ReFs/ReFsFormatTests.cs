using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Xunit;

namespace CorpusTests.ReFs;

/// <summary>
/// Deliberate wrong answers in the form that <see cref="ReFsFormat" /> gives them, against a listing in the set's form: each one has to be a
/// difference of its field. They need no set.
/// </summary>
public sealed class ReFsFormatTests
{
    private const string Sha = "c3eadce9e1c7d962b59cca79e2b189adc6d22e82c5984e88f546764f30e88be2";

    private const string StreamSha = "f712f18ad5f26ecba4ec0cabab5848fb4c11e744e16cb4c1113b16cbdd97a42b";

    /// <summary>A file with a snapshot, an extended attribute and sums for its data, as the listing has it.</summary>
    private const string Listed = """
        {"path": "/f", "type": "file", "size": 200, "mtime": "2026-12-29T23:56:41.2523197Z", "btime": "@910692730085.477580700",
         "xattrs": {"A": {"bytes": 1, "sha256": "aa", "refs:need_ea": false}}, "refs:integrity": "crc64",
         "refs:streams": {},
         "refs:snapshots": {"s1": {"size": 10, "allocated": 16, "runs": null, "content": {"sha256": "f712f18ad5f26ecba4ec0cabab5848fb4c11e744e16cb4c1113b16cbdd97a42b", "holes": []}}},
         "refs:reparse": null}
        """;

    /// <summary>The same file as the format gives it.</summary>
    private const string Given = """
        {"path": "/f", "type": "file", "size": 200, "mtime": "2026-12-29T23:56:41.252319700Z", "btime": "9999-12-31T23:59:59.999999900Z",
         "xattrs": {"A": {"bytes": 1, "sha256": "aa", "refs:need_ea": false}}, "refs:integrity": "some",
         "refs:streams": {},
         "refs:snapshots": {"s1": {"size": 10, "content": "f712f18ad5f26ecba4ec0cabab5848fb4c11e744e16cb4c1113b16cbdd97a42b"}},
         "refs:reparse": "none"}
        """;

    private static readonly ReFsFormat Format = new();

    [Fact]
    public void TheRightAnswerIsRight() => Assert.Empty(Differences(Given));

    [Fact]
    public void AnotherTime() => Assert.Equal(["/f mtime"], Differences(Given.Replace("252319700Z", "252319800Z")));

    [Fact]
    public void AMissingExtendedAttribute() =>
        Assert.Equal(["/f xattrs"], Differences(Given.Replace("{\"A\": {\"bytes\": 1, \"sha256\": \"aa\", \"refs:need_ea\": false}}", "{}")));

    [Fact]
    public void NoSumsWhereThereAreSome() => Assert.Equal(["/f refs:integrity"], Differences(Given.Replace("\"some\"", "\"none\"")));

    [Fact]
    public void ASnapshotWithAnotherContent() => Assert.Equal(["/f refs:snapshots"], Differences(Given.Replace(StreamSha, Sha)));

    [Fact]
    public void AMissingSnapshot() =>
        Assert.Equal(["/f refs:snapshots"], Differences(Given.Replace($"\"s1\": {{\"size\": 10, \"content\": \"{StreamSha}\"}}", "")));

    [Fact]
    public void ASnapshotListedAsAStream() => Assert.Equal(["/f refs:streams"],
        Differences(Given.Replace("\"refs:streams\": {}", $"\"refs:streams\": {{\"s1\": {{\"size\": 10, \"content\": \"{StreamSha}\"}}}}")));

    [Fact]
    public void AReparsePointWhereThereIsNone() => Assert.Equal(["/f refs:reparse"],
        Differences(Given.Replace("\"refs:reparse\": \"none\"", "\"refs:reparse\": {\"tag\": \"symlink\", \"data\": \"00\"}")));

    /// <summary>The fields that differ, as "path field", when the reader gives this line for the listed file, or nothing for it.</summary>
    private static List<string> Differences(string? given)
    {
        var expect = JsonNode.Parse("""{"open": "ok", "cases": []}""")!.AsObject();
        JsonObject Volume() => new() { ["volume"] = new JsonObject { ["format"] = "refs" } };
        var listing = new[] { Volume(), JsonNode.Parse(Listed)!.AsObject() }.Select(Format.AsAsked).ToList();
        List<JsonObject> mine = given is null ? [Volume()] : [Volume(), JsonNode.Parse(given)!.AsObject()];

        // As the judge does: what a gap names is not compared.
        foreach (var gap in Format.Gaps.Where(gap => gap.Precision is null))
        {
            mine.ForEach(line => line.Remove(gap.Field));
        }

        return [.. Guide.Check(expect, listing, mine).Wrong.Select(wrong => $"{wrong.Path} {wrong.Field}")];
    }
}

using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Xunit;

namespace CorpusTests.Ntfs;

/// <summary>
/// Deliberate wrong answers in the form that <see cref="NtfsFormat" /> gives them, against a listing in the set's form: each one has to be a
/// difference of its field. They need no set.
/// </summary>
public sealed class NtfsFormatTests
{
    private const string Sha = "c3eadce9e1c7d962b59cca79e2b189adc6d22e82c5984e88f546764f30e88be2";

    private const string StreamSha = "f712f18ad5f26ecba4ec0cabab5848fb4c11e744e16cb4c1113b16cbdd97a42b";

    /// <summary>A file with a named stream and a reparse point, as the listing has it.</summary>
    private const string Listed = """
        {"path": "/f", "type": "file", "size": 200, "mtime": "2026-12-29T23:56:41.2523197Z",
         "content": {"sha256": "c3eadce9e1c7d962b59cca79e2b189adc6d22e82c5984e88f546764f30e88be2", "holes": []}, "ntfs:runs": [[0, 40, 1], [1, 41, 2], [3, -1, 1]],
         "ntfs:reparse": {"tag": "symlink", "data": "000006000600060001000000730075006200730075006200", "print_name": "sub"},
         "ntfs:streams": {"s1": {"size": 10, "allocated": 16, "runs": null, "content": {"sha256": "f712f18ad5f26ecba4ec0cabab5848fb4c11e744e16cb4c1113b16cbdd97a42b", "holes": []}}},
         "ntfs:short_name": null}
        """;

    /// <summary>The same file as the format gives it.</summary>
    private const string Given = """
        {"path": "/f", "type": "file", "size": 200, "mtime": "2026-12-29T23:56:41.252319700Z",
         "content": {"sha256": "c3eadce9e1c7d962b59cca79e2b189adc6d22e82c5984e88f546764f30e88be2"}, "ntfs:runs": [[40, 3]],
         "ntfs:reparse": {"tag": "symlink", "data": "000006000600060001000000730075006200730075006200"},
         "ntfs:streams": {"s1": {"size": 10, "content": "f712f18ad5f26ecba4ec0cabab5848fb4c11e744e16cb4c1113b16cbdd97a42b", "runs": "none"}},
         "ntfs:short_name": "none"}
        """;

    private static readonly NtfsFormat Format = new();

    [Fact]
    public void TheRightAnswerIsRight() => Assert.Empty(Differences(Given));

    [Fact]
    public void AnotherContent() => Assert.Equal(["/f content"], Differences(Given.Replace($"\"sha256\": \"{Sha}\"", "\"sha256\": \"00\"")));

    [Fact]
    public void AnotherSize() => Assert.Equal(["/f size"], Differences(Given.Replace("\"size\": 200", "\"size\": 201")));

    [Fact]
    public void AnotherTime() => Assert.Equal(["/f mtime"], Differences(Given.Replace("252319700Z", "252319800Z")));

    [Fact]
    public void AMissingEntry() => Assert.Equal(["/f "], Differences(null));

    [Fact]
    public void AStreamWithAnotherContent() => Assert.Equal(["/f ntfs:streams"], Differences(Given.Replace(StreamSha, Sha)));

    [Fact]
    public void AStreamWithAnotherSize() => Assert.Equal(["/f ntfs:streams"], Differences(Given.Replace("\"size\": 10", "\"size\": 11")));

    [Fact]
    public void AMissingStream() => Assert.Equal(["/f ntfs:streams"], Differences(Given.Replace($"\"s1\": {{\"size\": 10, \"content\": \"{StreamSha}\", \"runs\": \"none\"}}", "")));

    [Fact]
    public void AnExtraStream() =>
        Assert.Equal(["/f ntfs:streams"], Differences(Given.Replace("\"runs\": \"none\"}}", $"\"runs\": \"none\"}}, \"s2\": {{\"size\": 0, \"content\": \"{Sha}\", \"runs\": \"none\"}}}}")));

    [Fact]
    public void AnotherReparseTarget() => Assert.Equal(["/f ntfs:reparse"], Differences(Given.Replace("730075006200730075006200", "730075006300730075006300")));

    [Fact]
    public void AShortNameWhereThereIsNone() => Assert.Equal(["/f ntfs:short_name"], Differences(Given.Replace("\"ntfs:short_name\": \"none\"", "\"ntfs:short_name\": \"F~1\"")));

    [Fact]
    public void ClustersWhereThereAreNone() => Assert.Equal(["/f ntfs:streams"], Differences(Given.Replace("\"runs\": \"none\"", "\"runs\": [[7, 1]]")));

    [Fact]
    public void OtherClusters() => Assert.Equal(["/f ntfs:runs"], Differences(Given.Replace("[[40, 3]]", "[[40, 2]]")));

    /// <summary>The fields that differ, as "path field", when the reader gives this line for the listed file, or nothing for it.</summary>
    private static List<string> Differences(string? given)
    {
        var expect = JsonNode.Parse("""{"open": "ok", "cases": []}""")!.AsObject();
        JsonObject Volume() => new() { ["volume"] = new JsonObject { ["format"] = "ntfs" } };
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

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Xunit;

namespace CorpusTests;

/// <summary>Guide.Check against what the Python of the guide answers: Vectors/make-vectors.py records the calls.</summary>
public class GuideVectorTests
{
    private static readonly JsonObject File = Load();

    public static IEnumerable<object[]> Vectors => Enumerable.Range(0, File["vectors"]!.AsArray().Count).Select(n => new object[] { n });

    [Theory]
    [MemberData(nameof(Vectors))]
    public void AnswersAsThePythonDoes(int vector)
    {
        var v = File["vectors"]![vector]!;
        var expect = (JsonObject)File["expects"]![(int)v["expect"]!]!.DeepClone();
        var mine = v["mine"] is JsonArray rows ? Lines(rows) : null;

        var said = Guide.Check(expect, Lines(v["listing"]!.AsArray()), mine, (bool)v["strict"]!);

        var isDisk = v["lenient"] is null;
        Assert.Equal(
            Sorted(v["wrong"]!.AsArray().Select(w => Row(w![0]!.AsArray().Select(Guide.Str), Guide.Str(w[1]), isDisk ? (string?)w[3] : (string?)w[2]))),
            Sorted(said.Wrong.Select(w => Row(w.Cases, w.Path, isDisk ? w.What : w.Field))));
        if (isDisk)
        {
            return;
        }

        Assert.Equal(Sorted(v["lenient"]!.AsArray().Select(Guide.Str)), Sorted(said.Lenient));
    }

    private static string Row(IEnumerable<string> cases, string path, string? field) => $"{string.Join(',', cases)} | {path} | {field ?? "-"}";

    private static List<string> Sorted(IEnumerable<string> rows) => rows.Order(StringComparer.Ordinal).ToList();

    private static List<JsonObject> Lines(JsonArray rows) => rows.Select(n => (JsonObject)File["lines"]![(int)n!]!.DeepClone()).ToList();

    private static JsonObject Load()
    {
        var assembly = typeof(GuideVectorTests).Assembly;
        var name = assembly.GetManifestResourceNames().Single(n => n.EndsWith("guide-vectors.json", StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(name)!;
        return (JsonObject)JsonNode.Parse(stream)!;
    }
}

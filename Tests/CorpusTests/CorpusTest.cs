using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace CorpusTests;

/// <summary>A test of a format's set: skipped when there is no set.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class CorpusFactAttribute : FactAttribute
{
    /// <summary>The test needs the set of this format.</summary>
    public CorpusFactAttribute(string format) => Skip = CorpusSet.SkipReason(format);
}

/// <summary>A theory over a format's set: skipped when there is no set. A row is skipped when it ends with a <see cref="NotJudgedException" />.</summary>
[AttributeUsage(AttributeTargets.Method)]
[Xunit.Sdk.XunitTestCaseDiscoverer("CorpusTests." + nameof(SkippingTheoryDiscoverer), "CorpusTests")]
public sealed class CorpusTheoryAttribute : TheoryAttribute
{
    /// <summary>The test needs the set of this format.</summary>
    public CorpusTheoryAttribute(string format) => Skip = CorpusSet.SkipReason(format);
}

/// <summary>
/// The tests of a format. The class of a format has the methods with the attributes, which cannot take the format's name from here.
/// </summary>
/// <typeparam name="TFormat">The format.</typeparam>
/// <param name="run">The run that all rows share.</param>
public abstract class CorpusTest<TFormat>(CorpusRun<TFormat> run) : IClassFixture<CorpusRun<TFormat>>
    where TFormat : ICorpusFormat, new()
{
    private const int FailuresShown = 20;

    /// <summary>The names of the fixtures.</summary>
    public static IEnumerable<object[]> Fixtures => CorpusRun<TFormat>.Fixtures;

    /// <summary>The verdicts of a fixture are those of the known failures.</summary>
    protected async Task Judge(string fixture)
    {
        var result = await run.Result(fixture);
        if (!CorpusRun<TFormat>.WritesBaseline)
        {
            result.AssertMatchesBaseline(run.Baseline);
        }
    }

    /// <summary>
    /// The files of a fixture that are right from front to back are right in other orders too, but for the known order failures. The reading is the
    /// one of <see cref="Judge" />, and each of the two tests can fail alone. Skipped when no file can be judged, or not all because the time was up or the reader hangs too often.
    /// </summary>
    protected async Task JudgeOrders(string fixture)
    {
        var known = run.OrderBaseline;
        var result = await run.Result(fixture);
        if (!CorpusRun<TFormat>.WritesBaseline)
        {
            result.Orders.AssertMatches(known, fixture);
        }
    }

    /// <summary>
    /// The reader gives the used and free space of the whole volume as the original driver did, but for the known failures. Skipped, with the
    /// reason, where the driver's number is no clear answer or the disk is not sound.
    /// </summary>
    protected async Task JudgeSpace(string fixture)
    {
        var known = run.SpaceBaseline;
        var result = await run.Result(fixture);
        if (!CorpusRun<TFormat>.WritesBaseline)
        {
            result.Space.AssertMatches(known, fixture);
        }
    }

    /// <summary>Every file that a manifest of the set names is there.</summary>
    protected static void CheckSet()
    {
        var set = CorpusRun<TFormat>.Set;
        Assert.True(set.Missing.Count == 0, Shown($"{set.Missing.Count} files are missing:", [.. set.Missing.Select(m => $"{m.File} of {m.Fixture}")]));
        Assert.NotEmpty(set.Fixtures);
    }

    /// <summary>
    /// The lists of known failures name no fixture that is not in the set, and nothing in a later stage that is not judged any more. This waits for
    /// the whole run. A narrowed one looks at its own fixtures alone.
    /// </summary>
    protected async Task CheckLists()
    {
        if (CorpusRun<TFormat>.WritesBaseline)
        {
            return;
        }

        var set = CorpusRun<TFormat>.Set;
        var stale = new List<string>();
        foreach (var fixture in set.Fixtures)
        {
            var result = await run.Result(fixture);
            stale.AddRange(run.OrderBaseline.Stale(fixture, result.Orders).Select(path => $"{fixture} {path} in {StageBaseline.OrdersFile}"));
            stale.AddRange(run.SpaceBaseline.Stale(fixture, result.Space).Select(name => $"{fixture} {name} in {StageBaseline.SpaceFile}"));
        }

        if (!CorpusSet.IsNarrowed)
        {
            // Of a fixture whose files are missing the test of the set tells.
            var there = set.Fixtures.Concat(set.Missing.Select(m => m.Fixture)).ToHashSet(StringComparer.Ordinal);
            stale.AddRange(run.Baseline.Fixtures.Concat(run.OrderBaseline.Fixtures).Concat(run.SpaceBaseline.Fixtures).Distinct().Where(name => !there.Contains(name))
                .Select(name => $"{name} is not in the set"));
        }

        Assert.True(stale.Count == 0, HalfPairs.Escape(Shown($"{stale.Count} known failures are not judged any more:", stale)));
    }

    /// <summary>The right answer itself is judged right, for every fixture. This has no reader read an image.</summary>
    protected static void CheckListings()
    {
        var format = new TFormat();
        var set = CorpusRun<TFormat>.Set;
        var wrong = set.Fixtures.AsParallel().WithDegreeOfParallelism(Room.Parallel).SelectMany(name =>
        {
            var fixture = set.Load(name);
            using var room = Room.For(fixture).GetAwaiter().GetResult();
            var (expect, listing, _, _) = CorpusTests.Judge.Prepare(format, format.GapsOf(fixture), fixture.Expect, fixture.ReadListing());
            var mine = fixture.Open == ExpectOpen.Refuses ? null : WithFaults(expect, Guide.Corrected(expect, listing));
            var wrong = Guide.Check(expect, listing, mine).Wrong.Select(w => $"{name} {w.Path}: {w.What}").ToList();
            foreach (var answer in mine is null ? [] : expect["cases"]!.AsArray().SelectMany(entry => Guide.AnswersOf(entry!.AsObject())))
            {
                var other = Guide.WithAnswer(expect, answer);
                wrong.AddRange(Guide.Check(expect, listing, WithFaults(other, Guide.Corrected(other, listing))).Wrong.Select(w => $"{name}, another right answer, {w.Path}: {w.What}"));
            }

            return wrong;
        }).ToList();
        Assert.True(wrong.Count == 0, Shown($"{wrong.Count} differences between a listing and itself:", wrong));
    }

    /// <summary>
    /// The corrected listing with the errors of a reader that checks. Where a case has a second answer without its fault, and
    /// Linux gives that one, the listing has no error: it is then at the case's own paths, or where both answers have it.
    /// </summary>
    private static List<JsonObject> WithFaults(JsonObject expect, List<JsonObject> lines)
    {
        foreach (var entry in expect["cases"]!.AsArray().Select(e => e!.AsObject()).Where(e => Guide.Str(e["result"]) == "error-on-access"))
        {
            var own = (entry["paths"] as JsonArray ?? []).Select(Guide.Str).ToList();
            var faults = (entry["lenient"] as JsonArray ?? []).Select(change => change!.AsObject())
                .Where(change => (change["line"]?["errors"] ?? (change["field"] is { } field && Guide.Str(field) == "errors" ? change["value"] : null)) is not null)
                .Select(change => Guide.Str(change["path"]))
                .Where(path => lines.Skip(1).Any(line => CorpusTests.Judge.PathOf(line) == path))    // not at an object that only the second answer has
                .ToList();
            if (faults.Count == 0 && entry.ContainsKey("lenient") && !lines.Any(line => line["errors"] is JsonObject && own.Any(p => Guide.Covers(p, CorpusTests.Judge.PathOf(line)))))
            {
                faults = own;
            }

            for (var n = 1; n < lines.Count; n++)
            {
                if (lines[n]["errors"] is null && faults.Contains(CorpusTests.Judge.PathOf(lines[n])))
                {
                    // The line can be the listing's own.
                    lines[n] = lines[n].DeepClone().AsObject();
                    lines[n]["errors"] = new JsonObject { ["read"] = "a fault" };
                }
            }
        }

        return lines;
    }

    private static string Shown(string title, List<string> lines) => string.Join('\n', lines.Take(FailuresShown).Prepend(title));
}

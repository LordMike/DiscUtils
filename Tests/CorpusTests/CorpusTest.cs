using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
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
/// What the test classes of a format have in common. Each test opens the disk itself and does one thing. They are in classes of their own, as xunit
/// runs classes at the same time. The methods with the attributes are in the format's classes: an attribute cannot take the format's name from here.
/// </summary>
/// <typeparam name="TFormat">The format.</typeparam>
public abstract class CorpusTest<TFormat>
    where TFormat : ICorpusFormat, new()
{
    private protected static readonly TFormat Format = new();

    private static readonly Lazy<CorpusSet?> LocatedSet = new(() => CorpusSet.Locate(Format.Name));

    private static readonly Lazy<KnownHangs> ListedHangs = new(() => KnownHangs.Load(CorpusRun<TFormat, object>.ListFile(KnownHangs.FileName)));

    /// <summary>The names of the fixtures as theory data. Empty when there is no set.</summary>
    public static IEnumerable<object[]> Fixtures => LocatedSet.Value?.Fixtures.Select(fixture => new object[] { fixture }) ?? [];

    /// <summary>The set of the format. The tests are skipped where there is none.</summary>
    internal static CorpusSet Set => LocatedSet.Value ?? throw new InvalidOperationException(CorpusSet.SkipReason(Format.Name));

    internal static KnownHangs Hangs => ListedHangs.Value;

    /// <summary>Whether the results are compared with the lists of known failures, or the lists are written from them.</summary>
    private protected static bool Compares => !CorpusRun<TFormat, object>.WritesLists;

    /// <summary>Whether the disk itself is a known hang, so that it cannot be opened.</summary>
    private protected static bool IsClosed(IReadOnlyList<KnownHang> hangs) => !KnownHangs.AreRun && hangs.Any(hang => hang.Path == Observation.VolumePath);

    private protected static NotJudgedException SkipFor(IEnumerable<KnownHang> hangs, string cases = "") => new(HalfSurrogates.Escape(string.Join("; ", hangs) + cases));
}

/// <summary>What the reader gives of a disk is what its listing says, with each file read from front to back.</summary>
/// <typeparam name="TFormat">The format.</typeparam>
/// <param name="run">The run that all rows share.</param>
public abstract class ReadingTest<TFormat>(ReadingRun<TFormat> run) : CorpusTest<TFormat>, IClassFixture<ReadingRun<TFormat>>
    where TFormat : ICorpusFormat, new()
{
    /// <summary>The verdicts of a fixture are those of the known failures. One with a known hang is skipped when all else is.</summary>
    protected void Judge(string name) => Alone.IfNeeded(() => JudgeRow(name));

    private void JudgeRow(string name)
    {
        var fixture = Set.Load(name);
        var hangs = Hangs.Of(name);
        using var turn = LargeFixtures.Wait(fixture);
        var (answer, took, mostAllocated, asked) = Read(fixture, hangs);
        var result = CorpusTests.Judge.Of(Format, fixture, answer) with { Asked = asked };
        run.Add((result, took, mostAllocated));
        if (Compares)
        {
            result.AssertMatchesBaseline(run.Known);
        }

        if (hangs.Count > 0)
        {
            var ended = hangs.Where(hang => !answer.LeftOut.Contains(hang.Path)).Select(hang => hang.Path).ToList();
            Assert.True(ended.Count == 0, HalfSurrogates.Escape($"{name}: {(KnownHangs.AreRun ? "the reader ends now" : "the disk has no such object")}, so the line has to leave {KnownHangs.FileName}: {string.Join(", ", ended)}"));
            var open = result.Cases.Where(known => known.Verdict == Verdict.NotTested).Select(known => known.Case).ToList();
            throw SkipFor(hangs, open.Count == 0 ? "" : $". Not judged: {string.Join(", ", open)}");
        }

        if (result.Cases.Count > 0 && result.Cases.All(known => known.Verdict == Verdict.NotTested))
        {
            throw new NotJudgedException("none of its cases can be judged with the reader's API");
        }
    }

    private static (Answer Answer, TimeSpan Took, long MostAllocated, string? Asked) Read(Fixture fixture, IReadOnlyList<KnownHang> hangs)
    {
        if (IsClosed(hangs))
        {
            var closed = new Observation(Format, fixture, hangs);
            closed.LeavesOut(Observation.VolumePath);
            return (closed.ToAnswer(), default, 0, null);
        }

        var into = FixtureReader.Read(Format, fixture, hangs, (disks, into) => Format.Read(fixture, disks, into));
        into.CheckTime(fixture);
        return (into.ToAnswer(), into.Took, into.MostAllocated, into.Asked);
    }
}

/// <summary>The files that are right from front to back are right in other orders too: backwards, shuffled, and two in turns.</summary>
/// <typeparam name="TFormat">The format.</typeparam>
/// <param name="run">The run that all rows share.</param>
public abstract class OtherOrdersTest<TFormat>(OtherOrdersRun<TFormat> run) : CorpusTest<TFormat>, IClassFixture<OtherOrdersRun<TFormat>>
    where TFormat : ICorpusFormat, new()
{
    /// <summary>What differs is what the known order failures say. Skipped when no file can be judged, or not all because the time was up.</summary>
    protected void Judge(string name) => Alone.IfNeeded(() => JudgeRow(name));

    private void JudgeRow(string name)
    {
        var fixture = Set.Load(name);
        var hangs = Hangs.Of(name);
        if (IsClosed(hangs))
        {
            throw SkipFor(hangs);
        }

        if (!Format.CanAsk(fixture))
        {
            throw new NotJudgedException("the reader's API cannot be asked for it");
        }

        using var turn = LargeFixtures.Wait(fixture);
        var into = FixtureReader.Read(Format, fixture, hangs, (disks, into) =>
        {
            // This finds the files that are right.
            into.IsForOtherOrders = true;
            Format.Read(fixture, disks, into);
            into.OtherOrders.Run(OtherOrders.TimeOf(fixture));
        });
        var result = into.OtherOrders.ResultOf(Format.GapsOf(fixture));
        run.Add((name, result));
        if (Compares)
        {
            result.AssertMatches(run.Known, name);
        }
    }
}

/// <summary>The reader gives the used and free space of the whole volume as the original driver did.</summary>
/// <typeparam name="TFormat">The format.</typeparam>
/// <param name="run">The run that all rows share.</param>
public abstract class SpaceTest<TFormat>(SpaceRun<TFormat> run) : CorpusTest<TFormat>, IClassFixture<SpaceRun<TFormat>>
    where TFormat : ICorpusFormat, new()
{
    /// <summary>What differs is what the known space failures say. Skipped where the driver's number is no clear answer or the disk is not sound.</summary>
    protected void Judge(string name) => Alone.IfNeeded(() => JudgeRow(name));

    private void JudgeRow(string name)
    {
        var fixture = Set.Load(name);
        var hangs = Hangs.Of(name);
        if (IsClosed(hangs))
        {
            throw SkipFor(hangs);
        }

        using var turn = LargeFixtures.Wait(fixture);
        var result = Space.ResultOf(Format, fixture, () =>
        {
            GivenNumbers? numbers = null;
            var into = FixtureReader.Read(Format, fixture, hangs, (disks, into) => numbers = Format.ReadSpace(fixture, disks, into));
            return (numbers, into.OpenError);
        });
        run.Add((name, result));
        if (Compares)
        {
            result.AssertMatches(run.Known, name);
        }
    }
}

/// <summary>Tests of the set and the lists, for which no image is read.</summary>
/// <typeparam name="TFormat">The format.</typeparam>
public abstract class SetTest<TFormat> : CorpusTest<TFormat>
    where TFormat : ICorpusFormat, new()
{
    private const int FailuresShown = 20;

    /// <summary>Few, as the other tests run at the same time and a listing in memory is large.</summary>
    private const int ListingsAtATime = 2;

    /// <summary>Every file that a manifest of the set names is there.</summary>
    protected static void CheckSet()
    {
        var set = Set;
        Assert.True(set.Missing.Count == 0, Shown($"{set.Missing.Count} files are missing:", [.. set.Missing.Select(m => $"{m.File} of {m.Fixture}")]));
        Assert.NotEmpty(set.Fixtures);
    }

    /// <summary>The lists name no fixture that is not in the set. Whether their other columns are current, the test of each fixture says.</summary>
    /// <param name="own">Further lists of the format, which <see cref="CheckOwnList" /> compares.</param>
    protected static void CheckLists(params string[] own)
    {
        // Of a fixture whose files are missing the test of the set tells.
        var there = Set.Fixtures.Concat(Set.Missing.Select(m => m.Fixture)).ToHashSet(StringComparer.Ordinal);
        var stale = new (string List, Func<string, IEnumerable<string>> Fixtures)[]
            {
                (Baseline.FileName, file => Baseline.Load(file).Fixtures),
                (PathBaseline.OrdersFile, file => PathBaseline.Load(file).Fixtures),
                (PathBaseline.SpaceFile, file => PathBaseline.Load(file).Fixtures),
                (KnownHangs.FileName, file => KnownHangs.Load(file).Fixtures),
            }
            .Concat(own.Select(name => (List: name, Fixtures: (Func<string, IEnumerable<string>>)(file => OwnList(file).Keys))))
            .SelectMany(list => CorpusRun<TFormat, object>.ListFile(list.List) is { } file ? list.Fixtures(file).Select(name => (Name: name, list.List)) : [])
            .Where(line => !CorpusSet.IsNarrowed && !there.Contains(line.Name))
            .Select(line => $"{line.Name} in {line.List}").ToList();
        Assert.True(stale.Count == 0, Shown($"{stale.Count} fixtures of the lists are not in the set:", stale));
    }

    /// <summary>
    /// Compares what one more test of a format found with its own list of known failures, which has a fixture and what DiscUtils does in each row. The
    /// list is written instead when the others are.
    /// </summary>
    /// <param name="name">The name of the list.</param>
    /// <param name="found">What DiscUtils does wrong, by fixture.</param>
    protected static void CheckOwnList(string name, IReadOnlyDictionary<string, string> found)
    {
        var file = CorpusRun<TFormat, object>.ListFile(name);
        var known = OwnList(file);
        if (!Compares)
        {
            using var locked = Baseline.LockForWriting(file);
            var rows = found.Concat(known.Where(k => CorpusSet.IsNarrowed && !Set.Fixtures.Contains(k.Key))).OrderBy(f => f.Key, StringComparer.Ordinal);
            File.WriteAllText(file!, string.Join('\n', rows.Select(f => $"{f.Key}\t{f.Value}").Prepend("# fixture\twhat DiscUtils does")) + "\n");
            return;
        }

        var changed = found.Where(f => known.GetValueOrDefault(f.Key) != f.Value).Select(f => $"{f.Key}: {f.Value}   list: {known.GetValueOrDefault(f.Key) ?? "right"}")
            .Concat(known.Where(k => Set.Fixtures.Contains(k.Key) && !found.ContainsKey(k.Key)).Select(k => $"{k.Key}: right   list: {k.Value}")).ToList();
        Assert.True(changed.Count == 0, Shown($"{changed.Count} fixtures differ from {name}:", changed));
    }

    private static Dictionary<string, string> OwnList(string? file) => (File.Exists(file) ? File.ReadLines(file) : [])
        .Where(line => line.Length > 0 && line[0] != '#')
        .Select(line => line.Split('\t', 2))
        .ToDictionary(columns => columns[0], columns => columns[1], StringComparer.Ordinal);

    /// <summary>Asks DiscUtils something of the disks of a fixture, with the time limit of the other tests.</summary>
    protected static void WithDisks(Fixture fixture, Action<FixtureDisks> ask) =>
        Alone.IfNeeded(() => FixtureReader.Read(Format, fixture, [], (disks, _) => ask(disks)));

    /// <summary>The right answer itself is judged right, for every fixture. This has no reader read an image.</summary>
    protected static void CheckListings()
    {
        var format = Format;
        var set = Set;
        var wrong = set.Fixtures.AsParallel().WithDegreeOfParallelism(ListingsAtATime).SelectMany(name =>
        {
            var wrong = new List<string>();
            Alone.IfNeeded(() => wrong = Check(name));
            return wrong;
        }).ToList();
        Assert.True(wrong.Count == 0, Shown($"{wrong.Count} differences between a listing and itself:", wrong));

        List<string> Check(string name)
        {
            var fixture = set.Load(name);
            using var turn = LargeFixtures.Wait(fixture);
            if (fixture.ReadListing() is var disk && DiskRange.IsDisk(disk[0]))
            {
                return [.. WrongInOwn(fixture, disk)];
            }

            var (expect, listing, _, _) = CorpusTests.Judge.Prepare(format, format.GapsOf(fixture), fixture.Expect, fixture.ReadListing());
            var mine = fixture.Open == ExpectOpen.Refuses ? null : WithFaults(expect, Guide.Corrected(expect, listing));
            var wrong = Guide.Check(expect, listing, mine).Wrong.Select(w => $"{name} {w.Path}: {w.What}").ToList();
            foreach (var answer in mine is null ? [] : expect["cases"]!.AsArray().SelectMany(entry => Guide.AnswersOf(entry!.AsObject())))
            {
                var other = Guide.WithAnswer(expect, answer);
                wrong.AddRange(Guide.Check(expect, listing, WithFaults(other, Guide.Corrected(other, listing))).Wrong.Select(w => $"{name}, another right answer, {w.Path}: {w.What}"));
            }

            return wrong;
        }
    }

    /// <summary>The same for a virtual disk: as a reader gives it that refuses what it has to, and as one that opens it where that is right too.</summary>
    private static IEnumerable<string> WrongInOwn(Fixture fixture, List<JsonObject> listing)
    {
        List<JsonObject> own = [new() { ["disk"] = listing[0]["disk"]!.DeepClone() }, .. listing.Skip(1).SelectMany(line => DiskRange.Of(line).Select(range => new JsonObject
        {
            ["range"] = new JsonArray(range.At, range.Length),
            [range.Hash is null ? "errors" : "sha256"] = range.Hash is null ? line["errors"]!.DeepClone() : range.Hash,
        }))];
        var refuses = fixture.Open == ExpectOpen.Refuses;
        var wrong = refuses ? Guide.CheckDisk(fixture.Expect, listing, null).Wrong : [];
        if (!refuses || fixture.Cases.All(c => c.HasLenient))
        {
            wrong = [.. wrong, .. Guide.CheckDisk(fixture.Expect, listing, own).Wrong];
        }

        return wrong.Select(w => $"{fixture.Name} {w.Path}: {w.What}");
    }

    /// <summary>
    /// The corrected listing with the errors of a reader that checks: on many a broken disk Linux does not notice the fault, and its listing alone
    /// would be the answer of a reader that has to be wrong. Where a case has a second answer without its fault, and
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

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace CorpusTests;

/// <summary>
/// The files of a run, in &lt;DISCUTILS_CORPUS_REPORT&gt;/&lt;format&gt;/&lt;framework&gt;: summary.md, results.tsv with a line per case, differences/ with a file per
/// fixture that has any, orders.tsv and space.tsv with a line per fixture for the other orders and the used and free space, times.tsv with the time and memory of each stage, and the lists of known failures as they would be after the run.
/// </summary>
internal static class CorpusReport
{
    private const int DifferencesPerFixture = 10_000;

    private const int SlowestShown = 10;

    public static void Write(string folder, ICorpusFormat format, IReadOnlyList<FixtureResult> results, (Baseline Before, Baseline After) known,
        (StageBaseline Before, StageBaseline After) orders, (StageBaseline Before, StageBaseline After) space)
    {
        var (before, after) = known;
        var differences = Path.Combine(folder, "differences");
        if (Directory.Exists(differences))
        {
            Directory.Delete(differences, true);
        }

        Directory.CreateDirectory(differences);
        File.WriteAllLines(Path.Combine(folder, "results.tsv"), results
            .SelectMany(result => result.Cases.Select(verdict => Row(result, verdict, before)))
            .Prepend("# fixture\tcase\texpected\tverdict\tkinds\tanswer\tproven\tknown"));
        foreach (var result in results.Where(r => r.Cases.Any(c => c.Differences.Count > 0)))
        {
            File.WriteAllLines(Path.Combine(differences, result.Fixture.Name + ".tsv"), result.Cases
                .SelectMany(c => c.Differences).Distinct()
                .Take(DifferencesPerFixture)
                .Select(d => $"{string.Join(',', d.Cases.DefaultIfEmpty(Judge.NoCase))}\t{Escape(d.Path)}\t{d.Field}\t{Escape(d.What)}"));
        }

        after.Write(Path.Combine(folder, Baseline.FileName));
        var stages = StagesOf(results);
        File.WriteAllLines(Path.Combine(folder, "times.tsv"), results
            .SelectMany(r => stages.Where(r.Stages.ContainsKey).Select(name => (r.Fixture.Name, Stage: name, Reading: r.Stages[name])))
            .Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.Name}\t{s.Stage}\t{s.Reading.Time.TotalSeconds:0.00}\t{s.Reading.PeakBytes >> 20}\t{(s.Reading.IsWhole ? "" : "not ended")}"))
            .Prepend("# fixture\tstage\tseconds\tpeak MiB of the process\t"));
        orders.After.Write(Path.Combine(folder, StageBaseline.OrdersFile));
        File.WriteAllLines(Path.Combine(folder, "orders.tsv"), results
            .Select(r => string.Join('\t', r.Fixture.Name, VerdictOf(r.Orders), r.Orders.Judged.Count, r.Orders.Faults.Count, Escape(r.Orders.NotJudged ?? "")))
            .Prepend("# fixture\tverdict\tfiles judged\tfiles with a fault\tnot judged because"));
        space.After.Write(Path.Combine(folder, StageBaseline.SpaceFile));
        File.WriteAllLines(Path.Combine(folder, "space.tsv"), results
            .Select(r => string.Join('\t', r.Fixture.Name, VerdictOf(r.Space), Escape(r.Space.Told), Escape(r.Space.NotJudged ?? "")))
            .Prepend("# fixture\tverdict\twhat the reader gave\tnot judged because"));
        File.WriteAllLines(Path.Combine(folder, "summary.md"), Summary(format, results, before)
            .Concat(StageSummary("Other orders", "A test of its own: files that are right from front to back, read again. orders.tsv has each fixture.", results, r => r.Orders, orders.Before))
            .Concat(StageSummary("Used and free space", "A test of its own: the numbers of the whole volume. space.tsv has each fixture.", results, r => r.Space, space.Before))
            .Concat(Slowest(results, stages)));
    }

    // A fault that was seen is one, also when the time was up later.
    private static string VerdictOf(StageResult result) =>
        result.Faults.Count > 0 ? result.Pending ?? "wrong" : result.NotJudged is not null ? "not-judged" : "right";

    private static List<string> StagesOf(IReadOnlyList<FixtureResult> results) =>
        [.. results.SelectMany(r => r.Stages.Keys).Distinct().OrderBy(name => name != Stage.Read).ThenBy(name => name, StringComparer.Ordinal)];

    private static IEnumerable<string> Slowest(IReadOnlyList<FixtureResult> results, List<string> stages)
    {
        yield return "";
        yield return "## The slowest fixtures";
        yield return "";
        yield return "Seconds, and the peak memory of the process in MiB. It keeps what an earlier stage took. times.tsv has all.";
        yield return "";
        yield return $"| Fixture | {string.Join(" | ", stages.Select(s => $"{s} s | {s} MiB"))} |";
        yield return $"| --- |{string.Concat(stages.Select(_ => " ---: | ---: |"))}";
        foreach (var result in results.OrderByDescending(r => r.Stages.Values.Sum(s => s.Time.TotalSeconds)).Take(SlowestShown))
        {
            yield return $"| {result.Fixture.Name} | {string.Join(" | ", stages.Select(s => Cells(result.Stages.GetValueOrDefault(s))))} |";
        }

        yield return "";
        yield return "All together: " + string.Join(", ", stages.Select(name =>
            string.Create(CultureInfo.InvariantCulture, $"{name} {results.Sum(r => r.Stages.GetValueOrDefault(name)?.Time.TotalSeconds ?? 0):0.0} s"))) + ".";
    }

    private static string Cells(StageReading? reading) =>
        reading is null ? " | " : string.Create(CultureInfo.InvariantCulture, $"{reading.Time.TotalSeconds:0.0} | {reading.PeakBytes >> 20}");

    private static IEnumerable<string> StageSummary(string title, string about, IReadOnlyList<FixtureResult> results, Func<FixtureResult, StageResult> of,
        StageBaseline before)
    {
        yield return "";
        yield return $"## {title}";
        yield return "";
        yield return about;
        yield return "";
        yield return "| Verdict | Fixtures |";
        yield return "| --- | ---: |";
        foreach (var verdict in results.GroupBy(r => VerdictOf(of(r))).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            yield return $"| {verdict.Key} | {verdict.Count()} |";
        }

        yield return "";
        var known = 0;
        var events = new List<string>();
        foreach (var result in results)
        {
            var name = result.Fixture.Name;
            var stage = of(result);
            var changes = before.Compare(name, stage);
            foreach (var change in changes)
            {
                yield return $"- {name} {Escape(change.Path)}: {change.Before} -> {change.Now}";
            }

            foreach (var path in before.Stale(name, stage))
            {
                yield return $"- {name} {Escape(path)}: stale, it is listed and not judged any more";
            }

            var changed = changes.Select(change => change.Path).ToHashSet(StringComparer.Ordinal);
            var listed = stage.Faults.Keys.Where(path => !changed.Contains(path)).ToHashSet(StringComparer.Ordinal);
            known += listed.Count;
            events.AddRange(stage.Events.Where(e => !listed.Contains(e.Path) || e.Kind is Stage.TimeUp or OtherOrders.Slow).Select(e => $"- {name}: {e.Kind} {Escape(e.Path)}: {Escape(e.What)}"));
        }

        foreach (var name in CorpusSet.IsNarrowed ? [] : before.Fixtures.Except(results.Select(r => r.Fixture.Name)))
        {
            yield return $"- {name}: listed, and not in the set";
        }

        yield return "";
        yield return $"{known} fail as listed. What else happened:";
        yield return "";
        foreach (var e in events)
        {
            yield return e;
        }
    }

    private static string Row(FixtureResult result, CaseVerdict verdict, Baseline before)
    {
        var known = result.Fixture.Cases.FirstOrDefault(c => c.Id == verdict.Case);
        return string.Join('\t', result.Fixture.Name, verdict.Case, known?.ResultText, verdict.VerdictText, verdict.KindsText, verdict.Answer,
            known is null ? "" : known.Proven ? "proven" : "unproven", before.Has(result.Fixture.Name, verdict.Case) ? "known" : "");
    }

    private static IEnumerable<string> Summary(ICorpusFormat format, IReadOnlyList<FixtureResult> results, Baseline before)
    {
        var verdicts = results.SelectMany(r => r.Cases).ToList();
        yield return $"# {format.Name}";
        yield return "";
        yield return $"{results.Count} fixtures, {verdicts.Count} verdicts.";
        yield return "";
        yield return "| Verdict | Cases |";
        yield return "| --- | ---: |";
        foreach (var verdict in Enum.GetValues<Verdict>())
        {
            yield return $"| {CaseVerdict.TextOf(verdict)} | {verdicts.Count(v => v.Verdict == verdict)} |";
        }

        yield return "";
        yield return "| Kind of difference | Cases |";
        yield return "| --- | ---: |";
        foreach (var kind in verdicts.SelectMany(v => v.Kinds).GroupBy(k => k).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal))
        {
            yield return $"| {kind.Key} | {kind.Count()} |";
        }

        yield return "";
        yield return "## Not compared";
        yield return "";
        foreach (var gap in format.Gaps)
        {
            var what = gap.Precision is { } precision ? string.Create(CultureInfo.InvariantCulture, $"{gap.Field}, compared to {precision.TotalSeconds} s") : gap.Field;
            what += gap.Path is null ? "" : $" of {gap.Path}";
            yield return $"- {what}: {gap.Reason}{(gap.Defect ? " (a defect of the reader)" : "")}";
        }

        yield return "";
        yield return "## Against the known failures";
        yield return "";
        var changes = results.SelectMany(r => before.Compare(r).Select(c => (Name: r.Fixture.Name, Change: c))).ToList();
        yield return $"{changes.Count(c => c.Change.IsFixed)} fixed, {changes.Count(c => !c.Change.IsFixed)} worse or other.";
        yield return "";
        foreach (var (name, change) in changes)
        {
            yield return $"- {name} {change.Case}: {change.Before} -> {change.Now}";
        }

        var stale = CorpusSet.IsNarrowed ? [] : before.Fixtures.Except(results.Select(r => r.Fixture.Name)).ToList();
        foreach (var name in stale)
        {
            yield return $"- {name}: listed, and not in the set";
        }

        yield return "";
        yield return "## Hangs, crashes, timeouts, loops and memory";
        yield return "";
        foreach (var result in results)
        {
            foreach (var e in result.Events)
            {
                yield return $"- {result.Fixture.Name} ({result.Attempts} attempts): {e.Kind} in {e.Operation} {Escape(e.Path)}: {Escape(e.What)}";
            }
        }
    }

    private static string Escape(string text) =>
        HalfPairs.Escape(text.Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\n", "\\n").Replace("\r", "\\r"));
}

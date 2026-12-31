using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace CorpusTests;

/// <summary>
/// The files of a run, in &lt;DISCUTILS_CORPUS_REPORT&gt;/&lt;format&gt;/&lt;framework&gt;: summary.md, results.tsv with a line per case, differences/ with a file per
/// fixture that has any, and known-failures.tsv as it would be after the run.
/// </summary>
internal static class CorpusReport
{
    private const int DifferencesPerFixture = 10_000;

    public static void Write(string folder, ICorpusFormat format, IReadOnlyList<FixtureResult> results, Baseline before, Baseline after)
    {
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
        File.WriteAllLines(Path.Combine(folder, "summary.md"), Summary(format, results, before));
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
        yield return "## Hangs, crashes, timeouts, loops, memory and other orders";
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

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;

namespace CorpusTests;

/// <summary>
/// The known failures of a format's reader: known-failures.tsv in its test project, with the fixture, case, verdict and kinds of each case that
/// is not right, how many objects differ, and in some lists the reason. A case that is not in it has to be right, or not tested. A missing file has none.
/// </summary>
public sealed class Baseline
{
    internal const string FileName = "known-failures.tsv";

    private const string Header = "# fixture\tcase\tverdict\tkinds\tobjects";

    private readonly Dictionary<string, Dictionary<string, string>> _failures;

    private readonly KnownReasons _reasons;

    private Baseline(Dictionary<string, Dictionary<string, string>> failures, KnownReasons reasons) => (_failures, _reasons) = (failures, reasons);

    /// <summary>A case that is not as the list says. A verdict is followed by its kinds in brackets and the number of objects that differ.</summary>
    /// <param name="Case">The case's ID.</param>
    /// <param name="Before">What the list says.</param>
    /// <param name="Now">What the reader did.</param>
    public sealed record Change(string Case, string Before, string Now)
    {
        /// <summary>Whether a listed failure is gone.</summary>
        public bool IsFixed => Now == "right";
    }

    internal static Baseline Empty => new([], new());

    /// <summary>The fixtures that the list names.</summary>
    public IEnumerable<string> Fixtures => _failures.Keys;

    /// <summary>The list in the test project of an assembly, or null when the assembly does not run below the repository.</summary>
    public static string? FileOf(Assembly tests)
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "DiscUtils.slnx")))
            {
                return Path.Combine(folder.FullName, "Tests", tests.GetName().Name!, FileName);
            }
        }

        return null;
    }

    /// <summary>
    /// Makes sure that the list can be written, and that no other run writes it until the result is disposed: <c>dotnet test</c> without
    /// a framework runs all at the same time.
    /// </summary>
    internal static FileStream LockForWriting(string? file)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new InvalidOperationException("The known failures are those on Windows, where names with a backslash read differently. They cannot be written here.");
        }

        if (file is null)
        {
            throw new InvalidOperationException("The known failures can only be written below the repository.");
        }

        try
        {
            return new(file + ".lock", FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"{file} is being written by another run. Give one framework with -f.", e);
        }
    }

    /// <summary>Reads the list. A file that does not exist is an empty list.</summary>
    public static Baseline Load(string? file)
    {
        var failures = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        var reasons = new KnownReasons();
        foreach (var line in File.Exists(file) ? File.ReadLines(file) : [])
        {
            if (line.Length > 0 && line[0] != '#')
            {
                var columns = line.Split('\t');
                Cases(failures, columns[0]).Add(columns[1], Text(columns[2], columns[3], columns[4]));
                reasons.Take(columns, 5);
            }
        }

        return new(failures, reasons);
    }

    /// <summary>This list with the results of a run in it. The fixtures that did not run keep their lines when they are in <paramref name="kept" />.</summary>
    public Baseline With(IEnumerable<FixtureResult> results, IReadOnlySet<string> kept)
    {
        var failures = _failures.Where(f => kept.Contains(f.Key)).ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);
        foreach (var result in results)
        {
            failures.Remove(result.Fixture.Name);
            foreach (var verdict in result.Cases.Where(c => !c.IsFine))
            {
                Cases(failures, result.Fixture.Name).Add(verdict.Case, Text(verdict));
            }
        }

        return new(failures, _reasons);
    }

    /// <summary>Writes the list, sorted.</summary>
    public void Write(string file)
    {
        var lines = _failures.SelectMany(f => f.Value.Select(c => (Fixture: f.Key, Case: c.Key, Failure: c.Value)))
            .OrderBy(l => l.Fixture, StringComparer.Ordinal).ThenBy(l => l.Case, StringComparer.Ordinal)
            .Select(l => $"{l.Fixture}\t{l.Case}\t{l.Failure.Replace(" [", "\t").Replace("] ", "\t")}");
        File.WriteAllText(file, _reasons.Text(Header, lines));
    }

    /// <summary>The cases of a fixture that are not as the list says: worse, of another kind, or right now.</summary>
    public IReadOnlyList<Change> Compare(FixtureResult result)
    {
        var known = _failures.GetValueOrDefault(result.Fixture.Name) ?? [];
        var changes = new List<Change>();
        foreach (var verdict in result.Cases)
        {
            var before = known.GetValueOrDefault(verdict.Case);
            var now = verdict.IsFine ? verdict.VerdictText : Text(verdict);
            if (before is null ? !verdict.IsFine : before != now)
            {
                changes.Add(new(verdict.Case, before ?? "right", now));
            }
        }

        // The cases of the list that the result has no verdict for: objects without a case have one only when they differ.
        changes.AddRange(known.Where(k => result.Cases.All(c => c.Case != k.Key))
            .Select(k => new Change(k.Key, k.Value, k.Key == Judge.NoCase ? "right" : "no such case")));
        return changes;
    }

    /// <summary>Whether the list has this case of a fixture.</summary>
    public bool Has(string fixture, string id) => _failures.TryGetValue(fixture, out var cases) && cases.ContainsKey(id);

    private static Dictionary<string, string> Cases(Dictionary<string, Dictionary<string, string>> failures, string fixture)
    {
        if (!failures.TryGetValue(fixture, out var cases))
        {
            failures[fixture] = cases = new(StringComparer.Ordinal);
        }

        return cases;
    }

    private static string Text(CaseVerdict verdict) => Text(verdict.VerdictText, verdict.KindsText, verdict.Objects.ToString(CultureInfo.InvariantCulture));

    private static string Text(string verdict, string kinds, string objects) => $"{verdict} [{kinds}] {objects}";
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CorpusTests;

/// <summary>What came of the test of the other orders or of the space, by the paths of files or the names of values.</summary>
/// <param name="NotJudged">Why it says nothing, or not all, of the fixture. Null: all of it was judged.</param>
/// <param name="Judged">The paths or values that were judged, right or not.</param>
/// <param name="Faults">The kinds of what differs, sorted and separated by commas, for each path that has any.</param>
/// <param name="IsWhole">Whether it came to its end, or there is nothing that it could come to. A known failure that it did not see is none any more then.</param>
/// <param name="Events">What happened, with what is told and not judged.</param>
public sealed record PathResult(
    string? NotJudged, IReadOnlySet<string> Judged, IReadOnlyDictionary<string, string> Faults, bool IsWhole, IReadOnlyList<ReadEvent> Events)
{
    private const int EventsShown = 20;

    /// <summary>What the test does, for the message.</summary>
    internal string Title { get; init; } = "";

    /// <summary>What the reader gave, for the report.</summary>
    internal string Told { get; init; } = "";

    /// <summary>What a reader had to do first, and did not, so that the faults are of that. Null: they are of the count itself.</summary>
    internal string? Pending { get; init; }

    /// <summary>Nothing is judged.</summary>
    internal static PathResult Nothing(string why) => new(why, new HashSet<string>(), new Dictionary<string, string>(), true, []);

    /// <summary>Fails when a path or value is worse, better or other than the list says, and is skipped when that cannot be said.</summary>
    internal void AssertMatches(PathBaseline known, string fixture)
    {
        var changes = known.Compare(fixture, this);
        if (changes.Count > 0)
        {
            var paths = changes.Select(c => c.Path).ToHashSet(StringComparer.Ordinal);
            Xunit.Assert.Fail(HalfSurrogates.Escape(string.Join('\n', changes.Select(c => $"{c.Path}  {c.Now}   {known.FileName}: {c.Before}")
                .Prepend($"{fixture}: {Title}")
                .Concat(Events.Where(e => paths.Contains(e.Path)).Take(EventsShown).Select(e => $"  {e.Kind} {e.Path}: {e.What}")))));
        }

        if (NotJudged is not null)
        {
            throw new NotJudgedException(NotJudged);
        }
    }
}

/// <summary>
/// The known failures of a format's reader in the other orders, or in the space: a file in its test project, with the fixture, the path or value as
/// JSON, the kinds, and in some lists the reason. Each of the two tests has its own, apart from <see cref="Baseline" />. A missing file has none.
/// </summary>
internal sealed class PathBaseline
{
    /// <summary>The list of the other orders.</summary>
    internal const string OrdersFile = "known-order-failures.tsv";

    /// <summary>The list of the used and free space.</summary>
    internal const string SpaceFile = "known-space-failures.tsv";

    private const string Header = "# fixture\tpath\tkinds";

    private const string Right = "right";

    private const string NotRead = "not judged any more";

    private readonly Dictionary<string, IReadOnlyDictionary<string, string>> _faults;

    private readonly KnownReasons _reasons;

    private PathBaseline(string fileName, Dictionary<string, IReadOnlyDictionary<string, string>> faults, KnownReasons reasons) =>
        (FileName, _faults, _reasons) = (fileName, faults, reasons);

    /// <summary>The name of the list, for the messages.</summary>
    public string FileName { get; }

    /// <summary>A list with nothing in it.</summary>
    internal static PathBaseline Empty(string fileName) => new(fileName, [], new());

    /// <summary>The fixtures that the list names.</summary>
    public IEnumerable<string> Fixtures => _faults.Keys;

    public sealed record Change(string Path, string Before, string Now);

    public static PathBaseline Load(string file)
    {
        try
        {
            var reasons = new KnownReasons();
            return new(Path.GetFileName(file), Read(file, reasons), reasons);
        }
        catch (Exception e) when (e is not IOException)
        {
            throw new InvalidDataException($"{file} is not a list of known failures: {e.Message}", e);
        }
    }

    private static Dictionary<string, IReadOnlyDictionary<string, string>> Read(string file, KnownReasons reasons) => (File.Exists(file) ? File.ReadLines(file) : [])
        .Where(line => line.Length > 0 && line[0] != '#')
        .Select(line => line.Split('\t'))
        .Select(columns =>
        {
            reasons.Take(columns, 3);
            return columns;
        })
        .GroupBy(columns => columns[0], StringComparer.Ordinal)
        .ToDictionary(g => g.Key,
            g => (IReadOnlyDictionary<string, string>)g.ToDictionary(c => HalfSurrogates.FromJson<string>(c[1]), c => c[2], StringComparer.Ordinal), StringComparer.Ordinal);

    /// <summary>
    /// The files that are not as the list says. Of a file that was not read in all orders only something new counts. One that is not read again any more, as it
    /// is gone or wrong from front to back now, has to leave the list.
    /// </summary>
    public IReadOnlyList<Change> Compare(string fixture, PathResult result)
    {
        var known = Of(fixture);
        return [.. result.Faults
            .Where(fault => known.GetValueOrDefault(fault.Key) is var before && before != fault.Value
                && (result.Judged.Contains(fault.Key) || before is null || fault.Value.Split(',').Except(before.Split(',')).Any()))
            .Select(fault => new Change(fault.Key, known.GetValueOrDefault(fault.Key) ?? Right, fault.Value))
            .Concat(known.Where(k => result.Judged.Contains(k.Key) && !result.Faults.ContainsKey(k.Key)).Select(k => new Change(k.Key, k.Value, Right)))
            .Concat(known.Where(k => result.IsWhole && !result.Judged.Contains(k.Key) && !result.Faults.ContainsKey(k.Key)).Select(k => new Change(k.Key, k.Value, NotRead)))];
    }

    /// <summary>This list with the results of a run in it. Where the run did not come to the last file, what it did not judge keeps its lines.</summary>
    public PathBaseline With(IEnumerable<(string Fixture, PathResult Result)> results, IReadOnlySet<string> kept)
    {
        var faults = _faults.Where(f => kept.Contains(f.Key)).ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);
        foreach (var (fixture, result) in results)
        {
            var now = result.Faults.ToDictionary(StringComparer.Ordinal);
            foreach (var (path, kinds) in result.IsWhole ? [] : Of(fixture).Where(k => !result.Judged.Contains(k.Key)))
            {
                now[path] = now.TryGetValue(path, out var also)
                    ? string.Join(',', kinds.Split(',').Union(also.Split(',')).Order(StringComparer.Ordinal))
                    : kinds;
            }

            faults[fixture] = now;
        }

        return new(FileName, faults, _reasons);
    }

    /// <summary>Writes the list, sorted. There is no file for an empty one.</summary>
    public void Write(string file)
    {
        var lines = _faults.SelectMany(f => f.Value.Select(p => (Fixture: f.Key, Path: HalfSurrogates.ToJson(p.Key), Kinds: p.Value)))
            .OrderBy(l => l.Fixture, StringComparer.Ordinal).ThenBy(l => l.Path, StringComparer.Ordinal)
            .Select(l => $"{l.Fixture}\t{l.Path}\t{l.Kinds}").ToList();
        if (lines.Count > 0)
        {
            File.WriteAllText(file, _reasons.Text(Header, lines));
        }
        else
        {
            File.Delete(file);
        }
    }

    private IReadOnlyDictionary<string, string> Of(string fixture) => _faults.GetValueOrDefault(fixture) ?? new Dictionary<string, string>();
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CorpusTests;

/// <summary>What came of a later stage, by the paths of files or the names of values. No verdict of a case hangs on it.</summary>
/// <param name="NotJudged">Why it says nothing, or not all, of the fixture. Null: all of it was judged, but for a file that hangs or crashes.</param>
/// <param name="Judged">The paths or values that were judged, right or not.</param>
/// <param name="Faults">The kinds of what differs, sorted and separated by commas, for each path that has any.</param>
/// <param name="IsWhole">Whether it came to its end, or there is nothing that it could come to. A known failure that it did not see is stale then.</param>
/// <param name="Events">What happened, with what is told and not judged.</param>
public sealed record StageResult(
    string? NotJudged, IReadOnlySet<string> Judged, IReadOnlyDictionary<string, string> Faults, bool IsWhole, IReadOnlyList<ReadEvent> Events)
{
    private const int EventsShown = 20;

    /// <summary>What the stage does, for the message.</summary>
    internal string Title { get; init; } = "";

    /// <summary>What the reader gave, for the report.</summary>
    internal string Told { get; init; } = "";

    /// <summary>What a reader had to do first, and did not, so that the faults are of that. Null: they are of the stage's own kind.</summary>
    internal string? Pending { get; init; }

    /// <summary>Nothing is judged.</summary>
    internal static StageResult Nothing(string why, bool isWhole) => new(why, new HashSet<string>(), new Dictionary<string, string>(), isWhole, []);

    /// <summary>Fails when a path or value is worse, better or other than the list says, and is skipped when that cannot be said.</summary>
    internal void AssertMatches(StageBaseline known, string fixture)
    {
        var changes = known.Compare(fixture, this);
        if (changes.Count > 0)
        {
            var paths = changes.Select(c => c.Path).ToHashSet(StringComparer.Ordinal);
            Xunit.Assert.Fail(HalfPairs.Escape(string.Join('\n', changes.Select(c => $"{c.Path}  {c.Now}   {known.FileName}: {c.Before}")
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
/// The known failures of a format's reader in a later stage: a file in its test project, with the fixture, the path or value as JSON and the
/// kinds. Each stage has its own, apart from <see cref="Baseline" />, so that each test can fail alone. A missing file has none.
/// </summary>
internal sealed class StageBaseline
{
    /// <summary>The list of the other orders.</summary>
    internal const string OrdersFile = "known-order-failures.tsv";

    /// <summary>The list of the used and free space.</summary>
    internal const string SpaceFile = "known-space-failures.tsv";

    private const string Header = "# fixture\tpath\tkinds";

    private const string Right = "right";

    private readonly Dictionary<string, IReadOnlyDictionary<string, string>> _faults;

    private StageBaseline(string fileName, Dictionary<string, IReadOnlyDictionary<string, string>> faults) => (FileName, _faults) = (fileName, faults);

    /// <summary>The name of the list, for the messages.</summary>
    public string FileName { get; }

    /// <summary>A list with nothing in it.</summary>
    public static StageBaseline Empty(string fileName) => new(fileName, []);

    /// <summary>The fixtures that the list names.</summary>
    public IEnumerable<string> Fixtures => _faults.Keys;

    public sealed record Change(string Path, string Before, string Now);

    public static StageBaseline Load(string file)
    {
        try
        {
            return new(Path.GetFileName(file), Read(file));
        }
        catch (Exception e) when (e is not IOException)
        {
            throw new InvalidDataException($"{file} is not a list of known failures: {e.Message}", e);
        }
    }

    private static Dictionary<string, IReadOnlyDictionary<string, string>> Read(string file) => (File.Exists(file) ? File.ReadLines(file) : [])
        .Where(line => line.Length > 0 && line[0] != '#')
        .Select(line => line.Split('\t'))
        .GroupBy(columns => columns[0], StringComparer.Ordinal)
        .ToDictionary(g => g.Key,
            g => (IReadOnlyDictionary<string, string>)g.ToDictionary(c => HalfPairs.FromJson<string>(c[1]), c => c[2], StringComparer.Ordinal), StringComparer.Ordinal);

    /// <summary>The files that are not as the list says. Of a file that was not read in all orders only something new counts.</summary>
    public IReadOnlyList<Change> Compare(string fixture, StageResult result)
    {
        var known = Of(fixture);
        return [.. result.Faults
            .Where(fault => known.GetValueOrDefault(fault.Key) is var before && before != fault.Value
                && (result.Judged.Contains(fault.Key) || before is null || fault.Value.Split(',').Except(before.Split(',')).Any()))
            .Select(fault => new Change(fault.Key, known.GetValueOrDefault(fault.Key) ?? Right, fault.Value))
            .Concat(known.Where(k => result.Judged.Contains(k.Key) && !result.Faults.ContainsKey(k.Key)).Select(k => new Change(k.Key, k.Value, Right)))];
    }

    /// <summary>
    /// The known failures of files that are not read again any more: gone, not right from front to back, or left out. The test of the lists
    /// fails for them, and not the one of the fixture, as the cause is another one. They are not written again.
    /// </summary>
    public IReadOnlyList<string> Stale(string fixture, StageResult result) =>
        result.IsWhole ? [.. Of(fixture).Keys.Where(path => !result.Judged.Contains(path) && !result.Faults.ContainsKey(path))] : [];

    /// <summary>This list with the results of a run in it. Where the run did not come to the last file, what it did not judge keeps its lines.</summary>
    /// <remarks>A process that did not go on is a failure, but not one that a list can know: the next run judges again.</remarks>
    public StageBaseline With(IEnumerable<FixtureResult> results, Func<FixtureResult, StageResult> of, IReadOnlySet<string> kept)
    {
        var faults = _faults.Where(f => kept.Contains(f.Key)).ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);
        foreach (var result in results)
        {
            var stage = of(result);
            var now = stage.Faults.Where(f => f.Value != Stage.NoChild).ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);
            foreach (var (path, kinds) in stage.IsWhole ? [] : Of(result.Fixture.Name).Where(k => !stage.Judged.Contains(k.Key)))
            {
                now[path] = now.TryGetValue(path, out var also)
                    ? string.Join(',', kinds.Split(',').Union(also.Split(',')).Order(StringComparer.Ordinal))
                    : kinds;
            }

            faults[result.Fixture.Name] = now;
        }

        return new(FileName, faults);
    }

    /// <summary>Writes the list, sorted. There is no file for an empty one.</summary>
    public void Write(string file)
    {
        var lines = _faults.SelectMany(f => f.Value.Select(p => (Fixture: f.Key, Path: HalfPairs.ToJson(p.Key), Kinds: p.Value)))
            .OrderBy(l => l.Fixture, StringComparer.Ordinal).ThenBy(l => l.Path, StringComparer.Ordinal)
            .Select(l => $"{l.Fixture}\t{l.Path}\t{l.Kinds}").ToList();
        if (lines.Count > 0)
        {
            File.WriteAllText(file, string.Join('\n', lines.Prepend(Header)) + "\n");
        }
        else
        {
            File.Delete(file);
        }
    }

    private IReadOnlyDictionary<string, string> Of(string fixture) => _faults.GetValueOrDefault(fixture) ?? new Dictionary<string, string>();
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CorpusTests;

/// <summary>What a reader did with the files of a fixture that were read again in other orders. No verdict of a case hangs on it.</summary>
/// <param name="NotJudged">Why it says nothing, or not all, of the fixture. Null: all files were read again, but for one that hangs or crashes.</param>
/// <param name="Judged">The paths of the files that were read in all orders.</param>
/// <param name="Faults">The kinds of what differs, sorted and separated by commas, for each path that has any.</param>
/// <param name="IsWhole">Whether it came to the last file, or there is nothing that it could come to. A known failure that it did not see is stale then.</param>
/// <param name="Events">What happened, with what is told and not judged.</param>
public sealed record OrderResult(
    string? NotJudged, IReadOnlySet<string> Judged, IReadOnlyDictionary<string, string> Faults, bool IsWhole, IReadOnlyList<ReadEvent> Events)
{
    private const int EventsShown = 20;

    /// <summary>Judges what the reader gave, without the objects that its API does not give and the kinds that are a gap.</summary>
    internal static OrderResult Of(IReadOnlyList<Gap> gaps, IReadOnlySet<string> hidden, bool canAsk, Answer answer)
    {
        static OrderResult Nothing(string why, bool isWhole) => new(why, new HashSet<string>(), new Dictionary<string, string>(), isWhole, []);

        if (!canAsk)
        {
            return Nothing("the reader's API cannot be asked for it", true);
        }

        if (!answer.Opened)
        {
            // A hang there can be the machine's.
            return Nothing($"the reader did not open it: {answer.OpenError}", !answer.Events.Any(e => e.Operation == Observation.Mount));
        }

        if (answer.Stages.GetValueOrDefault(OtherOrders.Operation) is not { } orders)
        {
            return Nothing("the reading did not come to it", false);
        }

        var events = orders.Events.Where(e => !hidden.Contains(e.Path) && !gaps.Any(gap => gap.Field == e.Kind && (gap.Path is null || gap.Path == e.Path))).ToList();
        var judged = orders.Said.Select(said => HalfPairs.FromJson<string>(said)).Where(path => !hidden.Contains(path)).ToHashSet(StringComparer.Ordinal);
        var faults = events.Where(e => e.Kind is not (OtherOrders.Slow or Stage.TimeUp)).GroupBy(e => e.Path, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => string.Join(',', g.Select(e => e.Kind).Distinct().Order(StringComparer.Ordinal)), StringComparer.Ordinal);
        var why = orders.Events.FirstOrDefault(e => e.Kind == Stage.TimeUp) is { } end ? $"at {end.Path} {end.What}"
            : !orders.IsWhole ? orders.Events.LastOrDefault() is { } last ? $"the files after {last.Path} were not read: {last.Kind}, {last.What}" : "it ended early"
            : judged.Count == 0 && faults.Count == 0 ? "no file is right from front to back"
            : null;
        return new(why, judged, faults, orders.IsWhole, events);
    }

    /// <summary>Fails when a file is worse, better or other than the list says, and is skipped when that cannot be said.</summary>
    internal void AssertMatches(OrderBaseline known, string fixture)
    {
        var changes = known.Compare(fixture, this);
        if (changes.Count > 0)
        {
            var paths = changes.Select(c => c.Path).ToHashSet(StringComparer.Ordinal);
            Xunit.Assert.Fail(HalfPairs.Escape(string.Join('\n', changes.Select(c => $"{c.Path}  {c.Now}   {OrderBaseline.FileName}: {c.Before}")
                .Prepend($"{fixture}: other orders than front to back")
                .Concat(Events.Where(e => paths.Contains(e.Path)).Take(EventsShown).Select(e => $"  {e.Kind} {e.Path}: {e.What}")))));
        }

        if (NotJudged is not null)
        {
            throw new NotJudgedException(NotJudged);
        }
    }
}

/// <summary>
/// The known failures of a format's reader in other orders: known-order-failures.tsv in its test project, with the fixture, the path as JSON and
/// the kinds. It is apart from <see cref="Baseline" />, so that each of the two tests can fail alone. A missing file has none.
/// </summary>
internal sealed class OrderBaseline
{
    internal const string FileName = "known-order-failures.tsv";

    private const string Header = "# fixture\tpath\tkinds";

    private const string Right = "right";

    private readonly Dictionary<string, IReadOnlyDictionary<string, string>> _faults;

    private OrderBaseline(Dictionary<string, IReadOnlyDictionary<string, string>> faults) => _faults = faults;

    /// <summary>The fixtures that the list names.</summary>
    public IEnumerable<string> Fixtures => _faults.Keys;

    public sealed record Change(string Path, string Before, string Now);

    public static OrderBaseline Load(string? file)
    {
        try
        {
            return new(Read(file));
        }
        catch (Exception e) when (e is not IOException)
        {
            throw new InvalidDataException($"{file} is not a list of known failures: {e.Message}", e);
        }
    }

    private static Dictionary<string, IReadOnlyDictionary<string, string>> Read(string? file) => (File.Exists(file) ? File.ReadLines(file) : [])
        .Where(line => line.Length > 0 && line[0] != '#')
        .Select(line => line.Split('\t'))
        .GroupBy(columns => columns[0], StringComparer.Ordinal)
        .ToDictionary(g => g.Key,
            g => (IReadOnlyDictionary<string, string>)g.ToDictionary(c => HalfPairs.FromJson<string>(c[1]), c => c[2], StringComparer.Ordinal), StringComparer.Ordinal);

    /// <summary>The files that are not as the list says. Of a file that was not read in all orders only something new counts.</summary>
    public IReadOnlyList<Change> Compare(string fixture, OrderResult result)
    {
        var known = Of(fixture);
        return [.. result.Faults
            .Where(fault => known.GetValueOrDefault(fault.Key) is var before && before != fault.Value
                && (result.Judged.Contains(fault.Key) || before is null || fault.Value.Split(',').Except(before.Split(',')).Any()))
            .Select(fault => new Change(fault.Key, known.GetValueOrDefault(fault.Key) ?? Right, fault.Value))
            .Concat(known.Where(k => result.Judged.Contains(k.Key) && !result.Faults.ContainsKey(k.Key)).Select(k => new Change(k.Key, k.Value, Right)))];
    }

    /// <summary>
    /// The known failures of files that are not read again any more: gone, not right from front to back, or left out. No test fails for them, as
    /// the cause is not the order. The report tells them, and they are not written again.
    /// </summary>
    public IReadOnlyList<string> Stale(string fixture, OrderResult result) =>
        result.IsWhole ? [.. Of(fixture).Keys.Where(path => !result.Judged.Contains(path) && !result.Faults.ContainsKey(path))] : [];

    /// <summary>This list with the results of a run in it. Where the run did not come to the last file, what it did not judge keeps its lines.</summary>
    public OrderBaseline With(IEnumerable<FixtureResult> results, IReadOnlySet<string> kept)
    {
        var faults = _faults.Where(f => kept.Contains(f.Key)).ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);
        foreach (var result in results)
        {
            var now = new Dictionary<string, string>(result.Orders.Faults, StringComparer.Ordinal);
            foreach (var (path, kinds) in result.Orders.IsWhole ? [] : Of(result.Fixture.Name).Where(k => !result.Orders.Judged.Contains(k.Key)))
            {
                now[path] = now.TryGetValue(path, out var also)
                    ? string.Join(',', kinds.Split(',').Union(also.Split(',')).Order(StringComparer.Ordinal))
                    : kinds;
            }

            faults[result.Fixture.Name] = now;
        }

        return new(faults);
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

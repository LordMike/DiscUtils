using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CorpusTests;

/// <summary>What a reader gave of a fixture.</summary>
/// <param name="Opened">Whether the reader opened the volume.</param>
/// <param name="OpenError">Why it did not.</param>
/// <param name="Lines">The volume's line, then the objects.</param>
/// <param name="Events">What went wrong beside the errors of objects.</param>
/// <param name="LeftOut">The known hangs, which were not touched. It can be the volume.</param>
internal sealed record Answer(bool Opened, string? OpenError, IReadOnlyList<JsonObject> Lines, IReadOnlyList<ReadEvent> Events, IReadOnlySet<string> LeftOut)
{
    /// <summary>The folders that were only gone through: see <see cref="Observation.NextBelow" />.</summary>
    public IReadOnlySet<string> GoneThrough { get; init; } = new HashSet<string>();
}

/// <summary>What a reader did with a case.</summary>
public enum Verdict
{
    /// <summary>As the fixture says.</summary>
    Right,

    /// <summary>Another answer than the fixture says.</summary>
    Wrong,

    /// <summary>The reader did not come to it, or was not let to it: see <see cref="KnownHangs" />.</summary>
    NotTested,
}

/// <summary>What a reader did with one case of a fixture.</summary>
/// <param name="Case">The case's ID, or <see cref="Judge.NoCase" />.</param>
/// <param name="Verdict">The verdict.</param>
/// <param name="Kinds">Sorted: the fields that differ, and missing, extra, count, errors, open, limit, loop, memory.</param>
/// <param name="Answer">"strict" or "lenient", where the case has both answers: the one that the reader was held to.</param>
/// <param name="Differences">Where the reader differs from the right answer.</param>
/// <param name="Objects">How many objects differ, the volume being one. A new fault of a kind that is there already shows in it.</param>
public sealed record CaseVerdict(string Case, Verdict Verdict, IReadOnlyList<string> Kinds, string? Answer, IReadOnlyList<Guide.Wrong> Differences, int Objects)
{
    /// <summary>Whether it is nothing to list as a known failure.</summary>
    public bool IsFine => Verdict is Verdict.Right or Verdict.NotTested;

    /// <summary>The verdict as the reports and the list of known failures have it.</summary>
    public string VerdictText => TextOf(Verdict);

    /// <summary>The kinds, separated by commas.</summary>
    public string KindsText => string.Join(',', Kinds);

    internal static string TextOf(Verdict verdict) => verdict == Verdict.NotTested ? "not-tested" : verdict.ToString().ToLowerInvariant();
}

/// <summary>What a reader did with a fixture.</summary>
/// <param name="Fixture">The fixture.</param>
/// <param name="Opened">Whether the reader opened the volume.</param>
/// <param name="OpenError">Why the reader refused the volume.</param>
/// <param name="Cases">A verdict for each case, and one for the differences that no case is about.</param>
/// <param name="Events">Loops, memory and the limit of a broken disk.</param>
public sealed record FixtureResult(Fixture Fixture, bool Opened, string? OpenError, IReadOnlyList<CaseVerdict> Cases, IReadOnlyList<ReadEvent> Events)
{
    private const int DifferencesShown = 10;

    /// <summary>The paths that the reader asked for, where it was given a file system.</summary>
    public string? Asked { get; init; }

    /// <summary>Fails when a case is worse, better or other than the list of known failures says.</summary>
    public void AssertMatchesBaseline(Baseline baseline)
    {
        var changes = baseline.Compare(this);
        Xunit.Assert.True(changes.Count == 0, Describe(changes));
    }

    private string Describe(IReadOnlyList<Baseline.Change> changes)
    {
        var text = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"{Fixture.Name}: {changes.Count} {(changes.Count == 1 ? "case differs" : "cases differ")} from {Baseline.FileName}\n"));
        if (OpenError is not null)
        {
            text.Append($"the reader did not open it: {OpenError}\n");
        }

        if (Asked is not null)
        {
            text.Append($"the reader asked for: {Asked}\n");
        }

        foreach (var change in changes)
        {
            var known = Fixture.Cases.FirstOrDefault(c => c.Id == change.Case);
            text.Append($"{change.Case}  {change.Now}   baseline: {change.Before}");
            if (known is not null)
            {
                text.Append($"   expected: {known.ResultText}   proven: {(known.Proven ? "yes" : "no")}");
            }

            text.Append('\n');
            if (known?.Mistake is { } mistake)
            {
                text.Append($"  the disk shows: {mistake}\n");
            }

            var differences = Cases.FirstOrDefault(c => c.Case == change.Case)?.Differences ?? [];
            foreach (var difference in differences.Take(DifferencesShown))
            {
                text.Append($"  {difference.Path}: {difference.What}\n");
            }

            if (differences.Count > DifferencesShown)
            {
                text.Append($"  (the first {DifferencesShown} of {differences.Count}; DISCUTILS_CORPUS_REPORT gives all)\n");
            }
        }

        foreach (var happened in Events)
        {
            text.Append($"{happened.Kind} in {happened.Operation} {happened.Path}: {happened.What}\n");
        }

        return HalfSurrogates.Escape(text.Append($"readme: {Fixture.ReadmePath}\n").ToString());
    }
}

/// <summary>Turns a reader's answer into a verdict for each case.</summary>
internal static partial class Judge
{
    /// <summary>Stands for a case where a difference is in none: a disk can hold more than its cases are about.</summary>
    public const string NoCase = "-";

    /// <summary>The kind of an event where a reader missed the time of a broken disk's limit.</summary>
    internal const string Limit = "limit";

    private static readonly string[] TimeFields = ["mtime", "atime", "ctime", "btime"];

    public static string PathOf(JsonObject line) => Guide.Str(line["path"]);

    public static FixtureResult Of(ICorpusFormat format, Fixture fixture, Answer answer)
    {
        var gaps = format.GapsOf(fixture);
        var whole = fixture.ReadListing();

        // A disk that a right reader may refuse. One that gives nothing and no error has not refused it, nor has one that runs out of memory.
        var mayRefuse = answer.Opened || fixture.Open == ExpectOpen.Refuses || answer.Events.Any(e => e.Operation == Observation.Mount) ? null
            : fixture.Cases.Select(c => c.MayRefuse).FirstOrDefault(why => why is not null);
        if (DiskRange.IsDisk(whole[0]))
        {
            return OfDisk(gaps, fixture, whole, answer, mayRefuse);
        }

        var (expect, listing, hidden, unseen) = Prepare(format, gaps, fixture.Expect, whole);
        if (mayRefuse is null)
        {
            foreach (var entry in expect["cases"]!.AsArray())
            {
                entry!.AsObject().Remove("may_refuse");
            }
        }

        var corrected = Guide.Corrected(expect, listing);
        TakeEmptyLabel(corrected, answer);
        var refused = !answer.Opened || format.EmptyMeansRefused && answer.Lines.Count == 1
            && (fixture.Open == ExpectOpen.Refuses || corrected.Count > 1);
        var openError = answer.OpenError ?? (refused ? "it gives no object" : null);

        FixtureResult Result(IEnumerable<CaseVerdict> verdicts) => new(fixture, !refused, openError, [.. verdicts], answer.Events);

        if (answer.LeftOut.Contains(Observation.VolumePath) || !format.CanAsk(fixture) && !answer.Events.Any(e => e.Kind == "memory"))
        {
            return Result(fixture.Cases.Select(c => new CaseVerdict(c.Id, Verdict.NotTested, [], null, [], 0)));
        }

        // A reader that runs out of memory while it opens the volume has no answer at all. That is never the refusal that is asked for.
        if (answer.Events.FirstOrDefault(e => e.Operation == Observation.Mount) is { } end)
        {
            return Result(fixture.Cases.Select(c => c.Id).DefaultIfEmpty(NoCase).Select(id => new CaseVerdict(id, VerdictOf([end], []), [end.Kind], null, [], ObjectsOf([end], []))));
        }

        IReadOnlyList<JsonObject> mine = answer.Lines.Count > 0
            ? [answer.Lines[0].DeepClone().AsObject(), .. answer.Lines.Skip(1).Where(line => !hidden.Contains(PathOf(line)))]
            : [new() { ["volume"] = new JsonObject() }];
        TakeLocalTimes(corrected, mine);
        var absent = AbsentOf(expect);
        LeaveOut(gaps, mine[0]["volume"]!.AsObject(), Observation.VolumePath, absent);
        foreach (var line in mine.Skip(1))
        {
            LeaveOut(gaps, line, PathOf(line), absent);
        }

        var check = Guide.Check(expect, listing, refused ? null : mine);
        if (check.Answer != expect)
        {
            corrected = Guide.Corrected(check.Answer!, listing);
        }

        // Objects that the reader did not come to are not missing: a known hang with all below it, and what is below a folder with an error that is wrong.
        var closed = check.Wrong.Where(w => w.Field == "errors").Select(w => w.Path).Concat(answer.LeftOut).ToHashSet(StringComparer.Ordinal);
        var read = mine.Skip(1).Select(PathOf).ToHashSet(StringComparer.Ordinal);
        var unread = refused ? [] : corrected.Skip(1).Select(PathOf)
            .Where(path => !read.Contains(path) && (answer.LeftOut.Contains(path) || closed.Any(c => c != path && Guide.Covers(c, path))))
            .ToHashSet(StringComparer.Ordinal);
        var errorsOf = ErrorsOf(mine);

        // The folders of cases that were taken out. What is right there is not settled, also for a case of the whole volume.
        var gone = (expect["no_case"] as JsonArray ?? []).Select(folder => Guide.Str(folder!["path"])).ToList();
        var differences = check.Wrong.Where(w => KindOf(w) != "missing" || !unread.Contains(w.Path) && !answer.GoneThrough.Contains(w.Path))
            .Where(w => !gone.Any(path => Guide.Covers(path, w.Path)))
            .Select(w => w.Field == "errors" ? w with { What = w.What + string.Concat(errorsOf[w.Path]) } : w)
            .ToList();

        var entries = expect["cases"]!.AsArray();
        var events = answer.Events.Where(e => e.Kind != "loop" || !gone.Any(path => Guide.Covers(path, e.Path))).Select(e => (Event: e, Owners: Guide.Owners(entries, e.Path))).ToList();
        var verdicts = new List<CaseVerdict>();
        foreach (var known in fixture.Cases)
        {
            var own = differences.Where(w => w.Cases.Contains(known.Id)).ToList();
            var happened = events.Where(e => e.Owners.Contains(known.Id)).Select(e => e.Event).ToList();
            var aside = format.Beside(fixture, known, refused ? null : answer.Lines.Count > 0 ? answer.Lines[0]["volume"]!.AsObject() : []);
            if (aside is { Field: { } field })
            {
                own.Add(new([known.Id], Observation.VolumePath, field, aside.What));
            }

            var verdict = VerdictOf(happened, own);
            var isOpen = aside is { Field: null }
                || mayRefuse is not null && known.MayRefuse is null
                || refused && fixture.Open == ExpectOpen.Refuses && known.Result != CaseResult.Refuses
                || unseen.Contains(known.Id)
                || (known.WholeVolume ? answer.LeftOut.Any(path => Guide.Owners(entries, path).Contains(known.Id)) : unread.Any(path => known.Paths.Any(p => Guide.Covers(p, path))));
            if (verdict == Verdict.Right && isOpen)
            {
                verdict = Verdict.NotTested;
            }

            var held = !known.HasLenient || known.IsBootFault || verdict == Verdict.NotTested ? null : check.Lenient.Contains(known.Id) ? "lenient" : "strict";
            verdicts.Add(new(known.Id, verdict, KindsOf(happened, own), held, own, ObjectsOf(happened, own)));
        }

        var others = differences.Where(w => w.Cases.Count == 0).ToList();
        var othersHappened = events.Where(e => e.Owners.Count == 0).Select(e => e.Event).ToList();
        if (others.Count + othersHappened.Count > 0 || fixture.Cases.Count == 0)
        {
            verdicts.Add(new(NoCase, VerdictOf(othersHappened, others), KindsOf(othersHappened, others), null, others, ObjectsOf(othersHappened, others)));
        }

        return Result(verdicts);
    }

    /// <summary>The same for a VHD or VHDX: the ranges of its disk in the place of objects. Each case is about the whole disk.</summary>
    private static FixtureResult OfDisk(IReadOnlyList<Gap> gaps, Fixture fixture, IReadOnlyList<JsonObject> listing, Answer answer, string? mayRefuse)
    {
        FixtureResult Result(Func<string, CaseVerdict> verdict) =>
            new(fixture, answer.Opened, answer.OpenError, [.. fixture.Cases.Select(c => c.Id).DefaultIfEmpty(NoCase).Select(verdict)], answer.Events);

        if (answer.LeftOut.Contains(Observation.VolumePath))
        {
            return Result(id => new(id, Verdict.NotTested, [], null, [], 0));
        }

        // A reader that runs out of memory while it opens the disk has not refused it.
        if (answer.Events.FirstOrDefault(e => e.Operation == Observation.Mount) is { } end)
        {
            return Result(id => new(id, VerdictOf([end], []), [end.Kind], null, [], ObjectsOf([end], [])));
        }

        List<JsonObject>? mine = null;
        var differences = new List<Guide.Wrong>();
        var ids = fixture.Cases.Select(c => c.Id).ToList();
        if (answer.Opened)
        {
            var disk = answer.Lines[0]["volume"]!.DeepClone().AsObject();
            if (disk["errors"] is { } errors)
            {
                differences.Add(new(ids, "disk", "errors", $"its size, sectors or chain give an error: {errors.ToJsonString()}"));
                disk.Remove("errors");
            }

            LeaveOut(gaps, disk, Observation.VolumePath, []);
            mine = [new() { ["disk"] = disk }, .. answer.Lines.Skip(1).Select(RangeOf)];
        }

        var said = answer.Lines.Skip(1).GroupBy(PathOf).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var check = Guide.CheckDisk(fixture.Expect, listing, mine);

        // A known hang is not read, and not missing either.
        differences.AddRange(check.Wrong.Where(w => w.Field != "missing" || !answer.LeftOut.Contains(w.Path))
            .Select(w => said.TryGetValue(w.Path, out var line) && (line["errors"] ?? line["content"]?["sha256"]) is { } given ? w with { What = $"{w.What}; {given.ToJsonString()}" } : w));
        var verdict = VerdictOf(answer.Events, differences);
        return Result(id => new(id,
            verdict == Verdict.Right && (answer.LeftOut.Count > 0 || mayRefuse is not null && fixture.Cases.First(c => c.Id == id).MayRefuse is null) ? Verdict.NotTested : verdict,
            KindsOf(answer.Events, differences),
            fixture.Cases.FirstOrDefault(c => c.Id == id) is { HasLenient: true } ? check.Lenient.Contains(id) ? "lenient" : "strict" : null,
            differences,
            ObjectsOf(answer.Events, differences)));
    }

    private static JsonObject RangeOf(JsonObject line)
    {
        var range = new JsonObject { ["range"] = JsonNode.Parse(PathOf(line)) };
        if (line["errors"] is { } errors)
        {
            range["errors"] = errors.DeepClone();
        }
        else
        {
            range["sha256"] = (string?)line["content"]?["sha256"];
        }

        return range;
    }
    /// <summary>
    /// The block and the listing as a reader of this format can answer them: without the objects that its API does not give, and with the
    /// times cut to what it can hold. Hidden: those objects, which count neither way when the reader gives them after all. Unseen: the cases
    /// that are about such objects alone.
    /// </summary>
    public static (JsonObject Expect, List<JsonObject> Listing, IReadOnlySet<string> Hidden, IReadOnlySet<string> Unseen) Prepare(
        ICorpusFormat format, IReadOnlyList<Gap> gaps, JsonObject expect, IReadOnlyList<JsonObject> listing)
    {
        expect = expect.DeepClone().AsObject();
        listing = [.. listing.Select(format.AsAsked)];
        var changes = ChangesOf(expect).ToList();
        foreach (var (_, change) in changes)
        {
            AsAsked(format, change);
        }

        var known = listing.Skip(1).GroupBy(PathOf).ToDictionary(g => g.Key, g => g.First());
        var hidden = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        bool CanSee(JsonObject line)
        {
            var can = format.CanSee(line);
            (can ? seen : hidden).Add(PathOf(line));
            return can;
        }

        // What an object is can be known only from the corrections, where Linux does not say it.
        var corrections = changes.Where(c => c.List == expect["right"] && c.Change["field"] is not null && !c.Change.ContainsKey("nth"))
            .ToLookup(c => PathOf(c.Change), c => c.Change);
        var lines = listing.Skip(1).Where(line => CanSee(Corrected(line, corrections[PathOf(line)]))).ToList();
        foreach (var (list, change) in changes)
        {
            if (change["line"] is JsonObject line)
            {
                // The line of a change can be a part of one, and the listing has the rest.
                var whole = known.TryGetValue(PathOf(change), out var listed) ? listed.DeepClone().AsObject() : [];
                foreach (var (field, value) in line)
                {
                    whole[field] = value?.DeepClone();
                }

                whole["path"] = PathOf(change);
                if (CanSee(whole))
                {
                    CutTimes(gaps, line);
                }
                else
                {
                    list.Remove(change);
                }
            }
            else if (change["field"] is { } name && TimeFields.Contains(Guide.Str(name)))
            {
                change["value"] = Cut(gaps, Guide.Str(name), change["value"])?.DeepClone();
            }
        }

        foreach (var line in lines)
        {
            CutTimes(gaps, line);
        }

        bool Only(JsonObject entry) => entry["paths"] is JsonArray { Count: > 0 } paths
            && paths.Select(Guide.Str).ToList() is var own
            && hidden.Any(path => own.Any(p => Guide.Covers(p, path)))
            && !seen.Any(path => own.Any(p => Guide.Covers(p, path)));

        var unseen = expect["cases"]!.AsArray().Select(e => e!.AsObject()).Where(Only).Select(e => Guide.Str(e["id"])).ToHashSet(StringComparer.Ordinal);
        hidden.ExceptWith(seen);
        return (expect, [listing[0], .. lines], hidden, unseen);
    }

    /// <summary>
    /// A change in the form of <see cref="ICorpusFormat.AsAsked" />. The format is shown the line or the value with the path, as the listing has
    /// them. A value whose field the format leaves out stays as it is: the gap leaves it out of the comparison.
    /// </summary>
    private static void AsAsked(ICorpusFormat format, JsonObject change)
    {
        var path = PathOf(change);
        if (change["line"] is JsonObject part)
        {
            var line = format.AsAsked(With(part, "path", path));
            change["line"] = line == part ? part : With(line, "path", null);
        }
        else if (change["field"] is { } name)
        {
            var field = Guide.Str(name);
            var isVolume = path == Observation.VolumePath;
            var value = new JsonObject { [field] = change["value"]?.DeepClone() };
            var asked = format.AsAsked(isVolume ? new() { ["volume"] = value } : With(value, "path", path));
            if ((isVolume ? asked["volume"] as JsonObject : asked) is { } fields && fields.TryGetPropertyValue(field, out var given))
            {
                change["value"] = given?.DeepClone();
            }
        }
    }

    /// <summary>A copy of the line with the field set, or left out where the value is null.</summary>
    private static JsonObject With(JsonObject line, string field, string? value)
    {
        var copy = line.DeepClone().AsObject();
        copy.Remove(field);
        if (value is not null)
        {
            copy[field] = value;
        }

        return copy;
    }

    private static JsonObject Corrected(JsonObject line, IEnumerable<JsonObject> corrections)
    {
        foreach (var correction in corrections)
        {
            line = line.DeepClone().AsObject();
            line[Guide.Str(correction["field"])] = correction["value"]?.DeepClone();
        }

        return line;
    }

    /// <summary>The errors that the reader gave for each object, for the report. Looked up once: a disk can have thousands that fail.</summary>
    private static ILookup<string, string> ErrorsOf(IReadOnlyList<JsonObject> mine) =>
        mine.Skip(1)
            .SelectMany(line => line["errors"] is JsonObject errors
                ? errors.Select(error => (Path: PathOf(line), Text: $"; {error.Key}: {error.Value}"))
                : [])
            .Distinct()
            .ToLookup(error => error.Path, error => error.Text, StringComparer.Ordinal);

    private static IEnumerable<(JsonArray List, JsonObject Change)> ChangesOf(JsonObject expect) =>
        Guide.ChangesOf(expect).SelectMany(list => list.Select(change => (list, change!.AsObject())));

    /// <summary>The fields that have to be absent from an object in the right answer: what a reader gives there is its own invention, and a case is about it.</summary>
    private static HashSet<(string Path, string Field)> AbsentOf(JsonObject expect) =>
        [.. ChangesOf(expect).Where(c => c.List == expect["right"] && c.Change["field"] is not null && c.Change.ContainsKey("value") && c.Change["value"] is null)
            .Select(c => (PathOf(c.Change), Guide.Str(c.Change["field"])))];

    /// <summary>Takes the fields of the gaps from a line of the reader. A defect is no excuse for a field that a case says is absent.</summary>
    private static void LeaveOut(IReadOnlyList<Gap> gaps, JsonObject line, string path, HashSet<(string Path, string Field)> absent)
    {
        foreach (var gap in gaps.Where(gap => gap.Precision is null && (gap.Path is null || gap.Path == path) && !(gap.Defect && absent.Contains((path, gap.Field)))))
        {
            line.Remove(gap.Field);
            line.Remove(gap.Field + Observation.Raw);
        }

        CutTimes(gaps, line);
    }

    /// <summary>A string is how the reader says that there is no label too. It counts as an empty one only where that is the right answer.</summary>
    private static void TakeEmptyLabel(List<JsonObject> corrected, Answer answer)
    {
        if (answer.Lines.Count > 0 && answer.Lines[0]["volume"] is JsonObject volume && Is(volume, "") && !Is(corrected[0]["volume"] as JsonObject, ""))
        {
            volume["label"] = null;
        }

        static bool Is(JsonObject? of, string label) => of?["label"] is JsonValue value && value.TryGetValue(out string? text) && text == label;
    }

    /// <summary>Puts the reader's local time in the place of its UTC time where the right one has no zone.</summary>
    private static void TakeLocalTimes(IEnumerable<JsonObject> corrected, IEnumerable<JsonObject> mine)
    {
        var local = corrected.Skip(1).SelectMany(line => TimeFields.Where(field => line[field] is { } time && WholeTime().Match(Guide.Str(time)) is { Success: true } match && match.Groups[3].Length == 0)
            .Select(field => (Path: PathOf(line), Field: field))).ToLookup(x => x.Path, x => x.Field);
        if (local.Count == 0)
        {
            return;
        }

        foreach (var line in mine.Skip(1))
        {
            foreach (var field in local[PathOf(line)])
            {
                if (line[field + Observation.Local] is { } time)
                {
                    line[field] = time.DeepClone();
                }
            }
        }
    }

    private static void CutTimes(IReadOnlyList<Gap> gaps, JsonObject line)
    {
        foreach (var field in TimeFields)
        {
            if (line[field] is { } time)
            {
                line[field] = Cut(gaps, field, time)?.DeepClone();
            }
        }
    }

    /// <summary>A time without the digits that the reader cannot give. A DateTime holds seven.</summary>
    private static JsonNode? Cut(IReadOnlyList<Gap> gaps, string field, JsonNode? time)
    {
        if (time is null || WholeTime().Match(Guide.Str(time)) is not { Success: true } match)
        {
            return time;
        }

        var precision = gaps.FirstOrDefault(gap => gap.Field == field)?.Precision ?? TimeSpan.FromTicks(1);
        var ticks = long.Parse(match.Groups[2].Value[..7], CultureInfo.InvariantCulture);
        return string.Create(CultureInfo.InvariantCulture, $"{match.Groups[1].Value}.{ticks - ticks % precision.Ticks:D7}00{match.Groups[3].Value}");
    }

    [GeneratedRegex(@"^(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d)\.(\d{9})(Z?)$")]
    private static partial Regex WholeTime();

    private static Verdict VerdictOf(IReadOnlyList<ReadEvent> events, IReadOnlyList<Guide.Wrong> differences) =>
        differences.Count > 0 || events.Count > 0 ? Verdict.Wrong : Verdict.Right;

    private static List<string> KindsOf(IEnumerable<ReadEvent> events, IEnumerable<Guide.Wrong> differences) =>
        [.. events.Select(e => e.Kind).Concat(differences.Select(KindOf)).Distinct().Order(StringComparer.Ordinal)];

    private static int ObjectsOf(IEnumerable<ReadEvent> events, IEnumerable<Guide.Wrong> differences) =>
        events.Select(e => e.Path).Concat(differences.Select(wrong => wrong.Path)).Distinct(StringComparer.Ordinal).Count();

    private static string KindOf(Guide.Wrong wrong) =>
        wrong.Field is { } field ? field
        : wrong.What.StartsWith("there, ", StringComparison.Ordinal) ? "extra"
        : wrong.What.StartsWith("there 0 times", StringComparison.Ordinal) ? "missing"
        : wrong.What.StartsWith("there ", StringComparison.Ordinal) ? "count"
        : "open";
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using DiscUtils;

namespace CorpusTests;

/// <summary>What the original driver said of the space of a volume, in bytes: `space` in the listing.</summary>
/// <param name="Size">The whole space.</param>
/// <param name="Free">All that is free.</param>
/// <param name="Available">What a user can have of it.</param>
/// <param name="By">The system whose driver said it: linux or windows.</param>
public sealed record GivenSpace(long Size, long Free, long Available, string By)
{
    /// <summary>The space that is not free.</summary>
    public long Used => Size - Free;
}

/// <summary>A right value for the space of a volume.</summary>
/// <param name="Least">The smallest right number of bytes.</param>
/// <param name="Most">The largest one.</param>
/// <param name="What">What the number is, for the report.</param>
public sealed record SpaceValue(long Least, long Most, string What)
{
    /// <summary>One number alone is right.</summary>
    public SpaceValue(long exact, string what) : this(exact, exact, what)
    {
    }
}

/// <summary>What a reader has to give for the space of a volume.</summary>
/// <param name="Used">The right values for the used space.</param>
/// <param name="Free">The right values for the free space. Empty: it is not compared.</param>
/// <param name="NotJudged">Why the volume has no clear answer. Null: it has.</param>
/// <param name="Pending">What a reader has to do before its numbers can be right, in one word: a fault then is one of that, and not of the space.</param>
public sealed record SpaceRule(IReadOnlyList<SpaceValue> Used, IReadOnlyList<SpaceValue> Free, string? NotJudged = null, string? Pending = null)
{
    /// <summary>The changes in the journal have to be applied first.</summary>
    public const string Journal = "journal";

    /// <summary>The volume has no clear answer.</summary>
    public static SpaceRule None(string why) => new([], [], why);

    /// <summary>Used and free space are both a count of records on the disk.</summary>
    public static SpaceRule Exact(GivenSpace given) => new([new(given.Used, "in use")], [new(given.Free, "all that is free")]);
}

/// <summary>
/// The <see cref="Stage" /> that asks for the used and free space of the whole volume. What is right is what the original driver said, as
/// the format's <see cref="ICorpusFormat.SpaceOf" /> reads it.
/// </summary>
internal static class Space
{
    /// <summary>The name of the stage.</summary>
    internal const string Operation = "space";

    /// <summary>The names of the two values, in the list of known failures too.</summary>
    internal const string Used = "used";

    /// <inheritdoc cref="Used" />
    internal const string Free = "free";

    // The used and free space together are more than this value.
    private const string Size = "size";

    private const string Title = "used and free space";

    private const string TooHigh = "too-high";
    private const string TooLow = "too-low";
    private const string Between = "wrong";
    private const string NotGiven = "not-given";
    private const string NoRule = "no-rule";

    /// <summary>A value that the reader gave.</summary>
    internal sealed record Value(string Name, long Bytes);

    /// <summary>Whether the disk is one that every reader has to read whole. The numbers of a broken one say little.</summary>
    internal static bool IsSound(Fixture fixture) => fixture.Open == ExpectOpen.Ok
        && fixture.Expect["cases"]!.AsArray().All(entry => (string?)entry!["class"] == "VAL");

    /// <summary>
    /// The stage. It asks the first reader, as a third opening of the volume would cost more than the question. The ordinary reading has ended
    /// by then, so a hang or crash here takes nothing of it along, and the stage after it has a reader of its own.
    /// </summary>
    internal static Stage StageOf(Observation into) => new(Operation, (reader, _) =>
    {
        var fs = (DiscFileSystem)reader;
        into.Say(new Value(Used, fs.UsedSpace));
        into.Say(new Value(Free, fs.AvailableSpace));
        into.Say(new Value(Size, fs.Size));
    }, OnFirst: true);

    /// <summary>Compares what the reader gave.</summary>
    internal static StageResult ResultOf(ICorpusFormat format, Fixture fixture, IReadOnlyList<JsonObject> listing, Answer answer)
    {
        if (!IsSound(fixture))
        {
            return StageResult.Nothing("a case of it is about a broken or odd disk", true);
        }

        if (listing.Skip(1).Any(line => line["errors"] is JsonObject { Count: > 0 }))
        {
            return StageResult.Nothing("Linux did not read all of it", true);
        }

        JsonNode? Field(string name) => VolumeField(fixture, listing[0], $"{format.Name}:{name}");
        if (GivenOf(VolumeField(fixture, listing[0], "space"), Field) is not { } space)
        {
            return StageResult.Nothing("the listing does not have the space of the volume", true);
        }

        SpaceRule? rule;
        try
        {
            rule = format.SpaceOf(fixture, space, Field);
        }
        catch (Exception e)
        {
            // The listing is not as the format expects it. That is a matter of this test alone.
            return Fault(NoRule, $"the listing does not say what is right: {Observation.Text(e)}");
        }

        if (rule is null)
        {
            return StageResult.Nothing("the reader does not give it", true);
        }

        if (rule.NotJudged is not null)
        {
            return StageResult.Nothing(rule.NotJudged, true);
        }

        if (!answer.Opened)
        {
            // A hang there can be the machine's.
            return StageResult.Nothing($"the reader did not open it: {answer.OpenError}", !answer.Events.Any(e => e.Operation == Observation.Mount));
        }

        if (answer.Stages.GetValueOrDefault(Operation) is not { } stage)
        {
            if (answer.Stages.ContainsKey(OtherOrders.Operation))
            {
                return Fault(NotGiven, "the reader says that it does not give the space");
            }

            return StageResult.Nothing("the reading did not come to it", false);
        }

        var values = stage.Said.Select(said => HalfPairs.FromJson<Value>(said)).ToDictionary(value => value.Name, value => value.Bytes, StringComparer.Ordinal);
        var faults = stage.Events.Where(e => e.Kind != Stage.TimeUp).GroupBy(e => e.Path, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => string.Join(',', g.Select(e => e.Kind).Distinct().Order(StringComparer.Ordinal)), StringComparer.Ordinal);
        var events = stage.Events.ToList();
        var judged = new HashSet<string>(StringComparer.Ordinal);
        if (stage.IsWhole)
        {
            // What was known to throw does not any more.
            judged.Add(Observation.VolumePath);
        }

        var isPending = false;
        var told = new List<string>();
        foreach (var (name, right) in new[] { (Used, rule.Used), (Free, rule.Free) }.Where(value => value.Item2.Count > 0 && values.ContainsKey(value.Item1)))
        {
            judged.Add(name);
            var given = values[name];
            var asked = string.Join(" or ", right.Select(Text));
            if (right.FirstOrDefault(value => value.Least <= given && given <= value.Most) is { } same)
            {
                told.Add(string.Create(CultureInfo.InvariantCulture, $"{name} {given}: {same.What}"));
                continue;
            }

            // With the distance, so that a known fault that grows is another one.
            var (least, most) = (right.Min(value => value.Least), right.Max(value => value.Most));
            var kind = given > most ? $"{TooHigh} by {given - most}" : given < least ? $"{TooLow} by {least - given}" : $"{Between}: {given}";
            if (rule.Pending is not null)
            {
                isPending = true;
                kind = $"{rule.Pending}: {kind}";
            }

            var what = string.Create(CultureInfo.InvariantCulture, $"the {name} space is {given}, and has to be {asked}, by {space.By}");
            faults[name] = kind;
            events.Add(new(kind, Operation, name, what));
            told.Add(what);
        }

        if (values.TryGetValue(Size, out var whole))
        {
            judged.Add(Size);
            if (values[Used] < 0 || values[Free] < 0 || values[Used] > whole - values[Free])
            {
                const string kind = "exceeded";
                faults[Size] = kind;
                events.Add(new(kind, Operation, Size, $"{values[Used]} used and {values[Free]} free do not go into {whole}"));
                told.Add(events[^1].What);
            }
        }

        var why = stage.IsWhole ? null : $"it ended early: {stage.Events.LastOrDefault()?.What}";
        return new(why, judged, faults, stage.IsWhole, events) { Title = Title, Told = string.Join("; ", told), Pending = isPending && faults.Keys.All(name => name is Used or Free) ? rule.Pending : null };

        static StageResult Fault(string kind, string what) => new(null, new HashSet<string>(), new Dictionary<string, string> { [Observation.VolumePath] = kind }, true,
            [new(kind, Operation, Observation.VolumePath, what)]) { Title = Title, Told = what };
    }

    // A listing that is older than the field has Linux' statfs() in blocks.
    private static GivenSpace? GivenOf(JsonNode? space, Func<string, JsonNode?> field)
    {
        if (space is not null)
        {
            var free = (long)space["free"]!;
            return new((long)space["size"]!, free, (long?)space["available"] ?? free, (string)space["by"]!);
        }

        return field("statfs_frsize") is { } block && field("statfs_blocks") is { } blocks && field("statfs_bfree") is { } unused && field("statfs_bavail") is { } available
            ? new((long)blocks * (long)block, (long)unused * (long)block, (long)available * (long)block, "linux")
            : null;
    }

    private static string Text(SpaceValue value) =>
        string.Create(CultureInfo.InvariantCulture, $"{value.Least}{(value.Most == value.Least ? "" : $" to {value.Most}")} ({value.What})");

    /// <summary>A field of the volume as the block corrects it, else as Linux shows it.</summary>
    private static JsonNode? VolumeField(Fixture fixture, JsonObject volume, string field) =>
        (fixture.Expect["right"] as JsonArray)?.FirstOrDefault(r => (string?)r!["path"] == Observation.VolumePath && (string?)r["field"] == field) is { } given
            ? given["value"]
            : volume["volume"]?[field];
}

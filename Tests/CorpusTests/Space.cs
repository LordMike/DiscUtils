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

/// <summary>What a reader gave for the space of a volume, in bytes.</summary>
/// <param name="Used">The used space.</param>
/// <param name="Free">The free space.</param>
/// <param name="Size">The size of the volume, which both have to go into.</param>
public sealed record GivenNumbers(long Used, long Free, long Size);

/// <summary>
/// Compares the used and free space of the whole volume. What is right is what the original driver said, as
/// the format's <see cref="ICorpusFormat.SpaceOf" /> reads it.
/// </summary>
internal static class Space
{
    /// <summary>The name of the operation.</summary>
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
    private const string Throws = "throws";

    /// <summary>Whether the disk is one that every reader has to read whole. The numbers of a broken one say little.</summary>
    internal static bool IsSound(Fixture fixture) => fixture.Open == ExpectOpen.Ok
        && fixture.Expect["cases"]!.AsArray().All(entry => (string?)entry!["class"] == "VAL");

    /// <summary>Works out what is right, and has the reader asked only where there is a right answer.</summary>
    /// <param name="format">The format.</param>
    /// <param name="fixture">The fixture.</param>
    /// <param name="read">Asks the reader, and says why it did not open the volume if so.</param>
    internal static PathResult ResultOf(ICorpusFormat format, Fixture fixture, Func<(GivenNumbers? Numbers, string? OpenError)> read)
    {
        if (!IsSound(fixture))
        {
            return PathResult.Nothing("a case of it is about a broken or odd disk");
        }

        var volume = fixture.Listing().First();
        JsonNode? Field(string name) => VolumeField(fixture, volume, $"{format.Name}:{name}");
        if (GivenOf(VolumeField(fixture, volume, "space"), Field) is not { } space)
        {
            return PathResult.Nothing("the listing does not have the space of the volume");
        }

        SpaceRule? rule;
        try
        {
            rule = format.SpaceOf(fixture, space, Field);
        }
        catch (Exception e) when (!Alone.IsNoMemory(e))
        {
            // The listing is not as the format expects it. That is a matter of this test alone.
            return Fault(NoRule, $"the listing does not say what is right: {Observation.Text(e)}");
        }

        if (rule is null)
        {
            return PathResult.Nothing("the reader does not give it");
        }

        if (rule.NotJudged is not null)
        {
            return PathResult.Nothing(rule.NotJudged);
        }

        if (fixture.HasErrors())
        {
            return PathResult.Nothing("Linux did not read all of it");
        }

        GivenNumbers? numbers;
        try
        {
            (numbers, var openError) = read();
            if (openError is not null)
            {
                return PathResult.Nothing($"the reader did not open it: {openError}");
            }
        }
        catch (Exception e) when (e is not (TookTooLongException or AgainException) && !Alone.IsNoMemory(e))
        {
            return Fault(Throws, Observation.Text(e));
        }

        if (numbers is null)
        {
            return Fault(NotGiven, "the reader says that it does not give the space");
        }

        // What was known to throw does not any more.
        var judged = new HashSet<string>(StringComparer.Ordinal) { Observation.VolumePath };
        var faults = new Dictionary<string, string>(StringComparer.Ordinal);
        var events = new List<ReadEvent>();
        var isPending = false;
        var told = new List<string>();
        foreach (var (name, given, right) in new[] { (Used, numbers.Used, rule.Used), (Free, numbers.Free, rule.Free) }.Where(value => value.Item3.Count > 0))
        {
            judged.Add(name);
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

        judged.Add(Size);
        if (numbers.Used < 0 || numbers.Free < 0 || numbers.Used > numbers.Size - numbers.Free)
        {
            const string kind = "exceeded";
            faults[Size] = kind;
            events.Add(new(kind, Operation, Size, $"{numbers.Used} used and {numbers.Free} free do not go into {numbers.Size}"));
            told.Add(events[^1].What);
        }

        return new(null, judged, faults, true, events) { Title = Title, Told = string.Join("; ", told), Pending = isPending && faults.Keys.All(name => name is Used or Free) ? rule.Pending : null };

        static PathResult Fault(string kind, string what) => new(null, new HashSet<string>(), new Dictionary<string, string> { [Observation.VolumePath] = kind }, true,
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
        (fixture.Expect["right"] as JsonArray)?.FirstOrDefault(r => Guide.Str(r!["path"]) == Observation.VolumePath && (string?)r["field"] == field) is { } given
            ? given["value"]
            : volume["volume"]?[field];
}

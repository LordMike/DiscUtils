using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using DiscUtils.ExFat;

namespace CorpusTests.ExFat;

/// <summary>exFAT.</summary>
public sealed class ExFatFormat : FileSystemFormat<ExFatFileSystem>
{
    private const string Free = "free";

    private static readonly Encoding QuestionMarks = Encoding.GetEncoding("utf-8", new EncoderReplacementFallback("?"), DecoderFallback.ExceptionFallback);

    /// <inheritdoc />
    public override string Name => "exfat";

    /// <inheritdoc />
    // Both are the count of the bitmap's bits. The numbers are Windows' where it opens the disk.
    public override SpaceRule SpaceOf(Fixture fixture, GivenSpace given, Func<string, JsonNode?> field) => SpaceRule.Exact(given);

    /// <inheritdoc />
    public override IReadOnlyList<Gap> Gaps =>
    [
        new("label", "the reader does not read the label: it is always empty", Defect: true),
        new(Free, "the reader counts the clusters of a bitmap byte only when all eight are in use", Defect: true),
    ];

    /// <inheritdoc />
    // What is left out because the reader gives it wrongly everywhere counts for the cases that are about it.
    public override Aside? Beside(Fixture fixture, ExpectCase known, JsonObject? volume)
    {
        if (volume is null)
        {
            return null;
        }

        // Two cases of the area are about the volume GUID, which lies beside the label: the label does not count for them.
        if (known.Id.Contains("-LABEL-", StringComparison.Ordinal) && known.Id is not ("EXFAT-VAL-LABEL-001" or "EXFAT-VAL-LABEL-002"))
        {
            // Without a label to give, the reader is right only because it never gives one.
            var right = (string?)Right(fixture, "label");
            var label = (string?)volume["label"];
            var others = known.Id is { } id && fixture.Expect["cases"]!.AsArray().Select(e => e!.AsObject()).First(e => (string?)e["id"] == id) is var entry
                ? Guide.AnswersOf(entry).SelectMany(answer => answer).Where(x => (string?)x!["path"] == "volume" && (string?)x["field"] == "label").Select(x => (string?)x!["value"]).ToList() : [];
            return string.IsNullOrEmpty(label) && others.Contains(null) ? Aside.NotTested
                : others.Contains(label) ? null
                : label != right ? new("label", $"label is '{label}', and has to be '{right}'")
                : right is null ? Aside.NotTested
                : null;
        }

        if (known.Id.Contains("-BITMAP-", StringComparison.Ordinal) && Right(fixture, "exfat:statfs_bfree") is { } clusters)
        {
            var right = (long)clusters * (long)Right(fixture, "exfat:statfs_bsize")!;
            var free = volume[Free];
            return JsonNode.DeepEquals(free, right) ? null : new("free", $"the free space is {free}, and has to be {right}");
        }

        return null;
    }

    /// <summary>A field of the volume as the block corrects it, else as Linux shows it.</summary>
    private static JsonNode? Right(Fixture fixture, string field) =>
        fixture.Expect["right"]?.AsArray().FirstOrDefault(r => (string?)r!["path"] == "volume" && (string?)r["field"] == field) is { } given
            ? given["value"]
            : fixture.Listing().First()["volume"]![field];

    /// <inheritdoc />
    protected override Func<ExFatFileSystem> Opening(Fixture fixture, FixtureDisks disks)
    {
        var volume = disks.Image.Content;
        return () => new(volume);
    }

    /// <inheritdoc />
    // The set writes half a surrogate pair as a question mark.
    protected override Func<string, string> Shown(ExFatFileSystem fs, Fixture fixture) => name => Encoding.UTF8.GetString(QuestionMarks.GetBytes(name));

    /// <inheritdoc />
    // Its error is no error of the volume: the files do not need the bitmap.
    protected override void Volume(ExFatFileSystem fs, JsonObject volume)
    {
        try
        {
            volume[Free] = fs.AvailableSpace;
        }
        catch (Exception e)
        {
            volume[Free] = $"{e.GetType().Name}: {e.Message}";
        }
    }

    /// <inheritdoc />
    protected override void Entry(ExFatFileSystem fs, string fsPath, string type, JsonObject line)
    {
        line["exfat:attributes"] = DosAttributes.Of(fs.GetAttributes(fsPath));
        line["mtime" + Observation.Local] = Observation.LocalTime(fs.GetLastWriteTimeUtc(fsPath), fs.GetLastWriteTime(fsPath));
        line["atime" + Observation.Local] = Observation.LocalTime(fs.GetLastAccessTimeUtc(fsPath), fs.GetLastAccessTime(fsPath));
        line["btime" + Observation.Local] = Observation.LocalTime(fs.GetCreationTimeUtc(fsPath), fs.GetCreationTime(fsPath));
    }
}

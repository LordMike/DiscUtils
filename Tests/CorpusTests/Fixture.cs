using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace CorpusTests;

/// <summary>An image of a fixture. Its file may be named after another fixture, whose image it then is.</summary>
/// <param name="File">The name of the file, without the .zst of the published form.</param>
/// <param name="Role">image, journal, volume, realtime, log or pv, and of a VHD or VHDX parent, extent or decoy.</param>
/// <param name="Place">The path that the file has to have for the others to find it, where the container itself is under test. Null: it is a VHDX that only holds the disk.</param>
/// <param name="Link">The full path by which it names its parent, where it does.</param>
public sealed record FixtureImage(string File, string Role, string? Place = null, FullPathLink? Link = null);

/// <summary>Whether a volume has to open. Unlisted: it has to, and only the objects of the block are known.</summary>
public enum ExpectOpen
{
    /// <summary>It has to open.</summary>
    Ok,

    /// <summary>It has to be refused.</summary>
    Refuses,

    /// <summary>It has to open, and the block does not say all that is in it.</summary>
    Unlisted,
}

/// <summary>What a right reader does with a case.</summary>
public enum CaseResult
{
    /// <summary>It gives what is listed.</summary>
    ReadsAsValid,

    /// <summary>It gives an error for the object.</summary>
    ErrorOnAccess,

    /// <summary>It does not open the volume.</summary>
    Refuses,
}

/// <summary>A case of the <c>expect</c> block, for the verdicts and messages; <see cref="Guide" /> reads the block itself.</summary>
/// <param name="Id">The case's ID.</param>
/// <param name="Result">The right answer, or the strict one of two.</param>
/// <param name="HasLenient">Whether a reader that does not check has a right answer too.</param>
/// <param name="WholeVolume">Whether it is about the volume.</param>
/// <param name="Paths">The objects it is about. A folder stands for all below it.</param>
/// <param name="Mistake">What a wrong reader does. It is printed, and no test depends on it.</param>
/// <param name="Proven">Whether a reader with that mistake was run and caught when the fixture was made.</param>
/// <param name="IsBootFault">Whether the fault is in the boot catalog of a disc, so that no object of the listing shows it.</param>
/// <param name="MayRefuse">Why a reader may refuse the whole disk instead. Null: it may not.</param>
public sealed record ExpectCase(
    string Id, CaseResult Result, bool HasLenient, bool WholeVolume, IReadOnlyList<string> Paths, string? Mistake, bool Proven, bool IsBootFault, string? MayRefuse)
{
    /// <summary>The result in the word of the block.</summary>
    public string ResultText => Result switch
    {
        CaseResult.ReadsAsValid => "reads-as-valid",
        CaseResult.ErrorOnAccess => "error-on-access",
        _ => "refuses",
    };
}

/// <summary>How long and with how much memory a right reader ends on a broken disk.</summary>
/// <param name="Time">The time.</param>
/// <param name="MemoryBytes">The memory.</param>
public sealed record DiskLimit(TimeSpan Time, long MemoryBytes);

/// <summary>A fixture's manifest.</summary>
public sealed class Fixture
{
    private readonly JsonObject _view;

    /// <summary>Behind the name of a fixture: the row of one with a full path in which the reader is given a file system that has it.</summary>
    internal const string Intercepted = "+finder";

    internal Fixture(CorpusSet set, string name, JsonObject manifest)
    {
        Set = set;
        Name = name;
        Images = [.. manifest["images"]!.AsArray().Select(image => new FixtureImage((string)image!["file"]!, (string)image["role"]!,
            (string?)image["container"] == "none" ? (string)image["place"]! : null, FullPathLink.Of(image["full_path"])))];
        _view = manifest["views"]![0]!.AsObject();
        Mount = [.. (_view["mount"] as JsonArray ?? []).Select(option => (string)option!)];
        SectorSize = (int?)manifest["sector_size"] ?? 512;
        Expect = manifest["expect"]!.AsObject();
        Open = OpenOf((string)Expect["open"]!);
        if (Expect["linux"] is { } linux)
        {
            OpenOf((string)linux!);
        }

        Cases = [.. Expect["cases"]!.AsArray().Select(entry => CaseOf(entry!.AsObject()))];
        Limit = LimitOf(manifest, Expect);
    }

    /// <summary>The limit of a broken disk, or null: the disk is sound, or its manifest is older than version 7.</summary>
    public DiskLimit? Limit { get; }

    /// <summary>The fixture's name, with <see cref="Intercepted" /> behind it for that row.</summary>
    public string Name { get; }

    /// <summary>Whether the reader is given a file system that has the files, and no path of this machine.</summary>
    public bool IsIntercepted => Name.EndsWith(Intercepted, StringComparison.Ordinal);

    /// <summary>The set it is of.</summary>
    public CorpusSet Set { get; }

    /// <summary>In the manifest's order.</summary>
    public IReadOnlyList<FixtureImage> Images { get; }

    /// <summary>The options that Linux was given to mount the volume.</summary>
    public IReadOnlyList<string> Mount { get; }

    /// <summary>The bytes in a sector of the disk. A container can say another size than the disk is made for.</summary>
    public int SectorSize { get; }

    /// <summary>The block as it stands in the manifest.</summary>
    public JsonObject Expect { get; }

    /// <summary>Whether the volume has to open.</summary>
    public ExpectOpen Open { get; }

    /// <summary>The cases of the block. It can be empty.</summary>
    public IReadOnlyList<ExpectCase> Cases { get; }

    /// <summary>The text about the fixture for people.</summary>
    public string ReadmePath => Path.Combine(Set.ManifestFolder, CorpusSet.ManifestNameOf(Name) + ".readme.md");

    internal string ListingFile => (string)_view["file"]!;

    /// <summary>The value of a mount option: "2048" of <c>bs=2048</c>, "" of a flag, null when it is not there.</summary>
    public string? MountOption(string name)
    {
        foreach (var option in Mount)
        {
            if (option == name)
            {
                return "";
            }

            if (option.StartsWith(name + "=", StringComparison.Ordinal))
            {
                return option[(name.Length + 1)..];
            }
        }

        return null;
    }

    /// <summary>The value of a mount option that every fixture of the format has.</summary>
    public string NeedMountOption(string name) =>
        MountOption(name) ?? throw new InvalidDataException($"{Name} has no mount option {name}.");

    /// <summary>The size of the listing. It is up to 1.7 GB.</summary>
    internal long ListingBytes => (long?)_view["bytes"] ?? 0;

    /// <summary>What Linux shows of the volume: the volume's line, then one for each object.</summary>
    public IEnumerable<JsonObject> Listing() => Lines().Where(line => !IsBootLine(line));

    /// <summary>The entries of a disc's boot catalog. They are in the listing, and are no objects of it.</summary>
    public IEnumerable<JsonObject> BootEntries() => Lines().Where(IsBootLine);

    internal static bool IsBootLine(JsonObject line) => line.ContainsKey("boot");

    /// <summary>Whether Linux had an error at any object.</summary>
    internal bool HasErrors() => Texts().Where(line => line.Contains("\"errors\"", StringComparison.Ordinal)).Select(line => JsonNode.Parse(line)!.AsObject())
        .Any(line => line["errors"] is JsonObject { Count: > 0 });

    private IEnumerable<JsonObject> Lines() => Texts().Select(line => JsonNode.Parse(line)!.AsObject());

    private IEnumerable<string> Texts()
    {
        using var reader = new StreamReader(Set.OpenFile(ListingFile));
        while (reader.ReadLine() is { } line)
        {
            if (line.Length > 0)
            {
                yield return line;
            }
        }
    }

    /// <summary>All of <see cref="Listing" />.</summary>
    public List<JsonObject> ReadListing() => [.. Listing()];

    // A word that is not known here stops the test: the contract has changed.
    private static ExpectOpen OpenOf(string word) => word switch
    {
        "ok" => ExpectOpen.Ok,
        "refuses" => ExpectOpen.Refuses,
        "unlisted" => ExpectOpen.Unlisted,
        _ => throw new InvalidDataException($"Unknown word in the expect block: open '{word}'."),
    };

    // A broken disk is one with a case of a class other than VAL. Version 6 has no classes. A block that does not give the limit yet has
    // the default one of fixture.md, section 3: 10 s and 1 s for each 100 MiB of the stored images, and 256 MiB.
    private static DiskLimit? LimitOf(JsonObject manifest, JsonObject expect)
    {
        var broken = expect["cases"]!.AsArray().Select(entry => entry!.AsObject())
            .Where(entry => (string?)entry["class"] is { } word && word != "VAL")
            .ToList();
        if (broken.Count == 0)
        {
            return null;
        }

        var stored = manifest["images"]!.AsArray().Sum(image => (long?)image!["bytes"] ?? 0);
        var seconds = broken.Max(entry => (double?)entry["limit"]?["seconds"] ?? 10 + stored / (double)(100 << 20));
        var mebibytes = broken.Max(entry => (double?)entry["limit"]?["memory_mb"] ?? 256);
        return new(TimeSpan.FromSeconds(seconds), (long)(mebibytes * (1 << 20)));
    }

    private static ExpectCase CaseOf(JsonObject entry) => new(
        (string)entry["id"]!,
        (string)entry["result"]! switch
        {
            "reads-as-valid" => CaseResult.ReadsAsValid,
            "error-on-access" => CaseResult.ErrorOnAccess,
            "refuses" => CaseResult.Refuses,
            var word => throw new InvalidDataException($"Unknown word in the expect block: result '{word}'."),
        },
        entry.ContainsKey("lenient"),
        entry.ContainsKey("volume"),
        [.. (entry["paths"] as JsonArray ?? []).Select(Guide.Str)],
        (string?)entry["mistake"],
        (bool?)entry["proven"] ?? false,
        entry.ContainsKey("boot"),
        (string?)entry["may_refuse"]);
}

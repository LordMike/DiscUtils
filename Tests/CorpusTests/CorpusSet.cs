using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace CorpusTests;

/// <summary>
/// The fixtures of one format on this machine: a folder with the manifests, and the listings and images beside them or in a second folder.
/// </summary>
public sealed class CorpusSet
{
    /// <summary>The root of a Test-Fixtures dataset, the same variable as LibraryTests' <c>Dataset.RootVariable</c>.</summary>
    private const string DatasetVariable = "DISCUTILS_DATASET";

    private const string ManifestSuffix = ".manifest.json";

    private readonly Lazy<(List<string> Fixtures, List<(string, string)> Missing, List<string> Unfinished)> _fixtures;

    internal CorpusSet(string format, string manifestFolder, string? imagesFolder = null, IReadOnlyCollection<string>? only = null)
    {
        Format = format;
        ManifestFolder = manifestFolder;
        ImagesFolder = imagesFolder ?? manifestFolder;
        _fixtures = new(() => FindFixtures(only ?? []));
    }

    /// <summary>The name of the format.</summary>
    public string Format { get; }

    /// <summary>Holds &lt;fixture&gt;.manifest.json.</summary>
    public string ManifestFolder { get; }

    /// <summary>Holds the listings and images that are not beside the manifests.</summary>
    public string ImagesFolder { get; }

    /// <summary>The fixtures with all their files, in ordinal order, narrowed by <c>DISCUTILS_CORPUS_ONLY</c>.</summary>
    public IReadOnlyList<string> Fixtures => _fixtures.Value.Fixtures;

    /// <summary>The files that a manifest names and that are not there.</summary>
    public IReadOnlyList<(string Fixture, string File)> Missing => _fixtures.Value.Missing;

    /// <summary>The fixtures whose manifest has no <c>expect</c> block yet, which the schema allows. There is nothing to judge them by.</summary>
    public IReadOnlyList<string> Unfinished => _fixtures.Value.Unfinished;

    /// <summary>Whether <c>DISCUTILS_CORPUS_ONLY</c> narrows the fixtures.</summary>
    public static bool IsNarrowed => Only().Length != 0;

    /// <summary>The variable that names the folder of a format's set.</summary>
    internal static string Variable(string format) => "DISCUTILS_CORPUS_" + format.ToUpperInvariant();

    /// <summary>The set of a format ("squashfs"), or null when none is configured (its tests are then skipped).</summary>
    public static CorpusSet? Locate(string format) => Folder(format) is { } folder
        ? new(format, folder, Setting(Variable(format) + "_IMAGES"), Only())
        : null;

    /// <summary>Why the tests of a format are skipped, or null when it has a set.</summary>
    public static string? SkipReason(string format) => Folder(format) is null
        ? $"No {format} fixtures: set {Variable(format)}, DISCUTILS_CORPUS or {DatasetVariable} (see \"Corpus sets\" in BUILD.md)."
        : null;

    /// <summary>Reads the manifest of a fixture.</summary>
    public Fixture Load(string fixture) => new(this, fixture, Manifest(fixture));

    /// <summary>The name of a fixture's files, which two rows can share.</summary>
    internal static string ManifestNameOf(string fixture) =>
        fixture.EndsWith(Fixture.Intercepted, StringComparison.Ordinal) ? fixture[..^Fixture.Intercepted.Length] : fixture;

    private JsonObject Manifest(string fixture) =>
        JsonNode.Parse(File.ReadAllBytes(Path.Combine(ManifestFolder, ManifestNameOf(fixture) + ManifestSuffix)))!.AsObject();

    /// <summary>Opens a listing or an image: the file itself, or its published form &lt;file&gt;.zst.</summary>
    public Stream OpenFile(string file)
    {
        var path = Find(file) ?? throw new FileNotFoundException($"{file} is neither in {ManifestFolder} nor in {ImagesFolder}.", file);
        return path.EndsWith(".zst", StringComparison.Ordinal)
            ? new SeekableZstdStream(path)
            : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    private static string? Folder(string format)
    {
        // A folder that is named for the format is taken as it is, so that a mistake in it fails instead of skipping.
        if (Setting(Variable(format)) is { } folder)
        {
            return folder;
        }

        if (Setting("DISCUTILS_CORPUS") is { } corpus && Path.Combine(corpus, format) is var child && Directory.Exists(child))
        {
            return child;
        }

        return Setting(DatasetVariable) is { } root && Path.Combine(root, "images", format) is var images
            && Directory.Exists(images) && Directory.EnumerateFiles(images, "*" + ManifestSuffix).Any()
                ? images
                : null;
    }

    private static string? Setting(string variable) => Environment.GetEnvironmentVariable(variable) is { Length: > 0 } value ? value : null;

    private static string[] Only() =>
        (Setting("DISCUTILS_CORPUS_ONLY") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private string? Find(string file) =>
        new[] { ManifestFolder, ImagesFolder }
            .SelectMany(folder => new[] { Path.Combine(folder, file), Path.Combine(folder, file + ".zst") })
            .FirstOrDefault(File.Exists);

    private (List<string> Fixtures, List<(string Fixture, string File)> Missing, List<string> Unfinished) FindFixtures(IReadOnlyCollection<string> only)
    {
        var names = Directory.EnumerateFiles(ManifestFolder, "*" + ManifestSuffix)
            .Select(path => Path.GetFileName(path)[..^ManifestSuffix.Length])
            .Where(name => only.Count == 0 || only.Any(o => ManifestNameOf(o) == name))
            .Order(StringComparer.Ordinal);
        var fixtures = new List<string>();
        var missing = new List<(string, string)>();
        var unfinished = new List<string>();
        foreach (var name in names)
        {
            if (!Manifest(name).ContainsKey("expect"))
            {
                unfinished.Add(name);
                continue;
            }

            var fixture = Load(name);
            var absent = fixture.Images.Select(image => image.File).Prepend(fixture.ListingFile).Where(file => Find(file) is null).ToList();
            missing.AddRange(absent.Select(file => (name, file)));
            if (absent.Count == 0)
            {
                // Two checks of the same cases: see FullPaths.cs.
                string[] rows = fixture.Images.Any(image => image.Link is not null) ? [name, name + Fixture.Intercepted] : [name];
                fixtures.AddRange(rows.Where(row => only.Count == 0 || only.Contains(name) || only.Contains(row)));
            }
        }

        return (fixtures, missing, unfinished);
    }
}

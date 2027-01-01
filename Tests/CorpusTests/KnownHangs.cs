using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CorpusTests;

/// <summary>An object at which the reader never ends, or ends the whole process.</summary>
/// <param name="Path">The path of the object, or "volume" where the disk cannot even be opened.</param>
/// <param name="Kind">hang or crash.</param>
/// <param name="Reason">What the reader does.</param>
public sealed record KnownHang(string Path, string Kind, string Reason)
{
    /// <summary>The entry as the reason of a skipped row.</summary>
    public override string ToString() => $"DiscUtils {(Kind == "hang" ? "hangs" : "crashes")} on {(Path == Observation.VolumePath ? "the volume itself" : Path)}: {Reason}";
}

/// <summary>
/// The list of known hangs in a format's test project: disk, path as JSON, hang or crash, and the reason. A test cannot end a thread that
/// hangs, and nothing outlives a stack overflow, so the tests do not touch these objects. The rest of the disk is read and compared.
/// </summary>
internal sealed class KnownHangs
{
    internal const string FileName = "known-hangs.tsv";

    /// <summary>With the value <c>run</c> the listed objects are read all the same, to see whether a change of DiscUtils helps.</summary>
    internal const string Variable = "DISCUTILS_CORPUS_KNOWN_HANGS";

    private readonly ILookup<string, KnownHang> _listed;

    private KnownHangs(IEnumerable<(string Fixture, KnownHang Hang)> listed) => _listed = listed.ToLookup(l => l.Fixture, l => l.Hang, StringComparer.Ordinal);

    /// <summary>Whether the listed objects are read all the same.</summary>
    public static bool AreRun => Environment.GetEnvironmentVariable(Variable) == "run";

    /// <summary>The fixtures that the list names.</summary>
    public IEnumerable<string> Fixtures => _listed.Select(g => g.Key);

    /// <summary>The list beside the other lists of a format. A missing file is an empty one.</summary>
    public static KnownHangs Load(string? file) => new((File.Exists(file) ? File.ReadLines(file) : [])
        .Where(line => line.Length > 0 && line[0] != '#')
        .Select(line => line.Split('\t') is [var fixture, var path, var kind and ("hang" or "crash"), { Length: > 0 } reason]
            ? (fixture, new KnownHang(HalfSurrogates.FromJson<string>(path), kind, reason))
            : throw new InvalidDataException($"{file}: '{line}' is not a disk, a path as JSON, hang or crash, and a reason, with tabs between them.")));

    /// <summary>The entries of a fixture.</summary>
    public IReadOnlyList<KnownHang> Of(string fixture) => [.. _listed[fixture]];
}

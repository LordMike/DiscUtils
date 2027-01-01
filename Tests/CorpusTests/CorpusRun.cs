using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CorpusTests;

/// <summary>
/// What the rows of a test class share: the list of known failures, and the results, of which the report and the list are written at the end when asked. No row
/// depends on another one.
/// </summary>
/// <typeparam name="TFormat">The format.</typeparam>
/// <typeparam name="TResult">What came of a row.</typeparam>
public abstract class CorpusRun<TFormat, TResult> : IDisposable
    where TFormat : ICorpusFormat, new()
{
    private readonly FileStream? _lock;
    private readonly string? _file;
    private readonly string _listName;

    private protected CorpusRun(string listName)
    {
        _listName = listName;
        _file = ListFile(listName);
        _lock = WritesLists ? Baseline.LockForWriting(_file) : null;
    }

    /// <summary>Whether the known failures are written from this run, and not compared with it.</summary>
    internal static bool WritesLists => Environment.GetEnvironmentVariable("DISCUTILS_CORPUS_BASELINE") == "write";

    private protected List<TResult> Results { get; } = [];

    /// <summary>The path of a list in the test project of the format, or null when the tests do not run below the repository.</summary>
    internal static string? ListFile(string name) => Baseline.FileOf(typeof(TFormat).Assembly) is { } file ? Path.Combine(Path.GetDirectoryName(file)!, name) : null;

    internal void Add(TResult result) => Results.Add(result);

    /// <summary>Writes the report and the known failures.</summary>
    public void Dispose()
    {
        using var locked = _lock;
        if (Results.Count == 0)
        {
            return;
        }

        if (CorpusReport.FolderOf(new TFormat().Name) is { } folder)
        {
            Report(folder);
            WriteList(Path.Combine(folder, _listName));
        }

        if (WritesLists)
        {
            WriteList(_file!);
        }
    }

    private protected abstract void Report(string folder);

    private protected abstract void WriteList(string file);

    /// <summary>The fixtures whose lines stay when they have no result. A narrowed run says nothing about the others; a full one drops those that are gone.</summary>
    private protected static IReadOnlySet<string> Kept(IEnumerable<string> listed) =>
        (CorpusSet.IsNarrowed ? listed : CorpusTest<TFormat>.Set.Fixtures).ToHashSet(StringComparer.Ordinal);
}

/// <summary>The run of <see cref="ReadingTest{TFormat}" />.</summary>
/// <typeparam name="TFormat">The format.</typeparam>
public sealed class ReadingRun<TFormat>() : CorpusRun<TFormat, (FixtureResult Result, TimeSpan Took, long MostAllocated)>(Baseline.FileName)
    where TFormat : ICorpusFormat, new()
{
    internal Baseline Known { get; } = Baseline.Load(ListFile(Baseline.FileName));

    private protected override void Report(string folder) => CorpusReport.Write(folder, new TFormat(), Results, Known);

    private protected override void WriteList(string file) => Known.With(Results.Select(r => r.Result), Kept(Known.Fixtures)).Write(file);
}

/// <summary>The run of a test whose known failures are by paths or values.</summary>
/// <typeparam name="TFormat">The format.</typeparam>
public abstract class PathRun<TFormat> : CorpusRun<TFormat, (string Fixture, PathResult Result)>
    where TFormat : ICorpusFormat, new()
{
    private readonly string _report;

    private protected PathRun(string listName, string report) : base(listName)
    {
        _report = report;
        Known = ListFile(listName) is { } file ? PathBaseline.Load(file) : PathBaseline.Empty(listName);
    }

    internal PathBaseline Known { get; }

    private protected override void Report(string folder) => CorpusReport.Write(folder, _report, Results);

    private protected override void WriteList(string file) => Known.With(Results, Kept(Known.Fixtures)).Write(file);
}

/// <summary>The run of <see cref="OtherOrdersTest{TFormat}" />.</summary>
/// <typeparam name="TFormat">The format.</typeparam>
public sealed class OtherOrdersRun<TFormat>() : PathRun<TFormat>(PathBaseline.OrdersFile, "orders.tsv")
    where TFormat : ICorpusFormat, new();

/// <summary>The run of <see cref="SpaceTest{TFormat}" />.</summary>
/// <typeparam name="TFormat">The format.</typeparam>
public sealed class SpaceRun<TFormat>() : PathRun<TFormat>(PathBaseline.SpaceFile, "space.tsv")
    where TFormat : ICorpusFormat, new();

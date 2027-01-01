using System;
using System.Collections.Generic;
using System.Linq;

namespace CorpusTests;

/// <summary>
/// The last column of a list of known failures, for people: what the reader does wrong there. A list need not have it, and no test depends on it. A
/// written list keeps the reason of a row that is the same as before. One that fails in another way keeps it too, marked with what the row said
/// before, as it needs a new one.
/// </summary>
internal sealed class KnownReasons
{
    /// <summary>The place of a row: the fixture, and the case or the path.</summary>
    private const int Place = 2;

    private readonly Dictionary<string, string> _byRow = new(StringComparer.Ordinal);

    private readonly Dictionary<string, (string Before, string Reason)> _byPlace = new(StringComparer.Ordinal);

    /// <summary>Takes the reason of a row, if it has one.</summary>
    public void Take(string[] columns, int count)
    {
        if (columns.Length > count && columns[count].Length > 0)
        {
            _byRow[string.Join('\t', columns.Take(count))] = columns[count];
            _byPlace[string.Join('\t', columns.Take(Place))] = (string.Join(' ', columns.Take(count).Skip(Place)), columns[count]);
        }
    }

    /// <summary>A row that changed before and was not reviewed keeps the mark of then.</summary>
    private static string Marked(string before, string reason) => reason.Contains(" [before: ", StringComparison.Ordinal) ? reason : $"{reason} [before: {before}]";

    /// <summary>The header and the rows, with the reasons where there are any.</summary>
    public string Text(string header, IEnumerable<string> rows)
    {
        var lines = rows.Select(row => _byRow.TryGetValue(row, out var reason) ? $"{row}\t{reason}"
            : _byPlace.TryGetValue(string.Join('\t', row.Split('\t').Take(Place)), out var old) ? $"{row}\t{Marked(old.Before, old.Reason)}"
            : row).ToList();
        var title = lines.Exists(line => line.Count(c => c == '\t') > header.Count(c => c == '\t')) ? header + "\treason" : header;
        return string.Join('\n', lines.Prepend(title)) + "\n";
    }
}

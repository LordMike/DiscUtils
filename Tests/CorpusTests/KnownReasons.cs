using System;
using System.Collections.Generic;
using System.Linq;

namespace CorpusTests;

/// <summary>
/// The last column of a list of known failures, for people: what the reader does wrong there. A list need not have it, and no test depends on it. A
/// written list keeps the reason of a row that is the same as before. One that fails in another way needs a new one.
/// </summary>
internal sealed class KnownReasons
{
    private readonly Dictionary<string, string> _byRow = new(StringComparer.Ordinal);

    /// <summary>Takes the reason of a row, if it has one.</summary>
    public void Take(string[] columns, int count)
    {
        if (columns.Length > count && columns[count].Length > 0)
        {
            _byRow[string.Join('\t', columns.Take(count))] = columns[count];
        }
    }

    /// <summary>The header and the rows, with the reasons where there are any.</summary>
    public string Text(string header, IEnumerable<string> rows)
    {
        var lines = rows.Select(row => _byRow.TryGetValue(row, out var reason) ? $"{row}\t{reason}" : row).ToList();
        var title = lines.Exists(line => line.Count(c => c == '\t') > header.Count(c => c == '\t')) ? header + "\treason" : header;
        return string.Join('\n', lines.Prepend(title)) + "\n";
    }
}

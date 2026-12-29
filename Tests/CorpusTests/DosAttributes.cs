using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace CorpusTests;

/// <summary>The attributes of FAT and exFAT in the words of the listing.</summary>
public static class DosAttributes
{
    // In the order of the listing.
    private static readonly (FileAttributes Flag, string Name)[] Names =
    [
        (FileAttributes.ReadOnly, "ro"),
        (FileAttributes.Hidden, "hidden"),
        (FileAttributes.System, "sys"),
        ((FileAttributes)8, "volume"),    // the label on FAT, reserved on exFAT; .NET has no name for it
        (FileAttributes.Directory, "dir"),
        (FileAttributes.Archive, "arch"),
    ];

    /// <summary>The names of those that are set.</summary>
    public static JsonArray Of(FileAttributes attributes) => [.. Names.Where(a => attributes.HasFlag(a.Flag)).Select(a => JsonValue.Create(a.Name))];
}

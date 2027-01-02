using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace CorpusTests;

/// <summary>What the listings that Windows made have in common, in the form in which it is compared.</summary>
public static class WindowsFields
{
    /// <summary>The tag of a symbolic link.</summary>
    public const uint SymbolicLink = 0xA000000C;

    /// <summary>The length of a time of the listing, such as 2026-12-30T00:05:09.3015772Z.</summary>
    private const int SevenDigits = 28;

    /// <summary>The four times of an object.</summary>
    public static readonly string[] TimeFields = ["mtime", "atime", "ctime", "btime"];

    // By their bits, in the order of these. The set's own words.
    private static readonly (uint Bit, string Word)[] Attributes =
    [
        (0x1, "readonly"), (0x2, "hidden"), (0x4, "system"), (0x10, "directory"), (0x20, "archive"), (0x40, "device"), (0x80, "normal"),
        (0x100, "temporary"), (0x200, "sparse_file"), (0x400, "reparse_point"), (0x800, "compressed"), (0x1000, "offline"),
        (0x2000, "not_content_indexed"), (0x4000, "encrypted"), (0x8000, "integrity_stream"), (0x10000, "virtual"), (0x20000, "no_scrub_data"),
        (0x40000, "ea"), (0x80000, "pinned"), (0x100000, "unpinned"), (0x400000, "recall_on_data_access"),
    ];

    private static readonly Dictionary<uint, string> Tags = new()
    {
        [0xA0000003] = "mount_point",
        [SymbolicLink] = "symlink",
        [0x80000017] = "wof",
        [0x80000013] = "dedup",
        [0x8000001B] = "app_exec_link",
        [0xA000001D] = "lx_symlink",
        [0x80000023] = "af_unix",
    };

    /// <summary>The set's word for the tag of a reparse point.</summary>
    public static string TagOf(uint tag) => Tags.GetValueOrDefault(tag) ?? string.Create(CultureInfo.InvariantCulture, $"unknown_0x{tag:x8}");

    /// <summary>A time with the digits of the other formats: the listing writes it to the 100 ns of Windows.</summary>
    public static JsonNode? Padded(JsonNode? time) =>
        time is JsonValue value && value.TryGetValue(out string? text) && text is { Length: SevenDigits } && text[^1] == 'Z' ? text[..^1] + "00Z" : time;

    /// <summary>The attributes as the set's words.</summary>
    public static JsonArray WordsOf(uint attributes)
    {
        var words = Attributes.Where(attribute => (attributes & attribute.Bit) != 0).Select(attribute => (JsonNode)attribute.Word).ToList();
        var unknown = Attributes.Aggregate(attributes, (left, attribute) => left & ~attribute.Bit);
        if (unknown != 0)
        {
            words.Add(string.Create(CultureInfo.InvariantCulture, $"0x{unknown:x}"));
        }

        return new([.. words.DefaultIfEmpty("normal")]);
    }

    /// <summary>A security descriptor by its parts. They can lie in any order, and with room between them.</summary>
    public static string PartsOf(ReadOnlySpan<byte> descriptor)
    {
        var parts = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"control {BinaryPrimitives.ReadUInt16LittleEndian(descriptor[2..]):x4}"));
        foreach (var (name, place) in new[] { ("owner", 4), ("group", 8), ("sacl", 12), ("dacl", 16) })
        {
            var at = BinaryPrimitives.ReadInt32LittleEndian(descriptor[place..]);
            if (at != 0)
            {
                // The second byte of an SID counts its numbers, and the second word of a list is its size.
                var part = descriptor[at..];
                var size = name is "owner" or "group" ? 8 + 4 * part[1] : BinaryPrimitives.ReadUInt16LittleEndian(part[2..]);
                parts.Append(CultureInfo.InvariantCulture, $" {name} {Convert.ToHexStringLower(part[..size])}");
            }
        }

        return parts.ToString();
    }

    /// <summary>The SHA-256 of what lies outside the holes, as the guide hashes a content. A hole has to read as zeros.</summary>
    public static string WithoutHoles(Stream content, List<(long Offset, long Length)> holes)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 16];
        var at = 0L;
        int read;
        while ((read = content.Read(buffer)) > 0)
        {
            for (var i = 0; i < read; i++, at++)
            {
                var place = at;
                if (!holes.Exists(hole => place >= hole.Offset && place < hole.Offset + hole.Length))
                {
                    hash.AppendData(buffer, i, 1);
                }
                else if (buffer[i] != 0)
                {
                    return $"not zero in a hole at {at}";
                }
            }
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}

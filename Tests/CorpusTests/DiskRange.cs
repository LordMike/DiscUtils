using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace CorpusTests;

/// <summary>A part of a virtual disk that is read as one: a range of the listing, or a piece of a large one of zeros.</summary>
/// <param name="At">Where it begins.</param>
/// <param name="Length">Its length.</param>
/// <param name="Hash">The SHA-256 of its bytes. Null: every read of a sector there has to fail.</param>
internal sealed record DiskRange(long At, long Length, string? Hash)
{
    /// <summary>A range of zeros that is larger is read at its two ends, and at some places between them.</summary>
    private const long WholeZeros = OtherOrders.WholeLimit;

    private const int Piece = 1 << 20;

    private const int PiecesBetween = 14;

    /// <summary>Where the content of this range is in the reader's answer: its path, as if it were a file.</summary>
    public string Path => Guide.PathOfRange(At, Length);

    /// <summary>Whether a listing is that of a virtual disk.</summary>
    public static bool IsDisk(JsonObject first) => first.ContainsKey("disk");

    /// <summary>What to read of a line of the listing.</summary>
    public static IEnumerable<DiskRange> Of(JsonObject line)
    {
        var (at, length) = ((long)line["range"]![0]!, (long)line["range"]![1]!);
        if (line["errors"] is JsonObject { Count: > 0 })
        {
            return [new(at, length, null)];
        }

        if ((string?)line["sha256"] is { } hash)
        {
            return [new(at, length, hash)];
        }

        // The places between are in the middle of equal parts, at a whole piece of the disk.
        var part = length / PiecesBetween;
        return length <= WholeZeros ? [new(at, length, Guide.HashOfZeros(length))]
            : Enumerable.Range(0, PiecesBetween).Select(i => (at + part * i + part / 2) / Piece * Piece)
                .Where(place => place >= at + Piece && place + Piece <= at + length - Piece)
                .Prepend(at).Append(at + length - Piece).Distinct()
                .Select(place => new DiskRange(place, Piece, Guide.HashOfZeros(Piece)));
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CorpusTests;

/// <summary>
/// The check() of the fixture sets' docs/using-the-sets.md, function for function.
/// A path is a string, a line of a listing a JsonObject. No line that comes in is changed: a changed line is a new object.
/// </summary>
public static class Guide
{
    public sealed record Wrong(IReadOnlyList<string> Cases, string Path, string? Field, string What);

    /// <summary>Lenient: the cases the reader was held to the lenient answer for.</summary>
    public sealed record Checked(IReadOnlyList<Wrong> Wrong, IReadOnlySet<string> Lenient)
    {
        /// <summary>The block with the right answer that the reader was held to: it has several where a case has `also`.</summary>
        public JsonObject? Answer { get; init; }
    }

    private static readonly string[] Operations = ["lstat", "open", "read", "seek", "readdir", "readlink", "getxattr", "listxattr"];

    /// <summary>The guide's check(). mine is null when the reader refused the volume.</summary>
    public static Checked Check(JsonObject expect, IReadOnlyList<JsonObject> listing, IReadOnlyList<JsonObject>? mine, bool strict = false)
    {
        if (listing.Concat(mine ?? []).Any(line => line.ContainsKey("range")))
        {
            return CheckDisk(expect, listing, mine, strict);
        }

        var entries = Objects(expect["cases"]);
        if (mine is null && Str(expect["open"]) != "refuses" && entries.Any(e => e.ContainsKey("may_refuse")))
        {
            return new([], new HashSet<string>()) { Answer = expect };
        }

        var best = CheckOne(expect, listing, mine, strict) with { Answer = expect };
        foreach (var e in entries)
        {
            if (best.Wrong.Count == 0 || mine is null)
            {
                break;
            }

            var block = best.Answer!;    // the answers of one case do not add up
            foreach (var changes in AnswersOf(e))
            {
                var other = WithAnswer(block, changes);
                var said = CheckOne(other, listing, mine, strict);
                if (said.Wrong.Count < best.Wrong.Count)
                {
                    best = said with { Answer = other };
                }
            }
        }

        return best;
    }

    /// <summary>
    /// The guide's check_disk(), for a VHD or VHDX, whose listing has ranges. mine: {"disk": {"bytes", "sector_size"}}, then {"range", "sha256"}, or
    /// "errors" for `sha256`. The fields are this port's own: that of the disk, or range, content, errors and missing.
    /// </summary>
    public static Checked CheckDisk(JsonObject expect, IReadOnlyList<JsonObject> listing, IReadOnlyList<JsonObject>? mine, bool strict = false)
    {
        const string disk = "disk";
        var entries = Objects(expect["cases"]);
        var ids = entries.Select(Id).ToList();
        var refuses = Str(expect["open"]) == "refuses";
        var refused = entries.Where(e => Result(e) == "refuses").ToList();
        var none = new HashSet<string>();
        Checked Said(IReadOnlyList<Wrong> wrong, IReadOnlySet<string>? lenient = null) => new(wrong, lenient ?? none) { Answer = expect };
        if (mine is null)
        {
            return Said(refuses || entries.Any(e => e.ContainsKey("may_refuse")) ? [] : [new(ids, disk, null, "refused, and has to open")]);
        }

        if (refuses && (strict || !refused.All(e => e.ContainsKey("lenient"))))
        {
            return Said([new(ids, disk, null, "opened, and has to be refused")]);
        }

        var best = CompareDisk(ids, listing, mine);
        var lenient = refuses ? refused.Select(Id).ToHashSet(StringComparer.Ordinal) : new HashSet<string>(StringComparer.Ordinal);

        // A case can name other ranges that a lenient reader gives. The guide's check_disk() does not look at them.
        foreach (var (id, other) in LenientDisks(expect, listing))
        {
            if (best.Count > 0 && CompareDisk(ids, other, mine) is var said && said.Count < best.Count)
            {
                best = said;
                lenient.Add(id);
            }
        }

        return Said(best, lenient);
    }

    /// <summary>For each case whose `lenient` has a value for the volume's `ranges`, the listing with those in the place of the lines that they cover.</summary>
    internal static IEnumerable<(string Case, List<JsonObject> Listing)> LenientDisks(JsonObject expect, IReadOnlyList<JsonObject> listing)
    {
        static (long At, long End) Of(JsonObject line) => (Number(line["range"]![0]!), Number(line["range"]![0]!) + Number(line["range"]![1]!));
        foreach (var entry in Objects(expect["cases"]))
        {
            foreach (var change in (entry["lenient"] as JsonArray ?? []).Select(c => c!.AsObject()).Where(c => (string?)c["field"] == "ranges"))
            {
                var others = Objects(change["value"]).ToList();
                var covered = listing.Skip(1).Where(line => others.Any(other => Of(other).At < Of(line).End && Of(line).At < Of(other).End)).ToList();
                if (others.Sum(other => Of(other).End - Of(other).At) != covered.Sum(line => Of(line).End - Of(line).At))
                {
                    throw new InvalidDataException($"{Id(entry)}: the lenient ranges do not cover whole lines of the listing.");
                }

                yield return (Id(entry), [listing[0], .. listing.Skip(1).Except(covered).Concat(others).OrderBy(line => Of(line).At)]);
            }
        }
    }

    private static List<Wrong> CompareDisk(List<string> ids, IReadOnlyList<JsonObject> listing, IReadOnlyList<JsonObject> mine)
    {
        const string disk = "disk";
        var given = listing[0][disk]!.DeepClone().AsObject();
        given.TryAdd("parent_chain", new JsonArray());    // a listing without it says that the disk has no parent
        var wrong = mine[0][disk]!.AsObject().Where(p => given.ContainsKey(p.Key) && !JsonNode.DeepEquals(given[p.Key], p.Value))
            .Select(p => new Wrong(ids, disk, p.Key, $"{p.Key} is {Repr(p.Value)}, not {Repr(given[p.Key])}")).ToList();
        static (long At, long Length) RangeOf(JsonObject line) => (Number(line["range"]![0]!), Number(line["range"]![1]!));
        static bool FailsAt(JsonObject line) => line["errors"] is JsonObject { Count: > 0 };
        var bytes = given["bytes"] is { } known ? Number(known) : 0;
        foreach (var got in mine.Skip(1))
        {
            var (at, length) = RangeOf(got);    // a whole range of the listing, or a part of one that has no data
            var line = listing.Skip(1).FirstOrDefault(x => RangeOf(x) is var (start, size) && start <= at && at + length <= start + size);
            if (at + length <= bytes && !listing.Skip(1).Any(x => RangeOf(x) is var (start, size) && start < at + length && at < start + size))
            {
                continue;    // bytes of the disk that no line has are not compared
            }

            var path = PathOfRange(at, length);
            if (line is null || line.ContainsKey("sha256") && RangeOf(line) != (at, length))
            {
                wrong.Add(new(ids, path, "range", "no range of the listing"));
            }
            else if (FailsAt(line) != FailsAt(got))
            {
                wrong.Add(new(ids, path, "errors", FailsAt(got) ? "an error, and has to be its data" : "no error, and has to be one"));
            }
            else if (!FailsAt(line) && Str(got["sha256"]) != (line["sha256"] is { } hash ? Str(hash) : HashOfZeros(length)))
            {
                wrong.Add(new(ids, path, "content", "other data"));
            }
        }

        var read = mine.Skip(1).Select(x => RangeOf(x).At).ToHashSet();
        wrong.AddRange(listing.Skip(1).Select(RangeOf).Where(x => !read.Any(at => x.At <= at && at < x.At + x.Length))
            .Select(x => new Wrong(ids, PathOfRange(x.At, x.Length), "missing", "not read")));
        return wrong;
    }

    /// <summary>A range as the Python writes it.</summary>
    internal static string PathOfRange(long at, long length) => string.Create(CultureInfo.InvariantCulture, $"[{at}, {length}]");

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<long, string> ZeroHashes = new();

    /// <summary>The SHA-256 of so many zeros.</summary>
    internal static string HashOfZeros(long length) => ZeroHashes.GetOrAdd(length, static bytes =>
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var zeros = new byte[1 << 16];
        for (var left = bytes; left > 0; left -= zeros.Length)
        {
            digest.AppendData(zeros, 0, (int)Math.Min(left, zeros.Length));
        }

        return Convert.ToHexStringLower(digest.GetHashAndReset());
    });

    /// <summary>The answers of an entry's `also`, each a list of changes.</summary>
    public static IEnumerable<JsonArray> AnswersOf(JsonObject entry) => (entry["also"] as JsonArray ?? []).Select(changes => changes!.AsArray());

    /// <summary>The lists of all changes that the block knows: `right`, and `lenient` and `also` of each entry.</summary>
    public static IEnumerable<JsonArray> ChangesOf(JsonObject expect) =>
        new[] { expect["right"] }.Concat(Objects(expect["cases"]).SelectMany(e => AnswersOf(e).Prepend(e["lenient"]))).OfType<JsonArray>();

    /// <summary>The block with one answer of `also` in place of what it says of the same fields.</summary>
    internal static JsonObject WithAnswer(JsonObject expect, JsonArray changes)
    {
        static (string, long?, string) KeyOf(JsonObject x) => (PathOf(x), x["nth"] is { } n ? Number(n) : null, Str(x["field"]));

        var given = Objects(changes);
        var fields = given.Where(x => x.ContainsKey("field")).Select(KeyOf).ToHashSet();
        var gone = given.Where(x => x.ContainsKey("absent")).Select(PathOf).ToHashSet(StringComparer.Ordinal);
        var right = Objects(expect["right"]).Where(x => !gone.Contains(PathOf(x)) && (!x.ContainsKey("field") || !fields.Contains(KeyOf(x))))
            .Concat(given).Select(x => x.DeepClone()).ToArray();
        var block = expect.DeepClone().AsObject();
        block["right"] = new JsonArray(right);
        return block;
    }

    /// <summary>The same for one answer: the block as it stands.</summary>
    private static Checked CheckOne(JsonObject expect, IReadOnlyList<JsonObject> listing, IReadOnlyList<JsonObject>? mine, bool strict)
    {
        listing = [.. listing.Where(line => !Fixture.IsBootLine(line))];    // boot entries are no objects, and are not compared
        mine = mine is null ? null : [.. mine.Where(line => !Fixture.IsBootLine(line))];
        var entries = Objects(expect["cases"]);
        var refused = entries.Where(e => Result(e) == "refuses").ToList();
        var opened = !strict && refused.Count != 0 && refused.All(e => e.ContainsKey("lenient"));    // a lenient reader opens what has to be refused
        var everyone = entries.Select(Id).ToList();
        var onlyFaults = entries.Count != 0 && entries.All(e => Result(e) != "reads-as-valid" && !e.ContainsKey("boot"));
        var word = Str(expect["open"]);
        var none = new HashSet<string>();
        if (word == "refuses" && mine is not null && !opened)
        {
            return new([new(everyone, "volume", null, "opened, and has to be refused")], none);
        }

        if (mine is null)
        {
            return new(word == "refuses" || onlyFaults ? [] : [new(everyone, "volume", null, "refused, and has to open")], none);
        }

        var mild = opened ? refused : [];    // the entries for which this reader is held to the lenient answer
        if (!strict)
        {
            var listed = HeldTo(expect, listing, entries, mild).Listing;
            mild = [.. mild, .. entries.Where(e => e.ContainsKey("lenient") && Result(e) == "error-on-access" && !Reports(e, listed, mine, entries))];
        }

        var (held, fixedValues, faults, forced) = HeldTo(expect, listing, entries, mild);
        if (!onlyFaults)
        {
            faults = [];    // a folder above may fail instead: nothing sound is hidden by that
        }

        var hard = entries.Where(e => !In(mild, e)).ToList();
        var rightBy = ByPath(held);
        var wrong = new List<Wrong>();
        var mineBy = AnyName(expect, rightBy, ByPath(mine));
        var spared = Objects(expect["right"]).Concat(mild.SelectMany(e => Objects(e["lenient"])))    // the reader may leave these out
            .Where(x => x.ContainsKey("optional")).Select(PathOf).Where(p => !mineBy.ContainsKey(p)).ToList();
        foreach (var (path, right, got) in ToCompare(hard, forced, StillFailing(mild), rightBy, mineBy))
        {
            if (got.Count == 0 && spared.Any(p => Covers(p, path)))
            {
                continue;
            }

            if (right.Count == 0 && word != "ok" && !opened)
            {
                continue;    // only the objects of `right` are known
            }

            var ways = new List<List<(string? Field, string What)>>();
            foreach (var pairs in Pairings(right, got))
            {
                ways.Add([]);
                foreach (var (r, g) in pairs)
                {
                    // {**fixed.get((path, None), {}), **fixed.get((path, place(r)), {})}
                    var said = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
                    foreach (var key in new (string, long?)[] { (path, null), (path, Place(r)) })
                    {
                        if (fixedValues.TryGetValue(key, out var values))
                        {
                            foreach (var (f, v) in values)
                            {
                                said[f] = v;
                            }
                        }
                    }

                    foreach (var (field, what) in Differences(hard, path, r, g, said))
                    {
                        if ((field is not null && said.ContainsKey(field) || !LeftOut(expect, path, field, r))
                            && !(field == "errors" && Above(path, got, faults)))
                        {
                            ways[^1].Add((field, field is not null || right.Count == 0 || got.Count == 0 ? what : $"there {got.Count} times, and has to be {right.Count}"));
                        }
                    }
                }

                if (ways[^1].Count == 0)
                {
                    break;
                }
            }

            // min(ways, key=len): the first of the shortest
            var best = ways[0];
            foreach (var way in ways)
            {
                if (way.Count < best.Count)
                {
                    best = way;
                }
            }

            foreach (var (field, what) in best.Distinct())
            {
                wrong.Add(new(Owners(entries, path), path, field, what));
            }
        }

        return new(wrong, mild.Select(Id).ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>
    /// What the reader has to give when it is lenient for the entries `mild` and strict for the others: the listing, the values that the
    /// block gave it, the paths where a strict reader reports a fault, and those of them where the listing has no error.
    /// </summary>
    private static (List<JsonObject> Listing, Dictionary<(string, long?), Dictionary<string, JsonNode?>> Fixed, HashSet<string> Faults, HashSet<string> Forced)
        HeldTo(JsonObject expect, IReadOnlyList<JsonObject> listing, List<JsonObject> entries, List<JsonObject> mild)
    {
        var word = Str(expect["open"]);
        if (mild.Any(e => Result(e) == "refuses"))    // opened: what Linux lists counts, where it opens the volume too
        {
            word = expect.ContainsKey("linux") ? Str(expect["linux"]) : "refuses";    // the word alone is replaced, not a copy of the block
        }

        listing = Corrected(word, expect, listing);
        var hard = entries.Where(e => Result(e) == "error-on-access" && !In(mild, e)).ToList();
        var split = hard.Where(e => e.ContainsKey("lenient")).ToList();
        var changes = mild.SelectMany(e => Objects(e["lenient"])).ToList();
        changes.AddRange(split.SelectMany(OfVolume).Select(f => new JsonObject { ["path"] = "volume", ["field"] = f, ["value"] = null }));
        var faults = new HashSet<string>(hard.SelectMany(e => FaultsOf(e, listing, entries)), StringComparer.Ordinal);
        var said = new HashSet<string>(split.SelectMany(e => FaultsOf(e, listing, entries)), StringComparer.Ordinal);
        var applied = Applied(changes, listing);
        var first = applied[0];
        var lines = applied.GetRange(1, applied.Count - 1);
        var forced = new HashSet<string>(lines.Where(line => said.Contains(PathOf(line)) && !Fails(line)).Select(PathOf), StringComparer.Ordinal);
        var still = StillFailing(mild);
        var given = new HashSet<(string, string?)>();
        foreach (var x in changes)
        {
            // x.get("line") or [x.get("field")]
            var path = PathOf(x);
            if (x["line"] is JsonObject { Count: > 0 } line)
            {
                foreach (var (f, _) in line)
                {
                    given.Add((path, f));
                }
            }
            else
            {
                given.Add((path, x["field"] is { } f ? Str(f) : null));
            }
        }

        if (still.Count != 0)    // else no line hangs on an error
        {
            lines = lines.Select(line =>
            {
                var path = PathOf(line);
                var hung = HangsOn(still.GetValueOrDefault(path));
                var gone = line.Select(p => p.Key).Where(f => hung.Contains(f) && !given.Contains((path, f))).ToList();
                return gone.Count == 0 ? line : With(line, gone.Select(f => (f, (JsonNode?)null)));
            }).ToList();
        }

        lines = lines.Select(line => forced.Contains(PathOf(line))
            ? With(line, [("errors", new JsonObject { ["read"] = "a fault" }), ("content", null)])
            : line).ToList();
        return ([first, .. lines], ValuesOf(Objects(expect["right"]).Concat(changes)), faults, forced);
    }

    /// <summary>{path: its errors} of the objects that `lenient` gives an error: they fail for a lenient reader too.</summary>
    private static Dictionary<string, JsonNode?> StillFailing(IEnumerable<JsonObject> entries)
    {
        var errors = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        foreach (var x in entries.SelectMany(e => Objects(e["lenient"])))
        {
            var line = x["line"] as JsonObject;
            if (x["field"] is { } field && Str(field) == "errors" || line is not null && line.ContainsKey("errors"))
            {
                errors[PathOf(x)] = x.ContainsKey("field") ? x["value"] : line!["errors"];
            }
        }

        return errors.Where(p => Failed(p.Value).Count != 0).ToDictionary(StringComparer.Ordinal);
    }

    /// <summary>The fields that an object with these errors does not have.</summary>
    private static HashSet<string> HangsOn(JsonNode? errors)
    {
        var fields = new HashSet<string>(StringComparer.Ordinal);
        foreach (var operation in Failed(errors))
        {
            fields.UnionWith(operation.Contains("xattr", StringComparison.Ordinal) ? ["xattrs"] : ["content", "target"]);
        }

        return fields;
    }

    /// <summary>Where a strict reader gives an error for an entry: what fails in the listing at its paths, without what another entry is closer to; else the path itself.</summary>
    private static HashSet<string> FaultsOf(JsonObject entry, IReadOnlyList<JsonObject> listing, List<JsonObject> entries)
    {
        if (entry.ContainsKey("boot"))
        {
            return [];    // a fault of the boot catalog, at no object
        }

        static int Near(JsonObject e, string path) => Paths(e).Where(p => Covers(p, path)).Select(p => p.Length).DefaultIfEmpty(0).Max();

        var rest = entries.Where(e => !ReferenceEquals(e, entry) && Result(e) == "error-on-access").ToList();
        var bad = listing.Skip(1).Where(Fails).Select(PathOf).ToList();
        bad = bad.Where(p => Near(entry, p) >= rest.Select(e => Near(e, p)).DefaultIfEmpty(0).Max()).ToList();
        var found = new HashSet<string>(StringComparer.Ordinal);
        var named = entry.ContainsKey("paths");
        foreach (var path in named ? Paths(entry) : ["/"])
        {
            if (path != "volume")
            {
                var below = bad.Where(p => Covers(path, p)).ToList();
                if (below.Count != 0)
                {
                    found.UnionWith(below);
                }
                else if (named)
                {
                    found.Add(path);
                }
            }
        }

        return found;
    }

    /// <summary>The fields of the volume that only a lenient reader gives, for an entry with the path `volume`.</summary>
    private static List<string> OfVolume(JsonObject entry) =>
        Paths(entry).Contains("volume")
            ? Objects(entry["lenient"]).Where(x => PathOf(x) == "volume").Select(x => Str(x["field"])).ToList()
            : [];

    /// <summary>
    /// Whether the reader reports the entry's fault: at one of the objects, or for a folder above. For fields of the volume: it gives none of them.
    /// Where a lenient reader has the same errors: it gives no value that only the lenient answer has.
    /// </summary>
    private static bool Reports(JsonObject entry, IReadOnlyList<JsonObject> listing, IReadOnlyList<JsonObject> mine, List<JsonObject> entries)
    {
        var faults = FaultsOf(entry, listing, entries);
        var fields = OfVolume(entry);
        if (fields.Count != 0 && faults.Count == 0)
        {
            var volume = ByPath([mine[0]])["volume"][0];
            return fields.All(f => volume[f] is null);
        }

        var still = StillFailing([entry]);
        if (faults.Count != 0 && faults.All(still.ContainsKey))
        {
            var right = ByPath(listing);
            var got = ByPath(mine);
            var only = new List<(string Path, string Field)>();
            foreach (var x in Objects(entry["lenient"]))
            {
                // x.get("line", {x.get("field"): x.get("value")}).items()
                IEnumerable<KeyValuePair<string, JsonNode?>> values = x["line"] is JsonObject line ? line
                    : x["field"] is { } name ? new KeyValuePair<string, JsonNode?>[] { new(Str(name), x["value"]) }    // not a JsonObject: the value has a parent
                    : Array.Empty<KeyValuePair<string, JsonNode?>>();
                only.AddRange(values.Where(p => p.Key != "errors" && p.Value is not null).Select(p => (PathOf(x), p.Key)));
            }

            return !only.Any(o => got.GetValueOrDefault(o.Path, []).Any(g => g[o.Field] is { } value
                && !right.GetValueOrDefault(o.Path, []).Any(r => r[o.Field] is { } known && Same(known, value, o.Field == "content"))));
        }

        faults.ExceptWith(still.Keys);
        return mine.Skip(1).Any(line => faults.Contains(PathOf(line)) && Fails(line)
            || !still.ContainsKey(PathOf(line)) && Above(PathOf(line), [line], faults));
    }

    /// <summary>Whether the reader could not list this folder, and the damaged part is below it.</summary>
    private static bool Above(string path, IReadOnlyList<JsonObject> lines, HashSet<string> faults) =>
        lines.Any(Shut) && faults.Any(p => path != p && Covers(path, p));

    /// <summary>Whether `not_compared` has this field: everywhere, or for this object.</summary>
    private static bool LeftOut(JsonObject expect, string path, string? field, JsonObject? line)
    {
        if (expect["not_compared"] is not JsonArray rows)
        {
            return false;
        }

        var kind = line?["type"];
        foreach (var x in rows)
        {
            if (x is not JsonObject row)
            {
                if (field is not null && x is not null && Str(x) == field)
                {
                    return true;
                }

                continue;
            }

            if (field is not null && Str(row["field"]) == field && (!row.ContainsKey("type") || Eq(row["type"], kind)))
            {
                var at = row["path"] is { } a ? Str(a) : null;
                bool meant;
                if (at is null)
                {
                    meant = path != "volume";
                }
                else if (Truthy(row["below"]))
                {
                    meant = path != "volume" && path != at && Covers(at, path);
                }
                else
                {
                    meant = path == at && (row.ContainsKey("nth") ? Number(row["nth"]) : Place(line)) == Place(line);
                }

                if (meant)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// The reader's objects, those with the field `name` in `not_compared` under the listing's path, whatever name the reader has in that folder.
    /// Several in one folder are paired so that the fewest differences are left. A row with `below` is about all names below its folder.
    /// </summary>
    private static Dictionary<string, List<JsonObject>> AnyName(JsonObject expect, Dictionary<string, List<JsonObject>> listing, Dictionary<string, List<JsonObject>> mine)
    {
        var rows = (expect["not_compared"] as JsonArray ?? []).OfType<JsonObject>().Where(x => Str(x["field"]) == "name").ToList();
        foreach (var x in rows.Where(x => Truthy(x["below"])).OrderBy(x => PathOf(x).Length))
        {
            mine = AnyTree(expect, PathOf(x), listing, mine);
        }

        var unnamed = rows.Where(x => !Truthy(x["below"])).Select(PathOf).ToHashSet(StringComparer.Ordinal);
        static string FolderOf(string path) => path.LastIndexOf('/') is var at and >= 0 ? path[..at] : path;
        foreach (var folder in unnamed.Select(FolderOf).Distinct().Order(CodePointOrder.Instance).OrderBy(f => f.Length).ToList())
        {
            var paths = unnamed.Where(p => FolderOf(p) == folder && listing.ContainsKey(p) && !mine.ContainsKey(p)).Order(CodePointOrder.Instance).ToList();
            var others = mine.Keys.Where(p => p is not ("volume" or "/") && FolderOf(p) == folder && !listing.ContainsKey(p)).Cast<string?>().ToList();
            while (others.Count < paths.Count)
            {
                others.Add(null);
            }

            if (paths.Count != 0)
            {
                var current = mine;
                bool Apart((string Path, string? Other) p) =>
                    p.Other is null || Kind(listing[p.Path][0]) is { } want && Kind(current[p.Other][0]) is { } got && want != got;
                int Far(List<(string Path, string? Other)> pairs) =>
                    pairs.Sum(p => Apart(p) ? 99 : Differences([], p.Path, listing[p.Path][0], current[p.Other!][0], []).Count());

                var ways = (others.Count <= 6 ? Permutations(others, paths.Count) : [others])
                    .Select(way => paths.Zip(way, (p, o) => (Path: p, Other: o)).ToList());
                var renames = new List<(string Old, string New)>();
                var best = ways.MinBy(Far)!;    // MinBy takes the first of equals, as min() does
                var isShort = best.Any(Apart);    // then one that failed without a type stands in for nothing
                foreach (var (p, o) in best)
                {
                    if (!Apart((p, o)) && !(isShort && Kind(listing[p][0]) is not null && Kind(current[o!][0]) is null))
                    {
                        renames.Add((o!, p));
                    }
                }

                var renamed = new Dictionary<string, List<JsonObject>>(StringComparer.Ordinal);
                foreach (var (path, lines) in current)
                {
                    var name = path;
                    foreach (var (o, n) in renames)
                    {
                        if (Covers(o, path))
                        {
                            name = n + path[o.Length..];
                            break;
                        }
                    }

                    renamed[name] = lines;
                }

                mine = renamed;
            }
        }

        return mine;
    }

    /// <summary>
    /// The reader's objects, those below the folder `top` under the listing's paths: the same tree, whatever the names. In each folder an object is
    /// paired by its name, else with one that has the same tree below it, else with an equal one, else with the one that differs least, always of
    /// the same type. One without a type, because it failed, is paired last, and only when there are enough of them for all that is left: it
    /// stands in for nothing.
    /// </summary>
    private static Dictionary<string, List<JsonObject>> AnyTree(JsonObject expect, string top, Dictionary<string, List<JsonObject>> listing, Dictionary<string, List<JsonObject>> mine)
    {
        Dictionary<string, JsonObject> Below(Dictionary<string, List<JsonObject>> side) =>
            side.Where(p => p.Key != "volume" && p.Key != top && Covers(top, p.Key)).ToDictionary(p => p.Key, p => p.Value[0], StringComparer.Ordinal);

        var want = Below(listing);
        var got = Below(mine);
        var known = want.Values.Concat(got.Values).ToList();
        var saidByAll = new HashSet<string>(StringComparer.Ordinal);
        if (known.Count != 0)
        {
            saidByAll.UnionWith(known[0].Select(p => p.Key));
            foreach (var line in known)
            {
                saidByAll.RemoveWhere(k => !line.ContainsKey(k));
            }

            saidByAll.ExceptWith(["path", "nth", "errors"]);
        }

        var keys = saidByAll.Order(CodePointOrder.Instance)
            .Where(k => known.All(line => IsStringOrInt(line[k])) && !want.Any(p => LeftOut(expect, p.Key, k, p.Value)))
            .ToList();

        static string Parent(string p) => p.LastIndexOf('/') is var at and > 0 ? p[..at] : "/";
        static string Name(string p) => p[(p.LastIndexOf('/') + 1)..];

        // ({path: digest of the object}, {path: digest of it and all below}, {folder: the paths in it})
        (Dictionary<string, string> Own, Dictionary<string, string> Tree, Dictionary<string, List<string>> Inside) Digests(Dictionary<string, JsonObject> side)
        {
            var own = side.ToDictionary(p => p.Key, p => Text(keys.Select(k => p.Value[k])), StringComparer.Ordinal);
            var tree = new Dictionary<string, string>(StringComparer.Ordinal);
            var inside = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var p in side.Keys.OrderByDescending(p => p.Count(c => c == '/')).ThenBy(p => p, CodePointOrder.Instance))
            {
                var children = inside.GetValueOrDefault(p, []).Select(c => tree[c]).Order(StringComparer.Ordinal);
                tree[p] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{own[p].Length}:{own[p]}{string.Join(',', children)}")));
                if (!inside.TryGetValue(Parent(p), out var list))
                {
                    inside[Parent(p)] = list = [];
                }

                list.Add(p);
            }

            return (own, tree, inside);
        }

        var (wantOwn, wantTree, wantIn) = Digests(want);
        var (gotOwn, gotTree, gotIn) = Digests(got);
        var result = mine.Where(p => !got.ContainsKey(p.Key)).ToDictionary(StringComparer.Ordinal);
        var todo = new Stack<(string Want, string Got)>();
        todo.Push((top, top));
        (Dictionary<string, string>? Want, Dictionary<string, string>? Got, bool IsLast)[] rounds = [(wantTree, gotTree, false), (wantOwn, gotOwn, false), (null, null, false), (null, null, true)];
        while (todo.Count != 0)
        {
            var (folder, other) = todo.Pop();
            var left = new Dictionary<string, string>(StringComparer.Ordinal);    // name: path. Only removed from, so the order stays
            foreach (var p in wantIn.GetValueOrDefault(folder, []).Order(CodePointOrder.Instance))
            {
                left[Name(p)] = p;
            }

            var right = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var p in gotIn.GetValueOrDefault(other, []).Order(CodePointOrder.Instance))
            {
                right[Name(p)] = p;
            }

            var pairs = new List<(string Want, string Got)>();
            foreach (var name in left.Keys.Where(right.ContainsKey).Order(CodePointOrder.Instance).ToList())
            {
                pairs.Add((left[name], right[name]));
                left.Remove(name);
                right.Remove(name);
            }

            foreach (var (wantKey, gotKey, isLast) in rounds)
            {
                // by type and digest; "" for all in the last round
                var alike = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                foreach (var q in right.Values)
                {
                    var kind = Kind(got[q]);
                    if (!isLast && kind is null)
                    {
                        continue;
                    }

                    var key = isLast ? "" : $"{kind} {gotKey?[q]}";
                    if (!alike.TryGetValue(key, out var list))
                    {
                        alike[key] = list = [];
                    }

                    list.Add(q);
                }

                if (isLast && right.Values.Count(q => Kind(got[q]) is null) < left.Values.Count(p => Kind(want[p]) is not null))
                {
                    break;
                }

                foreach (var (name, p) in left.ToList())
                {
                    int Far(string q) => Differences([], p, want[p], got[q], []).Count(d => !LeftOut(expect, p, d.Field, want[p]));

                    string? best = null;
                    var least = 0;
                    var kind = Kind(want[p]);
                    var candidates = isLast ? alike.GetValueOrDefault("", []) : kind is null ? [] : alike.GetValueOrDefault($"{kind} {wantKey?[p]}", []);
                    foreach (var q in candidates.Take(200))    // of so many equal ones the first is as good
                    {
                        if (isLast && kind is not null && Kind(got[q]) is not null)
                        {
                            continue;
                        }

                        var n = Far(q);
                        if (best is null || n < least)
                        {
                            (best, least) = (q, n);
                        }

                        if (n == 0)
                        {
                            break;
                        }
                    }

                    if (best is not null && !(least != 0 && ReferenceEquals(wantKey, wantTree)))
                    {
                        candidates.Remove(best);
                        left.Remove(name);
                        right.Remove(Name(best));
                        pairs.Add((p, best));
                    }
                }
            }

            pairs.AddRange(right.Select(p => (folder.TrimEnd('/') + "/" + p.Key, p.Value)));
            foreach (var (p, q) in pairs)
            {
                result[p] = mine[q];
            }

            foreach (var pair in pairs)
            {
                todo.Push(pair);
            }
        }

        var seen = new HashSet<List<JsonObject>>(result.Values, ReferenceEqualityComparer.Instance);
        foreach (var (p, lines) in mine)    // what is in a folder that the reader does not list
        {
            if (!seen.Contains(lines))
            {
                result[p] = lines;
            }
        }

        return result;
    }

    /// <summary>Which of its path's lines this is, from 1.</summary>
    private static long Place(JsonObject? line) => line is not null && line.ContainsKey("nth") ? Number(line["nth"]) : 1;

    /// <summary>Which line an object of `right` is about. Null: each of its path.</summary>
    private static long? About(JsonObject x) =>
        x.TryGetPropertyValue("nth", out var nth) ? nth is null ? null : Number(nth) : x.ContainsKey("line") ? 1 : null;

    /// <summary>{(path, which line): {field: value}} of what these objects of `right` or `lenient` say. `null` in a `line` says nothing, as in the listing.</summary>
    private static Dictionary<(string, long?), Dictionary<string, JsonNode?>> ValuesOf(IEnumerable<JsonObject> changes)
    {
        var values = new Dictionary<(string, long?), Dictionary<string, JsonNode?>>();
        foreach (var x in changes)
        {
            var key = (PathOf(x), About(x));
            if (!values.TryGetValue(key, out var said))
            {
                values[key] = said = new(StringComparer.Ordinal);
            }

            if (x.ContainsKey("field"))
            {
                said[Str(x["field"])] = x["value"];
            }
            else if (x["line"] is JsonObject line)
            {
                foreach (var (f, v) in line)
                {
                    if (v is not null)
                    {
                        said[f] = v;
                    }
                }
            }
        }

        return values;
    }

    /// <summary>The listing with the corrections of `right`. Nothing is listed of a volume that has to be refused, or that only Linux refuses.</summary>
    public static List<JsonObject> Corrected(JsonObject expect, IReadOnlyList<JsonObject> listing) => Corrected(Str(expect["open"]), expect, listing);

    // word stands for expect["open"], which HeldTo replaces
    private static List<JsonObject> Corrected(string word, JsonObject expect, IReadOnlyList<JsonObject> listing)
    {
        if (word != "ok")
        {
            listing = [new JsonObject { ["volume"] = new JsonObject() }];
        }

        return Applied(Objects(expect["right"]), listing);
    }

    /// <summary>The listing with these changes.</summary>
    private static List<JsonObject> Applied(IEnumerable<JsonObject> changes, IReadOnlyList<JsonObject> listing)
    {
        var first = listing[0];
        var lines = listing.Skip(1).ToList();
        var paths = lines.Select(PathOf).ToList();    // beside lines, so that a change does not read every path again
        var seen = new Dictionary<string, long>(StringComparer.Ordinal);
        for (var n = 0; n < lines.Count; n++)
        {
            var path = paths[n];
            seen[path] = lines[n].ContainsKey("nth") ? Number(lines[n]["nth"]) : seen.GetValueOrDefault(path) + 1;
            if (seen[path] > 1)
            {
                lines[n] = With(lines[n], [("nth", JsonValue.Create(seen[path]))]);
            }
        }

        foreach (var x in changes)
        {
            var path = PathOf(x);
            var about = About(x);
            var meant = new List<int>();
            for (var n = 0; n < paths.Count; n++)
            {
                if (paths[n] == path && (about is null || about == Place(lines[n])))
                {
                    meant.Add(n);
                }
            }

            if (x.ContainsKey("line"))
            {
                var given = ((JsonObject)x["line"]!).Select(p => (p.Key, p.Value?.DeepClone()));
                if (meant.Count != 0)    // it is there, listed or by another line of the list
                {
                    lines[meant[0]] = With(lines[meant[0]], given);
                }
                else
                {
                    var made = new JsonObject { ["path"] = x["path"]!.DeepClone() };
                    if (about > 1)
                    {
                        made["nth"] = about;
                    }

                    lines.Add(With(made, given));
                    paths.Add(path);
                }
            }
            else if (x.ContainsKey("optional"))
            {
                continue;    // it stays in the listing; Check() knows that it may be missing
            }
            else if (x.ContainsKey("absent"))
            {
                Remove(meant);
            }
            else if (path == "volume")
            {
                var key = Truthy(first["disk"]) ? "disk" : "volume";
                first = With(first, [(key, With((JsonObject)first[key]!, [(Str(x["field"]), x["value"]?.DeepClone())]))]);
            }
            else
            {
                foreach (var n in meant)
                {
                    var field = Str(x["field"]);
                    lines[n] = With(lines[n], [(field, x["value"]?.DeepClone())]);
                    if (field == "path")
                    {
                        paths[n] = PathOf(lines[n]);
                    }
                }
            }
        }

        return [first, .. lines];

        void Remove(List<int> indexes)
        {
            for (var i = indexes.Count - 1; i >= 0; i--)
            {
                lines.RemoveAt(indexes[i]);
                paths.RemoveAt(indexes[i]);
            }
        }
    }

    /// <summary>{path: its lines}. The first line is the volume.</summary>
    private static Dictionary<string, List<JsonObject>> ByPath(IReadOnlyList<JsonObject> lines)
    {
        var first = lines[0];
        var volume = Truthy(first["volume"]) ? (JsonObject)first["volume"]! : Truthy(first["disk"]) ? (JsonObject)first["disk"]! : first;
        var objects = new Dictionary<string, List<JsonObject>>(StringComparer.Ordinal) { ["volume"] = [volume] };
        foreach (var line in lines.Skip(1))
        {
            var path = PathOf(line);
            if (!objects.TryGetValue(path, out var list))
            {
                objects[path] = list = [];
            }

            list.Add(line);
        }

        return objects;
    }

    /// <summary>Whether `other` is `path` or below it.</summary>
    internal static bool Covers(string path, string other) =>
        path == "/" || other == path || other.Length > path.Length && other[path.Length] == '/' && other.StartsWith(path, StringComparison.Ordinal);

    /// <summary>The ids of the cases to name: the entries with the longest path that covers this one, else those of the whole volume.</summary>
    public static IReadOnlyList<string> Owners(JsonArray cases, string path) => Owners(Objects(cases), path);

    private static List<string> Owners(List<JsonObject> entries, string path)
    {
        var longest = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var e in entries)
        {
            longest[Id(e)] = Paths(e).Where(p => Covers(p, path)).Select(p => p.Length).DefaultIfEmpty(0).Max();
        }

        var most = longest.Values.DefaultIfEmpty(0).Max();
        return most != 0 ? longest.Where(p => p.Value == most).Select(p => p.Key).ToList() : entries.Where(e => e.ContainsKey("volume")).Select(Id).ToList();
    }

    private static bool IsLimit(string operation, JsonNode? error) =>
        operation.Contains("xattr", StringComparison.Ordinal) && Text(error) is "E2BIG" or "ERANGE";

    /// <summary>The operations that gave an error for the object. `getxattr:user.a` names the attribute.</summary>
    private static List<string> Failed(JsonNode? errors)
    {
        var failed = new List<string>();
        if (errors is JsonObject map)
        {
            foreach (var (key, error) in map)
            {
                var operation = key.Split(':')[0];

                // Of an access list that the driver lists, ENOTSUP says that it does not know the form of the value.
                var isUnsupported = Text(error) is "ENOTSUP" or "EOPNOTSUPP" && !key.StartsWith("getxattr:system.posix_acl_", StringComparison.Ordinal);
                if (Operations.Contains(operation) && !isUnsupported && !IsLimit(operation, error))
                {
                    failed.Add(operation);
                }
            }
        }

        return failed;
    }

    /// <summary>Whether the object gives an error.</summary>
    internal static bool Fails(JsonObject line) =>
        Failed(line["errors"]).Count != 0
        || line.TryGetPropertyValue("lvm:lv_active", out var active) && active is null && line["content"] is null
            && !Truthy(line["lvm:lv_skip_activation"])
            && line["lvm:lv_role"] is JsonArray roles && roles.Any(r => Text(r) == "public");

    /// <summary>The type of an object, null where the line does not know it.</summary>
    private static string? Kind(JsonObject line) => Failed(line["errors"]).Contains("lstat") || !Truthy(line["type"]) ? null : Text(line["type"]);

    /// <summary>Whether a folder could not be opened or listed. One of which only an attribute failed still has to show its content.</summary>
    internal static bool Shut(JsonObject line) => Failed(line["errors"]).Any(o => !o.Contains("xattr", StringComparison.Ordinal));

    /// <summary>Whether Linux did not say that the object can be read: it met a limit of its system call, or did not read the content.</summary>
    internal static (bool Limit, bool Unread) MayFail(JsonObject line)
    {
        var limit = line["errors"] is JsonObject errors && errors.Any(p => IsLimit(p.Key, p.Value));
        return (limit, Text(line["type"]) is "file" or "blockdev" && line.TryGetPropertyValue("content", out var content) && content is null);
    }

    /// <summary>Whether a right reader gives an error for the object: Linux did, or an entry says so where Linux met a limit or did not read.</summary>
    private static bool HasToFail(IReadOnlyList<JsonObject> entries, string path, JsonObject line)
    {
        if (Fails(line))
        {
            return true;
        }

        var (limit, unread) = MayFail(line);
        return (limit || unread) && IsNamed(entries, path);
    }

    private static bool IsNamed(IReadOnlyList<JsonObject> entries, string path) =>
        entries.Any(e => Result(e) == "error-on-access" && Paths(e).Any(p => Covers(p, path)));

    /// <summary>
    /// Each (path, the listing's lines, the reader's lines), without what is below a folder that gives an error. An object that is not in the listing
    /// is left out only where Linux could not list the folder: then nobody knows. still: where `lenient` has the error, and says what is there.
    /// </summary>
    private static IEnumerable<(string Path, List<JsonObject> Right, List<JsonObject> Got)> ToCompare(
        List<JsonObject> entries, HashSet<string> forced, Dictionary<string, JsonNode?> still,
        Dictionary<string, List<JsonObject>> listing, Dictionary<string, List<JsonObject>> mine)
    {
        var unknown = listing.Where(p => !forced.Contains(p.Key) && !still.ContainsKey(p.Key) && p.Value.Any(Shut)).Select(p => p.Key).ToList();
        var closed = listing.Where(p => !still.ContainsKey(p.Key) && p.Value.Any(Shut)).Select(p => p.Key).ToList();
        closed.AddRange(mine.Where(p => p.Value.Any(Shut)                                                  // the reader's own error, which is a difference
            && !listing.GetValueOrDefault(p.Key, []).Any(line => HasToFail(entries, p.Key, line))).Select(p => p.Key));
        foreach (var path in listing.Keys.Union(mine.Keys, StringComparer.Ordinal).Order(CodePointOrder.Instance))
        {
            var right = listing.GetValueOrDefault(path, []);
            var got = mine.GetValueOrDefault(path, []);
            if (right.Count != 0 && got.Count != 0 || !(right.Count != 0 ? closed : unknown).Any(folder => path != folder && Covers(folder, path)))
            {
                yield return (path, right, got);
            }
        }
    }

    /// <summary>The ways to pair the lines of one path, those in order first; null where one side has no more. Of more than six lines only that way.</summary>
    private static IEnumerable<IEnumerable<(JsonObject?, JsonObject?)>> Pairings(List<JsonObject> right, List<JsonObject> got)
    {
        var most = Math.Max(right.Count, got.Count);
        List<JsonObject?> Padded(List<JsonObject> lines) => [.. lines, .. Enumerable.Repeat<JsonObject?>(null, most - lines.Count)];
        var r = Padded(right);
        var g = Padded(got);
        return (most <= 6 ? Permutations(r, most) : [r]).Select(way => way.Zip(g));
    }

    // itertools.permutations: by position, in the order of the positions
    private static IEnumerable<List<T>> Permutations<T>(List<T> items, int length)
    {
        var used = new bool[items.Count];
        var way = new List<T>(length);
        return Next();

        IEnumerable<List<T>> Next()
        {
            if (way.Count == length)
            {
                yield return [.. way];
                yield break;
            }

            for (var i = 0; i < items.Count; i++)
            {
                if (used[i])
                {
                    continue;
                }

                used[i] = true;
                way.Add(items[i]);
                foreach (var one in Next())
                {
                    yield return one;
                }

                way.RemoveAt(way.Count - 1);
                used[i] = false;
            }
        }
    }

    /// <summary>Each (field, what) of two lines. The field is null where there is only one of them. said: the values that `right` gives the line.</summary>
    private static IEnumerable<(string? Field, string What)> Differences(
        IReadOnlyList<JsonObject> entries, string path, JsonObject? r, JsonObject? g, Dictionary<string, JsonNode?> said)
    {
        if (r is null || g is null)
        {
            yield return (null, r is not null ? "there 0 times, and has to be" : "there, and has not to be");
            yield break;
        }

        var must = HasToFail(entries, path, r);
        var unread = MayFail(r).Unread;
        if (Fails(g) != must && (must || !unread))
        {
            yield return ("errors", must ? "no error, and has to give one" : "an error, and has to be read");
        }

        if (r["name_raw"] is { } name && !g.ContainsKey("name_raw") && Hex(PathOf(g)[(PathOf(g).LastIndexOf('/') + 1)..]) != Str(name))
        {
            yield return ("name", $"the name is given as text alone, and has the bytes {Repr(name)}");
        }

        foreach (var (field, right) in r)    // the Python takes these in no fixed order
        {
            if (field is "errors" or "path" or "nth" or "content_prefix" || !g.TryGetPropertyValue(field, out var got))
            {
                continue;
            }

            if (said.TryGetValue(field, out var value) && value is null)
            {
                if (got is not null)
                {
                    yield return (field, $"{field} is {Repr(got)}, and the disk has none");
                }

                continue;
            }

            if (right is null || got is null && Fails(g))
            {
                continue;    // Linux did not say it, or the reader's error is the difference
            }

            if (field == "type" && r["errors"] is JsonObject errors && errors.ContainsKey("lstat"))
            {
                continue;    // `other`: Linux could not say what it is
            }

            // Not valid UTF-8: the bytes count, and the text is for display.
            if (r[field + Observation.Raw] is { } raw && TextOf(right) is { } text && text.Contains('\ufffd') && TextOf(got) is { } given)
            {
                var mine = g[field + Observation.Raw] is { } own ? Str(own) : Hex(given);
                if (mine != Str(raw))
                {
                    yield return (field, $"{field} has the bytes {Repr(mine)}, and has to have {Repr(raw)}");
                }

                continue;
            }

            if (!Same(right, got, field == "content"))
            {
                yield return (field, $"{field} is {Repr(got)}, and has to be {Repr(right)}");
            }
        }
    }

    private static string? TextOf(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    // The bytes that the text is of when nothing else is said. The Python has escapes for single bytes here, which no .NET decoder makes.
    private static string Hex(string text) => Convert.ToHexStringLower(Encoding.UTF8.GetBytes(text));

    /// <summary>
    /// The guide's equal(): `null` in the listing is not compared. part: the reader may leave keys out (`holes` and `ranges` of the content).
    /// A reader's content may have `by_holes`, a list of {holes, sha256}: the hash made with the holes of the answer it is compared with.
    /// </summary>
    internal static bool Same(JsonNode? right, JsonNode? got, bool part = false)
    {
        if (right is JsonObject r && got is JsonObject g)
        {
            if (part && g["by_holes"] is JsonArray hashes)
            {
                g = ForHoles(r["holes"], g, hashes);
            }

            return (part || r.Count == g.Count && r.All(p => g.ContainsKey(p.Key)))
                && r.All(p => !g.TryGetPropertyValue(p.Key, out var v) || Same(p.Value, v));
        }

        return right is null || Eq(right, got);
    }

    private static JsonObject ForHoles(JsonNode? holes, JsonObject content, JsonArray hashes)
    {
        foreach (var one in hashes.OfType<JsonObject>())
        {
            if (Eq(one["holes"] ?? new JsonArray(), holes ?? new JsonArray()))
            {
                return With(content, [("sha256", one["sha256"]?.DeepClone())]);
            }
        }

        return content;
    }

    /// <summary>Python's == on JSON values: numbers by their exact value, and true is 1.</summary>
    private static bool Eq(JsonNode? a, JsonNode? b)
    {
        switch (a, b)
        {
            case (null, null):
                return true;
            case (null, _) or (_, null):
                return false;
            case (JsonObject x, JsonObject y):
                return x.Count == y.Count && x.All(p => y.TryGetPropertyValue(p.Key, out var v) && Eq(p.Value, v));
            case (JsonArray x, JsonArray y):
                return x.Count == y.Count && x.Zip(y).All(p => Eq(p.First, p.Second));
            case (JsonValue x, JsonValue y):
                var (s, t) = (x.GetValueKind(), y.GetValueKind());
                if (s == JsonValueKind.String || t == JsonValueKind.String)
                {
                    return s == t && Str(x) == Str(y);
                }

                return SameNumber(NumberText(x), NumberText(y));
            default:
                return false;
        }
    }

    private static string NumberText(JsonValue value) => value.GetValueKind() switch
    {
        JsonValueKind.True => "1",
        JsonValueKind.False => "0",
        _ => value.ToJsonString(),
    };

    private static bool SameNumber(string a, string b)
    {
        if (a == b)
        {
            return true;
        }

        var (realA, realB) = (IsReal(a), IsReal(b));
        if (!realA && !realB)
        {
            return BigInteger.Parse(a, CultureInfo.InvariantCulture) == BigInteger.Parse(b, CultureInfo.InvariantCulture);
        }

        if (realA && realB)
        {
            return double.Parse(a, CultureInfo.InvariantCulture) == double.Parse(b, CultureInfo.InvariantCulture);
        }

        var real = double.Parse(realA ? a : b, CultureInfo.InvariantCulture);
        return double.IsInteger(real) && new BigInteger(real) == BigInteger.Parse(realA ? b : a, CultureInfo.InvariantCulture);

        static bool IsReal(string s) => s.AsSpan().IndexOfAny('.', 'e', 'E') >= 0;
    }

    // isinstance(value, (str, int))
    private static bool IsStringOrInt(JsonNode? node) => node is JsonValue value
        && (value.GetValueKind() != JsonValueKind.Number || value.ToJsonString().AsSpan().IndexOfAny('.', 'e', 'E') < 0);

    // Stands for json.dumps of a list: equal texts exactly where the values are written alike
    private static string Text(IEnumerable<JsonNode?> values) =>
        string.Concat(values.Select(v => v!.GetValueKind() == JsonValueKind.String ? $"s{Str(v).Length}:{Str(v)}" : $"v{v.ToJsonString()};"));

    private static string? Text(JsonNode? node) => node is JsonValue v && v.GetValueKind() == JsonValueKind.String ? Str(v) : null;

    /// <summary>
    /// A string value. A name may hold half of a surrogate pair, written as \udc00, which Python takes and System.Text.Json does not.
    /// </summary>
    public static string Str(JsonNode? node)
    {
        var value = node!.AsValue();
        try
        {
            return value.GetValue<string>();
        }
        catch (InvalidOperationException) when (value.TryGetValue<JsonElement>(out var element) && element.ValueKind == JsonValueKind.String)
        {
            return Unescape(element.GetRawText());
        }
    }

    private static string Unescape(string raw)
    {
        var text = new StringBuilder(raw.Length);
        for (var i = 1; i < raw.Length - 1; i++)
        {
            if (raw[i] != '\\')
            {
                text.Append(raw[i]);
                continue;
            }

            switch (raw[++i])
            {
                case 'b': text.Append('\b'); break;
                case 'f': text.Append('\f'); break;
                case 'n': text.Append('\n'); break;
                case 'r': text.Append('\r'); break;
                case 't': text.Append('\t'); break;
                case 'u':
                    text.Append((char)ushort.Parse(raw.AsSpan(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                    i += 4;
                    break;
                default: text.Append(raw[i]); break;
            }
        }

        return text.ToString();
    }

    // !r:.80, near enough to Python's repr to read the same
    private static string Repr(JsonNode? node)
    {
        var text = new StringBuilder();
        Write(node);
        return text.Length > 80 ? text.ToString(0, 80) : text.ToString();

        void Write(JsonNode? n)
        {
            if (text.Length > 80)
            {
                return;
            }

            switch (n)
            {
                case null:
                    text.Append("None");
                    break;
                case JsonObject o:
                    text.Append('{');
                    var at = text.Length;
                    foreach (var (key, v) in o)
                    {
                        text.Append(text.Length > at ? ", " : "").Append('\'').Append(key).Append("': ");
                        Write(v);
                    }

                    text.Append('}');
                    break;
                case JsonArray a:
                    text.Append('[');
                    for (var i = 0; i < a.Count && text.Length <= 80; i++)
                    {
                        text.Append(i > 0 ? ", " : "");
                        Write(a[i]);
                    }

                    text.Append(']');
                    break;
                default:
                    var kind = n.GetValueKind();
                    if (kind == JsonValueKind.String)
                    {
                        var s = Str(n);
                        var quote = s.Contains('\'') && !s.Contains('"') ? '"' : '\'';
                        text.Append(quote);
                        foreach (var c in s)
                        {
                            _ = c == quote || c == '\\' ? text.Append('\\').Append(c)
                                : c < ' ' || c == '\x7f' ? text.Append(CultureInfo.InvariantCulture, $"\\x{(int)c:x2}")
                                : text.Append(c);
                        }

                        text.Append(quote);
                    }
                    else
                    {
                        text.Append(kind == JsonValueKind.True ? "True" : kind == JsonValueKind.False ? "False" : n.ToJsonString());
                    }

                    break;
            }
        }
    }

    // Python's truth of a value
    private static bool Truthy(JsonNode? node) => node switch
    {
        null => false,
        JsonObject o => o.Count != 0,
        JsonArray a => a.Count != 0,
        _ => node.GetValueKind() switch
        {
            JsonValueKind.False => false,
            JsonValueKind.String => Str(node).Length != 0,
            JsonValueKind.Number => !SameNumber(node.ToJsonString(), "0"),
            _ => true,
        },
    };

    private static long Number(JsonNode? node) => long.Parse(node!.ToJsonString(), CultureInfo.InvariantCulture);

    // {**line, field: value, ...}. The values given must not have a parent yet.
    private static JsonObject With(JsonObject line, IEnumerable<(string Field, JsonNode? Value)> values)
    {
        var copy = (JsonObject)line.DeepClone();
        foreach (var (field, value) in values)
        {
            copy[field] = value;
        }

        return copy;
    }

    // `e not in mild`: by value
    private static bool In(List<JsonObject> entries, JsonObject entry) => entries.Any(e => ReferenceEquals(e, entry) || Eq(e, entry));

    private static List<JsonObject> Objects(JsonNode? array) => array is JsonArray a ? a.Select(x => (JsonObject)x!).ToList() : [];

    private static string Id(JsonObject entry) => Str(entry["id"]);

    private static string Result(JsonObject entry) => Str(entry["result"]);

    private static string PathOf(JsonObject line) => Str(line["path"]);

    private static IEnumerable<string> Paths(JsonObject entry) => entry["paths"] is JsonArray paths ? paths.Select(Str) : [];

    // Python sorts strings by code point, which is not the UTF-16 order above U+D7FF
    private sealed class CodePointOrder : IComparer<string>
    {
        public static readonly CodePointOrder Instance = new();

        public int Compare(string? x, string? y)
        {
            var n = Math.Min(x!.Length, y!.Length);
            var i = x.AsSpan(0, n).CommonPrefixLength(y.AsSpan(0, n));
            if (i == n)
            {
                return x.Length.CompareTo(y.Length);
            }

            static int Rank(char c) => char.IsSurrogate(c) ? c + 0x10000 : c;
            return Rank(x[i]).CompareTo(Rank(y[i]));
        }
    }
}

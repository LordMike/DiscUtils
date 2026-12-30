#!/usr/bin/env python3
"""Translates the known-failures.tsv of a format through the fixture repository's catalog/<format>/names.tsv, in place.
Run: python translate-known-failures.py <names.tsv> <known-failures.tsv> <folder with the new manifests>
A row of a renamed disk or case gets the new names, a row of a dropped disk goes, a row of a removed case stays as '-'
(a difference that no case is about). What else happens is printed. A second run changes nothing."""
import collections, csv, json, sys
from pathlib import Path

names_file, known_file, manifests = map(Path, sys.argv[1:])
with names_file.open(encoding="utf-8", newline="") as f:
    rows = list(csv.DictReader(f, delimiter="\t", quoting=csv.QUOTE_NONE))

cases_of = {}    # disk -> the cases of its expect block
for m in manifests.glob("*.manifest.json"):
    block = json.loads(m.read_bytes()).get("expect")
    if block is not None:
        cases_of[m.name[:-len(".manifest.json")]] = {c["id"] for c in block["cases"]}

disks = collections.defaultdict(list)    # old disk -> new disks
renamed = collections.defaultdict(list)    # old case -> new cases
exact = {}
for r in rows:
    if r["old_image"]:
        disks[r["old_image"]].append(r["new_image"])
        exact[r["old_image"], r["old"]] = r
    renamed[r["old"]].append(r["new"])
new_cases = {r["new"] for r in rows}

result = collections.defaultdict(list)    # (disk, case) -> [(old disk, old case, verdict, kinds)]
count = collections.Counter()
for line in known_file.read_text(encoding="utf-8").splitlines():
    if not line or line.startswith("#"):
        continue
    disk, case, verdict, kinds = line.split("\t")
    count["rows before"] += 1
    if disk not in disks:
        if disk in cases_of:    # a new name already, or a disk that kept its name
            result[disk, case].append((disk, case, verdict, kinds))
        else:
            count["dropped: unknown disk"] += 1
            print(f"unknown disk, row dropped: {disk} {case}")
        continue
    candidates = sorted({d for d in disks[disk] if d})
    if not candidates:
        count["dropped: disk gone"] += 1
        continue
    row = exact.get((disk, case))
    new = case if case == "-" else row["new"] if row else next((n for n in renamed.get(case, []) if n != "-"), None)
    if new is None:
        new = "-" if case in renamed or case not in new_cases else case
    # "open" is said of every case of a disk, and "boot", "free" and "label" of a case that a format looks at beside the listing:
    # without the case, none of them can be a difference that no case is about.
    if new == "-" and case != "-" and set(kinds.split(",")) <= {"open", "boot", "free", "label"}:
        count["dropped: removed case, a kind that only a case has"] += 1
        continue
    target = row["new_image"] if row else ""
    if not target:
        holding = [d for d in candidates if new in cases_of.get(d, ())]
        target = holding[0] if holding else next((d for d in candidates if "-val-" in d), candidates[0])
        if len(candidates) > 1 and not holding:
            print(f"disk split into {candidates}, row put on {target}: {disk} {case}")
    if target not in cases_of:
        print(f"disk has no manifest (yet): {target}, of {disk} {case}")
    elif new != "-" and new not in cases_of[target]:
        print(f"{target} has no case {new}, row made '-': {disk} {case}")
        new = "-"
        if set(kinds.split(",")) <= {"open", "boot", "free", "label"}:
            count["dropped: removed case, a kind that only a case has"] += 1
            continue
    if new == "-" and case != "-":
        count["made '-': case removed from the disk"] += 1
    result[target, new].append((disk, case, verdict, kinds))

rank = {"wrong": 0, "crash": 1, "hang": 2}
lines = []
for (disk, case), sources in sorted(result.items()):
    verdict = max((s[2] for s in sources), key=rank.__getitem__)
    kinds = ",".join(sorted({k for s in sources for k in s[3].split(",")}))
    if len(sources) > 1:
        count["merged away"] += len(sources) - 1
        print(f"several to one: {disk} {case} <- " + "; ".join(f"{s[0]} {s[1]} {s[2]} [{s[3]}]" for s in sources))
    lines.append(f"{disk}\t{case}\t{verdict}\t{kinds}")
count["rows after"] = len(lines)
known_file.write_text("\n".join(["# fixture\tcase\tverdict\tkinds", *lines]) + "\n", encoding="utf-8", newline="\n")
print(dict(count))

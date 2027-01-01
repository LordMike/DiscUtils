#!/usr/bin/env python3
"""Records every call of the guide's check() while test_guide.py runs its made-up set.
Run: python make-vectors.py <fixture repository>    writes guide-vectors.json beside this script."""
import contextlib, io, json, subprocess, sys
from pathlib import Path

repo = Path(sys.argv[1])
test = repo / "tools/corpus/common/tests/fixture/test_guide.py"
space = {"__file__": str(test), "__name__": "test_guide"}
exec(compile(test.read_text(encoding="utf-8").split('\nif "--set" in sys.argv:')[0], str(test), "exec"), space)
guide, check, held_to, differences = space["guide"], *(space["guide"][n] for n in ("check", "held_to", "differences"))
check_one = guide["check_one"]

class What(str):
    """check() drops the field of a difference: keep it on the text."""
    field = None

def with_field(*args):
    for field, text in differences(*args):
        text = What(text)
        text.field = field
        yield field, text

mild = []
def seen_held_to(expect, listing, entries, lenient):
    mild[:] = [e["id"] for e in lenient]    # the last call of a check_one() is the one that judges
    return held_to(expect, listing, entries, lenient)

answers = []
def seen_check_one(*args):
    mild.clear()
    answers.append((check_one(*args), sorted(set(mild))))
    return answers[-1][0]    # check() gives the list of the answer that it keeps

tables, vectors = {"expects": {}, "lines": {}}, {}
def index(table, value):
    return tables[table].setdefault(json.dumps(value), len(tables[table]))

def record(expect, listing, mine, strict=False):
    answers.clear()
    wrong = check(expect, listing, mine, strict)
    lenient = next((ids for said, ids in answers if said is wrong), [])
    if any("range" in line for line in [*listing, *(mine or [])]):
        lenient = None    # check_disk() does not say it, nor in which field a difference is
    if mine and "space" in (mine[0].get("volume") or {}):
        return wrong    # Space.cs compares the space, in a test of its own
    vector = {"expect": index("expects", expect), "listing": [index("lines", x) for x in listing],
              "mine": None if mine is None else [index("lines", x) for x in mine], "strict": strict,
              "wrong": [[list(cases), path, getattr(what, "field", None), *([what] if lenient is None else [])] for cases, path, what in wrong], "lenient": lenient}
    vectors.setdefault(json.dumps([vector[k] for k in ("expect", "listing", "mine", "strict")]), vector)
    return wrong

guide.update(check=record, check_one=seen_check_one, held_to=seen_held_to, differences=with_field)
with contextlib.redirect_stdout(io.StringIO()) as said:
    space["made_up"]()
if space["failures"]:
    sys.exit(said.getvalue())

commit = subprocess.run(["git", "-C", str(repo), "rev-parse", "HEAD"], capture_output=True, text=True, check=True,
                        creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0)).stdout.strip()
rows = lambda values: "[\n" + ",\n".join(values) + "\n]"
text = (f'{{"commit": "{commit}",\n"expects": {rows(tables["expects"])},\n"lines": {rows(tables["lines"])},\n'
        f'"vectors": {rows(json.dumps(v) for v in vectors.values())}}}\n')
(Path(__file__).parent / "guide-vectors.json").write_text(text, encoding="utf-8", newline="\n")
print(f"{len(vectors)} vectors, {len(tables['lines'])} lines, {len(text)} bytes")

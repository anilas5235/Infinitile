"""The table and the verdicts of compare.sh, which calls it.

    python Docs/Tools/perf_suite/compare_eval.py <set folder> [--again]

It reads the starts in the folder: <number>-<A or B>, r<number>-<A or B> for a repeated one, dry-<A or B> of a trial.
A start is disturbed when its control row is more than 3 % above the median control of all starts, or when a row had no focus.
It is thrown away as a whole and repeated; --again prints only the sides that need one more start.
A row holds its limit when B - A, less what the control row moved, is not above it. It is undecided when that is nearer to
the limit than half of what the starts of one side differ by (less with more starts). Only a full A B B A with two good starts
of each side gets a verdict.
"""
import glob
import json
import math
import os
import statistics
import sys

DISTURBED = 1.03  # times the median control


def median(path, row, stage="generation"):
    with open(path, encoding="utf-8") as file:
        groups = [g for result in json.load(file)["Results"] for g in result["SampleGroups"]]
    return next((g["Median"] for g in groups if g["Name"] == f"{row}/{stage}"), None)


def read(rows, folders):
    """{name of the row: {start: ms}}, {start: rows that were timed with the focus}"""
    found, focus = {name: {} for name, *_ in rows}, {}
    for folder in folders:
        start, done = os.path.basename(folder.rstrip("/\\")), os.path.join(folder, "pass1")
        if not os.path.exists(os.path.join(done, "done")):
            print(f"{start}: not through, left out")
            continue
        looks = os.path.join(done, "focused")
        focus[start] = 0
        if os.path.exists(looks):
            with open(looks, encoding="utf-8") as file:
                focus[start] = sum(1 for line in file if line.strip())
        for name, row, _, _, *stage in rows:
            value = median(os.path.join(done, name + ".json"), row, *stage)
            if value is None:
                sys.exit(f"{start} has no value for {row}")
            found[name][start] = value
    return found, focus


def order(start):
    """1-A, 2-B … 10-A, then the repeated ones r1-B, r2-A."""
    name = start.rsplit("-", 1)[0]
    return not name.isdigit(), int("".join(ch for ch in name if ch.isdigit()) or 0), start


def disturbed(control, focus, rows):
    """{start: why it does not count}"""
    middle, why = statistics.median(control.values()), {}
    for start, value in control.items():
        if focus[start] < rows:
            why[start] = f"focus on {focus[start]} of {rows} rows"
        elif value > DISTURBED * middle:
            why[start] = f"control {value / middle - 1:+.1%} against the median"
    return why


def main(argv):
    if not argv or argv[1:] not in ([], ["--again"]):
        sys.exit(__doc__)
    with open(os.path.join(argv[0], "rows"), encoding="utf-8") as file:
        rows = [line.rstrip("\r\n").split("|") for line in file if line.strip() and not line.startswith("#")]
    folders = [f for f in glob.glob(os.path.join(argv[0], "*-[AB]")) if os.path.isdir(f)]
    measured = [f for f in folders if not os.path.basename(f).startswith("dry-")]
    found, focus = read(rows, measured or folders)
    starts = sorted(focus, key=order)
    if {s[-1] for s in starts} != {"A", "B"}:
        sys.exit("One side is missing.")
    out = disturbed(found["control"], focus, len(rows)) if measured else {}
    good = {s: [start for start in starts if start.endswith(s) and start not in out] for s in "AB"}
    if argv[1:]:
        planned = {s: sum(1 for start in starts if start.endswith(s) and start[0] != "r") for s in "AB"}
        print(*(s for s in "AB" for _ in range(planned[s] - len(good[s]))))
        return
    if not good["A"] or not good["B"]:
        sys.exit("Every start of one side was disturbed: " + ", ".join(f"{s} ({w})" for s, w in out.items()))
    print(f"{'ms per chunk (median)':<44}" + "".join(f"{s + ('*' if s in out else ''):>9}" for s in starts) + f"{'A':>9}{'B':>9}{'B - A':>9}{'spread':>9}")
    moved, spread = {}, {}
    for name, _, label, *_ in rows:
        side = {s: [found[name][start] for start in good[s]] for s in "AB"}
        a, b = statistics.mean(side["A"]), statistics.mean(side["B"])
        moved[name], spread[name] = b - a, max(max(v) - min(v) for v in side.values())
        print(f"{label:<44}" + "".join(f"{found[name][start]:9.3f}" for start in starts) + f"{a:9.3f}{b:9.3f}{b - a:+9.3f}{spread[name]:9.3f}")
    for start, why in out.items():
        print(f"* {start} was disturbed and does not count: {why}")
    if len({s[-1] for s in out}) == 1 and len(out) > 1:
        print(f"LOOK: only starts of {next(iter(out))[-1]} were disturbed. That can be the change itself.")
    fewest = min(len(v) for v in good.values())
    if not {"1-A", "2-B", "3-B", "4-A"} <= set(starts) or fewest < 2:
        print("NO VERDICT: this is not a full A B B A with two good starts of each side.")
        return
    for name, _, label, limit, *_ in rows:
        if name == "control":
            continue
        cost = moved[name] - moved["control"]
        if limit == "-":
            word = "no limit"
        elif abs(float(limit) - cost) < spread[name] / 2 / math.sqrt(fewest / 2):
            word = f"UNDECIDED against the limit {limit}, the starts differ too much"
        else:
            word = f"{'HELD' if cost <= float(limit) else 'OVER THE LIMIT'} ({limit})"
        print(f"{label}: {cost:+.3f} ms after the control's {moved['control']:+.3f}: {word}")


if __name__ == "__main__":
    main(sys.argv[1:])

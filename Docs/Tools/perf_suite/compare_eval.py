"""The table and the verdicts of compare.sh, which calls it.

    python Docs/Tools/perf_suite/compare_eval.py <set folder> <start folder> ...    named <number>-<A or B> or dry-<A or B>

A row holds its limit when B - A, less what the control row moved, is not above it. It is undecided when that is nearer to
the limit than half of what the starts of one side differ by. Only a full A B B A with the focus on every row gets a verdict.
"""
import json
import os
import statistics
import sys


def median(path, row):
    with open(path, encoding="utf-8") as file:
        groups = [g for result in json.load(file)["Results"] for g in result["SampleGroups"]]
    return next((g["Median"] for g in groups if g["Name"] == row + "/generation"), None)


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
        for name, row, *_ in rows:
            value = median(os.path.join(done, name + ".json"), row)
            if value is None:
                sys.exit(f"{start} has no value for {row}")
            found[name][start] = value
    return found, focus


def main():
    if len(sys.argv) < 3:
        sys.exit(__doc__)
    with open(os.path.join(sys.argv[1], "rows"), encoding="utf-8") as file:
        rows = [line.rstrip("\r\n").split("|") for line in file if line.strip() and not line.startswith("#")]
    found, focus = read(rows, sys.argv[2:])
    starts = sorted(focus)
    if {s[-1] for s in starts} != {"A", "B"}:
        sys.exit("One side is missing.")
    print(f"{'generation, ms per chunk (median)':<44}" + "".join(f"{s:>9}" for s in starts) + f"{'A':>9}{'B':>9}{'B - A':>9}{'spread':>9}")
    moved, spread = {}, {}
    for name, _, label, _ in rows:
        side = {s: [found[name][start] for start in starts if start.endswith(s)] for s in "AB"}
        a, b = statistics.mean(side["A"]), statistics.mean(side["B"])
        moved[name], spread[name] = b - a, max(max(v) - min(v) for v in side.values())
        print(f"{label:<44}" + "".join(f"{found[name][start]:9.3f}" for start in starts) + f"{a:9.3f}{b:9.3f}{b - a:+9.3f}{spread[name]:9.3f}")
    print("rows timed with the focus: " + ", ".join(f"{s} {n} of {len(rows)}" for s, n in focus.items()))
    if starts != ["1-A", "2-B", "3-B", "4-A"] or any(n < len(rows) for n in focus.values()):
        print("NO VERDICT: this is not a full A B B A with the focus on every row.")
        return
    for name, _, label, limit in rows:
        if name == "control":
            continue
        cost = moved[name] - moved["control"]
        if limit == "-":
            word = "no limit"
        elif abs(float(limit) - cost) < spread[name] / 2:
            word = f"UNDECIDED against the limit {limit}, the starts differ too much"
        else:
            word = f"{'HELD' if cost <= float(limit) else 'OVER THE LIMIT'} ({limit})"
        print(f"{label}: {cost:+.3f} ms after the control's {moved['control']:+.3f}: {word}")


if __name__ == "__main__":
    main()

"""Reads the CSV files of a goal run with -goalrun-trace and says what the slow frames did.

    python Docs/Tools/goal_trace.py <run>-trace-draw12.csv [more.csv ...] [--phase flight] [--slow 8.33] [--list 25]

Per file and phase (build, stand, flight 20, stop after 20, ...):
  - frame times p50, p95, p99, max, frames over 8.33 and 16.7 ms
  - slow frames against normal ones: the mean of every column in both, sorted by the milliseconds the slow ones have more
  - how many frames have Unity's own CPU and GPU times, and whether those follow the frame times row by row; a warning
    when most are missing or when they fit a row up to eight away better
  - which of the columns was the largest in how many slow frames
  - where the slow frames lie in the half second after the last focus check
  - the slowest frames one by one, with their largest parts

A slow frame is one over --slow ms; when fewer than 10 are, the slowest 1 % of the phase count as slow too. The frame
timings (cpu, main, render, gpu) arrive late and miss some frames; those frames stay out of their means. submit_at,
present_at and done_at are milliseconds after the frame's start: the first work for the GPU, the call of Present, the GPU
done with the frame. A "loop A.B" is a part of the phase "loop A". Needs only Python. test_goal_trace.py checks this script with made-up frames.
"""
import argparse
import csv
import sys
from collections import Counter

LOOP = "loop "
FEW = 10
SHIFTS = 8  # how many rows away a better fit of the timings is looked for
TIMINGS = ("cpu_ms", "main_ms", "main_wait_ms", "render_ms", "gpu_ms", "submit_at", "present_at", "done_at")


def percentile(sorted_values, p):
    return sorted_values[min(len(sorted_values) - 1, int(len(sorted_values) * p))] if sorted_values else 0.0


def load(path):
    with open(path, encoding="utf-8", newline="") as file:
        rows = list(csv.reader(file))
    head = rows[0]
    return head, [[r[0]] + [float(c) if c else 0.0 for c in r[1:]] for r in rows[1:]]


def pick_slow(rows, ms, slow_ms):
    """The slow frames, slowest first, and the frames to hold them against (the faster three quarters)."""
    ordered = sorted(rows, key=lambda r: -r[ms])
    count = sum(r[ms] > slow_ms for r in rows)
    if count < FEW:
        count = max(count, 1, len(rows) // 100)
    slow = ordered[:count]
    normal = ordered[max(count, len(rows) - int(len(rows) * .75)):]
    return slow, normal


def timing_fit(rows, ms, cpu, shift):
    """How far cpu_ms is from the ms of the row shift rows later, the mean over the frames that have one. No
    median: among steady frames only the few slow ones tell."""
    pairs = [(rows[i][cpu], rows[i + shift][ms]) for i in range(len(rows)) if 0 <= i + shift < len(rows) and rows[i][cpu] > 0]
    return sum(abs(a - b) for a, b in pairs) / len(pairs) if pairs else 0.0


def timings_line(col, rows):
    """Can the CPU and GPU times of these frames be trusted? What to print about them."""
    cpu = sum(r[col["cpu_ms"]] > 0 for r in rows)
    gpu = sum(r[col["gpu_ms"]] > 0 for r in rows)
    text = f"frame timings: CPU in {cpu}, GPU in {gpu} of {len(rows)} frames"
    if len(rows) < 100:  # too few to tell; the last frames of a run miss theirs
        return text
    if cpu == gpu == 0:
        return "no frame timings: the player was built without them, or none found its row; the run's report says which"
    if min(cpu, gpu) < len(rows) / 2:
        return "WARNING: only " + text + "; do not judge the waits from them"
    fits = {shift: timing_fit(rows, col["ms"], col["cpu_ms"], shift)
            for shift in sorted(range(-SHIFTS, SHIFTS + 1), key=abs)}
    best = min(fits, key=fits.get)
    text += f"; cpu_ms is {fits[0]:.3f} ms from ms (mean)"
    if fits[best] < 0.8 * fits[0] and fits[0] - fits[best] > 0.05:  # steady frames fit every row alike
        return f"WARNING: {text}, but only {fits[best]:.3f} from the row {best:+d}: the timings sit in the wrong rows"
    return text


def report(path, phase, head, rows, slow_ms, listed):
    col = {name: i for i, name in enumerate(head)}
    ms = col["ms"]
    times = sorted(r[ms] for r in rows)
    total = sum(times) / 1000.0
    print(f"\n## {path}: {phase}, {len(rows)} frames in {total:.1f} s")
    print(f"p50 {percentile(times, .5):.2f}  p95 {percentile(times, .95):.2f}  p99 {percentile(times, .99):.2f}  "
          f"max {times[-1]:.2f} ms;  over 8.33 ms: {sum(t > 8.33 for t in times)}, over 16.7 ms: {sum(t > 16.7 for t in times)}")
    print(timings_line(col, rows))

    slow, normal = pick_slow(rows, ms, slow_ms)
    if not normal:
        print("too few frames to compare")
        return
    print(f"slow = the {len(slow)} slowest frames, from {slow[-1][ms]:.2f} ms on, {sum(r[ms] > slow_ms for r in slow)} of them "
          f"over {slow_ms:g} ms; normal = the {len(normal)} fastest")
    timings = {col[n] for n in TIMINGS if n in col}
    untimed = sum(r[col["cpu_ms"]] == 0 for r in slow)
    if untimed:
        print(f"{untimed} of {len(slow)} slow frames have no frame timing (cpu, main, render, gpu)")

    def mean(frames, i):
        if i in timings:  # an empty cell is a frame without a timing, not a frame of 0 ms
            probe = i if head[i] in ("gpu_ms", "submit_at", "present_at", "done_at") else col["cpu_ms"]
            frames = [r for r in frames if r[probe] > 0]
        return sum(r[i] for r in frames) / len(frames) if frames else 0.0

    timed = [i for i, n in enumerate(head) if n.endswith(" ms") or n.startswith(LOOP) or n.endswith(("_ms", "_at"))]
    print("\n| part | slow, mean ms | normal, mean ms | more | slow, max |\n|---|---|---|---|---|")
    for i in sorted(timed, key=lambda i: mean(normal, i) - mean(slow, i))[:22]:
        a, b = mean(slow, i), mean(normal, i)
        if a - b < 0.02:
            break
        print(f"| {head[i]} | {a:.2f} | {b:.2f} | {a - b:+.2f} | {max(r[i] for r in slow):.2f} |")

    counts = [i for i, n in enumerate(head) if i > ms and i not in timed and n not in ("x", "stage", "clock")]
    print("\n| count | slow, mean | normal, mean | slow, max |\n|---|---|---|---|")
    for i in counts:
        a, b = mean(slow, i), mean(normal, i)
        if abs(a - b) > 0.1 * max(a, b) and max(a, b) > 0.005:
            print(f"| {head[i]} | {a:.2f} | {b:.2f} | {max(r[i] for r in slow):.0f} |")

    # GC, GPU and the loop's phases say where; the markers say what
    markers = [i for i in timed if not head[i].startswith(LOOP) and not head[i].endswith(("_ms", "_at"))]
    largest = Counter(head[i] if r[i] > 0 else "none" for r in slow for i in [max(markers, key=lambda i: r[i])])
    print("\nlargest marker of the slow frames (a marker holds the ones opened inside it): " +
          ", ".join(f"{n} {c}x" for n, c in largest.most_common(6)))
    with_gpu = [r for r in slow if r[col["gpu_ms"]] > 0]
    if with_gpu:
        bound = sum(r[col["gpu_ms"]] > 0.8 * r[ms] for r in with_gpu)
        print(f"GPU time over 80 % of the frame in {bound} of {len(with_gpu)} slow frames with a GPU time")
    collected = sum(r[col["gc"]] > 0 for r in slow)
    print(f"garbage collections in {collected} of {len(slow)} slow frames, {sum(r[col['gc']] > 0 for r in rows)} in all frames")

    beat(col, rows, slow)

    if listed:
        print(f"\nslowest {min(listed, len(slow))}: seconds, ms, GPU, builds started/finished, then the largest parts")
        for r in sorted(sorted(slow, key=lambda r: -r[ms])[:listed], key=lambda r: r[col["seconds"]]):
            parts = sorted(timed, key=lambda i: -r[i])
            parts = [i for i in parts if head[i] not in ("ms", "cpu_ms", "main_ms", "gpu_ms") and not head[i].endswith("_at")][:6]
            gpu = f"{r[col['gpu_ms']]:5.2f}" if r[col["gpu_ms"]] > 0 else "    ?"
            print(f"  {r[col['seconds']]:8.2f}  {r[ms]:6.2f}  gpu {gpu}  "
                  f"{r[col['n BuildsStarted']]:.0f}/{r[col['n BuildsFinished']]:.0f}  " +
                  ", ".join(f"{head[i].removesuffix(' ms')} {r[i]:.2f}" for i in parts))


def beat(col, rows, slow):
    """Slow frames per 50 ms after the last focus check, and the frame numbers between them."""
    check, seconds = col.get("Voxel.Focus.Check n"), col["seconds"]
    if check is None:
        return
    last, bins, every = None, Counter(), Counter()
    slow_ids = {id(r) for r in slow}
    for r in rows:
        if r[check] > 0:
            last = r[seconds]
        if last is None:
            continue
        slot = min(int((r[seconds] - last) / 0.05), 12)
        every[slot] += 1
        if id(r) in slow_ids:
            bins[slot] += 1
    if not every:
        return
    print("\nslow frames by the time since the last focus check (share of the frames there):")
    for slot in sorted(every):
        name = f"{slot * 50:4d} ms" if slot < 12 else " 600+ ms"
        print(f"  {name}: {bins[slot]:4d} of {every[slot]:5d}  {100.0 * bins[slot] / every[slot]:5.1f} %  {'#' * min(60, bins[slot])}")


def main():
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("files", nargs="+")
    parser.add_argument("--phase", default="", help="only phases whose name holds this text")
    parser.add_argument("--slow", type=float, default=8.33, help="a frame over this many ms is slow (default 8.33)")
    parser.add_argument("--list", type=int, default=25, help="how many of the slowest frames to list (0 = none)")
    args = parser.parse_args()
    for path in args.files:
        head, rows = load(path)
        phases = list(dict.fromkeys(r[0] for r in rows))
        for phase in phases:
            if args.phase in phase:
                report(path, phase, head, [r for r in rows if r[0] == phase], args.slow, args.list)


if __name__ == "__main__":
    main()

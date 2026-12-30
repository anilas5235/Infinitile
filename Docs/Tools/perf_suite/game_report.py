"""The result of a finished game measured alone (run.sh --game): which places, whether a part counts, the file and its page.

    python Docs/Tools/perf_suite/game_report.py places <result.json> <list> [--only a,b | --slowest <n> <tour folder>]
    python Docs/Tools/perf_suite/game_report.py check <run folder> <part> <3840x2160> [--dry]
    python Docs/Tools/perf_suite/game_report.py collect <run folder> <result.json> <commit> <3840x2160> <folder> [--dry]

<result.json> is a result of the suite: it has the eye and the flight of every place, and its frame times stand beside
the new ones. The new file is no result of the suite, and perf_report.py refuses it: it has no chunk times, another
picture size and mostly one look per place.
"""
import argparse
import csv
import datetime
import json
import os
import re
import statistics
import struct
import sys

sys.dont_write_bytecode = True
sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
import perf_report as pr  # noqa: E402

KIND = "a finished game alone, not a run of the suite"
GOAL = pr.GOAL_FRAME_MS
NAMES = {"turn": "turn", "above": "from above", "flight": "flight"}
CARD, PROCESSOR = 90, 75  # percent of the time the graphics card drew: from here on it is the limit, up to here the processor is
OTHER_WORLD = 0.02  # more points than this differ: something at the place was built differently
SHOT_AFTER = 0.6  # seconds the picture of a turn needs to reach the disk, at most


def named(size):
    return size.replace("x", " x ")


# ------------------------------------------------------------------------------------------------------------ places

def places(result, path, only, slowest):
    run = pr.read(result)
    wanted = list(run["places"])
    if only:
        wanted = only.split(",")
        if set(wanted) - set(run["places"]):
            raise pr.Refused(f"no such place in {result}: {', '.join(sorted(set(wanted) - set(run['places'])))}")
    if slowest:
        stops = pr.read(os.path.join(slowest[1], "tour.json"))["stops"]
        by = {s["row"]: max(p["p95"] for p in s["parts"]) for s in stops}
        wanted = sorted(by, key=by.get, reverse=True)[:int(slowest[0])]
    samples = []
    for row in wanted:
        place = run["places"][row]
        x, y, z, fx, fy, fz, yaw = place["at"]
        samples.append({"row": row, "eye": {"x": x, "y": y, "z": z}, "visible": True,
                        "flight": {"x": fx, "y": fy, "z": fz, "yaw": yaw, "share": place["flight_share"] if "flight" in place["parts"] else 0}})
    with open(path, "w", encoding="utf-8") as f:
        json.dump({"seed": run["seed"], "samples": samples}, f)


# ------------------------------------------------------------------------------------------------------------- check

def picture_size(path):
    """None without a whole picture: the game may end before its last one is on the disk."""
    if not os.path.exists(path) or os.path.getsize(path) < 24:
        return None
    with open(path, "rb") as f:
        return "%d x %d" % struct.unpack(">II", f.read(24)[16:])


def check(folder, part, size, dry):
    """Refuses a part whose picture was not as large as asked for, not on the main monitor, or that did not end well."""
    seen = os.path.join(folder, part + ".window.json")
    if os.path.exists(seen):
        window = pr.read(seen)
    elif part == "goal":  # the first part; later the game itself says enough
        raise pr.Refused(f"{part}: nobody saw the window, so its monitor is unknown")
    else:
        window = None
    wide, high = (int(n) for n in size.split("x"))
    if window is not None and (window.get("size") != [wide, high] or window.get("monitor") != [wide, high] or not window.get("main_monitor")):
        raise pr.Refused(f"{part}: the window does not fill the main monitor with {named(size)}: {window or 'no window'}")
    if part == "goal":
        path = os.path.join(folder, "goal", "goal.txt")
        pr.goal_of(path, dry)
        with open(path, encoding="utf-8-sig") as f:
            windows = set(re.findall(r"^window.*?: (\d+ x \d+, \w+)", f.read(), re.M))
        if windows != {f"{named(size)}, FullScreenWindow"}:
            raise pr.Refused(f"{path}: the window was {', '.join(sorted(windows)) or 'not named'}")
        return
    visible = [s["row"] for s in pr.read(os.path.join(folder, part + ".places"))["samples"]]
    _, stops = pr.tour_of(os.path.join(folder, part, "tour.json"), visible, dry, named(size))
    for row, stop in stops.items():
        drawn = picture_size(os.path.join(folder, part, stop["shot"]))
        if drawn is None:
            print(f"{part}: no picture of {row}, its numbers count all the same")
        elif drawn != named(size):
            raise pr.Refused(f"{part}: the picture of {row} is {drawn}")


# ----------------------------------------------------------------------------------------------------------- collect

class Card:
    """How busy the graphics card was: the looks of game_watch.py, one a second, each over the second before it."""

    def __init__(self, path, tour):
        self.looks, self.end = [], os.path.getmtime(tour) if os.path.exists(tour) else 0
        if os.path.exists(path):
            with open(path, encoding="ascii") as f:
                self.looks = [{k: float(v) for k, v in row.items()} for row in csv.DictReader(f) if None not in row.values()]

    def busy(self, start, end):
        """Percent between two times for all programs, or None without a whole second in between: the game waits for the others too."""
        inside = [look["game"] + look["others"] for look in self.looks if start + 1 <= look["time"] <= end]
        return round(min(statistics.fmean(inside), 100.0), 1) if inside else None

    def others(self):
        return round(statistics.fmean(look["others"] for look in self.looks), 1) if self.looks else 0.0

    def done_after(self, time):
        """When the tour wrote its result the next time: the end of the place whose picture was taken then."""
        return min((done for done in [look["place_done"] for look in self.looks] + [self.end] if done > time), default=None)  # the last one can fall after the last look


def card_at(card, shot, kinds):
    """Percent per part of a place. The turn ends with the picture, the look from above follows it, the flight is the last."""
    if not os.path.exists(shot):
        return dict.fromkeys(kinds)
    taken = os.path.getmtime(shot)
    done = card.done_after(taken)
    times = {"turn": (taken - SHOT_AFTER - 10, taken - SHOT_AFTER), "above": (taken + 1, taken + 5.5), "flight": (done - 14.5, done) if done else (0, 0)}
    return {kind: card.busy(*times[kind]) for kind in kinds}


def card_on_goal(card, path):
    """The same for the goal run, whose phases follow each other up to its end: 20 s standing, two flights of 30 s."""
    end = os.path.getmtime(path)
    return {"stand 20-40 s": card.busy(end - 76, end - 65), "flight 80 u/s 30 s": card.busy(end - 56, end - 35), "flight 40 u/s 30 s": card.busy(end - 26, end - 5)}


def text_of(folder, name):
    with open(os.path.join(folder, name), encoding="utf-8", errors="replace") as f:
        return f.read().strip()


def collect(folder, against, commit, size, dry):
    before = pr.read(against)
    goal, draws, windows, others = {}, {}, set(), []
    for name in ("goal", "tour12", "tour16", "again12", "again16"):
        if not os.path.exists(os.path.join(folder, name + ".done")):
            continue
        card = Card(os.path.join(folder, name + ".gpu.csv"), os.path.join(folder, name, "tour.json"))
        used, seconds = (int(n) for n in re.findall(r"\d+", text_of(folder, name + "-others")))
        others.append({"where": name, "used": used, "seconds": seconds, "most": text_of(folder, name + "-others-top"), "card": card.others()})
        if name == "goal":
            path = os.path.join(folder, "goal", "goal.txt")
            busy = card_on_goal(card, path)
            goal = {phase: {**part, "card": busy.get(phase)} for phase, part in pr.goal_of(path, dry).items()}
            continue
        tour = pr.read(os.path.join(folder, name, "tour.json"))
        windows.add(tour["window"])
        draw = draws.setdefault(str(tour["draw"]), {})
        for stop in tour["stops"]:
            place = draw.setdefault(stop["row"], {"parts": {}, "load_seconds": [], "points": stop["points"], "store_pages": stop["store_pages"], "worst_yaw": []})
            place["load_seconds"].append(round(stop["load_seconds"], 2))
            place["worst_yaw"].append(stop["parts"][0]["worst_yaw"])
            busy = card_at(card, os.path.join(folder, name, stop["shot"]), [p["kind"] for p in stop["parts"]])
            for part in stop["parts"]:
                keys = ("p50", "p95", "p99", "max", "over_goal", "over_stutter", "card") + (("near_low",) if part["kind"] == "flight" else ())
                values = place["parts"].setdefault(part["kind"], {key: [] for key in keys})
                for key in keys:
                    values[key].append(busy[part["kind"]] if key == "card" else round(part[key], 3))
    if not draws or len(windows) != 1:
        raise pr.Refused(f"no finished tour, or tours in other windows: {', '.join(sorted(windows))}")
    return {"kind": KIND, "date": datetime.datetime.now().strftime("%Y-%m-%dT%H:%M:%S"), "commit": commit, "size": size, "window": windows.pop(), "seed": before["seed"], "try": dry,
            "against": os.path.basename(against), "others": others, "goal": goal, "draws": draws}


# -------------------------------------------------------------------------------------------------------------- page

def mean(values):
    """Over the looks that have the number."""
    values = [v for v in values if v is not None]
    return statistics.fmean(values) if values else None


def limit(card):
    return "?" if card is None else "graphics card" if card >= CARD else "processor" if card <= PROCESSOR else "both"


def percent(card):
    return "?" if card is None else f"{card:.0f} %"


def p95_of(part):
    return f"{mean(part['p95']):.2f}" if part else "–"


def slowest_part(place):
    return max(place["parts"], key=lambda kind: mean(place["parts"][kind]["p95"]))


def shown(values):
    return " / ".join(f"{v:.2f}" for v in values)


def table(draw, beside, beside_name):
    """One line per place, the slowest first: its slowest part, beside it the same part of another run, and the worst frame of all parts."""
    lines = [f"| Place | Part | {beside_name} p95 | p95 | p99 | Worst frame | Frames over 16.67 ms | Card busy | Limit |", "|---|---|---|---|---|---|---|---|---|"]
    for row in sorted(draw, key=lambda r: -mean(draw[r]["parts"][slowest_part(draw[r])]["p95"])):
        kind = slowest_part(draw[row])
        part, old = draw[row]["parts"][kind], beside.get(row, {}).get("parts", {}).get(kind)
        card, bold = mean(part["card"]), "**" if max(part["p95"]) > GOAL else ""
        worst = [max(looks) for looks in zip(*(p["max"] for p in draw[row]["parts"].values()))]
        stutters = " / ".join(str(sum(looks)) for looks in zip(*(p["over_stutter"] for p in draw[row]["parts"].values())))
        lines.append(f"| {row} | {NAMES[kind]} | {p95_of(old)} | {bold}{shown(part['p95'])}{bold} | {shown(part['p99'])} | {shown(worst)} | {stutters} | {percent(card)} | {limit(card)} |")
    return lines


def over(draw):
    """The places with a part over the goal in every look, and those where the looks do not agree."""
    slow = [row for row, place in draw.items() if any(min(part["p95"]) > GOAL for part in place["parts"].values())]
    return slow, [row for row, place in draw.items() if row not in slow and any(max(part["p95"]) > GOAL for part in place["parts"].values())]


def page(run, before):
    size, old_size = named(run["size"]), before["window"].split(",")[0]
    draws = sorted(run["draws"].items(), key=lambda d: int(d[0]))
    lines = [f"# The finished game at {size}: {run['commit'][:8]}, {run['date'][:10]}", ""]
    if run["try"]:
        lines += ["**A try: its numbers count for nothing.**", ""]
    for draw, at in draws:
        slow, unsure = over(at)
        lines.append(f"- Draw distance {draw}: {len(at) - len(slow) - len(unsure)} of {len(at)} places measured there reach 120 fps (p95 at most {GOAL:.2f} ms)."
                     + (f" Over it: {', '.join(slow)}." if slow else "") + (f" Over it in one of two looks only: {', '.join(unsure)}." if unsure else ""))
    lines += ["", f"The finished game alone, full screen on the main monitor. This is not a run of the suite. The numbers at {old_size} are from [{run['against']}](../runs/{run['against']}), "
              f"an earlier build ({before['commit'][:8]}).", "",
              "Times in ms. Two numbers in a cell are two looks, each in a fresh game. \"Card busy\" is the share of the time the graphics card drew, by Windows' own counter, one look a "
              f"second, on average over the part: from {CARD} % on the card is the limit, up to {PROCESSOR} % the processor. The tables show the slowest part of every place; the worst frame and the frames over 16.67 ms are those of all its parts. The file beside this page has every part.", ""]
    if run["goal"]:
        lines += ["## Goal run, draw distance 12", "", f"| Phase | {old_size} p95 | p95 | p99 | Worst frame | Card busy | Limit |", "|---|---|---|---|---|---|---|"]
        for phase, part in run["goal"].items():
            old = before.get("goal", {}).get(phase)
            lines.append(f"| {phase} | {p95_of(old)} | {part['p95']:.2f} | {part['p99']:.2f} | {part['max']:.2f} | {percent(part['card'])} | {limit(part['card'])} |")
        lines.append("")
    same = str(before["draw"])
    for draw, at in draws:
        beside, name = (before["places"], old_size) if draw == same else (run["draws"].get(same, {}), f"distance {same}")
        lines += [f"## Draw distance {draw}", "", *table(at, beside, name), ""]
    changed = []
    for row, place in run["draws"].get(same, {}).items():
        points = before["places"][row]["points"][0]
        if points and abs(place["points"] / points - 1) > OTHER_WORLD:
            changed.append(f"{row} {place['points'] / points - 1:+.0%}")
    lines += ["## What to know", "", f"- Places with more or less to draw than in the run beside it (points, over {OTHER_WORLD:.0%}): {', '.join(changed) or 'none'}."]
    late = sorted({row for _, at in draws for row, place in at.items() if min(place["parts"].get("flight", {}).get("near_low", [1])) < pr.LEAST_BUILT})
    if late:
        lines.append(f"- The world near the player was not always built on the flight, so its frames were too cheap: {', '.join(late)}.")
    for o in run["others"]:
        if o["used"] > pr.BUSY_CORES * o["seconds"] or o["card"] > 5:
            lines.append(f"- {o['where']}: other programs kept {o['used'] / o['seconds']:.1f} processor cores busy (most of it {o['most']}) and the graphics card {o['card']:.0f} % of the time.")
    return "\n".join(lines) + "\n"


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    do = parser.add_subparsers(dest="do", required=True)
    p = do.add_parser("places")
    p.add_argument("result")
    p.add_argument("list")
    p.add_argument("--only", default="")
    p.add_argument("--slowest", nargs=2)
    c = do.add_parser("check")
    r = do.add_parser("collect")
    for command, names in ((c, ("folder", "part", "size")), (r, ("folder", "result", "commit", "size", "to"))):
        for name in names:
            command.add_argument(name)
        command.add_argument("--dry", action="store_true")
    args = parser.parse_args(argv)
    try:
        if args.do == "places":
            places(args.result, args.list, args.only, args.slowest)
        elif args.do == "check":
            check(args.folder, args.part, args.size, args.dry)
        else:
            run = collect(args.folder, args.result, args.commit, args.size, args.dry)
            os.makedirs(args.to, exist_ok=True)
            first = name = os.path.normpath(os.path.join(args.to, f"{run['date'][:10]}-{args.commit[:8]}-{args.size}"))
            for number in range(2, 100):  # another run of the same day keeps its file
                if not os.path.exists(name + ".json") or pr.read(name + ".json")["draws"] == run["draws"]:
                    break
                name = f"{first}-{number}"
            with open(name + ".json", "w", encoding="utf-8", newline="\n") as f:
                f.write(pr.dump(run, flat_below=3) + "\n")
            with open(name + ".md", "w", encoding="utf-8", newline="\n") as f:
                f.write(page(run, pr.read(args.result)))
            print(f"result: {name}.json, page: {name}.md")
    except pr.Refused as e:
        print(f"REFUSED: {e}")
        return 2
    return 0


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    sys.exit(main())

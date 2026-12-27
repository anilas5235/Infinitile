"""Turns the passes of the full performance suite into one result file, and a result file into the owner's page.

    python Docs/Tools/perf_report.py collect <run folder> [--out Docs/Performance/runs]
    python Docs/Tools/perf_report.py check <TestResults.xml>
    python Docs/Tools/perf_report.py report <result.json> [--against <result.json> | --alone] [--html <file>]

A run folder is what Docs/Tools/perf_suite/run.sh leaves: run.json and one folder pass1, pass2 … per Editor start,
each with suite.json (the Performance Testing results of FullPerfSuite), suite.xml (which tests ran and passed),
samples.json (the chunks and what they hold), and everyday.json and everyday.xml (the plain benchmarks). collect
refuses a run with a failed test, a missing row, too few rounds or other chunks in its second pass, because a report on
it would be wrong without a word. check does the first of these for one file.

report compares with the last accepted run: results reach origin/master only with the owner's yes, so it is the newest
older one that lies there, in the folder of this result. A pinned run is compared with the newest one that timed the same
chunks, and is never the last accepted run itself. A row with other chunks than last time is "moved" and is not judged
against it: its change may come from the place. A change smaller than the spread between the passes is no change.

Red: a limit is broken. Yellow: a chunk over 12 ms, a stage more than 10 % slower than in the last run on the same
chunks, or passes so far apart that such a change could hide between them. The same goes for the everyday benchmarks.
Yellow, and first on the page: another computer, Unity, seed or number of worker threads than in the last run, no row to
compare, or other programs that computed meanwhile. A yellow row wants a sentence of explanation: write it into the result
file under "explained", with the name the page shows ("Biome.Jungle/light"), and make the page again. Exit code of
report: 0 green or explained, 10 not, 2 refused.
"""
import argparse
import datetime
import html
import json
import os
import re
import statistics
import subprocess
import sys
from xml.etree import ElementTree

FORMAT = 1
STAGES = ["generation", "light", "colliders", "points"]
STAGE_NAMES = {"generation": "Generation", "light": "Light", "colliders": "Colliders", "points": "Point build"}
COUNTS = ["solid points", "transparent points", "foliage points", "cut-out points", "partitions with voxels",
          "partitions with points", "pages", "runs per column"]
CLASS = "Class."
ROUNDS = 20
RUNS = "Docs/Performance/runs"
NOT_GREEN = 10  # the exit code of a page with something red or yellow; Python itself ends with 1 when a script breaks

MEAN_GENERATION_MS = 10.0  # DEC-235, on the mean of the six classes
MEAN_LIGHT_MS = 3.0  # DEC-805, on the same mean
WARN_GENERATION_MS = 12.0  # DEC-1142
WARN_SLOWER = 0.10  # DEC-1142
BUSY_CORES = 0.5  # other programs that keep more than this busy are in the numbers; a resting computer stays under 0.3
WIDE = 0.10  # passes further apart than this can hide a change that wants an explanation
LEAST_CHANGE = 0.01  # below this a change is noise, however close the passes lie


class Refused(Exception):
    """The run cannot be reported; the message says why."""


# ---------------------------------------------------------------------------------------------------------- collect

def read(path):
    with open(path, encoding="utf-8-sig") as f:
        return json.load(f)


def quantile(samples, q):
    """Linear between the two nearest, as the Performance Testing package takes its median."""
    s = sorted(samples)
    at = (len(s) - 1) * q
    low = int(at)
    return s[low] + (s[min(low + 1, len(s) - 1)] - s[low]) * (at - low)


def cases_of(path):
    """The names of the tests of a TestResults.xml that ran; every one of them has to have passed."""
    names = []
    for case in ElementTree.parse(path).iter("test-case"):
        if case.get("result") == "Passed":
            names.append(case.get("name"))
        elif case.get("result") != "Skipped":  # an explicit test nobody asked for
            raise Refused(f"{os.path.basename(path)}: {case.get('name')} is {case.get('result')}")
    if not names:
        raise Refused(f"{os.path.basename(path)}: no test ran")
    return names


def groups_of(results):
    """Sample group name -> samples, over every test of a results file."""
    groups = {}
    for test in results["Results"]:
        for group in test["SampleGroups"]:
            if group["Name"] in groups:
                raise Refused(f"two tests write the sample group {group['Name']}")
            groups[group["Name"]] = group["Samples"]
    return groups


def collect(folder):
    run = read(os.path.join(folder, "run.json"))
    passes = [f"pass{n}" for n in range(1, run["passes"] + 1)]
    for name in passes:
        if not os.path.exists(os.path.join(folder, name, "done")):
            raise Refused(f"{name} is not finished")
    suites, everydays, samples, machine, unity = [], [], [], None, None
    for name in passes:
        passed = set(re.findall(r'Row\("([^"]+)"\)', " ".join(cases_of(os.path.join(folder, name, "suite.xml")))))
        suite = read(os.path.join(folder, name, "suite.json"))
        suites.append(groups_of(suite))
        everyday = os.path.join(folder, name, "everyday.json")
        everydays.append(groups_of(read(everyday)) if os.path.exists(everyday) else {})
        if os.path.exists(everyday):
            cases_of(os.path.join(folder, name, "everyday.xml"))
        samples.append(read(os.path.join(folder, name, "samples.json")))
        expected = {run["only"]} if run.get("only") else set(samples[-1]["all"])
        if not expected or passed != expected:
            raise Refused(f"{name}: rows without a passed test, or unknown ones: {', '.join(sorted(passed ^ expected))}")
        hardware = suite["Hardware"]  # without DeviceName: it may hold a person's name
        here = {"cpu": hardware["ProcessorType"].strip(), "threads": hardware["ProcessorCount"], "gpu": hardware["GraphicsDeviceName"].strip(),
                "memory_mb": hardware["SystemMemorySizeMB"], "os": re.sub(r"\s+", " ", hardware["OperatingSystem"]),
                "graphics_api": suite["Player"]["GraphicsApi"]}
        if machine not in (None, here) or unity not in (None, suite["Editor"]["Version"]):
            raise Refused(f"{name} ran on another machine or Unity version")
        machine, unity = here, suite["Editor"]["Version"]

    rows = {}
    for sample in samples[0]["samples"]:
        row = sample["row"]
        for name, others in zip(passes[1:], samples[1:]):
            other = next((s for s in others["samples"] if s["row"] == row), None)
            if other is None or other["chunks"] != sample["chunks"]:
                raise Refused(f"{name} timed other chunks for {row}")
        rows[row] = {"chunks": [[c["x"], c["z"]] for c in sample["chunks"]], "lost": sample.get("lost", []), "pinned": sample["pinned"], "ms": {}, "counts": {}}
        for stage in STAGES:
            timed = [suite.get(f"{row}/{stage}") for suite in suites]
            for name, times in zip(passes, timed):
                if times is None or len(times) < ROUNDS:
                    raise Refused(f"{name}: {row}/{stage} has {len(times or [])} of {ROUNDS} rounds")
            rows[row]["ms"][stage] = {"p50": [round(quantile(t, 0.5), 4) for t in timed], "p95": [round(quantile(t, 0.95), 4) for t in timed]}
        for count in COUNTS:
            values = [suite.get(f"{row}/{count}") for suite in suites]
            if None in values:
                raise Refused(f"{row} has no {count}")
            if len({v[0] for v in values}) > 1:
                raise Refused(f"{row}: the passes count other {count}: {', '.join(str(v[0]) for v in values)}")
            rows[row]["counts"][count] = round(values[0][0], 2)
    timed_rows = {name.split("/")[0] for suite in suites for name in suite}
    if timed_rows != set(rows):
        raise Refused(f"timed but not in the chunk list, or the other way round: {', '.join(sorted(timed_rows ^ set(rows)))}")
    if expected != set(rows):
        raise Refused(f"rows without a result: {', '.join(sorted(expected ^ set(rows)))}")

    everyday = {}
    for group in sorted(set().union(*everydays)):
        timed = [e.get(group) for e in everydays]
        if None in timed:
            raise Refused(f"only some passes ran the everyday benchmark {group}")
        everyday[group] = [round(quantile(t, 0.5), 5) for t in timed]
    return {"format": FORMAT, "date": run["date"], "commit": run["commit"], "branch": run.get("branch", ""), "unity": unity, "seed": samples[0]["seed"],
            "pinned": bool(run.get("pinned")), "workers": run.get("workers"), "passes": len(passes), "machine": machine,
            "try": bool(run.get("only") or run.get("dry") or not everyday or len(passes) < 2),
            "checks": run.get("checks", []), "others": run.get("others", []), "explained": {}, "rows": rows, "everyday": everyday}


def dump(value, indent=0, flat_below=2):
    """JSON with one row or benchmark per line, so that a change in git reads line by line."""
    if isinstance(value, dict) and value and indent < flat_below:
        pad = "  " * (indent + 1)
        body = ",\n".join(f"{pad}{json.dumps(k, ensure_ascii=False)}: {dump(v, indent + 1, flat_below)}" for k, v in value.items())
        return "{\n" + body + "\n" + "  " * indent + "}"
    return json.dumps(value, ensure_ascii=False)


# ------------------------------------------------------------------------------------------------------------ judge

class Value:
    """A number of one run: the mean of its passes and how far they lie apart."""

    def __init__(self, passes):
        self.ms = statistics.fmean(passes)
        self.spread = max(passes) - min(passes)


class Finding:
    def __init__(self, level, name, text, explained=None):
        self.level, self.name, self.text, self.explained = level, name, text, explained


def class_mean(run, stage):
    """The mean of the six classes, per pass: the number the gates speak of."""
    classes = [row["ms"][stage]["p50"] for name, row in run["rows"].items() if name.startswith(CLASS)]
    return Value([statistics.fmean(one) for one in zip(*classes)]) if classes else None


def change(new, old):
    """The change as a share, or 0.0 when it is not larger than what the passes of either run differ by."""
    delta = new.ms - old.ms
    return 0.0 if old.ms <= 0 or abs(delta) <= max(new.spread, old.spread) or abs(delta) < LEAST_CHANGE * old.ms else delta / old.ms


def slower_or_wide(new, old):
    """What wants an explanation about a time: slower than in the last run, or passes too far apart to tell."""
    by = change(new, old) if old else None
    why = [f"{by:+.0%} against the last run"] if by is not None and by > WARN_SLOWER else []
    apart = wide(new, old)
    return why + ([apart] if apart else [])


def wide(new, old):
    """Whether the passes lie too far apart to say that nothing got slower, and in which words."""
    if new.spread > WIDE * new.ms:
        return f"the passes differ by {new.spread / new.ms:.0%}: a change could hide between them"
    if old and new.ms - old.ms > WARN_SLOWER * old.ms and change(new, old) == 0.0:
        return f"{(new.ms - old.ms) / old.ms:+.0%} against the last run, but its passes differ by {old.spread / old.ms:.0%}"
    return None


class Judged:
    """A run beside an earlier one: the changes, what broke a limit and what wants an explanation."""

    def __init__(self, run, old=None):
        self.run, self.old = run, old
        self.values, self.changes, self.moved, self.findings = {}, {}, [], []
        explained = run.get("explained", {})
        for name, row in run["rows"].items():
            before = old["rows"].get(name) if old else None
            same = before is not None and before["chunks"] == row["chunks"]
            if before is not None and not same:
                self.moved.append(name)
            for stage in STAGES:
                value = self.values[name, stage] = Value(row["ms"][stage]["p50"])
                last = Value(before["ms"][stage]["p50"]) if same else None
                self.changes[name, stage] = change(value, last) if last else None
                why = []
                if stage == "generation" and value.ms > WARN_GENERATION_MS:
                    why.append(f"{value.ms:.2f} ms per chunk, over {WARN_GENERATION_MS:g} ms")
                why += slower_or_wide(value, last)
                if why:
                    key = f"{name}/{stage}"
                    self.findings.append(Finding("yellow", key, " and ".join(why), explained.get(key)))
            if row["lost"]:
                key = f"{name}/content"
                self.findings.append(Finding("yellow", key, f"the pinned chunks no longer hold {', '.join(row['lost'])}", explained.get(key)))

        self.means = {}
        for stage, limit in (("generation", MEAN_GENERATION_MS), ("light", MEAN_LIGHT_MS)):
            mean = self.means[stage] = class_mean(run, stage)
            if mean and mean.ms > limit:
                self.findings.append(Finding("red", f"Six classes/{stage}", f"{mean.ms:.2f} ms on the mean of the six classes, the limit is {limit:g} ms"))

        self.everyday = {}
        for name, passes in run.get("everyday", {}).items():
            before = old.get("everyday", {}).get(name) if old else None
            value, last = Value(passes), Value(before) if before else None
            self.everyday[name] = (value, change(value, last) if last else None)
            why = slower_or_wide(value, last)
            if why:
                self.findings.append(Finding("yellow", name, " and ".join(why), explained.get(name)))

        # What puts the whole comparison in doubt stands first.
        doubts = [(f"Run/{what}", text) for what, text in (comparable(run, old) if old else [])]
        if old and not self.compared:
            doubts.append(("Run/comparison", "no row stands on the chunks of the last run, so nothing was compared"))
        doubts += [(f"Run/{o['where']}", f"other programs kept {o['used'] / o['seconds']:.1f} processor cores busy, most of it {o['most']}")
                   for o in run.get("others", []) if o["used"] > BUSY_CORES * o["seconds"]]
        self.doubts = [Finding("yellow", name, text, explained.get(name)) for name, text in doubts]
        self.findings = self.doubts + self.findings
        self.findings.sort(key=lambda f: (f.level != "red", f.explained is not None))

    @property
    def compared(self):
        """How many rows stand beside themselves of the last run."""
        return sum(1 for name in self.run["rows"] if self.changes[name, STAGES[0]] is not None)

    @property
    def level(self):
        if any(f.level == "red" for f in self.findings):
            return "red"
        return "yellow" if any(not f.explained for f in self.findings) else "green"


def comparable(run, old):
    """What is not the same in two runs, so that their difference is not the code's alone: (what, then and now)."""
    pairs = [(what, old.get(key), run.get(key)) for key, what in (("unity", "Unity"), ("seed", "seed"), ("workers", "worker threads"))]
    pairs += [(what, old["machine"].get(key), run["machine"].get(key)) for key, what in (("cpu", "processor"), ("gpu", "graphics card"), ("graphics_api", "graphics API"))]
    return [(what, f"{then} in the last run, {now} in this one") for what, then, now in pairs if then != now]


def read_result(path):
    result = read(path)
    if result.get("format") != FORMAT:
        raise Refused(f"{path} has the format {result.get('format')}, this script reads {FORMAT}")
    return result


def accepted(folder):
    """The names of the results in this folder that lie on origin/master; outside a repository all of them."""
    git = subprocess.run(["git", "-C", folder, "ls-tree", "--name-only", "origin/master", "./"], capture_output=True, text=True, check=False)
    return {os.path.basename(line) for line in git.stdout.splitlines()} if git.returncode == 0 else set(os.listdir(folder))


def last_accepted(path):
    """The accepted result to compare this one with, or None."""
    folder, me = os.path.dirname(os.path.abspath(path)), read_result(path)
    older = []
    for name in sorted(accepted(folder) & set(os.listdir(folder)) - {os.path.basename(path)}):
        if name.endswith(".json"):
            other = read_result(os.path.join(folder, name))
            if other["date"] < me["date"] and not other["pinned"]:
                same = sum(other["rows"].get(n, {}).get("chunks") == row["chunks"] for n, row in me["rows"].items() if row["pinned"])
                older.append((same, other["date"], os.path.join(folder, name)))
    return max(older)[2] if older else None


# ------------------------------------------------------------------------------------------------------------- page

STYLE = """
:root{color-scheme:light;--page:#f6f6f4;--card:#ffffff;--ink:#191919;--soft:#5f5f5f;--line:#e2e2de;--bar:#257de0;--track:#efefed;--good:#0a7d1b;--warn:#8a5a00;--bad:#b92526;
--good-mark:#0aac23;--warn-mark:#fbb315;--bad-mark:#dc3c3d}
@media (prefers-color-scheme:dark){:root{color-scheme:dark;--page:#121212;--card:#191919;--ink:#efefef;--soft:#a6a6a6;--line:#303030;--bar:#338ced;--track:#262626;--good:#4cc95e;--warn:#fbb315;--bad:#f07a7b}}
*{box-sizing:border-box}body{margin:0;background:var(--page);color:var(--ink);font:15px/1.5 system-ui,"Segoe UI",sans-serif}
main{max-width:1180px;margin:0 auto;padding:32px 20px 64px}h1{font-size:26px;line-height:1.25;margin:0 0 4px}h2{font-size:18px;margin:36px 0 10px}h3{font-size:14px;margin:0 0 8px}
p{margin:0 0 10px;max-width:75ch}.soft{color:var(--soft)}.card{background:var(--card);border:1px solid var(--line);border-radius:8px;padding:16px}
.verdict{display:flex;gap:12px;align-items:flex-start;margin:20px 0}.mark{flex:none;width:14px;height:14px;border-radius:50%;margin-top:5px}
.green .mark,.mark.green{background:var(--good-mark)}.yellow .mark,.mark.yellow{background:var(--warn-mark)}.red .mark,.mark.red{background:var(--bad-mark)}
.verdict strong{font-size:17px}.grid{display:grid;gap:12px;grid-template-columns:repeat(auto-fit,minmax(200px,1fr))}.wide{grid-template-columns:repeat(auto-fit,minmax(440px,1fr))}
.tile b{display:block;font-size:26px;font-weight:600;line-height:1.3}.bars{display:grid;grid-template-columns:minmax(120px,auto) 1fr auto;gap:6px 10px;align-items:center;font-size:13px}
.track{height:10px;background:var(--track);border-radius:0 4px 4px 0;position:relative}.fill{height:100%;background:var(--bar);border-radius:0 4px 4px 0}
.scroll{overflow-x:auto}table{border-collapse:collapse;width:100%;font-size:13px}th,td{padding:5px 10px;text-align:right;white-space:nowrap;border-bottom:1px solid var(--line);font-variant-numeric:tabular-nums}
th:first-child,td:first-child{text-align:left}th{font-weight:600;color:var(--soft);vertical-align:bottom}th button{all:unset;cursor:pointer}th button:hover,th button:focus-visible{text-decoration:underline}
tr.group td{font-weight:600;padding-top:16px}.up{color:var(--bad)}.down{color:var(--good)}td.text,th.text{text-align:left;white-space:normal}
details{margin-top:14px}summary{cursor:pointer;font-weight:600}input{font:inherit;padding:6px 10px;border:1px solid var(--line);border-radius:6px;background:var(--card);color:var(--ink);width:260px;max-width:100%}
ul{margin:0;padding-left:20px}
"""

SCRIPT = """
const table=document.querySelector('#rows'),body=table.tBodies[0],all=[...body.rows];
const find=document.querySelector('#find'),heads=[...table.tHead.rows[0].cells];
let last=-1,down=true;
const show=()=>{const t=find.value.toLowerCase();all.forEach(r=>r.hidden=r.classList.contains('group')?!!t||last>=0:!r.cells[0].textContent.toLowerCase().includes(t))};
find.addEventListener('input',show);
table.tHead.querySelectorAll('button').forEach((b,i)=>b.addEventListener('click',()=>{
  heads.forEach(h=>h.removeAttribute('aria-sort'));
  if(i===0){all.forEach(r=>body.append(r));last=-1;show();return}
  down=last===i?!down:true;last=i;heads[i].setAttribute('aria-sort',down?'descending':'ascending');show();const v=r=>parseFloat(r.cells[i].dataset.v);
  all.filter(r=>!r.classList.contains('group')).sort((a,b)=>down?v(b)-v(a):v(a)-v(b)).forEach(r=>body.append(r))}));
"""

GROUPS = [("Class.", "The six classes"), ("Typical", "A typical chunk"), ("Biome.", "Biomes"), ("Volcanic.", "Volcanoes, islands, springs"), ("Cave.", "Caves"), ("Land.", "Rivers, coasts, rock")]
LABELS = {"green": "All within the limits", "yellow": "Wants an explanation", "red": "A limit is broken"}


def esc(text):
    return html.escape(str(text))


def percent(by):
    """A change as text with its colour; an arrow says the direction without the colour."""
    if by is None:
        return '<span class="soft">–</span>'
    if by == 0:
        return '<span class="soft">no change</span>'
    return f'<span class="{"up" if by > 0 else "down"}">{"▲" if by > 0 else "▼"} {abs(by):.1%}</span>'


def short(name):
    return name.split(".", 1)[-1].replace("_", " ")


def bars(items, unit="ms"):
    """Name, bar from zero and value; one hue, so no legend."""
    top = max((v for _, v in items), default=1) or 1
    return '<div class="bars">' + "".join(
        f'<span>{esc(name)}</span><span class="track" title="{esc(name)}: {value:.2f} {unit}"><span class="fill" style="display:block;width:{100 * value / top:.1f}%"></span></span><span>{value:.2f} {unit}</span>'
        for name, value in items) + "</div>"


def findings_html(judged):
    if not judged.findings:
        return ""
    lines = []
    for f in judged.findings:
        level = "green" if f.explained else f.level
        state = {"red": "Red", "yellow": "Yellow", "green": "Explained"}[level]
        lines.append(f'<tr><td><span class="mark {level}" style="display:inline-block;margin:0 6px 0 0;width:10px;height:10px"></span>{state}</td><td class="text">{esc(f.name)}</td>'
                     f'<td class="text">{esc(f.text)}</td><td class="text">{esc(f.explained or "")}</td></tr>')
    return ('<h2>Red and yellow</h2><div class="card scroll"><table><thead><tr><th>State</th><th class="text">Where</th><th class="text">What</th><th class="text">Explanation</th></tr></thead><tbody>'
            + "".join(lines) + "</tbody></table></div>")


def tiles(judged):
    run, out = judged.run, []
    for stage, limit in (("generation", MEAN_GENERATION_MS), ("light", MEAN_LIGHT_MS)):
        mean = judged.means[stage]
        if mean:
            old = class_mean(judged.old, stage) if judged.old and not any(n.startswith(CLASS) for n in judged.moved) else None
            out.append((f"{STAGE_NAMES[stage]}, mean of the six classes", f"{mean.ms:.2f} ms", f"limit {limit:g} ms · {percent(change(mean, old)) if old else 'nothing to compare with'}"))
    if "Typical" in run["rows"]:
        out.append(("A typical chunk, all four stages", f"{sum(judged.values['Typical', s].ms for s in STAGES):.2f} ms", "one thread, for information"))
    apart = [v.spread / v.ms for v in judged.values.values() if v.ms > 0]
    if run["passes"] > 1:
        out.append((f"Spread between the {run['passes']} passes", f"{statistics.median(apart):.1%}", f"in the middle; at most {max(apart):.1%}"))
    return '<div class="grid">' + "".join(f'<div class="card tile"><span class="soft">{esc(a)}</span><b>{esc(b)}</b><span class="soft">{c}</span></div>' for a, b, c in out) + "</div>"


def most_expensive(judged):
    cards = []
    for stage in STAGES:
        rows = sorted(((short(n), judged.values[n, stage].ms) for n in judged.run["rows"] if not n.startswith(CLASS)), key=lambda x: -x[1])[:5]
        cards.append(f'<div class="card"><h3>{STAGE_NAMES[stage]}, per chunk</h3>{bars(rows)}</div>')
    return '<h2>The five most expensive places per stage</h2><div class="grid wide">' + "".join(cards) + "</div>"


def row_table(judged):
    heads = ["Row"] + [h for s in STAGES for h in (f"{STAGE_NAMES[s]}<br>ms", "p95<br>ms", "change")] + ["Points", "Pages", "Runs per<br>column"]
    out = ['<h2>Every row</h2><p class="soft">Milliseconds per chunk on one thread: the median of the rounds, averaged over the passes. '
           "Click a head to sort, the first one for the first order.</p><p><input id=\"find\" type=\"search\" placeholder=\"Find a row\" aria-label=\"Find a row\"></p>"
           '<div class="card scroll"><table id="rows"><thead><tr>' + "".join(f"<th><button>{h}</button></th>" for h in heads) + "</tr></thead><tbody>"]
    left = list(judged.run["rows"])
    for prefix, title in GROUPS + [("", "Others")]:
        names = [n for n in left if n.startswith(prefix)]
        if not names:
            continue
        left = [n for n in left if n not in names]
        out.append(f'<tr class="group"><td colspan="{len(heads)}">{esc(title)}</td></tr>')
        for n in names:
            row = judged.run["rows"][n]
            cells = [f'<td data-v="0">{esc(short(n))}{" (moved)" if n in judged.moved else ""}</td>']
            for s in STAGES:
                value, by = judged.values[n, s], judged.changes[n, s]
                p95 = statistics.fmean(row["ms"][s]["p95"])
                cells += [f'<td data-v="{value.ms}" title="spread {value.spread:.2f} ms">{value.ms:.2f}</td>', f'<td data-v="{p95}" class="soft">{p95:.2f}</td>', f'<td data-v="{by or 0}">{percent(by)}</td>']
            points = sum(row["counts"][c] for c in COUNTS[:4])
            split = ", ".join(f"{c.split()[0]} {row['counts'][c]:,.0f}" for c in COUNTS[:4])
            cells += [f'<td data-v="{points}" title="{split}">{points:,.0f}</td>', f'<td data-v="{row["counts"]["pages"]}">{row["counts"]["pages"]:.0f}</td>',
                      f'<td data-v="{row["counts"]["runs per column"]}">{row["counts"]["runs per column"]:.1f}</td>']
            out.append("<tr>" + "".join(cells) + "</tr>")
    out.append("</tbody></table></div>")
    return "".join(out)


def notes(judged, against):
    run, lines = judged.run, []
    if judged.old:
        lines.append(f"Compared with the run of {judged.old['date'][:10]} on {judged.old['commit'][:8]} ({against}).")
        old_everyday, new_everyday = set(judged.old.get("everyday", {})), set(run.get("everyday", {}))
        if new_everyday and old_everyday - new_everyday:
            lines.append(f"Everyday benchmarks that are gone: {', '.join(sorted(old_everyday - new_everyday))}.")
        if judged.moved:
            lines.append(f"Moved, so not judged against the last run: {', '.join(judged.moved)}. The world changed there, so the suite took other chunks. "
                         "To see whether the code or the place made a difference, time the old chunk list on this version (a pinned run).")
        gone, new = sorted(set(judged.old["rows"]) - set(run["rows"])), sorted(set(run["rows"]) - set(judged.old["rows"]))
        if new:
            lines.append(f"New rows: {', '.join(new)}.")
        if gone:
            lines.append(f"Rows that are gone: {', '.join(gone)}.")
    else:
        lines.append("There is no earlier run to compare with: this one is the first reference.")
    if not run.get("everyday"):
        lines.append("The everyday benchmarks did not run.")
    if run["pinned"]:
        searched = [n for n, row in run["rows"].items() if not row["pinned"]]
        lines.append("The chunks were pinned: taken from an earlier run, not searched" + (f", but for the rows that one did not have: {', '.join(searched)}." if searched else "."))
    if run["passes"] < 2:
        lines.append("Only one pass: the spread is unknown, so small changes may be chance.")
    lines += run.get("checks", [])
    lines += [f"{o['where']}: other programs used {o['used']} s of processor time in {o['seconds']} s, most of it {o['most']}." for o in run.get("others", [])]
    lines.append("The frame times of the finished game (at most 8.33 ms at p95) are not part of this run.")
    lines.append("What a volcanic feature costs its own chunks (at most 1 ms, DEC-541) is not a row here: DensityChunkBenchmark times it with and without the features, on request.")
    m = run["machine"]
    where = f"{m['cpu']} ({m['threads']} threads), {m['gpu']}, {m['memory_mb'] / 1024:.0f} GB, {m['os']}, Unity {run['unity']}, {m['graphics_api']}, seed {run['seed']}, {run['passes']} passes"
    everyday = "".join(f'<tr><td>{esc(n)}</td><td>{v.ms:.4g}</td><td>{percent(by)}</td></tr>' for n, (v, by) in judged.everyday.items())
    return ('<h2>Notes</h2><div class="card"><ul>' + "".join(f"<li>{esc(x)}</li>" for x in lines) + "</ul>"
            f'<details><summary>Machine and settings</summary><p>{esc(where)}. Commit {esc(run["commit"])}.</p></details>'
            + (f'<details><summary>The everyday benchmarks</summary><div class="scroll"><table><thead><tr><th>Benchmark</th><th>median</th><th>change</th></tr></thead><tbody>{everyday}</tbody></table></div></details>' if everyday else "")
            + "</div>")


def verdict(judged):
    red = sum(f.level == "red" for f in judged.findings)
    open_, told = sum(f.level == "yellow" and not f.explained for f in judged.findings), sum(bool(f.explained) for f in judged.findings)
    text = f"{len(judged.run['rows'])} rows timed. " + (f"{red} red, {open_} yellow without an explanation, {told} explained." if judged.findings else "Nothing red, nothing yellow.")
    if judged.old:
        gone = len(set(judged.old["rows"]) - set(judged.run["rows"]))
        text += f" {judged.compared} rows compared with the last run, {len(judged.moved)} moved" + (f", {gone} gone." if gone else ".")
    else:
        text += " Nothing to compare with."
    if any(not f.explained for f in judged.doubts):
        text += " Read first: " + "; ".join(f"{f.name.split('/', 1)[-1]}: {f.text}" for f in judged.doubts if not f.explained) + "."
    return f'<div class="card verdict {judged.level}"><span class="mark"></span><div><strong>{LABELS[judged.level]}</strong><br>{esc(text)}</div></div>'


def page(judged, against=""):
    run = judged.run
    day = datetime.date.fromisoformat(run["date"][:10])
    return ("<!DOCTYPE html>\n<html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">"
            f"<title>Performance suite {day}</title><style>{STYLE}</style></head><body><main>"
            f'<h1>Performance suite</h1><p class="soft">{day.day} {day:%B %Y}, commit {esc(run["commit"][:8])}</p>'
            + verdict(judged) + tiles(judged) + findings_html(judged) + most_expensive(judged) + row_table(judged) + notes(judged, against)
            + f"</main><script>{SCRIPT}</script></body></html>\n")


# ------------------------------------------------------------------------------------------------------------- main

def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)
    commands.add_parser("check").add_argument("xml")
    c = commands.add_parser("collect")
    c.add_argument("folder")
    c.add_argument("--out", help=f"instead of {RUNS}")
    r = commands.add_parser("report")
    r.add_argument("result")
    r.add_argument("--against")
    r.add_argument("--alone", action="store_true", help="compare with nothing")
    r.add_argument("--html")
    args = parser.parse_args(argv)
    try:
        if args.command == "check":
            print(f"{len(cases_of(args.xml))} tests passed")
            return 0
        if args.command == "collect":
            result = collect(args.folder)
            if result["try"] and not args.out:
                raise Refused(f"a try, not a result for {RUNS}: a whole run has every row, two passes and the everyday benchmarks")
            folder = args.out or RUNS
            os.makedirs(folder, exist_ok=True)
            path = os.path.join(folder, f"{result['date'][:10]}-{result['commit'][:8]}{'-pinned' if result['pinned'] else ''}.json")
            if os.path.exists(path):
                raise Refused(f"{path} exists already; move it away first")
            with open(path, "w", encoding="utf-8", newline="\n") as f:
                f.write(dump(result) + "\n")
            print(path)
            return 0
        against = None if args.alone else args.against or last_accepted(args.result)
        judged = Judged(read_result(args.result), read_result(against) if against else None)
        out = args.html or os.path.splitext(args.result)[0] + ".html"
        with open(out, "w", encoding="utf-8", newline="\n") as f:
            f.write(page(judged, os.path.basename(against) if against else ""))
        print(f"{judged.level}: {out}")
        for f in judged.findings:
            print(f"  {'explained' if f.explained else f.level}  {f.name}: {f.text}")
        return 0 if judged.level == "green" else NOT_GREEN
    except (Refused, FileNotFoundError, KeyError, ElementTree.ParseError, json.JSONDecodeError) as e:
        print(f"refused: {e if isinstance(e, Refused) else repr(e)}", file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())

"""Picks the Unity tests a pull request needs from the files it changes, prints the commands, and runs them.

    python Docs/Tools/select_tests.py                     what this branch needs against origin/master, and why
    python Docs/Tools/select_tests.py --run --name <session>
                                                          the same, and runs it, never on the screen, when the queue, the
                                                          number of open Unitys and the free memory allow it; takes a free
                                                          lock line first (or --line EDITOR2) and frees it at the end
    python Docs/Tools/select_tests.py --tested <commit>   what must run again since the commit the tests ran on
    python Docs/Tools/select_tests.py --range A..B        what the changes from A to B need (a merged pull request: M^1..M)
    python Docs/Tools/select_tests.py --files a.cs b.json what these files need
    python Docs/Tools/select_tests.py --results r.xml     counts, failures and tests that have grown over 5 s
    python Docs/Tools/select_tests.py --big --name <session>
                                                          the daily run: every test that may run beside others, one line in
                                                          the daily log. --timing: its other part, the benchmarks and the
                                                          timing gates, alone on the PC and on the screen, only with the
                                                          owner's yes. --window: both parts. --dry: only says what it would do
    python Docs/Tools/select_tests.py --check             whether test_areas.json fits the files of the repository

The file map is test_areas.json beside this script. A file no rule names picks everything, never less. On top of the map,
a changed type brings the tests of every area whose fixtures name it, unless its rule says "users": "ignored". --run and --big start Unity, so they need an Editor
slot (skill editor-queue-timing); the rules for pull requests are in the skill unity-tests. The queue and the daily log lie in
the folder infinitile of the git folder that all worktrees share, and are made when they are missing; editor_queue.py shows and
changes the queue.
"""
import argparse
import ctypes
import datetime
import html
import json
import math
import os
import re
import subprocess
import sys
import time

import quiet_unity

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(HERE))
RULES = os.path.join(HERE, "test_areas.json")
TESTS = "Assets/Engine/Tests/EditMode/"
KEEP_DAYS = 7  # how long a line stays in the log of queue.md
NEW_QUEUE = """# Who may start a Unity on this PC

All worktrees share this file. Look at it and change it with `python Docs/Tools/editor_queue.py`; the rules are in the skill
editor-queue-timing. Start a Unity only while a line names your session. The word `timing` on a line: nothing else may start.
`LIMIT: 1` above the lines: only one Unity at a time.

EDITOR: FREE
EDITOR2: FREE
EDITOR3: FREE
EDITOR4: FREE

## Log (lines older than a week are cut)

"""
NEW_LOG = """# The daily run (select_tests.py --big)

A release needs GREEN for its commit, or for one that differs only in documents, skills and tools.

"""

def read_areas():
    """The areas of TestAreas.cs: those of every code change, those of the world, and those that run only when a rule names them."""
    with open(os.path.join(ROOT, TESTS, "TestAreas.cs"), encoding="utf-8-sig") as file:
        names = re.findall(r"public const string (\w+) = Prefix \+", file.read())
    with open(RULES, encoding="utf-8") as file:
        rules = json.load(file)
    world, named = rules["world"], rules["only_named"]
    return [a for a in names if a not in world + named], [a for a in names if a in world], [a for a in names if a in named]


BASE, WORLD, NAMED = read_areas()  # every code change runs the plain tests of BASE; those of WORLD only a change to the world
AREAS = BASE + WORLD + NAMED
PARTS = {"Smoke", "PlayMode", "Window", "World", "WholeWorld", "All", "Fixture"} | set(AREAS)
SLOW_SECONDS = 5.0
MOST_UNITYS, FREE_GB = 4, 6  # how many may run at once, and the memory a start needs (skill editor-queue-timing)
WAITS, RUNS, SECOND = "timing, waits until it is alone", "timing, runs now", "waits for the timing on"  # what a timing writes on its lock line
HOLD = "timing, keeps the PC until it is freed"  # a timing of several parts, taken with editor_queue.py
HEAVY = ("infinitile.exe", "bee_backend.exe")  # what a timing cannot have beside it either: the game and Unity's compiler
SLOW_TEST = re.compile(r"^\s*(?:\[[^\]\n]*\]\s*)*\[(?:[^\]\n]*,\s*)?SlowTest\b", re.M)
BATCH, EDITOR, SCREEN = "no window", "a whole Editor on the hidden desktop", "an Editor on the screen, which takes the focus"  # how a run starts
NOT_EXPLICIT = "!^Slow$;!^SlowPlayMode$;!^Window$;!^Gate$;!^Report$"
# What an Editor rewrites on its own (skill pr-workflow): not a change as long as nobody commits it.
CHURN = re.compile(r"^ProjectSettings/|\.mat$|/PC_RPAsset\.asset$|/UniversalRenderPipelineGlobalSettings\.asset$|^Assets/InitTestScene")


def git(*args):
    return subprocess.run(["git", "-c", "core.quotepath=off", *args], cwd=ROOT, capture_output=True, check=True).stdout.decode("utf-8")


# ---- The map ---------------------------------------------------------------------------------------------------------

def pattern(glob):
    """* stays inside a folder, ** does not. TestAreasTests reads the rules the same way."""
    return re.compile("^" + re.escape(glob).replace(r"\*\*", ".*").replace(r"\*", "[^/]*") + "$")


def load_rules():
    with open(RULES, encoding="utf-8") as file:
        rules = json.load(file)["rules"]
    for rule in rules:
        rule["match"] = pattern(rule["path"])
    return rules


def rule_of(path, rules):
    """The rule of a file; a .meta file goes with its asset, a folder's with what lies in the folder."""
    if path.endswith(".meta"):
        path = path[:-5]
        if os.path.isdir(os.path.join(ROOT, path)):
            path += "/"
    return next((r for r in rules if r["match"].match(path)), None)


def read(path):
    try:
        with open(os.path.join(ROOT, path), encoding="utf-8-sig") as file:
            return re.sub(r"//[^\n]*", "", file.read())
    except (OSError, UnicodeDecodeError):
        return ""


def area_of_fixture(path):
    """The area of a fixture; one split over files has it in the main one (XTests.Edits.cs -> XTests.cs)."""
    folder, name = os.path.split(path)
    for file in (path, f"{folder}/{name.split('.')[0]}.cs"):
        found = re.search(r"\[Category\(TestAreas\.(\w+)\)\]", read(file))
        if found:
            return found.group(1)
    return None


def marked_tests(folder, mark):
    """Every test method under a mark in the source, as Fixture.Method -> file."""
    found = {}
    for path in git("ls-files", "--cached", "--others", "--exclude-standard", folder + "*.cs").splitlines():
        text = read(path)
        for at in mark.finditer(text):
            method = re.search(r"\bpublic\s+(?:[\w<>]+\s+)+(\w+)\s*\(", text[at.end():])
            if method:
                found[f"{os.path.basename(path).split('.')[0]}.{method.group(1)}"] = path
    return found


def slow_tests():
    """Every slow test the fixtures hold, as Fixture.Method -> area."""
    return {name: area_of_fixture(path) for name, path in marked_tests(TESTS, SLOW_TEST).items()}


def play_mode_tests(tier):
    """The explicit PlayMode tests of a tier, Window or Slow."""
    return set(marked_tests(TESTS.replace("EditMode", "PlayMode"), re.compile(rf"\[Category\(PlayModeTestTiers\.{tier}\)")))


def areas_with_slow_tests():
    return set(slow_tests().values())


def missing_tests(name, category, results):
    """What a run was asked for and does not show as passed or failed, or None: Unity leaves tests out without a word."""
    ran = {f"{c['classname'].split('.')[-1]}.{c['methodname']}" for c in results.cases if c["result"] in ("Passed", "Failed") and "methodname" in c}
    if name in ("Slow", "SlowPlayMode", "Window"):
        slow = slow_tests()
        wanted = play_mode_tests(name.replace("PlayMode", "")) if name != "Slow" else {n for n, area in slow.items() if re.search(category, "Slow") or re.search(category, f"Slow{area}")}
        missing = sorted(wanted - ran)
        return f"{len(missing)} of {len(wanted)} {name.lower()} tests did not run: {', '.join(missing)}" if missing else None
    if name == "EditMode":
        have = {area_of_fixture(f"{TESTS}{fixture}.cs") for fixture in {n.split(".")[0] for n in ran}}
        missing = [a for a in AREAS if re.search(category.split(";")[0], "Area" + a) and a not in have]
        return f"no test ran of {', '.join(missing)}" if missing else None
    return None


class Uses:
    """Which world areas have a fixture that names a type; the generator's own code counts as all of them."""

    def __init__(self):
        self.words = None

    def load(self):
        self.words = {}
        for path in git("ls-files", "--cached", "--others", "--exclude-standard", TESTS + "*.cs", "Assets/Engine/Scripts/WorldGen/*.cs", "Assets/Engine/Editor/WorldGen/*.cs").splitlines():
            area = area_of_fixture(path) if path.startswith(TESTS) else "World"
            if area in WORLD or area == "World":
                self.words[path] = (area, set(re.findall(r"\w+", read(path))))

    def of(self, path):
        if self.words is None:
            self.load()
        types = set(re.findall(r"^(?: {4}|\t)?(?:public|internal)\s+(?:(?:static|sealed|abstract|unsafe|partial|readonly|ref)\s+)*(?:class|struct|enum|interface)\s+(\w+)", read(path), re.M))
        found = {}
        for user, (area, words) in self.words.items():
            if user != path and types & words:
                found.setdefault(area, (sorted(types & words)[0], os.path.basename(user)))
        return found


# ---- The selection ---------------------------------------------------------------------------------------------------

class Selection:
    def __init__(self):
        self.parts = {}  # what to run: the reasons, reason -> files
        self.own = {}  # file -> the areas it belongs to, "All" for a shared one
        self.has_slow = areas_with_slow_tests()

    def add(self, part, why, path):
        if part.startswith("Slow") and part[4:] not in self.has_slow:
            return
        files = self.parts.setdefault(part, {}).setdefault(why, [])
        if path not in files:
            files.append(path)

    def areas(self):
        return [a for a in AREAS if a in self.parts]

    def slow(self):
        return [a for a in AREAS if "Slow" + a in self.parts]


def select(paths, rules=None):
    rules, uses, s = rules or load_rules(), Uses(), Selection()
    for path in paths:
        rule = rule_of(path, rules)
        run, why = (list(rule["run"]), rule["why"]) if rule else (["All"], "no rule in test_areas.json names the file")
        fixture = "Fixture" in run
        if fixture:
            area = area_of_fixture(path)
            gone = not os.path.exists(os.path.join(ROOT, path))
            run = [area] if area else ["Engine"] if gone else ["All"]
        for word in run:
            if word in ("World", "WholeWorld", "All"):
                for part in WORLD + ["PlayMode"] + (["Slow" + a for a in WORLD] if word == "WholeWorld" else []):
                    s.add(part, why, path)
            elif word in AREAS:
                s.add(word, why, path)
                if not fixture or SLOW_TEST.search(read(path)):
                    s.add("Slow" + word, why, path)
            else:
                s.add(word, why, path)
        if run and run != ["Smoke", "ChunkHash"]:
            for area in BASE:
                s.add(area, "every code change", path)
        named = {}
        if path.endswith(".cs") and run and not (rule and rule.get("users") == "ignored") and not {"World", "WholeWorld", "All"} & set(run) and (fixture or not path.startswith("Assets/Engine/Tests/")):
            named = uses.of(path)
            for area, (name, user) in named.items():
                for part in WORLD if area == "World" else [area]:
                    s.add(part, f"{user} uses {name}", path)
        s.own[path] = belongs_to(run, named)
    return s


def belongs_to(run, named=()):
    if "All" in run:
        return {"All"}
    areas = {w for w in run if w in AREAS or w in ("Smoke", "PlayMode")} | {a for a in named if a in WORLD}
    if "World" in named or "WholeWorld" in run or "World" in run and not areas & set(WORLD):
        areas |= set(WORLD)
    return areas - {"ChunkHash"} if len(areas) > 1 else areas


def uncommitted():
    return git("diff", "--name-only", "--no-renames", "HEAD").splitlines() + git("ls-files", "--others", "--exclude-standard").splitlines()


def again(tested, own_paths, rules):
    """What to repeat for a branch whose tests ran on another commit. What is not committed counts as later."""
    committed = git("diff", "--name-only", "--no-renames", tested, "HEAD").splitlines()
    return repeat(set(own_paths), sorted(set(committed + [p for p in uncommitted() if p in own_paths or not CHURN.search(p)])), rules)


def repeat(own_paths, since, rules):
    """The branch's own later changes in full. What came in from master repeats all parts of the branch when it is shared or
    in an area of the branch, and only its own area when the branch is what is shared."""
    s = select([p for p in since if p in own_paths], rules)
    mine, incoming = select(sorted(own_paths), rules), select([p for p in since if p not in own_paths], rules)
    areas = set().union(*mine.own.values())
    for path, theirs in incoming.own.items():
        if not theirs or not areas:
            continue
        if "All" in theirs or theirs & areas or areas == {"Smoke"}:
            parts = list(mine.parts)
        elif "Smoke" in theirs:
            parts = ["Smoke", "ChunkHash"]
        elif "All" in areas:
            parts = [*theirs, *("Slow" + a for a in theirs), "ChunkHash"] + (["PlayMode", "Window"] if theirs - set(WORLD) else [])
            parts = [p for p in parts if p in mine.parts]
        else:
            parts = ["ChunkHash"] if theirs & set(WORLD) and areas & set(WORLD) else []
        for part in parts:
            s.add(part, f"came in from master ({', '.join(sorted(theirs))})", path)
    return s


# ---- The commands ----------------------------------------------------------------------------------------------------

def unity_runs(s):
    """[(name, platform, assembly, category filter, how it starts)]. Unity skips every explicit test, silently, when the
    filter leaves out anything with "!", so the slow tests and the window tests have a run of their own without one."""
    runs = []
    wanted = (["Smoke"] if "Smoke" in s.parts else []) + ["Area" + a for a in s.areas()]
    if wanted:
        runs.append(("EditMode", "EditMode", "Engine.Tests.EditMode", f"^({'|'.join(wanted)})$;{NOT_EXPLICIT}", BATCH))
    if s.slow():
        runs.append(("Slow", "EditMode", "Engine.Tests.EditMode", f"^Slow({'|'.join(s.slow())})$", BATCH))
    if "PlayMode" in s.parts:  # the PlayMode tests of an area like Body have the area's name as their category
        without = "".join(f";!^Area{a}$" for a in NAMED if a not in s.parts)
        runs.append(("PlayMode", "PlayMode", "Engine.Tests.PlayMode", NOT_EXPLICIT + without, BATCH))
    if "Window" in s.parts:
        runs.append(("Window", "PlayMode", "Engine.Tests.PlayMode", "^Window$", EDITOR))
    return runs


def minutes(s):
    """About how long the runs take on a calm PC, with the starts of Unity."""
    with open(RULES, encoding="utf-8") as file:
        known = json.load(file)["seconds"]
    wanted = s.areas() + (["Smoke"] if "Smoke" in s.parts and "Engine" not in s.parts else [])
    seconds = 40 + sum(known.get(a, [5, 0])[0] for a in wanted) + (25 if set(WORLD) & set(wanted) else 0) if wanted else 0
    seconds += 25 + sum(known.get(a, [0, 10])[1] for a in s.slow()) if s.slow() else 0
    seconds += 170 + sum(known.get(a + "PlayMode", [0])[0] for a in NAMED if a in s.parts) if "PlayMode" in s.parts else 0
    return (seconds + (110 if "Window" in s.parts else 0)) / 60


def command(run, folder):
    name, platform, assembly, category, how = run
    return [quiet_unity.unity_exe(), *(["-batchmode"] if how == BATCH else []), "-projectPath", ROOT, "-runTests", "-testPlatform", platform, "-assemblyNames", assembly,
            "-testCategory", category, "-testResults", os.path.join(folder, name + ".xml"), "-logFile", os.path.join(folder, name + ".log")]


def shown_command(args, how=BATCH):
    """The command as one line for the shell. All but a run on the screen go through quiet_unity.py, so that they cannot take the focus."""
    if how != SCREEN:
        args = ["python", os.path.join(HERE, "quiet_unity.py"), *(["--editor"] if how == EDITOR else []), *(a for a in args[1:] if a != "-batchmode")]
    return " ".join(a if re.fullmatch(r"[\w.-]+", a) else f'"{a}"' for a in args)


def start_unity(args, how=BATCH):
    if how != SCREEN:
        return quiet_unity.QuietProcess(args, editor=how == EDITOR)
    return subprocess.Popen(args, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)


def open_editor_commands(s):
    """The same through an Editor that is already open: its runner takes one category at a time."""
    line = "unity cmd test run --mode {} --filter {} --filter-type category{} --async-tests true --timeout 1800"
    if set(s.areas()) >= set(BASE + WORLD):
        yield "unity cmd test run --mode editor --filter Engine.Tests.EditMode --async-tests true --timeout 1800"
    else:
        for category in (["Smoke"] if "Smoke" in s.parts and "Engine" not in s.parts else []) + ["Area" + a for a in s.areas()]:
            yield line.format("editor", category, "")
    if len(s.slow()) > 1 and len(s.slow()) == len(s.has_slow):
        yield line.format("editor", "Slow", " --include-explicit true")
    else:
        for area in s.slow():
            yield line.format("editor", "Slow" + area, " --include-explicit true")
    if "PlayMode" in s.parts:
        yield "unity cmd test run --mode playmode --async-tests true --timeout 3000"
    if "Window" in s.parts:
        yield line.format("playmode", "Window", " --include-explicit true")


def left_out(s):
    """What the change does not run, for the pull request's text."""
    plain, slow = [a for a in AREAS if a not in s.areas()], [a for a in AREAS if a in s.has_slow and a not in s.slow()]
    lost = [f"the plain tests of {', '.join(plain)}" + (" outside Smoke" if "Smoke" in s.parts else "")] if plain else []
    lost += [f"the slow tests of {', '.join(slow)}"] if slow else []
    lost += ["the slow PlayMode tests"] if "PlayMode" in s.parts else ["PlayMode"]
    lost += [] if "Window" in s.parts else ["the window tests"]
    return lost + ["the timing gates and benchmarks"]


def report(s, folder, again=False):
    if not s.parts:
        print("Nothing to repeat." if again else "No Unity test needed: only documents, skills or tools changed.")
        return
    shown = {}
    for part, reasons in s.parts.items():
        shown.setdefault(json.dumps(reasons, sort_keys=True), []).append(part)
    print("Tests to run, and why:")
    for key, parts in shown.items():
        print("  " + ", ".join(parts))
        for why, files in json.loads(key).items():
            print(f"      {why}: {', '.join(files[:3])}{f' and {len(files) - 3} more' if len(files) > 3 else ''}")
    print(f"About {math.ceil(minutes(s))} min on a calm PC")
    print(f"Left to the daily run: {'; '.join(left_out(s))}")
    changed = sorted({p for p in s.own if p.endswith(".cs") and p.startswith("Assets/Engine/Tests/") and re.search(r"Performance\]|Tiers\.(?:Gate|Report)\b", read(p)) and "Tiers.cs" not in p})
    if changed:
        print(f"Changed, but its benchmarks, gates or reports are not run here; run the changed ones yourself: {', '.join(changed)}")
    print("\nWithout the screen and the focus (--run does this, one after the other; needs an Editor slot):")
    for run in unity_runs(s):
        print("  " + shown_command(command(run, folder), run[4]))
    print("\nOr in an Editor that is already open on this worktree (poll `unity cmd test status` between them):")
    for line in open_editor_commands(s):
        print("  " + line)


# ---- Running ---------------------------------------------------------------------------------------------------------

def cpu_seconds(process):
    times = [ctypes.c_ulonglong() for _ in range(4)]
    if not ctypes.windll.kernel32.GetProcessTimes(ctypes.c_void_p(int(process._handle)), *(ctypes.byref(t) for t in times)):
        return time.monotonic()
    return (times[2].value + times[3].value) / 1e7


def compile_errors(log):
    if not os.path.exists(log):
        return []
    with open(log, encoding="utf-8", errors="replace") as file:
        return sorted(set(re.findall(r".*(?:error CS\d+|Burst error).*", file.read())))[:20]


def run_unity(args, minutes, how=BATCH, stall=240):
    """Runs Unity and stops it when it stands still or takes too long. Returns seconds and what went wrong, or None."""
    log, xml = args[args.index("-logFile") + 1], args[args.index("-testResults") + 1]
    os.makedirs(os.path.dirname(xml), exist_ok=True)
    for old in (log, xml):
        if os.path.exists(old):
            os.remove(old)
    start = moved = looked = time.monotonic()
    process, cpu, size = start_unity(args, how), 0.0, 0
    problem = None
    try:
        while process.poll() is None and problem is None:
            time.sleep(1)
            now = time.monotonic()
            if now - looked >= 20:  # an idle Unity uses a little time too, so it counts from 2 s in 20 s
                now_cpu, now_size = cpu_seconds(process), os.path.getsize(log) if os.path.exists(log) else 0
                if now_cpu - cpu > 2 or now_size != size:
                    moved = now
                cpu, size, looked = now_cpu, now_size, now
            if now - moved > stall:
                problem = f"stood still for {stall} s"
            elif now - start > minutes * 60:
                problem = f"took longer than {minutes} min"
    finally:
        if process.poll() is None:  # also when this script is stopped: no Unity stays behind in the slot
            process.kill()
            process.wait()
    if problem is None and not os.path.exists(xml):
        problem = f"no results (exit code {process.returncode}; see {log})" + "".join("\n    " + line for line in compile_errors(log))
    if problem is None and process.returncode and not Results(xml).failed():
        problem = f"exit code {process.returncode} without a failed test; see {log}"
    print("  memory at its peak: {:.1f} GB in RAM, {:.1f} GB reserved".format(*peak_gb(process)), flush=True)
    return time.monotonic() - start, problem


class Results:
    def __init__(self, path):
        with open(path, encoding="utf-8-sig") as file:
            text = file.read()
        self.cases = []
        # A method with cases has its categories on the suite above them.
        above = {}
        for tag in re.finditer(r'<test-suite type="ParameterizedMethod"[^>]*fullname="([^"]*)"[^>]*>\s*<properties>(.*?)</properties>', text, re.S):
            above[html.unescape(tag.group(1))] = re.findall(r'name="Category" value="([^"]*)"', tag.group(2))
        for tag in re.finditer(r"<test-case [^>]*?/?>", text):
            a = {k: html.unescape(v) for k, v in re.findall(r'([\w-]+)="([^"]*)"', tag.group(0))}
            body = "" if tag.group(0).endswith("/>") else text[tag.end():text.find("</test-case>", tag.end())]
            a["seconds"] = float((a.get("duration") or "0").replace(",", "."))
            a["categories"] = re.findall(r'<property name="Category" value="([^"]*)"', body) + above.get(f"{a.get('classname')}.{a.get('methodname')}", [])
            message = re.search(r"<message>(?:<!\[CDATA\[)?(.*?)(?:\]\]>)?</message>", body, re.S)
            a["message"] = message.group(1).strip() if message else ""
            output = re.search(r"<output>(?:<!\[CDATA\[)?(.*?)(?:\]\]>)?</output>", body, re.S)
            a["output"] = output.group(1) if output else ""
            self.cases.append(a)
        # A set-up or tear-down that fails after its tests is only in the suite.
        for tag in re.finditer(r'<test-suite [^>]*result="Failed"[^>]*>', text):
            a = {k: html.unescape(v) for k, v in re.findall(r'([\w-]+)="([^"]*)"', tag.group(0))}
            if a.get("site") not in (None, "Child", "Parent") or a.get("label") == "Invalid":
                message = re.search(r"<message>(?:<!\[CDATA\[)?(.*?)(?:\]\]>)?</message>", text[tag.end():], re.S)
                self.cases.append({"fullname": f"{a.get('fullname')} ({a.get('site') or a['label']})", "result": "Failed", "seconds": 0.0, "categories": [], "message": message.group(1).strip() if message else ""})

    def count(self, result):
        return sum(c["result"] == result for c in self.cases)

    def failed(self):
        return [c for c in self.cases if c["result"] == "Failed"]

    def grown(self):
        """Plain EditMode tests of 5 s or more."""
        return sorted((c for c in self.cases if c["seconds"] >= SLOW_SECONDS and "EditMode" in c["fullname"] and "Slow" not in c["categories"] and "Report" not in c["categories"]),
                      key=lambda c: -c["seconds"])

    def text(self):
        return f"{len(self.cases)} total, {self.count('Passed')} passed, {len(self.failed())} failed, {self.count('Skipped') + self.count('Inconclusive')} skipped, tests {sum(c['seconds'] for c in self.cases):.0f} s"


def show_results(path):
    r = Results(path)
    print(f"{os.path.basename(path)}: {r.text()}")
    for case in r.failed():
        print(f"  FAILED {case['fullname']}: {case['message'][:400]}")
    if r.grown():
        print("  5 s or more, not in Slow: make them faster or mark them [SlowTest] (skill unity-tests):")
        for case in r.grown():
            print(f"    {case['seconds']:6.1f} s  {case['fullname']}")
    return r


def show_gates(results):
    """The timing gates one by one, with the lines of their output that hold a p95."""
    for case in results.cases:
        print(f"  {case['result']:<8}{case['seconds']:6.1f} s  {case['fullname']}")
        for line in [line for line in case.get("output", "").splitlines() if "p95" in line][:6]:
            print(f"      {line.strip()[:220]}")


class ProcessEntry(ctypes.Structure):
    _fields_ = [("size", ctypes.c_uint32), ("usage", ctypes.c_uint32), ("id", ctypes.c_uint32), ("heap", ctypes.c_size_t), ("module", ctypes.c_uint32),
                ("threads", ctypes.c_uint32), ("parent", ctypes.c_uint32), ("priority", ctypes.c_long), ("flags", ctypes.c_uint32), ("name", ctypes.c_wchar * 260)]


class MemoryStatus(ctypes.Structure):
    _fields_ = [("size", ctypes.c_uint32), ("load", ctypes.c_uint32)] + [(n, ctypes.c_uint64) for n in ("total", "free", "total_page", "free_page", "total_virtual", "free_virtual", "extended")]


class MemoryCounters(ctypes.Structure):
    _fields_ = [("size", ctypes.c_uint32), ("faults", ctypes.c_uint32)] + [(n, ctypes.c_size_t) for n in ("peak_working", "working", "a", "b", "c", "d", "pagefile", "peak_pagefile")]


def running_unitys():
    """The ids of the running Unitys. Their import workers are started by a Unity themselves and do not count."""
    kernel, entry, found = ctypes.windll.kernel32, ProcessEntry(), {}
    kernel.CreateToolhelp32Snapshot.restype = ctypes.c_void_p
    snapshot = ctypes.c_void_p(kernel.CreateToolhelp32Snapshot(2, 0))
    entry.size = ctypes.sizeof(entry)
    more = kernel.Process32FirstW(snapshot, ctypes.byref(entry))
    while more:
        if entry.name.lower() == "unity.exe":
            found[entry.id] = entry.parent
        more = kernel.Process32NextW(snapshot, ctypes.byref(entry))
    kernel.CloseHandle(snapshot)
    return {i for i, parent in found.items() if parent not in found}


def running(names):
    """Which of these programs run."""
    kernel, entry, found = ctypes.windll.kernel32, ProcessEntry(), set()
    kernel.CreateToolhelp32Snapshot.restype = ctypes.c_void_p
    snapshot = ctypes.c_void_p(kernel.CreateToolhelp32Snapshot(2, 0))
    entry.size = ctypes.sizeof(entry)
    more = kernel.Process32FirstW(snapshot, ctypes.byref(entry))
    while more:
        found |= {entry.name.lower()} & set(names)
        more = kernel.Process32NextW(snapshot, ctypes.byref(entry))
    kernel.CloseHandle(snapshot)
    return sorted(found)


def with_a_window(ids):
    """Those of the processes that show a window."""
    found = set()

    @ctypes.WINFUNCTYPE(ctypes.c_bool, ctypes.c_void_p, ctypes.c_void_p)
    def look(window, _):
        owner = ctypes.c_uint32()
        ctypes.windll.user32.GetWindowThreadProcessId(ctypes.c_void_p(window), ctypes.byref(owner))
        if owner.value in ids and ctypes.windll.user32.IsWindowVisible(ctypes.c_void_p(window)):
            found.add(owner.value)
        return True

    ctypes.windll.user32.EnumWindows(look, None)
    return found


def free_gb():
    status = MemoryStatus()
    status.size = ctypes.sizeof(status)
    ctypes.windll.kernel32.GlobalMemoryStatusEx(ctypes.byref(status))
    return status.free / 2 ** 30


def peak_gb(process):
    """The most memory a process had at once, also after its end: (in RAM, reserved)."""
    counters = MemoryCounters()
    counters.size = ctypes.sizeof(counters)
    if not ctypes.windll.kernel32.K32GetProcessMemoryInfo(ctypes.c_void_p(int(process._handle)), ctypes.byref(counters), counters.size):
        return 0.0, 0.0
    return counters.peak_working / 2 ** 30, counters.peak_pagefile / 2 ** 30


def is_timing(state):
    """Whether a lock line speaks of a timing. What a timing of the scripts writes settles it, whatever the description says;
    else "no timing" anywhere in it settles that it is none."""
    if any(words in state for words in (WAITS, RUNS, HOLD)):
        return True
    words = r"(?:timings?|ABBA|benchmarks?|goal run)\b"
    return bool(re.search(r"\b" + words, state, re.I)) and not re.search(r"\b(?:no|not a|without)\b[^,;.:]*\b" + words, state, re.I)


def other_lines(queue, line):
    """[(name, state)] of the lock lines that are not free, without the own one."""
    return [(name, state.strip()) for name, state in re.findall(r"^(EDITOR\d*): *(.*)$", queue, re.M) if name != line and not state.startswith("FREE")]


def timing_elsewhere(queue, line):
    """The other line that speaks of a timing, or None."""
    return next((name for name, state in other_lines(queue, line) if is_timing(state)), None)


def why_not_start(queue, window, unitys, windows, free, line=None, alone=False, begun=False, heavy=()):
    """Why no Unity may start now, or None. queue: the text of queue.md, "" when it was not given. line: the lock line this run
    holds. alone: for a timing, which needs the PC for itself. begun: parts of this run are done. heavy: what else runs."""
    for name, state in other_lines(queue, line):
        # Who holds a line may finish while a timing still waits for it, or both would wait for each other.
        if is_timing(state) and not ((line or begun) and not alone and WAITS in state):
            return f"A timing run holds the line {name}: nothing else may run beside it."
        if alone and state and not state.startswith("CLOSED") and SECOND not in state:
            return f"{name} is still taken: {state[:100]}"
    if alone and unitys:
        return f"{unitys} other Unity{' still runs' if unitys == 1 else 's still run'}."
    if alone and heavy:
        return f"{' and '.join(heavy)} still runs."
    limit = re.search(r"^LIMIT: *(\d+)", queue, re.M)
    limit = int(limit.group(1)) if limit else MOST_UNITYS
    if unitys >= limit:
        return f"{unitys} Unity{'s run' if unitys > 1 else ' runs'} already, {limit} may."
    if window and windows:
        return "Another Unity has a window open, and only one may."
    if free < FREE_GB:
        return f"Only {free:.1f} GB of memory are free, a start needs {FREE_GB}."
    return None


def look(queue, window, line=None, alone=False, begun=False):
    text = queue_text(queue) if queue else ""
    ids = running_unitys()
    return why_not_start(text, window, len(ids), len(with_a_window(ids)) if window else 0, free_gb(), line, alone, begun, running(HEAVY) if alone else ())


def may_start(queue, window, patience=0, line=None, begun=False):
    """None, or why not; waits up to patience seconds for a place."""
    end = time.monotonic() + patience
    while True:
        why = look(queue, window, line, begun=begun)
        if why is None or time.monotonic() >= end:
            return why
        time.sleep(10)


def may_time(queue, window, patience, line=None, name=None, what="", then=RUNS):
    """None, or why not; waits up to patience seconds until the PC is free for a timing, and says for what. The lock line
    says so before the last look, so that nobody starts in between: first that the timing waits, then that it runs. A line
    that keeps the PC for several timings already says enough."""
    end, told = time.monotonic() + patience, None

    def says(words):
        state = line_state(queue, line) or ""
        return is_held_by(state, name) and words in state and is_timing(state) == is_timing(words) and not at_work(state)

    def tell(words):
        """Writes the line unless it says so already. Two timings may ask at once, and only one gets the word. It names this
        process, so that a second call can tell a running timing from one that was killed; HOLD outlives its process."""
        at = "" if words == HOLD else f"process {os.getpid()}, "
        state = keep_next(f"TAKEN since {datetime.datetime.now():%H:%M %Y-%m-%d} by {name}: {what}, {at}{words}", line_state(queue, line) or "")
        return says(words) or write_line(queue, line, state, f"{name}: {what}, {words}.", lambda old: is_held_by(old, name) and not at_work(old) and not (is_timing(state) and timing_elsewhere(queue_text(queue), line)))

    while True:
        kept = line and says(HOLD)
        announced = not line or kept or says(WAITS)
        why = look(queue, window, line, True)
        if why is None and announced and (not line or kept or tell(then)):
            return None
        if line and not is_held_by(line_state(queue, line) or "", name):
            return f"{line} is not held by {name} any more."
        if time.monotonic() >= end:
            return why or f"{line} could not be told that a timing comes."
        if line:
            first = timing_elsewhere(queue_text(queue), line)
            tell(f"{SECOND} {first}, no Unity open, no timing" if first else WAITS)
        if why and why != told:
            print(f"{datetime.datetime.now():%H:%M} the timing waits, up to {max(1, round((end - time.monotonic()) / 60))} min: {why}", flush=True)
            told = why
        time.sleep(10 if why else 2)


def read_queue(queue):
    """The bytes of queue.md. Somebody who writes it can leave it empty for a moment, so a text without a lock line is read again."""
    for _ in range(20):
        try:
            with open(queue, "rb") as file:
                text = file.read()
            if re.search(rb"^EDITOR\d*:", text, re.M):
                return text
        except PermissionError:
            pass
        time.sleep(0.25)
    sys.exit(f"Not started: {queue} has no line EDITOR: or cannot be read.")


def queue_text(queue):
    return read_queue(queue).decode("utf-8", "replace")


def line_state(queue, line):
    found = re.search(rb"^" + line.encode() + rb": *([^\r\n]*)", read_queue(queue), re.M)
    return found.group(1).decode("utf-8", "replace").strip() if found else None


def change_queue(queue, change):
    """Replaces the bytes of queue.md by change(bytes), unless that is None. Two runs of this script take turns, and a reader
    sees the old file or the new one."""
    lock, end_of_wait = queue + ".lock", time.monotonic() + 15
    while True:
        try:
            os.close(os.open(lock, os.O_CREAT | os.O_EXCL))
            break
        except (FileExistsError, PermissionError):
            if time.monotonic() > end_of_wait:  # left behind by a run that was killed
                break
            time.sleep(0.05)
    try:
        text = change(read_queue(queue))
        if text is None:
            return False
        new = f"{queue}.{os.getpid()}.new"
        with open(new, "wb") as file:
            file.write(text)
        for left in range(40, -1, -1):
            try:
                os.replace(new, queue)
                return True
            except PermissionError:  # somebody reads it right now
                if left == 0:
                    os.remove(new)
                    raise
                time.sleep(0.1)
    finally:
        if os.path.exists(lock):
            os.remove(lock)


def with_note(text, note):
    """The text with a line at the end of its log, and without the lines of the log that are too old."""
    end = b"\r\n" if b"\r\n" in text else b"\n"
    now = datetime.datetime.now()
    first = f"{now - datetime.timedelta(days=KEEP_DAYS):%Y-%m-%d}".encode()
    text = re.sub(rb"^- (\d{4}-\d\d-\d\d) \d\d:\d\d [^\n]*(?:\n|\Z)", lambda m: m.group(0) if m.group(1) >= first else b"", text, flags=re.M)
    return text + (b"" if text.endswith(b"\n") else end) + f"- {now:%Y-%m-%d %H:%M} {note}".encode() + end


def with_limit(text, limit):
    """The text with this LIMIT line above the lock lines, or without one for None."""
    end = b"\r\n" if b"\r\n" in text else b"\n"
    text = re.sub(rb"^LIMIT:[^\n]*(?:\n|\Z)", b"", text, flags=re.M)
    return re.sub(rb"^EDITOR\d*:", lambda m: limit.encode() + end + m.group(0), text, count=1, flags=re.M) if limit else text


def limit_of(text):
    found = re.search(r"^LIMIT:[^\r\n]*", text, re.M)
    return found.group(0) if found else None


def write_line(queue, line, state, note, only_if=lambda old: True):
    """Sets a lock line and adds a line to the log below; every other byte stays. Does nothing when only_if refuses what the
    line says now. A timing that runs also sets LIMIT: 1, and its limit goes when the line says something else."""
    def change(text):
        found = re.search(rb"^" + line.encode() + rb": *([^\r\n]*)", text, re.M)
        if not found or not only_if(found.group(1).decode("utf-8", "replace").strip()):
            return None
        text = text[:found.start()] + f"{line}: {state}".encode() + text[found.end():]
        limit, own = limit_of(text.decode("utf-8", "replace")), f"LIMIT: 1 (timing on {line})"
        runs = RUNS in state or HOLD in state
        if runs and limit is None or limit == own and not runs:
            text = with_limit(text, own if runs else None)
        return with_note(text, f"{line}: {note}")

    return change_queue(queue, change)


def is_held_by(state, name):
    return bool(re.match(rf"TAKEN(?: since [\d: -]+)? by {re.escape(name)}\s*(?::|$)", state))


def is_kept_for_another(state, name):
    """Whether the note NEXT names others only. A name that begins another one does not count."""
    kept = re.search(r"\bNEXT\b:? *(.*)", state)
    return bool(kept) and name not in [part.strip() for part in re.split(r"[,;.:()]|\band\b|\bthen\b", kept.group(1))]


def at_work(state):
    """The id of the script that wrote this lock line, when it still runs and is not this one, or None."""
    found = re.search(rf"\bprocess (\d+), (?:no timing|{WAITS}|{RUNS}|{SECOND})", state)
    return int(found.group(1)) if found and int(found.group(1)) != os.getpid() and is_python(int(found.group(1))) else None


def is_python(process):
    """Whether this process id runs and is a Python. Windows gives the id of a dead process to another one later."""
    kernel = ctypes.windll.kernel32
    kernel.OpenProcess.restype = ctypes.c_void_p
    handle = kernel.OpenProcess(0x1000, False, process)
    if not handle:
        return False
    handle, code, name, size = ctypes.c_void_p(handle), ctypes.c_uint32(), ctypes.create_unicode_buffer(1024), ctypes.c_uint32(1024)
    kernel.GetExitCodeProcess(handle, ctypes.byref(code))
    kernel.QueryFullProcessImageNameW(handle, 0, name, ctypes.byref(size))
    kernel.CloseHandle(handle)
    return code.value == 259 and os.path.basename(name.value).lower().startswith("py")


def keep_next(state, old):
    """The new state with the note NEXT of the old one, which another session wrote."""
    kept = re.search(r"\bNEXT\b.*", old)
    with_it = f"{state}. {kept.group(0)}" if kept and "NEXT" not in state else state
    return with_it if is_timing(with_it) == is_timing(state) else state


def free_line(queue, line, name):
    """Frees the line, unless it is somebody else's by now."""
    if not write_line(queue, line, f"FREE since {datetime.datetime.now():%H:%M %Y-%m-%d} ({name} done, no Unity open)", f"{name} done, line free.", lambda old: is_held_by(old, name)):
        print(f"{line} was not freed: it is not held by {name} any more.")


def still_open(patience=0):
    """What a timing may have left running, or None. Unity's helpers need some seconds to go."""
    end = time.monotonic() + patience
    while True:
        unitys, others = running_unitys(), running(HEAVY)
        if not unitys and not others or time.monotonic() >= end:
            return ", ".join(([f"{len(unitys)} Unity"] if unitys else []) + others) or None
        time.sleep(2)


def end_timing(queue, line, name):
    """Frees the line of a timing, and says that the PC is free again only when that is true: nothing of the timing still runs,
    no other line speaks of a timing, and nobody has limited the Unitys."""
    left = still_open(30)
    free_line(queue, line, name)
    text = queue_text(queue)
    other, limit = timing_elsewhere(text, None), limit_of(text)
    why = f"{other} speaks of a timing" if other else f"it still says {limit}" if limit else f"still open: {left}" if left else None
    note = f"the part of {name} is over, NOT all clear: {why}." if why else f"ALL CLEAR: the timing of {name} is over, Unitys may start again."
    change_queue(queue, lambda old: with_note(old, note))
    print(note, flush=True)
    return why


def a_line_for(queue, name):
    """The line the session holds, else the first that is free and not kept for somebody else, or None."""
    states = re.findall(r"^(EDITOR\d*): *(.*)$", queue_text(queue), re.M)
    held = [line for line, state in states if is_held_by(state, name)]
    free = [line for line, state in states if state.startswith("FREE") and not is_kept_for_another(state, name)]
    return (held + free + [None])[0]


def take_line(queue, line, name, what, wait=2):
    """Takes a free lock line and reads it back, because a session can write by hand at the same moment.
    Returns (whether it was taken here, why it may not be used)."""
    if ":" in name:
        return False, f"A session's name has no colon: {name}"
    state = line_state(queue, line)
    if state is None:
        return False, f"queue.md has no line {line}."
    if is_held_by(state, name):
        if at_work(state):
            return False, f"another run of {name} is still at work on {line} (process {at_work(state)}). For a timing of several parts: editor_queue.py take --timing."
        if not any(words in state for words in (WAITS, RUNS, SECOND)) and not re.search(r"\bprocess \d+, no timing", state):
            return False, None
        left = still_open() if RUNS in state else None
        if left:
            return False, f"the last timing of {name} on {line} left something open: {left}. Close what is yours, then editor_queue.py free."
        # Only this script writes that, and a run that was killed could not take it back.
        fresh = f"TAKEN since {datetime.datetime.now():%H:%M %Y-%m-%d} by {name}: {what}, no timing"
        return write_line(queue, line, keep_next(fresh, state), f"{name}: {what}.", lambda old: old == state), None
    if not state.startswith("FREE") or is_kept_for_another(state, name):
        return False, f"{line} is not free for {name}: {state}"

    def timed():
        return timing_elsewhere(queue_text(queue), line)

    if timed():
        return False, f"A timing run holds the line {timed()}: nothing else may run beside it."
    mine = f"TAKEN since {datetime.datetime.now():%H:%M %Y-%m-%d} by {name}: {what}, no timing"
    if not write_line(queue, line, mine, f"{name}: {what}.", lambda old: old == state and not timed()):
        return False, f"another session took {line} or a timing began at the same moment: {line_state(queue, line)}"
    try:
        time.sleep(wait)
    except BaseException:
        free_line(queue, line, name)
        raise
    state = line_state(queue, line)
    return (True, None) if state == mine else (False, f"another session took {line} at the same moment: {state}")


def give_back(queue, line, name, before, note, written=(WAITS, RUNS, SECOND)):
    """Lets a line that was held before say again what it said then, when a timing has written on it."""
    now = line_state(queue, line)
    if now != before and any(words in now for words in written) and not at_work(now):
        write_line(queue, line, keep_next(before, now), f"{name}: {note}", lambda old: old == now and is_held_by(old, name))


def on_the_line(args, what, work):
    """Runs work() while the lock line is held. Frees the line when it was taken here, else it says what it said before."""
    taken, before = False, None
    if args.line:
        taken, why = take_line(args.queue, args.line, args.name, f"{what}, process {os.getpid()}")
        if why:
            sys.exit(f"Not started: {why}")
        before = line_state(args.queue, args.line)
    try:
        return work()
    finally:
        now = line_state(args.queue, args.line) if args.line else ""
        if taken and any(words in now for words in (WAITS, RUNS)):
            end_timing(args.queue, args.line, args.name)
        elif taken:
            free_line(args.queue, args.line, args.name)
        elif args.line:
            give_back(args.queue, args.line, args.name, before, f"{what} done.")


def refuse_open_project():
    """Unity holds its lock file open while the project is open."""
    lock = os.path.join(ROOT, "Temp", "UnityLockfile")
    if os.path.exists(lock):
        try:
            os.remove(lock)
        except OSError:
            sys.exit("An Editor has this project open. Close it, or use the commands for an open Editor.")


def is_timed(run):
    """Whether the run measures times: the benchmarks and the timing gates."""
    return run[2] == "Engine.Tests.Performance" or bool(re.search(r"(?<!!)\^\(?[\w|]*\bGate\b", run[3]))


def execute(runs, folder, queue=None, minutes=40, line=None, name=None, what="", patience=3600, only=None):
    """Runs one after the other. A timing waits up to patience seconds until it is alone on the PC. only: this test alone."""
    refuse_open_project()
    done = []
    for run in runs:
        try:
            if is_timed(run):
                why = may_time(queue, run[4] == SCREEN, patience, line, name, what)
            else:
                why = may_start(queue, run[4] == SCREEN, 600 if done else 0, line, bool(done))
        except (OSError, SystemExit) as error:  # queue.md is locked or gone: what is done so far still counts
            why = str(error)
        if why:
            print(f"Not started, {run[0]}: {why}", flush=True)
            done.append((run[0], 0.0, None, why))
            break
        print(f"{datetime.datetime.now():%H:%M} {run[0]} ...", flush=True)
        seconds, problem = run_unity(command(run, folder) + (["-testFilter", only] if only else []), minutes, run[4])
        results = show_results(os.path.join(folder, run[0] + ".xml")) if problem is None else None
        if results is not None and run[0] == "Gate":
            show_gates(results)
        if results is not None and results.count("Passed") == 0:
            problem = "no test passed: does the category filter still fit?"
        elif results is not None and run[0] in ("Slow", "SlowPlayMode", "Window", "Gate") and results.count("Skipped"):
            problem = f"{results.count('Skipped')} explicit tests were skipped"
        elif results is not None and results.count("Inconclusive"):
            problem = f"{results.count('Inconclusive')} tests came to no result: {', '.join(c['fullname'] for c in results.cases if c['result'] == 'Inconclusive')}"
        elif results is not None:
            problem = missing_tests(run[0], run[3], results)
        print(f"  {seconds / 60:.1f} min with the Editor start" + (f"  PROBLEM: {problem}" if problem else ""), flush=True)
        done.append((run[0], seconds, results, problem))
        if results is None:
            break  # what does not compile or start does not do it the next time either
    return done


# ---- The daily run ---------------------------------------------------------------------------------------------------

def big_runs(tests=True, timing=True):
    runs = [("EditMode", "EditMode", "Engine.Tests.EditMode", f"^Area({'|'.join(AREAS)})$;{NOT_EXPLICIT}", BATCH),
            ("Slow", "EditMode", "Engine.Tests.EditMode", "^Slow$", BATCH),
            ("PlayMode", "PlayMode", "Engine.Tests.PlayMode", NOT_EXPLICIT, BATCH),
            ("SlowPlayMode", "PlayMode", "Engine.Tests.PlayMode", "^SlowPlayMode$", BATCH),
            ("Window", "PlayMode", "Engine.Tests.PlayMode", "^Window$", EDITOR),
            ("Performance", "EditMode", "Engine.Tests.Performance", NOT_EXPLICIT, BATCH),
            ("Gate", "PlayMode", "Engine.Tests.PlayMode", "^Gate$", SCREEN)]
    return [run for run in runs if (timing if is_timed(run) else tests)]


def same_code(a, b):
    """Whether two commits differ only in what needs no test: documents, skills, tools."""
    if a == b or b.startswith(a):
        return True
    try:
        return not select(git("diff", "--name-only", "--no-renames", a, b, "--").splitlines()).parts
    except subprocess.CalledProcessError:
        return False


def done_before(log, head):
    """The parts of the daily run that the log shows as green for the same code, so that tests and timing can run apart."""
    if not os.path.exists(log):
        return set()
    with open(log, encoding="utf-8") as file:
        lines = re.findall(r"^- \S+ \S+ (\w{7,40}) (GREEN|PARTIAL|RED) [^|\n]*\|([^|\n]*)", file.read(), re.M)
    done = set()
    for commit, state, counts in lines[-10:]:
        if same_code(commit, head):
            names = set(re.findall(r"(\w+) \d+/\d+", counts))
            crashed = set(re.findall(r"(\w+) -(?=,|\s|$)", counts))  # or not started: beside something red, neither proves anything
            done = done - names - crashed if state == "RED" else done | names
    return done


def last_green(log):
    """The commit of the last whole green run in the log."""
    if not os.path.exists(log):
        return None
    with open(log, encoding="utf-8") as file:
        found = re.findall(r"^- \S+ \S+ (\w{7,40}) GREEN\b", file.read(), re.M)
    return found[-1] if found else None


def merged_since(commit):
    if commit is None:
        return ["(no green run in the log yet)"]
    return re.findall(r"Merge pull request (#\d+)|\((#\d+)\)$", git("log", "--first-parent", "--format=%s", f"{commit}..HEAD"), re.M)


def pull_requests(commit):
    return [p if isinstance(p, str) else p[0] or p[1] for p in merged_since(commit)]


def alone_again(done, runs, folder, args):
    """Repeats the red tests once, each alone: [(name, whether it passed)]. More than three are no accident."""
    red = [(run, case["fullname"]) for run in runs for name, _, r, _ in done if name == run[0] and r for case in r.failed()]
    found = []
    for run, name in red if len(red) <= 3 else []:
        print(f"Once more, alone: {name}")
        _, _, r, _ = execute([run], os.path.join(folder, "again"), args.queue, 20, args.line, args.name, "a red test once more", only=name.split("(")[0])[0]
        found.append((name, r is not None and any(c["fullname"] == name and c["result"] == "Passed" for c in r.cases)))
    return found


def big(args, folder):
    git("fetch", "-q", "origin", "master")
    head, master = git("rev-parse", "HEAD").strip(), git("rev-parse", "origin/master").strip()
    on_master = same_code(head, master)
    if not on_master and not args.any_commit:
        sys.exit(f"The daily run tests master: HEAD is {head[:8]}, origin/master {master[:8]}. Check out origin/master, or pass --any-commit.")
    dirty = [p for p in uncommitted() if not CHURN.search(p)]
    if dirty:
        sys.exit("The worktree has changes, so the run would not test the commit:\n" + "\n".join(dirty[:10]))
    runs = big_runs(not args.timing, args.timing or args.window)
    if args.dry:
        print(f"Would run on {head[:8]}, log {args.log}, green there already: {', '.join(sorted(done_before(args.log, head))) or 'nothing'}")
        for run in runs:
            print(f"  {run[0]}: {run[4]}{', alone on the PC' if is_timed(run) else ''}\n    {shown_command(command(run, folder), run[4])}")
        print("A start now: " + (look(args.queue, args.timing, args.line, args.timing) or "allowed"))
        return 0
    with open(args.log, "a", encoding="utf-8"):
        pass  # a wrong folder shows now, not after the run
    green, before, start = last_green(args.log), done_before(args.log, head), time.monotonic()
    prs = pull_requests(green)
    done = execute(runs, folder, args.queue, 60, args.line, args.name, "timing part of the daily run" if args.timing else "daily run")
    again = alone_again(done, runs, folder, args)
    passed = [name for name, well in again if well]
    ran = [name for name, seconds, _, _ in done if seconds]  # what found no place is missing, not broken
    left = [r[0] for r in runs if r[0] not in ran]
    why = "".join(f" ({problem})" for _, seconds, _, problem in done if not seconds)
    bad = [f"{name}: {problem}" for name, _, _, problem in done if problem and name in ran]
    bad += [c["fullname"] for _, _, r, _ in done if r for c in r.failed() if c["fullname"] not in passed]
    whole = {r[0] for r in big_runs()} <= before | set(ran)
    state = "RED" if bad else "GREEN" if on_master and whole and not left else "PARTIAL"
    missing = [r[0] for r in big_runs() if r[0] not in before | set(ran) | set(left)]
    counts = ", ".join(f"{name} {r.count('Passed')}/{len(r.cases)}" if r else f"{name} -" for name, _, r, _ in done)
    line = (f"- {datetime.datetime.now():%Y-%m-%d %H:%M} {head[:8]} {state} {(time.monotonic() - start) / 60:.0f} min | {counts} | "
            f"merged since {green or 'the start'}: {' '.join(prs) or 'nothing new'}"
            + (f" | not run yet: {', '.join(missing)}" if missing else "") + (f" | not started: {', '.join(left)}{why}" if left else "")
            + (f" | red once, passed alone: {'; '.join(passed)}" if passed else "") + (" | FAILED " + "; ".join(bad) if bad else ""))
    with open(args.log, "a", encoding="utf-8", newline="\n") as file:
        file.write(line + "\n")
    print("\n" + line)
    if bad:
        print(f"One of these pull requests broke it (merged since the last green run): {' '.join(prs)}")
    return 1 if bad or left else 0


# ---- The live files --------------------------------------------------------------------------------------------------

def live_file(name, text):
    """A file of the folder that all worktrees of this clone share, made with this text when it is missing."""
    folder = os.path.join(git("rev-parse", "--path-format=absolute", "--git-common-dir").strip(), "infinitile")
    os.makedirs(folder, exist_ok=True)
    path = os.path.join(folder, name).replace("\\", "/")
    try:
        with open(path, "x", encoding="utf-8", newline="\n") as file:
            file.write(text)
    except FileExistsError:
        pass
    return path


def queue_options(parser):
    parser.add_argument("--name", help="the name of the session, for the lock line")
    parser.add_argument("--line", metavar="EDITOR2", help="with --name: this lock line and not the first free one")
    parser.add_argument("--queue", metavar="QUEUE.MD", help="another queue than the one all worktrees share, for tests")


def find_the_line(args):
    """Fills in the queue and the lock line that were not given."""
    if args.line and not args.name:
        sys.exit("--line needs --name.")
    args.queue = args.queue or live_file("queue.md", NEW_QUEUE)
    if args.name and not args.line:
        args.line = a_line_for(args.queue, args.name)
        if not args.line:
            sys.exit("Not started: no lock line is free. See python Docs/Tools/editor_queue.py show")
    elif not args.name:
        print("No --name: the queue is read, but no lock line says that this run is on.")


# ---- The map's own check ---------------------------------------------------------------------------------------------

def check(rules):
    files = [f for f in git("ls-files", "--cached", "--others", "--exclude-standard").splitlines() if not f.endswith(".meta") and os.path.exists(os.path.join(ROOT, f))]
    used, problems = set(), []
    for path in files:
        rule = rule_of(path, rules)
        if rule is None:
            problems.append(f"no rule: {path}")
        else:
            used.add(rule["path"])
            if rule["run"] == ["Fixture"] and area_of_fixture(path) not in AREAS + [None]:
                problems.append(f"unknown area: {path}")
    problems += [f"no file: {r['path']}" for r in rules if r["path"] not in used]
    problems += [f"unknown word {w}: {r['path']}" for r in rules for w in r["run"] if w not in PARTS]
    print("\n".join(problems) or f"{len(rules)} rules fit {len(files)} files.")
    return 1 if problems else 0


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--base", default="origin/master")
    parser.add_argument("--files", nargs="+")
    parser.add_argument("--range")
    parser.add_argument("--tested", metavar="COMMIT")
    parser.add_argument("--run", action="store_true")
    queue_options(parser)
    parser.add_argument("--results", nargs="+", metavar="XML")
    parser.add_argument("--big", action="store_true")
    parser.add_argument("--timing", action="store_true", help="with --big: only the benchmarks and the timing gates; takes the screen and the focus, only with the owner's yes")
    parser.add_argument("--window", action="store_true", help="with --big: the tests and then the timing part, with the same yes")
    parser.add_argument("--dry", action="store_true", help="with --big: check the commit and the queue, start nothing")
    parser.add_argument("--log", help="with --big: another log than the one all worktrees share, for tests")
    parser.add_argument("--any-commit", action="store_true", help="with --big: test HEAD although it is not master")
    parser.add_argument("--check", action="store_true")
    parser.add_argument("--out", default=os.path.join(ROOT, "Logs", "select_tests"))
    args = parser.parse_args()
    sys.stdout.reconfigure(encoding="utf-8")
    if args.results:
        bad = False
        for path in args.results:
            results = show_results(path)
            if results.count("Passed") == 0:
                print("  NO TEST PASSED: this is not a green run")
            bad |= bool(results.failed()) or results.count("Passed") == 0
        return 1 if bad else 0
    if args.big:
        if not args.name:
            parser.error("--big needs --name: the lock line must say when the timing runs")
        args.log = args.log or live_file("daily-tests.md", NEW_LOG)
        find_the_line(args)
        if args.dry:
            return big(args, args.out)
        what = "benchmarks and timing gates ON THE SCREEN" if args.timing else "daily run" + (" WITH A WINDOW ON THE SCREEN at its end" if args.window else ", no window")
        return on_the_line(args, what, lambda: big(args, args.out))
    rules = load_rules()
    if args.check:
        return check(rules)
    if args.files:
        paths = [p.replace("\\", "/") for p in args.files]
    elif args.range:
        paths = git("diff", "--name-only", "--no-renames", *args.range.split("..")).splitlines()
    else:
        # What is not committed yet belongs to the change too.
        fork = git("merge-base", args.base, "HEAD").strip()
        committed = git("diff", "--name-only", "--no-renames", fork, "HEAD").splitlines()
        open_changes = uncommitted()
        churn = [p for p in open_changes if CHURN.search(p) and p not in committed]
        paths = sorted(set(committed + open_changes) - set(churn))
        if churn:
            print(f"Not counted, the Editor rewrites them and they are not committed: {', '.join(churn)}\n")
    if args.tested and git("merge-base", args.base, "HEAD").strip() == git("rev-parse", "HEAD").strip():  # on master, every change since then counts
        committed = git("diff", "--name-only", "--no-renames", args.tested, "HEAD").splitlines()
        selection = select(sorted(set(committed + [p for p in uncommitted() if not CHURN.search(p)])), rules)
    else:
        selection = again(args.tested, paths, rules) if args.tested else select(paths, rules)
    report(selection, args.out, bool(args.tested))
    if not args.run or not selection.parts:
        return 0
    find_the_line(args)
    done = on_the_line(args, f"tests of its branch, about {math.ceil(minutes(selection))} min, no window", lambda: execute(unity_runs(selection), args.out, args.queue, line=args.line, name=args.name))
    bad = any(problem or r.failed() for _, _, r, problem in done)
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())

"""Picks the Unity tests a pull request needs from the files it changes, prints the commands, and runs them.

    python Docs/Tools/select_tests.py                     what this branch needs against origin/master, and why
    python Docs/Tools/select_tests.py --run               the same, and runs it without a window
    python Docs/Tools/select_tests.py --tested <commit>   what must run again since the commit the tests ran on
    python Docs/Tools/select_tests.py --range A..B        what the changes from A to B need (a merged pull request: M^1..M)
    python Docs/Tools/select_tests.py --files a.cs b.json what these files need
    python Docs/Tools/select_tests.py --results r.xml     counts, failures and tests that have grown over 5 s
    python Docs/Tools/select_tests.py --big --log <file>  the daily run: every test, one line in the log
    python Docs/Tools/select_tests.py --check             whether test_areas.json fits the files of the repository

The file map is test_areas.json beside this script. A file no rule names picks everything, never less. On top of the map,
a changed type brings the tests of every area whose fixtures name it. --run and --big start Unity, so they need an Editor
slot (skill editor-queue-timing); the rules for pull requests are in the skill unity-tests.
"""
import argparse
import ctypes
import datetime
import html
import json
import os
import re
import subprocess
import sys
import time

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(HERE))
RULES = os.path.join(HERE, "test_areas.json")
TESTS = "Assets/Engine/Tests/EditMode/"
UNITY = r"C:\Program Files\Unity\Hub\Editor\{0}\Editor\Unity.exe"



def read_areas():
    """The areas of TestAreas.cs, the world areas of the map last."""
    with open(os.path.join(ROOT, TESTS, "TestAreas.cs"), encoding="utf-8-sig") as file:
        names = re.findall(r"public const string (\w+) = Prefix \+", file.read())
    with open(RULES, encoding="utf-8") as file:
        world = json.load(file)["world"]
    return [a for a in names if a not in world], [a for a in names if a in world]


BASE, WORLD = read_areas()  # every code change runs the plain tests of BASE; those of WORLD only a change to the world
AREAS = BASE + WORLD
PARTS = {"Smoke", "PlayMode", "Window", "World", "WholeWorld", "All", "Fixture"} | set(AREAS)
SLOW_SECONDS = 5.0
SLOW_TEST = re.compile(r"^\s*(?:\[[^\]\n]*\]\s*)*\[(?:[^\]\n]*,\s*)?SlowTest\b", re.M)
# What an Editor rewrites on its own (skill pr-workflow): not a change as long as nobody commits it.
NOT_EXPLICIT = "!^Slow$;!^Window$;!^Gate$;!^Report$"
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


def areas_with_slow_tests():
    files = git("ls-files", "--cached", "--others", "--exclude-standard", TESTS + "*.cs").splitlines()
    return {area_of_fixture(path) for path in files if SLOW_TEST.search(read(path))}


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
                for part in WORLD + ["PlayMode"] + {"World": [], "WholeWorld": ["Slow" + a for a in WORLD], "All": ["Window"] + ["Slow" + a for a in AREAS]}[word]:
                    s.add(part, why, path)
            elif word in AREAS:
                s.add(word, why, path)
                s.add("Slow" + word, why, path)
            else:
                s.add(word, why, path)
        if run and run != ["Smoke", "ChunkHash"]:
            for area in BASE:
                s.add(area, "every code change", path)
        named = {}
        if path.endswith(".cs") and run and not {"World", "WholeWorld", "All"} & set(run) and (fixture or not path.startswith("Assets/Engine/Tests/")):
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


def again(tested, own_paths, rules):
    """What to repeat for a branch whose tests ran on another commit. What is not committed counts as later."""
    since = git("diff", "--name-only", "--no-renames", tested).splitlines() + git("ls-files", "--others", "--exclude-standard").splitlines()
    return repeat(set(own_paths), [p for p in since if p in own_paths or not CHURN.search(p)], rules)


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
    """[(name, platform, assembly, category filter, needs a window)]. Unity skips every explicit test, silently, when the
    filter leaves out anything with "!", so the slow tests and the window tests have a run of their own without one."""
    runs = []
    wanted = (["Smoke"] if "Smoke" in s.parts else []) + ["Area" + a for a in s.areas()]
    if wanted:
        runs.append(("EditMode", "EditMode", "Engine.Tests.EditMode", f"^({'|'.join(wanted)})$;{NOT_EXPLICIT}", False))
    if s.slow():
        runs.append(("Slow", "EditMode", "Engine.Tests.EditMode", f"^Slow({'|'.join(s.slow())})$", False))
    if "PlayMode" in s.parts:
        runs.append(("PlayMode", "PlayMode", "Engine.Tests.PlayMode", NOT_EXPLICIT, False))
    if "Window" in s.parts:
        runs.append(("Window", "PlayMode", "Engine.Tests.PlayMode", "^Window$", True))
    return runs


def unity_exe():
    with open(os.path.join(ROOT, "ProjectSettings", "ProjectVersion.txt"), encoding="utf-8") as file:
        return UNITY.format(re.search(r"m_EditorVersion: (\S+)", file.read()).group(1))


def command(run, folder):
    name, platform, assembly, category, window = run
    return [unity_exe(), *([] if window else ["-batchmode"]), "-projectPath", ROOT, "-runTests", "-testPlatform", platform, "-assemblyNames", assembly,
            "-testCategory", category, "-testResults", os.path.join(folder, name + ".xml"), "-logFile", os.path.join(folder, name + ".log")]


def open_editor_commands(s):
    """The same through an Editor that is already open: its runner takes one category at a time."""
    line = "unity cmd test run --mode {} --filter {} --filter-type category{} --async-tests true --timeout 1800"
    if set(s.areas()) == set(AREAS):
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
    lost = [f"the plain tests of {', '.join(a for a in WORLD if a not in s.areas())}"] if "Engine" in s.parts and not set(WORLD) <= set(s.areas()) else []
    lost += [f"the slow tests of {', '.join(a for a in AREAS if a in s.has_slow and a not in s.slow())}"] if s.has_slow - set(s.slow()) else []
    lost += [] if "Window" in s.parts else ["the tests that need a window"]
    print(f"Left to the daily run: {'; '.join(lost)}; the timing gates and benchmarks")
    changed = sorted({p for p in s.own if p.endswith(".cs") and p.startswith("Assets/Engine/Tests/") and re.search(r"Performance\]|Tiers\.(?:Gate|Report)\b", read(p)) and "Tiers.cs" not in p})
    if changed:
        print(f"Changed, but its benchmarks, gates or reports are not run here; run the changed ones yourself: {', '.join(changed)}")
    print("\nWithout a window (--run does this, one after the other; needs an Editor slot):")
    for run in unity_runs(s):
        print("  " + " ".join(a if re.fullmatch(r"[\w.-]+", a) else f'"{a}"' for a in command(run, folder)) + ("   <- opens a window: ask the coordinator first" if run[4] else ""))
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


def run_unity(args, minutes, stall=240):
    """Runs Unity and stops it when it stands still or takes too long. Returns seconds and what went wrong, or None."""
    log, xml = args[args.index("-logFile") + 1], args[args.index("-testResults") + 1]
    os.makedirs(os.path.dirname(xml), exist_ok=True)
    for old in (log, xml):
        if os.path.exists(old):
            os.remove(old)
    start = moved = looked = time.monotonic()
    process, cpu, size = subprocess.Popen(args, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL), 0.0, 0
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
            self.cases.append(a)
        # A set-up or tear-down that fails after its tests is only in the suite.
        for tag in re.finditer(r'<test-suite [^>]*result="Failed"[^>]*>', text):
            a = {k: html.unescape(v) for k, v in re.findall(r'([\w-]+)="([^"]*)"', tag.group(0))}
            if a.get("site") not in (None, "Child", "Parent"):
                message = re.search(r"<message>(?:<!\[CDATA\[)?(.*?)(?:\]\]>)?</message>", text[tag.end():], re.S)
                self.cases.append({"fullname": f"{a.get('fullname')} ({a['site']})", "result": "Failed", "seconds": 0.0, "categories": [], "message": message.group(1).strip() if message else ""})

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


def refuse_open_project():
    """Unity holds its lock file open while the project is open."""
    lock = os.path.join(ROOT, "Temp", "UnityLockfile")
    if os.path.exists(lock):
        try:
            os.remove(lock)
        except OSError:
            sys.exit("An Editor has this project open. Close it, or use the commands for an open Editor.")


def execute(runs, folder, minutes=40):
    refuse_open_project()
    done = []
    for run in runs:
        print(f"{datetime.datetime.now():%H:%M} {run[0]} ...", flush=True)
        seconds, problem = run_unity(command(run, folder), minutes)
        results = show_results(os.path.join(folder, run[0] + ".xml")) if problem is None else None
        if results is not None and results.count("Passed") == 0:
            problem = "no test passed: does the category filter still fit?"
        elif results is not None and run[0] in ("Slow", "Window") and results.count("Skipped"):
            problem = f"{results.count('Skipped')} explicit tests were skipped"
        print(f"  {seconds / 60:.1f} min with the Editor start" + (f"  PROBLEM: {problem}" if problem else ""), flush=True)
        done.append((run[0], seconds, results, problem))
        if results is None:
            break  # what does not compile or start does not do it the next time either
    return done


# ---- The daily run ---------------------------------------------------------------------------------------------------

def big_runs(window):
    runs = [("EditMode", "EditMode", "Engine.Tests.EditMode", f"^Area({'|'.join(AREAS)})$;{NOT_EXPLICIT}", False),
            ("Slow", "EditMode", "Engine.Tests.EditMode", "^Slow$", False),
            ("PlayMode", "PlayMode", "Engine.Tests.PlayMode", NOT_EXPLICIT, False),
            ("Performance", "EditMode", "Engine.Tests.Performance", NOT_EXPLICIT, False)]
    return runs + ([("Window", "PlayMode", "Engine.Tests.PlayMode", "^(Window|Gate)$", True)] if window else [])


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


def big(args, folder):
    git("fetch", "-q", "origin", "master")
    head, master = git("rev-parse", "HEAD").strip(), git("rev-parse", "origin/master").strip()
    if head != master and not args.any_commit:
        sys.exit(f"The daily run tests master: HEAD is {head[:8]}, origin/master {master[:8]}. Check out origin/master, or pass --any-commit.")
    dirty = [line for line in git("status", "--porcelain", "--untracked-files=no").splitlines() if line and not CHURN.search(line[3:])]
    if dirty:
        sys.exit("The worktree has changes, so the run would not test the commit:\n" + "\n".join(dirty[:10]))
    green, start = last_green(args.log), time.monotonic()
    prs = pull_requests(green)
    done = execute(big_runs(args.window), folder, 60)
    bad = [f"{name}: {problem}" for name, _, _, problem in done if problem]
    bad += [c["fullname"] for _, _, r, _ in done if r for c in r.failed()]
    state = "RED" if bad else "GREEN" if args.window and head == master else "PARTIAL"
    counts = ", ".join(f"{name} {r.count('Passed')}/{len(r.cases)}" if r else f"{name} -" for name, _, r, _ in done)
    line = (f"- {datetime.datetime.now():%Y-%m-%d %H:%M} {head[:8]} {state} {(time.monotonic() - start) / 60:.0f} min | {counts} | "
            f"merged since {green or 'the start'}: {' '.join(prs) or 'nothing new'}"
            + ("" if args.window else " | window and gate tests not run") + (" | FAILED " + "; ".join(bad) if bad else ""))
    with open(args.log, "a", encoding="utf-8", newline="\n") as file:
        file.write(line + "\n")
    print("\n" + line)
    if bad:
        print(f"One of these pull requests broke it (merged since the last green run): {' '.join(prs)}")
    return 1 if bad else 0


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
    parser.add_argument("--window", action="store_true", help="with --run or --big: also the tests that need a window (ask the coordinator first)")
    parser.add_argument("--results", nargs="+", metavar="XML")
    parser.add_argument("--big", action="store_true")
    parser.add_argument("--log", help="the daily run's log in the coordinator's notes")
    parser.add_argument("--any-commit", action="store_true", help="with --big: test HEAD although it is not master")
    parser.add_argument("--check", action="store_true")
    parser.add_argument("--out", default=os.path.join(ROOT, "Logs", "select_tests"))
    args = parser.parse_args()
    sys.stdout.reconfigure(encoding="utf-8")
    if args.results:
        return 1 if any([show_results(path).failed() for path in args.results]) else 0
    if args.big:
        if not args.log:
            parser.error("--big needs --log")
        return big(args, args.out)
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
        uncommitted = git("diff", "--name-only", "--no-renames", "HEAD").splitlines() + git("ls-files", "--others", "--exclude-standard").splitlines()
        churn = [p for p in uncommitted if CHURN.search(p) and p not in committed]
        paths = sorted(set(committed + uncommitted) - set(churn))
        if churn:
            print(f"Not counted, the Editor rewrites them and they are not committed: {', '.join(churn)}\n")
    selection = again(args.tested, paths, rules) if args.tested else select(paths, rules)
    report(selection, args.out, bool(args.tested))
    if not args.run or not selection.parts:
        return 0
    runs = [r for r in unity_runs(selection) if args.window or not r[4]]
    bad = any(problem or r.failed() for _, _, r, problem in execute(runs, args.out))
    if "Window" in selection.parts and not args.window:
        print("Not run: the tests that need a window (--window, ask the coordinator first).")
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())

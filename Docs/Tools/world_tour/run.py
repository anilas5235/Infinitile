"""The two steps of a world tour that need Unity. Each starts its own on the desktop nobody sees, and ends it.

    python Docs/Tools/world_tour/run.py dump 1337,4711 [--random 48] [--only Forest,cave] --queue <queue.md> --line EDITOR2 --name <session>
    python Docs/Tools/world_tour/run.py shoot Logs/tour/lists/1337-*.json              --queue <queue.md> --line EDITOR2 --name <session>

dump     writes the blocks, the light and maps of places in the world to --dump (default Logs/tour). An area
         takes about 80 MB; three seeds with 48 random areas each were 370 areas, 30 GB and 10 min. --only takes places
         whose name contains one of the words ("--only none" leaves only the random ones). It runs the report test Engine.Tests.EditMode.WorldDumpTests.
shoot    starts a whole Editor, plays, and takes the pictures of every list with the game's shot runner, then lays them
         out on sheets: <dump>/shots/<list>/sheets. A list that has all its pictures is left out, so a stopped run goes
         on where it stopped; a list that was written again since is taken again. It sets the seed of each list. The lists are sorted by seed, since another seed
         builds the world again.

--queue, --line and --name are those of select_tests.py (skill editor-queue-timing): the line is taken before Unity
starts and freed at the end. No Editor may have this checkout open. Unity's logs are in Logs/tour-*.log.
"""
import argparse
import glob
import json
import os
import re
import shutil
import subprocess
import sys
import time

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
import quiet_unity
import select_tests

ROOT = select_tests.ROOT
TEST = "Engine.Tests.EditMode.WorldDumpTests.Dump"
TEST_FILE = "Assets/Engine/Tests/EditMode/WorldDumpTests.cs"
SETTINGS = "Assets/EngineSettings/VoxelEngineSettings.asset"   # holds the seed
NO_WINDOW = 0x08000000


def cs(text):
    return json.dumps(text.replace("\\", "/"))


def unity(*args, seconds=60):
    """Runs a unity cmd for the Editor of this checkout. Returns its last line, or None when it did not answer."""
    try:
        done = subprocess.run(["unity", "cmd", *args], cwd=ROOT, stdin=subprocess.DEVNULL, capture_output=True, encoding="utf-8", errors="replace", timeout=seconds, creationflags=NO_WINDOW)
    except subprocess.TimeoutExpired:
        return None
    lines = [line.strip() for line in done.stdout.splitlines() if line.strip() and not re.search("token|bearer|authorization", line, re.I)]
    return lines[-1] if lines and done.returncode == 0 else None


def ask(code):
    return unity("eval", "--", code, seconds=25)


def wait(process, what, test, seconds, pause=3):
    """Waits until test() is true. Stops everything when it does not come true or the Editor is gone."""
    end = time.monotonic() + seconds
    while not test():
        if process.poll() is not None:
            sys.exit(f"The Editor ended while it waited for {what} (exit code {process.returncode}).")
        if time.monotonic() > end:
            sys.exit(f"{what} did not come in {seconds} s.")
        time.sleep(pause)


def say(text):
    print(time.strftime("%H:%M:%S"), text, flush=True)


def start_allowed(args):
    select_tests.refuse_open_project()
    if not args.queue:
        print("queue.md was not read (--queue): look yourself whether a timing run is on.")
    why = select_tests.may_start(args.queue, False, 600, args.line)
    if why:
        sys.exit(f"Not started: {why}")


def changed():
    """All files git status names, also those where only the line ends were rewritten."""
    said = subprocess.run(["git", "status", "--porcelain", "--no-renames", "-z"], cwd=ROOT, capture_output=True, encoding="utf-8").stdout
    return {entry[3:] for entry in said.split("\0") if entry}


def restore(before):
    """Takes back what only Unity rewrote; what was changed before stays."""
    churn = [p for p in changed() - before if select_tests.CHURN.search(p) or p == SETTINGS]
    if churn:
        subprocess.run(["git", "checkout", "--", *churn], cwd=ROOT, stderr=subprocess.DEVNULL)


def dump(args):
    if not os.path.exists(os.path.join(ROOT, TEST_FILE)):
        sys.exit(f"{TEST_FILE} is missing. The skill world-tour says where it is.")
    start_allowed(args)
    os.makedirs(args.dump, exist_ok=True)
    os.environ.update(TOUR_OUT=os.path.abspath(args.dump), TOUR_SEEDS=args.what[0], TOUR_RANDOM=str(args.random), TOUR_ONLY=args.only)
    logs = os.path.join(ROOT, "Logs")
    xml = os.path.join(logs, "tour-dump.xml")
    say("dump ...")
    before = changed()
    seconds, problem = select_tests.run_unity([quiet_unity.unity_exe(), "-batchmode", "-projectPath", ROOT, "-runTests", "-testPlatform", "EditMode", "-assemblyNames", "Engine.Tests.EditMode",
                                               "-testFilter", TEST, "-testResults", xml, "-logFile", os.path.join(logs, "tour-dump.log")], args.minutes)
    restore(before)
    if problem is None:
        results = select_tests.show_results(xml)
        if results.failed() or not results.count("Passed"):
            problem = "the dump test did not pass"
    say(f"{seconds / 60:.1f} min" + (f", PROBLEM: {problem}" if problem else ""))
    said = os.path.join(args.dump, "dump.txt")
    if os.path.exists(said):
        head = subprocess.run(["git", "rev-parse", "HEAD"], cwd=ROOT, capture_output=True, text=True).stdout.strip()
        with open(said, "a", encoding="utf-8") as file:
            file.write(f"commit {head}\n")
        with open(said, encoding="utf-8") as file:
            print("".join(line for line in file if re.search("differ|DIFFERENT|places|not found|no |^commit", line)), end="")
    return 1 if problem else 0


def what_is_wrong(path, folder):
    """Why the pictures of a list have to be taken (again); an empty text when they are all there."""
    manifest = os.path.join(folder, "manifest.json")
    if not os.path.exists(manifest):
        return "no pictures"
    if os.path.getmtime(manifest) < os.path.getmtime(path):
        return "the list is newer than its pictures"
    with open(manifest, encoding="utf-8") as file:
        run = json.load(file)
    late = [spot["name"] for spot in run["spots"] if spot["timedOut"]]
    if late:
        return "not ready in time: " + " ".join(late)
    if run["status"] != "done" or run["taken"] != run["planned"] or not all(shot["taken"] for spot in run["spots"] for shot in spot["shots"]):
        return f"{run['status']}, {run['taken']} of {run['planned']} pictures"
    return "" if os.path.exists(os.path.join(folder, "sheets", "overview.jpg")) else "no sheets"


def wanted_lists(args):
    """[(seed, path, its folder, the list)] without those that have their pictures."""
    found = []
    for path in sorted(p for pattern in args.what for p in glob.glob(pattern)):
        with open(path, encoding="utf-8") as file:
            shots = json.load(file)
        folder = os.path.join(os.path.abspath(args.dump), "shots", os.path.splitext(os.path.basename(path))[0])
        if what_is_wrong(path, folder):
            found.append((shots.get("seed", 1337), os.path.abspath(path), folder, shots))
    return sorted(found, key=lambda f: f[:2])


def take(process, seed, path, folder, shots):
    """Takes the pictures of one list. Returns whether all of them are good."""
    name, spots = os.path.basename(path), len(shots["spots"])
    world = "var w = Engine.Scripts.World.VoxelWorld.Instance; "
    if ask(world + "return w.Settings.Seed.ToString();") != str(seed):
        wait(process, "a world at rest", lambda: ask(world + 'return w.PipelineIdle ? "idle" : "busy";') == "idle", 180)
        if ask(world + f'w.Settings.Seed = {seed}; w.Regenerate(); return "set";') != "set":
            sys.exit(f"The seed {seed} could not be set.")
        say(f"seed {seed}")
    # A cave is black without a torch, so its pictures get the same light everywhere. Switching the cycle on sets the sky again.
    even = shots["name"].startswith("cave")
    light = ask("var c = UnityEngine.Object.FindFirstObjectByType<Engine.Scripts.Render.DayNightCycle>(); " + f"c.enabled = {str(not even).lower()}; "
        + ("Engine.Scripts.Render.VoxelLightingGlobals.Set(1f, UnityEngine.Color.white, .5f); " if even else "") + 'return "light";')
    if light != "light":
        say(f"{name}: left out, its light could not be set")
        return False
    if os.path.isdir(folder):
        shutil.rmtree(folder)   # an older try, which would mix with the new pictures
    answer = ask(f"return Engine.Scripts.Shots.ShotRunner.Run({cs(path)}, {cs(folder)});") or "no answer"
    if not answer.startswith("Shooting"):
        say(f"{name}: {answer}")
        return False
    began, manifest = time.monotonic(), os.path.join(folder, "manifest.json")
    wait(process, f"the end of {name}", lambda: os.path.exists(manifest), 120 * spots + 120)
    time.sleep(1)
    subprocess.run([sys.executable, os.path.join(os.path.dirname(HERE), "shot_sheet.py"), folder], stdout=subprocess.DEVNULL)
    wrong = what_is_wrong(path, folder)
    say(f"{name}: {spots} spots in {time.monotonic() - began:.0f} s" + (f", TAKE IT AGAIN ({wrong})" if wrong else ""))
    return not wrong


def shoot(args):
    lists = wanted_lists(args)
    if not lists:
        sys.exit("Nothing to do: no such list, or all of them have their pictures.")
    if b"Unity Hub.exe" not in subprocess.run(["tasklist", "/fi", "imagename eq Unity Hub.exe"], capture_output=True, creationflags=NO_WINDOW).stdout:
        sys.exit("Unity Hub does not run, so the Editor would hang. Start it first (skill unity-cli).")
    start_allowed(args)
    before = changed()
    log = os.path.join(ROOT, "Logs", "tour-shoot.log")
    os.makedirs(os.path.dirname(log), exist_ok=True)
    say(f"{len(lists)} lists: starting the Editor")
    process = quiet_unity.QuietProcess(quiet_unity.command(["-logFile", log], editor=True), editor=True)
    good, began = True, time.monotonic()
    try:
        wait(process, "the Editor", lambda: ask('return UnityEditor.EditorApplication.isCompiling || UnityEditor.EditorApplication.isUpdating ? "busy" : "idle";') == "idle", 900, 5)
        if ask('return UnityEditor.EditorUtility.scriptCompilationFailed ? "failed" : "good";') != "good":
            sys.exit("The scripts do not compile: " + " ".join(select_tests.compile_errors(log)))
        unity("scene", "open", "--path", "Assets/Scenes/SampleScene.unity")
        unity("editor.playmode", "start")
        wait(process, "the game", lambda: ask('return Engine.Scripts.Commands.CommandConsole.Active != null && Engine.Scripts.World.VoxelWorld.Instance.PipelineIdle ? "up" : "no";') == "up", 300, 5)
        say("the game runs")
        for one in lists:
            if time.monotonic() - began > args.minutes * 60:
                say(f"{args.minutes} min are over; the same call goes on with the lists that are left")
                good = False
                break
            good &= take(process, *one)
        unity("editor.playmode", "stop")
    finally:
        if process.poll() is None:
            try:
                subprocess.run(["unity", "close", ROOT, "--discard"], stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=60, creationflags=NO_WINDOW)
            except subprocess.TimeoutExpired:
                pass
            if process.wait(30) is None:
                process.kill()
                process.wait()
        restore(before)
    say(f"done in {(time.monotonic() - began) / 60:.1f} min")
    return 0 if good else 1


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("step", choices=("dump", "shoot"))
    parser.add_argument("what", nargs="+", help="dump: the seeds with commas; shoot: the shot lists")
    parser.add_argument("--dump", default=os.path.join(ROOT, "Logs", "tour"))
    parser.add_argument("--random", type=int, default=48, help="random areas per seed: only they say how often something is")
    parser.add_argument("--only", default="")
    parser.add_argument("--minutes", type=int, default=180, help="Unity is stopped after this time")
    parser.add_argument("--queue", metavar="QUEUE.MD")
    parser.add_argument("--line", metavar="EDITOR2")
    parser.add_argument("--name", help="the name of the session")
    args = parser.parse_args()
    if args.line and not (args.queue and args.name):
        parser.error("--line needs --queue and --name")
    what = "writes the world to disk for a tour, no window" if args.step == "dump" else "pictures of a world tour, no window"
    return select_tests.on_the_line(args, what, lambda: (dump if args.step == "dump" else shoot)(args))


if __name__ == "__main__":
    sys.exit(main())

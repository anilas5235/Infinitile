"""Is what was built on the disk when the game is ended by force right after the player switched to another program?

    python Docs/Tools/save_kill_check.py --name <session>

Starts Unity without a window four times, one after the other (about a minute each), with a lock line of the queue that
it frees at the end. Three runs build something in a saved world, are told that they lost the focus, and end their own
process within the same call: in the frame of the building, in the frame after it, and while another save runs. The last
run opens the three worlds and compares every block (SaveKillCheck.cs). Exit code 0 when nothing is lost.

What it does not show: that Windows tells the game about the lost focus. That is the same call, made by Unity.
"""
import argparse
import glob
import os
import re
import shutil
import subprocess
import sys
import tempfile

TOOLS = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(TOOLS))
TESTS = "Engine.Tests.PlayMode.SaveKillCheck."


def tool(name, *args, **more):
    return subprocess.run([sys.executable, os.path.join(TOOLS, name), *args], cwd=ROOT, **more).returncode


def run(test, name, worlds, when=""):
    """One Unity; the text of its result file, "" when the process ended before it could write one."""
    results = os.path.join(ROOT, "Logs", f"{name}.xml")
    if os.path.exists(results):
        os.remove(results)
    environment = {**os.environ, "INFINITILE_KILL_WORLDS": worlds, "INFINITILE_KILL_WHEN": when}
    tool("quiet_unity.py", "--minutes", "10", "-runTests", "-testPlatform", "PlayMode", "-testFilter", TESTS + test,
         "-testResults", results, "-logFile", os.path.join(ROOT, "Logs", f"{name}.log"), env=environment)
    for left in glob.glob(os.path.join(ROOT, "Assets", "InitTestScene*")):  # a run that is killed cannot tidy up
        os.remove(left)
    if not os.path.exists(results):
        return ""
    with open(results, encoding="utf-8") as file:
        return file.read()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--name", required=True, help="your session, for the lock line")
    name = parser.parse_args().name
    os.makedirs(os.path.join(ROOT, "Logs"), exist_ok=True)
    if tool("editor_queue.py", "take", name, "save_kill_check, no window, no timing"):
        return 9
    worlds = tempfile.mkdtemp(prefix="infinitile-kill-")
    try:
        for when in ("same-frame", "frame-before", "while-saving"):
            result = run("BuildSwitchAwayAndDie", f"save_kill_{when}", worlds, when)
            if result or not os.path.exists(os.path.join(worlds, when + ".txt")):
                print(f"{when}: the run was not ended by force, see Logs/save_kill_{when}.log")
                return 1
        result = run("WhatWasBuiltIsThere", "save_kill_result", worlds)
        print("\n".join(re.findall(r"^.*\d+ blocks, \d+ lost", result, re.M)) or "no result, see Logs/save_kill_result.log")
        good = re.search(r'<test-run [^>]*passed="1"', result) is not None
        print("nothing is lost" if good else "FAILED")
        return 0 if good else 1
    finally:
        shutil.rmtree(worlds, ignore_errors=True)
        tool("editor_queue.py", "free", name)


if __name__ == "__main__":
    sys.exit(main())

"""Shows who may start a Unity on this PC, and changes it. For people and sessions; the rules are in the skill editor-queue-timing.

    python Docs/Tools/editor_queue.py show                        the lock lines, the limit, which Unity runs for which worktree, free
                                                                  memory, the last lines of the log and of the daily runs
    python Docs/Tools/editor_queue.py take <session> "<what>"     takes a free lock line (--line EDITOR2: this one) for a Unity
                                                                  that no script starts, and prints which
    python Docs/Tools/editor_queue.py take <session> "<what>" --timing
                                                                  the same for a timing of several parts, only with the owner's
                                                                  yes: waits until the PC is empty (--minutes 60), then keeps it.
                                                                  the scripts for a single timing leave line and limit to it
    python Docs/Tools/editor_queue.py during <session> "<what>" -- <command ...>
                                                                  runs one command as a timing: waits until the PC is empty, keeps
                                                                  it, and frees it at the end in every case
    python Docs/Tools/editor_queue.py free <session>              frees the line. After a timing it lifts the limit and says "all
                                                                  clear", but only when nothing of it runs any more
                                                                  (--anyway: what still runs is somebody else's)
    python Docs/Tools/editor_queue.py limit on <session> "<why>"  one Unity at a time, for example while the owner plays something big
    python Docs/Tools/editor_queue.py limit off <session>         lifts it, when the session set it (--anyway: also another's)
    python Docs/Tools/editor_queue.py note <session> "<text>"     a line for the others in the log

select_tests.py and world_tour/run.py take and free their line themselves. The queue lies in the git folder that all worktrees
share (infinitile/queue.md) and is made when it is missing.
"""
import argparse
import ctypes
import datetime
import json
import os
import re
import subprocess
import sys

import select_tests as st


def now():
    return f"{datetime.datetime.now():%H:%M %Y-%m-%d}"


def at_the_pc():
    """(seconds since somebody touched the mouse or a key, the program whose window is in front)"""
    class LastInput(ctypes.Structure):
        _fields_ = [("size", ctypes.c_uint32), ("time", ctypes.c_uint32)]

    last, owner = LastInput(8, 0), ctypes.c_uint32()
    kernel, user = ctypes.windll.kernel32, ctypes.windll.user32
    user.GetLastInputInfo(ctypes.byref(last))
    user.GetForegroundWindow.restype = kernel.OpenProcess.restype = ctypes.c_void_p
    user.GetWindowThreadProcessId(ctypes.c_void_p(user.GetForegroundWindow()), ctypes.byref(owner))
    process, name, size = ctypes.c_void_p(kernel.OpenProcess(0x1000, False, owner.value)), ctypes.create_unicode_buffer(1024), ctypes.c_uint32(1024)
    kernel.QueryFullProcessImageNameW(process, 0, name, ctypes.byref(size))
    kernel.CloseHandle(process)
    return (kernel.GetTickCount() - last.time) % 2 ** 32 // 1000, os.path.basename(name.value) or "nobody"


def whose(ids):
    """[(id, the project folder's name, since when)] of these Unitys. Of the command line, only the project folder is read."""
    if not ids:
        return []
    ask = ("Get-CimInstance Win32_Process -Filter \"Name='Unity.exe'\" | ForEach-Object { [pscustomobject]@{ id = $_.ProcessId; "
           "since = $_.CreationDate.ToString('HH:mm yyyy-MM-dd'); line = $_.CommandLine } } | ConvertTo-Json -Compress")
    try:
        answer = subprocess.run(["powershell", "-NoProfile", "-Command", ask], capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=20, creationflags=0x08000000).stdout
        found = json.loads(answer or "[]")
    except (OSError, ValueError, subprocess.TimeoutExpired):
        found = []
    known = {p["id"]: (project_of(p["line"] or ""), p["since"]) for p in (found if isinstance(found, list) else [found])}
    return [(i, *known.get(i, ("unknown project", "?"))) for i in sorted(ids)]


def project_of(command_line):
    path = re.search(r'-projectpath\s+(?:"([^"]+)"|(\S+))', command_line, re.I)
    return re.split(r"[\\/]", (path.group(1) or path.group(2)).rstrip("\\/"))[-1] if path else "unknown project"


def show(queue, log=None):
    text = st.queue_text(queue)
    print(queue)
    for line in re.findall(r"^(?:LIMIT|EDITOR\d*):.*$", text, re.M):
        print("  " + line.strip()[:200])
    ids, (idle, front) = st.running_unitys(), at_the_pc()
    others = st.running(st.HEAVY)
    print(f"Unitys: {len(ids)}, with a window {len(st.with_a_window(ids))}{''.join(', ' + o for o in others)}. Free memory: {st.free_gb():.1f} GB. "
          f"Last input {idle // 60} min ago, in front: {front}")
    for number, project, since in whose(ids):
        print(f"  Unity {number}: {project}, since {since}")
    held = len(st.other_lines(text, None))
    if len(ids) > held:
        print(f"  ATTENTION: {len(ids)} running, but only {held} lines taken. Somebody works without a line or with an old queue file: ask before you start.")
    print("A start without a window now: " + (st.look(queue, False) or "allowed, with a line of its own"))
    print("The last lines of the log:")
    for line in re.findall(r"^- .*$", text, re.M)[-8:]:
        print("  " + line.strip()[:200])
    if log:
        with open(log, encoding="utf-8") as file:
            runs = re.findall(r"^- .*$", file.read(), re.M)[-3:]
        print(f"The last daily runs, {log}:")
        for line in runs or ["none yet"]:
            print("  " + line[:300])


def take(queue, name, what, line, timing, minutes):
    line = line or st.a_line_for(queue, name)
    if not line:
        return "No lock line is free."
    text = st.queue_text(queue)
    limit = None if timing or st.is_held_by(st.line_state(queue, line) or "", name) else st.limit_of(text)
    if limit:
        most = int(re.match(r"LIMIT: *(\d+)|", limit).group(1) or st.MOST_UNITYS)
        if max(len(st.other_lines(text, line)), len(st.running_unitys())) >= most:
            return f"{line} was not taken, the places are used up: {limit}"
        print(f"Mind the limit: {limit}")
    taken, why = st.take_line(queue, line, name, what)
    if why:
        return why
    if timing:
        before, why = st.line_state(queue, line), "it was stopped"
        try:
            why = st.may_time(queue, True, minutes * 60, line, name, what, st.HOLD)
        finally:  # also after Ctrl+C: a line that still says "timing" would keep everybody else out
            if why and taken:
                st.free_line(queue, line, name)
            elif why:
                st.give_back(queue, line, name, before, f"{what}: no timing came of it.", (st.WAITS, st.RUNS, st.SECOND, st.HOLD))
        if why:
            return f"{line} was not taken for the timing: {why}"
    print(f"{line}: {st.line_state(queue, line)}")
    return None


def free(queue, name, line, anyway):
    lines = [n for n, state in st.other_lines(st.queue_text(queue), None) if st.is_held_by(state, name) and line in (None, n)]
    if len(lines) != 1:
        return f"{name} holds {'the lines ' + ', '.join(lines) + ': say which with --line' if lines else 'no line'}."
    state = st.line_state(queue, lines[0])
    if st.at_work(state) and not anyway:
            return f"{lines[0]} was not freed: the run on it is still at work (process {st.at_work(state)}). It frees the line itself."
    if st.is_timing(state):
        left = st.still_open(30)
        if left and not anyway:
            return f"{lines[0]} was not freed, the timing is not over: {left} still runs. Close what is yours, or pass --anyway."
        st.end_timing(queue, lines[0], name)
    else:
        st.free_line(queue, lines[0], name)
    print(f"{lines[0]}: {st.line_state(queue, lines[0])}")
    return None


def git_bash():
    """The bash of Git: from PowerShell, plain "bash" can be the one of WSL."""
    path = os.path.join(st.git("--exec-path").strip(), "..", "..", "..", "bin", "bash.exe")
    return os.path.normpath(path) if os.path.exists(path) else "bash"


def during(queue, name, what, line, minutes, command):
    line = line or st.a_line_for(queue, name)
    if not line:
        return "No lock line is free."
    code = []

    def work():
        why = st.may_time(queue, True, minutes * 60, line, name, what)
        if why is None:
            code.append(subprocess.run([git_bash() if command[0] == "bash" else command[0], *command[1:]]).returncode)
        return why

    why = st.on_the_line(argparse.Namespace(queue=queue, line=line, name=name), what, work)
    return f"Not started: {why}" if why else f"The command ended with {code[0]}." if code[0] else None


def limit(queue, name, on, why, anyway):
    refused = []

    def change(text):
        old = st.limit_of(text.decode("utf-8", "replace"))
        on_line = re.search(r"\(timing on (EDITOR\d*)\)", old or "")
        state = (re.search(rf"^{on_line.group(1)}: *(.*)$", text.decode("utf-8", "replace"), re.M) if on_line else None)
        if state and (st.RUNS in state.group(1) or st.HOLD in state.group(1)):
            refused.append(f"{old} belongs to the timing and goes with it.")
        elif on_line and not anyway:
            refused.append(f"{old} is left over, its line says no timing any more. --anyway lifts it.")
        elif old and not old.startswith(f"LIMIT: 1 ({name},") and not anyway:
            refused.append(f"Another session set it: {old}. --anyway changes it all the same.")
        elif not on and not old:
            refused.append("There is no limit.")
        if refused:
            return None
        new = f"LIMIT: 1 ({name}, since {now()}: {why})" if on else None
        return st.with_note(st.with_limit(text, new), f"{name}: {new or 'the limit is lifted'}")

    st.change_queue(queue, change)
    return refused[0] if refused else None


def main(argv=None):
    argv = list(sys.argv[1:] if argv is None else argv)
    cut = argv.index("--") if "--" in argv else len(argv)
    argv, command = argv[:cut], argv[cut + 1:]
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("do", choices=("show", "take", "during", "free", "limit", "note"))
    parser.add_argument("words", nargs="*")
    parser.add_argument("--line", metavar="EDITOR2")
    parser.add_argument("--timing", action="store_true")
    parser.add_argument("--minutes", type=int, default=60, help="with a timing: how long to wait until the PC is empty")
    parser.add_argument("--anyway", action="store_true")
    parser.add_argument("--queue", metavar="QUEUE.MD", help="another queue than the one all worktrees share, for tests")
    args = parser.parse_args(argv)
    words = [" ".join(word.split()) for word in args.words]
    on = args.do == "limit" and words[:1] == ["on"]
    if args.do == "limit":
        if words[:1] not in (["on"], ["off"]):
            parser.error("limit on <session> \"<why>\", or limit off <session>")
        words = words[1:]
    if len(words) != {"show": 0, "take": 2, "during": 2, "free": 1, "limit": 2 if on else 1, "note": 2}[args.do]:
        parser.error("wrong number of words, see --help; put the text in quotes")
    if bool(command) != (args.do == "during"):
        parser.error("during needs -- and a command, nothing else does")
    queue = args.queue or st.live_file("queue.md", st.NEW_QUEUE)
    if args.do == "take" and not args.timing and st.is_timing(words[1]):
        parser.error("a timing needs --timing; anything else says so in other words")
    if args.do == "show":
        why = show(queue, st.live_file("daily-tests.md", st.NEW_LOG) if args.queue is None else None)
    elif args.do == "take":
        why = take(queue, *words, args.line, args.timing, args.minutes)
    elif args.do == "during":
        why = during(queue, *words, args.line, args.minutes, command)
    elif args.do == "free":
        why = free(queue, *words, args.line, args.anyway)
    elif args.do == "limit":
        why = limit(queue, words[0], on, words[-1], args.anyway)
    else:
        st.change_queue(queue, lambda text: st.with_note(text, f"{words[0]}: {words[1]}"))
        why = None
    if why:
        print(why)
    return 1 if why else 0


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    sys.exit(main())

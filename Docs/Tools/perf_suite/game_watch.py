"""Looks at a running game from outside, for run.sh --game: how busy it keeps the graphics card, and where its window is.

    python Docs/Tools/perf_suite/game_watch.py <name of the result files> <result file of the tour>

Waits for Infinitile.exe, writes one line a second into <name>.gpu.csv and ends with the game. A line is the time (Unix),
the share of the time the graphics card drew for the game and for all other programs, in percent, and when the tour last
wrote its result: that is the end of a place. <name>.window.json says how large the window is and on which monitor.
"""
import ctypes
import json
import os
import subprocess
import sys
import time
from ctypes import wintypes

GAME = "Infinitile.exe"
WAIT_SECONDS = 60
WINDOW_AFTER_SECONDS = 12  # Unity opens its window small and moves it


class Value(ctypes.Structure):  # PDH_FMT_COUNTERVALUE_ITEM_W for doubles
    _fields_ = [("name", wintypes.LPWSTR), ("status", wintypes.DWORD), ("value", ctypes.c_double)]


class MonitorInfo(ctypes.Structure):
    _fields_ = [("size", wintypes.DWORD), ("monitor", wintypes.RECT), ("work", wintypes.RECT), ("flags", wintypes.DWORD)]


def game_id():
    out = subprocess.run(["tasklist", "/fi", f"imagename eq {GAME}", "/fo", "csv", "/nh"], capture_output=True, text=True, errors="replace", creationflags=0x08000000).stdout
    found = [line.split('","')[1] for line in out.splitlines() if line.startswith(f'"{GAME}"')]
    return int(found[0]) if len(found) == 1 else None


class GraphicsLoad:
    """The time the engines for drawing were busy since the last look, per program, from Windows' own counters."""

    def __init__(self):
        self.pdh = ctypes.WinDLL("pdh")
        self.query, self.counter = wintypes.HANDLE(), wintypes.HANDLE()
        self.pdh.PdhOpenQueryW(None, None, ctypes.byref(self.query))
        if self.pdh.PdhAddEnglishCounterW(self.query, r"\GPU Engine(*)\Utilization Percentage", None, ctypes.byref(self.counter)):
            raise OSError("Windows has no counters for the graphics card")
        self.pdh.PdhCollectQueryData(self.query)

    def look(self, pid):
        """(percent for the game, percent for all others)"""
        self.pdh.PdhCollectQueryData(self.query)
        size, count = wintypes.DWORD(0), wintypes.DWORD(0)
        self.pdh.PdhGetFormattedCounterArrayW(self.counter, 0x200, ctypes.byref(size), ctypes.byref(count), None)
        buffer = ctypes.create_string_buffer(size.value)
        if not size.value or self.pdh.PdhGetFormattedCounterArrayW(self.counter, 0x200, ctypes.byref(size), ctypes.byref(count), buffer):
            return None
        own = other = 0.0
        for item in ctypes.cast(buffer, ctypes.POINTER(Value))[:count.value]:
            if item.status > 1 or not item.name.endswith("engtype_3D"):
                continue
            if item.name.startswith(f"pid_{pid}_"):
                own += item.value
            else:
                other += item.value
        return own, other


def window_of(pid):
    """The largest window of the process in real pixels, also on the desktop quiet_unity.py makes."""
    user = ctypes.WinDLL("user32")
    user.OpenDesktopW.restype = user.MonitorFromWindow.restype = wintypes.HANDLE
    user.MonitorFromWindow.argtypes = [wintypes.HWND, wintypes.DWORD]
    user.GetMonitorInfoW.argtypes = [wintypes.HANDLE, ctypes.POINTER(MonitorInfo)]
    found, kind = [], ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)

    def one(handle, _):
        owner, rect = wintypes.DWORD(), wintypes.RECT()
        user.GetWindowThreadProcessId(wintypes.HWND(handle), ctypes.byref(owner))
        if owner.value == pid and user.IsWindowVisible(wintypes.HWND(handle)):
            user.GetWindowRect(wintypes.HWND(handle), ctypes.byref(rect))
            info = MonitorInfo(ctypes.sizeof(MonitorInfo))
            user.GetMonitorInfoW(user.MonitorFromWindow(handle, 2), ctypes.byref(info))
            at = info.monitor
            found.append({"size": [rect.right - rect.left, rect.bottom - rect.top], "at": [rect.left, rect.top],
                          "monitor": [at.right - at.left, at.bottom - at.top], "main_monitor": bool(info.flags & 1)})
        return True

    look = kind(one)
    user.EnumWindows(look, 0)
    quiet = user.OpenDesktopW("QuietUnity", 0, False, 0x0041)  # DESKTOP_READOBJECTS | DESKTOP_ENUMERATE
    if quiet:
        user.EnumDesktopWindows(wintypes.HANDLE(quiet), look, 0)
        user.CloseDesktop(wintypes.HANDLE(quiet))
    return max(found, key=lambda w: w["size"][0] * w["size"][1], default=None)


def main(name, tour):
    ctypes.WinDLL("user32").SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))  # real pixels, whatever the scaling is
    end, pid = time.time() + WAIT_SECONDS, None
    while pid is None:
        if time.time() > end:
            return f"no {GAME} within {WAIT_SECONDS} s"
        time.sleep(1)
        pid = game_id()
    kernel = ctypes.WinDLL("kernel32")
    kernel.OpenProcess.restype = wintypes.HANDLE
    process = wintypes.HANDLE(kernel.OpenProcess(0x00100000, False, pid))  # SYNCHRONIZE
    began, load, window = time.time(), GraphicsLoad(), None
    with open(name + ".gpu.csv", "w", encoding="ascii") as out:
        out.write("time,game,others,place_done\n")
        while kernel.WaitForSingleObject(process, 1000) == 0x102:  # it runs
            busy = load.look(pid)
            done = os.path.getmtime(tour) if os.path.exists(tour) else 0
            if busy:
                out.write(f"{time.time():.2f},{busy[0]:.1f},{busy[1]:.1f},{done:.2f}\n")
                out.flush()
            if window is None and time.time() - began > WINDOW_AFTER_SECONDS:
                window = window_of(pid) or {}
                with open(name + ".window.json", "w", encoding="ascii") as f:
                    json.dump(window, f)
    return None


if __name__ == "__main__":
    sys.exit(main(*sys.argv[1:3]))

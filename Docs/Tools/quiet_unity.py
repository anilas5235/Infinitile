"""Starts Unity without a window in a way that can never take the focus.

    python Docs/Tools/quiet_unity.py -runTests -testPlatform EditMode -testFilter Foo -testResults C:/x/foo.xml -logFile C:/x/foo.log
    python Docs/Tools/quiet_unity.py --minutes 5 -executeMethod My.Method -quit -logFile C:/x/method.log
    python Docs/Tools/quiet_unity.py --editor -logFile C:/x/editor.log
    python Docs/Tools/quiet_unity.py --unity "D:/Unity/6000.3.28f1/Editor/Unity.exe" -quit -logFile C:/x/other.log

--minutes, --editor and --unity (another Unity.exe than the Hub's for this project's version) come first, all other
arguments go to Unity. -batchmode and the -projectPath of this worktree are added when they are missing. --editor starts a whole Editor with its window, which nobody can see: for `unity cmd`.
It waits for Unity and gives back its exit code. When this script is stopped, its Unity is stopped too.

Why: with -batchmode Unity opens a console window of its own. That window is hidden and still becomes the foreground
window for some seconds, so whoever plays or types loses the keyboard. Here Unity gets a desktop of its own, next to the
one on the screen: Windows gives the focus only to windows of the desktop on the screen. Everything Unity starts (import
workers, compilers) is on that desktop as well. It is made with the first Unity and is gone with the last process on it.
"""
import ctypes
import os
import re
import subprocess
import sys
import time
from ctypes import wintypes

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
UNITY = r"C:\Program Files\Unity\Hub\Editor\{0}\Editor\Unity.exe"
DESKTOP = "QuietUnity"
TOO_LONG = 124  # the exit code of the shell's timeout


def unity_exe(root=ROOT):
    with open(os.path.join(root, "ProjectSettings", "ProjectVersion.txt"), encoding="utf-8") as file:
        return UNITY.format(re.search(r"m_EditorVersion: (\S+)", file.read()).group(1))


def command(args, root=ROOT, editor=False, unity=None):
    """Unity's command line for these arguments, with the Unity version of the project they name, or the Unity.exe given."""
    given = [a.lower() for a in args]
    if "-projectpath" in given:
        root = args[given.index("-projectpath") + 1]
    else:
        args = ["-projectPath", root, *args]
    return [unity or unity_exe(root), *([] if editor or "-batchmode" in given else ["-batchmode"]), *args]


class StartupInfo(ctypes.Structure):
    _fields_ = [("cb", wintypes.DWORD), ("reserved", wintypes.LPWSTR), ("desktop", wintypes.LPWSTR), ("title", wintypes.LPWSTR)] + \
               [(n, wintypes.DWORD) for n in ("x", "y", "width", "height", "columns", "rows", "fill", "flags")] + \
               [("show", wintypes.WORD), ("size2", wintypes.WORD), ("reserved2", ctypes.c_void_p)] + \
               [(n, wintypes.HANDLE) for n in ("stdin", "stdout", "stderr")]


class ProcessInformation(ctypes.Structure):
    _fields_ = [("process", wintypes.HANDLE), ("thread", wintypes.HANDLE), ("pid", wintypes.DWORD), ("tid", wintypes.DWORD)]


class JobLimits(ctypes.Structure):  # JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    _fields_ = [("process_time", ctypes.c_int64), ("job_time", ctypes.c_int64), ("flags", wintypes.DWORD), ("min_set", ctypes.c_size_t), ("max_set", ctypes.c_size_t),
                ("processes", wintypes.DWORD), ("affinity", ctypes.c_size_t), ("priority", wintypes.DWORD), ("scheduling", wintypes.DWORD),
                ("io", ctypes.c_uint64 * 6), ("memory", ctypes.c_size_t * 4)]


def windows():
    """kernel32 and user32 with the types their calls need."""
    kernel, user = ctypes.WinDLL("kernel32", use_last_error=True), ctypes.WinDLL("user32", use_last_error=True)
    for dll, name, result, *arguments in (
            (user, "CreateDesktopW", wintypes.HANDLE, wintypes.LPCWSTR, ctypes.c_void_p, ctypes.c_void_p, wintypes.DWORD, wintypes.DWORD, ctypes.c_void_p),
            (user, "CloseDesktop", wintypes.BOOL, wintypes.HANDLE),
            (kernel, "CreateProcessW", wintypes.BOOL, wintypes.LPCWSTR, wintypes.LPWSTR, ctypes.c_void_p, ctypes.c_void_p, wintypes.BOOL, wintypes.DWORD,
             ctypes.c_void_p, wintypes.LPCWSTR, ctypes.POINTER(StartupInfo), ctypes.POINTER(ProcessInformation)),
            (kernel, "CreateJobObjectW", wintypes.HANDLE, ctypes.c_void_p, wintypes.LPCWSTR),
            (kernel, "SetInformationJobObject", wintypes.BOOL, wintypes.HANDLE, ctypes.c_int, ctypes.c_void_p, wintypes.DWORD),
            (kernel, "AssignProcessToJobObject", wintypes.BOOL, wintypes.HANDLE, wintypes.HANDLE),
            (kernel, "ResumeThread", wintypes.DWORD, wintypes.HANDLE),
            (kernel, "TerminateProcess", wintypes.BOOL, wintypes.HANDLE, wintypes.UINT),
            (kernel, "WaitForSingleObject", wintypes.DWORD, wintypes.HANDLE, wintypes.DWORD),
            (kernel, "GetExitCodeProcess", wintypes.BOOL, wintypes.HANDLE, ctypes.POINTER(wintypes.DWORD)),
            (kernel, "CloseHandle", wintypes.BOOL, wintypes.HANDLE)):
        function = getattr(dll, name)
        function.restype, function.argtypes = result, arguments
    return kernel, user


def checked(result):
    if not result:
        raise ctypes.WinError(ctypes.get_last_error())
    return result


class QuietProcess:
    """A process on the quiet desktop, with what select_tests.py uses of subprocess.Popen."""

    def __init__(self, args, show_output=False, editor=False):
        import msvcrt
        self._kernel, self._user = windows()
        self._handle = self._job = self._desktop = None
        self.returncode = None
        nul = os.open(os.devnull, os.O_RDWR)
        copies = [os.dup(nul)]
        for stream in (1, 2):
            try:
                copies.append(os.dup(stream) if show_output else os.dup(nul))
            except OSError:  # started without this stream
                copies.append(os.dup(nul))
        try:
            for copy in copies:
                os.set_inheritable(copy, True)
            # A desktop with this name that is still there is opened, so all Unitys share one.
            self._desktop = checked(self._user.CreateDesktopW(DESKTOP, None, None, 0, 0x10000000, None))  # GENERIC_ALL
            self._job = checked(self._kernel.CreateJobObjectW(None, None))
            # Unity ends with this script. What it starts itself is not in the job: the compile server serves other Unitys too.
            limits = JobLimits(flags=0x2000 | 0x1000)  # KILL_ON_JOB_CLOSE, SILENT_BREAKAWAY_OK
            checked(self._kernel.SetInformationJobObject(self._job, 9, ctypes.byref(limits), ctypes.sizeof(limits)))
            info, made = StartupInfo(desktop="winsta0\\" + DESKTOP, flags=0x1 | 0x100, show=int(editor)), ProcessInformation()  # USESHOWWINDOW with SW_HIDE or SW_SHOWNORMAL, USESTDHANDLES
            info.cb = ctypes.sizeof(info)
            info.stdin, info.stdout, info.stderr = (msvcrt.get_osfhandle(copy) for copy in copies)
            line = ctypes.create_unicode_buffer(subprocess.list2cmdline(args))
            checked(self._kernel.CreateProcessW(None, line, None, None, True, 0x4, None, None, ctypes.byref(info), ctypes.byref(made)))  # CREATE_SUSPENDED
            self._handle, self.pid = made.process, made.pid
            if not self._kernel.AssignProcessToJobObject(self._job, made.process):
                error = ctypes.WinError(ctypes.get_last_error())
                self._kernel.TerminateProcess(made.process, 1)
                self._kernel.CloseHandle(made.thread)
                raise error
            self._kernel.ResumeThread(made.thread)
            self._kernel.CloseHandle(made.thread)
        except BaseException:
            self._leave()
            raise
        finally:
            for copy in (nul, *copies):
                os.close(copy)

    def _leave(self):
        if self._job:
            self._kernel.CloseHandle(self._job)
        if self._desktop:
            self._user.CloseDesktop(self._desktop)
        self._job = self._desktop = None

    def wait(self, seconds=None):
        """The exit code, or None when the process still runs after this time."""
        if self.returncode is None and self._kernel.WaitForSingleObject(self._handle, 0xFFFFFFFF if seconds is None else int(seconds * 1000)) == 0:
            code = wintypes.DWORD()
            checked(self._kernel.GetExitCodeProcess(self._handle, ctypes.byref(code)))
            self.returncode = code.value
            self._leave()
        return self.returncode

    def poll(self):
        return self.wait(0)

    def kill(self):
        if self.poll() is None:
            self._kernel.TerminateProcess(self._handle, 1)

    def __del__(self):  # the handle stays until here: memory and time of the process are read after its end
        if getattr(self, "_handle", None):
            self._kernel.CloseHandle(self._handle)


def main(args):
    minutes, editor, unity = None, False, None
    while args[:1] in (["--minutes"], ["--editor"], ["--unity"]):
        if args[0] == "--editor":
            editor, args = True, args[1:]
        elif args[0] == "--unity":
            unity, args = args[1], args[2:]
        else:
            minutes, args = float(args[1]), args[2:]
    if not args or args[0] in ("-h", "--help"):
        print(__doc__)
        return 0 if args else 2
    process = QuietProcess(command(args, editor=editor, unity=unity), show_output=True, editor=editor)
    end = None if minutes is None else time.monotonic() + minutes * 60
    try:
        while process.wait(0.5) is None:  # in short steps, so that Ctrl+C gets through
            if end is not None and time.monotonic() > end:
                process.kill()
                process.wait()
                print(f"Unity stopped: it took longer than {minutes:g} min", file=sys.stderr)
                return TOO_LONG
    finally:
        process.kill()
    return process.returncode


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))

"""Changes every tracked C# file under Assets by one line end, so that Unity imports it again, and takes that back.

    python Docs/Tools/crlf_toggle.py add       before Refresh and recompile
    python Docs/Tools/crlf_toggle.py remove    when the work is done, with the Editor closed

For a Library copied from another worktree in which every ScriptableObject loads as null (skill unity-cli, "Library
copy"). Never commit in between. A file that was changed before "add" is left alone; "remove" stops when git shows a
change it did not make, so commit your own changes to C# files first or make them after "remove".
"""
import os
import subprocess
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
END = b"\r\n"


def files(*args):
    return [f for f in subprocess.run(["git", *args, "-z", "--", "Assets/*.cs"], cwd=ROOT, capture_output=True, check=True).stdout.decode().split("\0") if f]


def only_the_line_end(name, now):
    """Whether the file differs from the index by the added line end and nothing else."""
    was = subprocess.run(["git", "show", f":{name}"], cwd=ROOT, capture_output=True, check=True).stdout
    return now.endswith(END) and now[:-len(END)].replace(b"\r\n", b"\n") == was.replace(b"\r\n", b"\n")


def main():
    if sys.argv[1:] not in (["add"], ["remove"]):
        sys.exit(__doc__)
    changed, texts = files("diff", "--name-only"), {}
    if sys.argv[1] == "add":
        for name in set(files("ls-files")) - set(changed):
            with open(os.path.join(ROOT, name), "rb") as file:
                texts[name] = file.read() + END
    else:
        for name in changed:
            with open(os.path.join(ROOT, name), "rb") as file:
                now = file.read()
            if not only_the_line_end(name, now):
                sys.exit(f"Nothing changed: {name} has other changes too.")
            texts[name] = now[:-len(END)]
    for name, text in texts.items():
        with open(os.path.join(ROOT, name), "wb") as file:
            file.write(text)
    print(f"{sys.argv[1]}: {len(texts)} files")


if __name__ == "__main__":
    main()

#!/bin/bash
# What a change costs in the chunk generation: one commit against another, in the order A B B A, each start a fresh Editor
# with the whole code of its side. For a few rows of the suite; the full suite is run.sh.
#
#   bash Docs/Tools/perf_suite/compare.sh <set folder> <checkout> dry      A and B once on a desktop nobody sees: whether it
#                                                                          works, and to fill the Library. No numbers
#   bash Docs/Tools/perf_suite/compare.sh <set folder> <checkout> measure  the four starts that count. Takes the screen and the
#                                                                          focus: only with the owner's yes, nothing else may run
#   bash Docs/Tools/perf_suite/compare.sh <set folder> <checkout> eval     only the table
#
# <checkout>    another worktree than the one this script is in, clean, with no Editor open: each side is checked out there
#               (detached), and it stays on the last one.
# <set folder>  outside the repo. The results go into it, and a stopped "measure" goes on where it stopped. It holds:
#   sides        "<full sha of A, before> <full sha of B, after>"
#   rows         one line per row: <name>|<row of the suite>|<label>|<limit in ms, or ->. One row is named control: chunks the
#                change does not touch. What the control moves is taken off the others.
#   pinned.json  the chunks: samples.json of a pass of run.sh, so that both sides time the same ones
set -u
TOOLS="$(cd "$(dirname "$0")" && pwd -W)" SET="${1:-}" WT="${2:-}" DO="${3:-}"
usage(){ sed -n '2,/^set -u/p' "$0" | grep '^#'; exit 1; }
[ -f "$SET/rows" ] && [ -f "$SET/sides" ] && [ -f "$SET/pinned.json" ] && [ -f "$WT/ProjectSettings/ProjectVersion.txt" ] || usage
SET="$(cd "$SET" && pwd -W)" WT="$(cd "$WT" && pwd -W)"
[ "$WT" != "$(cd "$TOOLS/../../.." && pwd -W)" ] || { echo "STOP: $WT is the checkout of this script, take another"; exit 1; }
read -r A B < "$SET/sides"
[[ "$A $B" =~ ^[0-9a-f]{40}\ [0-9a-f]{40}$ ]] || { echo "STOP: $SET/sides holds no two full commits"; exit 1; }
grep -q '^control|' "$SET/rows" || { echo "STOP: no row is named control"; exit 1; }

start(){ # <folder> <A or B> [--dry]
  [ -z "$(git -C "$WT" status --porcelain -- Assets Packages ProjectSettings)" ] || { echo "STOP: $WT has changes"; return 2; }
  git -C "$WT" checkout -q --detach "$([ "$2" = A ] && echo "$A" || echo "$B")" || return 2
  ( cd "$WT" && bash "$TOOLS/run.sh" "$SET/$1" --rows "$SET/rows" --pinned "$SET/pinned.json" --passes 1 ${3:-} )
}

case "$DO" in
  dry) # The same script once more, on the quiet desktop: the Editor it opens is there too.
    python - "$TOOLS" "$(cygpath -w "$BASH")" "$SET" "$WT" <<'P'
import os, subprocess, sys
tools, bash, *where = sys.argv[1:]
sys.path.insert(0, os.path.dirname(tools))
import quiet_unity
process = quiet_unity.QuietProcess([bash, tools + "/compare.sh", *where, "dry-here"], show_output=True, editor=True)
code = process.wait(5400)
if code is None:
    print("STOP: took longer than 90 min"); process.kill()
    subprocess.run(["unity", "close", where[1], "--discard"], stdin=subprocess.DEVNULL, timeout=60)   # the Editor is no child of it
sys.exit(1 if code is None else code)
P
    ;;
  dry-here) rm -rf "$SET"/dry-[AB]; for S in A B; do start dry-$S $S --dry || exit 1; done; python "$TOOLS/compare_eval.py" "$SET" "$SET"/dry-A "$SET"/dry-B;;
  measure)
    N=0; for S in A B B A; do N=$((N+1)); [ -f "$SET/$N-$S/pass1/done" ] || start $N-$S $S || { C=$?; echo "STOP: start $N ($S) ended with $C; the same call goes on from here"; exit $C; }; done
    python "$TOOLS/compare_eval.py" "$SET" "$SET"/[1-4]-?;;
  eval) python "$TOOLS/compare_eval.py" "$SET" "$SET"/[1-4]-?;;
  *) usage;;
esac

#!/bin/bash
# What a change costs in the chunk generation: one commit against another, in the order A B B A, each start a fresh Editor
# with the whole code of its side. For a few rows of the suite; the full suite is run.sh.
#
#   bash Docs/Tools/perf_suite/compare.sh <set folder> <checkout> dry      A and B once on a desktop nobody sees: whether it
#                                                                          works, and to fill the Library. No numbers.
#                                                                          Needs a lock line: editor_queue.py take, then free
#   python Docs/Tools/editor_queue.py during <session> "cost of <what>" -- bash Docs/Tools/perf_suite/compare.sh <set folder> <checkout> measure
#                                                                          the four starts that count, 13 to 20 min. Takes the
#                                                                          screen and the focus: only with the owner's yes.
#                                                                          "during" keeps the PC for it and says when it is free.
#                                                                          "measure 2": a second round, when the first is undecided
#   bash Docs/Tools/perf_suite/compare.sh <set folder> <checkout> eval     only the table
#
# <checkout>    another worktree than the one this script is in, clean, with no Editor open: each side is checked out there
#               (detached), and it stays on the last one.
# <set folder>  outside the repo. The results go into it, and a stopped "measure" goes on where it stopped. A
#               disturbed start (compare_eval.py says which) is thrown away and repeated, at most twice a round. It holds:
#   sides        "<full sha of A, before> <full sha of B, after>"
#   rows         one line per row: <name>|<row of the suite>|<label>|<limit in ms, or ->[|<stage>]. The
#                limit stands here before the first start and is not changed afterwards. One row is named control: chunks the
#                change does not touch. What the control moves is taken off the others. Stage: generation, or light or points;
#                when generation changed everywhere, the light is the control: control|Class.Lowland|light|-|light
#   pinned.json  the chunks: samples.json of a pass of run.sh, so that both sides time the same ones
set -u
TOOLS="$(cd "$(dirname "$0")" && pwd -W)" SET="${1:-}" WT="${2:-}" DO="${3:-}" ROUNDS="${4:-1}"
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
  dry-here) rm -rf "$SET"/dry-[AB]; for S in A B; do start dry-$S $S --dry || exit 1; done; python "$TOOLS/compare_eval.py" "$SET";;
  measure)
    [[ "$ROUNDS" =~ ^[1-4]$ ]] || usage
    once(){ [ -f "$SET/$1/pass1/done" ] || start "$1" "${1##*-}" || { C=$?; echo "STOP: start $1 ended with $C; the same call goes on from here"; exit $C; }; }
    N=0; for R in $(seq "$ROUNDS"); do for S in A B B A; do N=$((N+1)); once $N-$S; done; done
    for R in $(seq $((2 * ROUNDS))); do   # each repeated start can show another one as disturbed, so ask again after each
      [ -z "$(compgen -G "$SET/r$R-?/pass1/done")" ] || continue
      read -r S _ <<< "$(python "$TOOLS/compare_eval.py" "$SET" --again | tail -1 | tr -d '\r')"; [ -n "$S" ] || break
      echo "a start of $S was disturbed, once more"; once "r$R-$S"
    done
    python "$TOOLS/compare_eval.py" "$SET";;
  eval) python "$TOOLS/compare_eval.py" "$SET";;
  *) usage;;
esac

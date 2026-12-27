#!/bin/bash
# The full performance suite, start to report. Run it from the root of a clean checkout with no Editor open:
#
#   bash Docs/Tools/perf_suite/run.sh <run folder> [--passes 2] [--only <row>] [--pinned <samples.json>] [--no-everyday] [--no-player] [--dry]
#
#   <run folder>   outside the repo; a stopped run goes on where it stopped when it is given the same folder and options again
#   --only         one row by its name (Biome.Jungle), to try the scripts
#   --pinned       time the chunks of an earlier run (its pass1/samples.json) instead of searching them
#   --no-player    only the Editor's half; the same call without it adds the player's half later, on the same commit
#   --dry          take no focus and make no result: the numbers are thrown away. Another Editor may be open
#
# A pass is the chunk timings in a fresh Editor, then in a fresh player the goal run and the tour through every place. The
# player is built once, without a window, before the first pass.
#
# Every pass is a fresh Editor: its start alone moves the numbers by a few percent, so one start says nothing about a
# small change. The computer has to be left alone meanwhile: the Editor needs the focus, and anything else that computes
# is in the numbers. It stops at the first problem, closes what it opened and counts nothing of that pass. Exit codes:
# 1 wrong call, 2 the checkout is not clean or changed meanwhile, 3 an Editor is open or the Hub is not, 4 the Editor did
# not start or close, 5 focus lost, 6 Burst is off, 7 a test failed or is missing, 8 the results cannot be read,
# 9 the player was not built or its run failed.
set -u
PASSES=2 ONLY="" PINNED="" EVERYDAY=yes PLAYER=yes DRY=no OUT=""
while [ $# -gt 0 ]; do case "$1" in
  --passes) PASSES=$2; shift 2;; --only) ONLY=$2; shift 2;; --pinned) PINNED=$2; shift 2;; --no-everyday) EVERYDAY=no; shift;; --no-player) PLAYER=no; shift;; --dry) DRY=yes; shift;;
  -*) echo "unknown option $1"; exit 1;; *) OUT=$1; shift;; esac; done
[ -n "$OUT" ] && [ -f ProjectSettings/ProjectVersion.txt ] || { sed -n '2,/^set -u/p' "$0" | grep '^#'; exit 1; }
mkdir -p "$OUT" && OUT=$(cd "$OUT" && pwd -W) || exit 1
ROOTW=$(pwd -W | tr / '\\') TOOLS="$(cd "$(dirname "$0")" && pwd -W)" REPORT="$(cd "$(dirname "$0")/.." && pwd -W)/perf_report.py"
UNITY=$(sed -n 's/^m_EditorVersion: //p' ProjectSettings/ProjectVersion.txt | tr -d '\r')
LISTS=Logs/perf-suite EDITOR="" PLAYERJOB="" WATCH="" WATCHER="" GAME="$OUT/player"

say(){ echo "$(date +%H:%M:%S) $*"; }
hidden(){ powershell -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass "$@"; }
cmd(){ timeout "$1" unity cmd "${@:2}" 2>&1; }
eval_(){ cmd 25 eval -- "$1" | grep -viE 'token|bearer|authorization' | grep -v '^$' | tail -1 | tr -d '\r'; }
cpu(){ hidden -Command "Get-Process | Where-Object CPU | ForEach-Object { '{0};{1};{2}' -f \$_.Id,\$_.ProcessName,[int]\$_.CPU }" | tr -d '\r' > "$1"; }
# An Editor starts further Unity.exe for its imports: those are not Editors.
editors(){ hidden -Command "@(Get-CimInstance Win32_Process -Filter \"Name='Unity.exe'\" | Where-Object { \$_.CommandLine -notmatch 'AssetImportWorker' }).Count" | tr -d '\r'; }
# What other programs computed between two looks of cpu. <name> <seconds>; writes <name> and, with the largest one, <name>-top
others(){
  awk -F';' -v s="$2" -v top="$PASS/$1-top" 'NR==FNR{a[$1]=$3;next} $2!~/^(Unity|Infinitile)/{d=$3-a[$1]; if(d>most){most=d;name=$2} all+=d} END{printf "%d s of processor time in %d s\n",all,s; printf "%s %d s\n",name,most > top}' "$PASS/$1-before" "$PASS/$1-after" > "$PASS/$1"
}
alone(){ [ $DRY = yes ] || [ "$(editors)" = "$1" ]; }
runs(){ hidden -Command "if (Get-Process -Id $1 -ErrorAction SilentlyContinue) { exit 0 } exit 1"; }
changes(){ git status --porcelain -- Assets Packages ProjectSettings; }
# Only what this run's Editor wrote: the checkout was clean when it began.
churn(){ git checkout -q -- ProjectSettings/ Assets/Engine/Shaders/Urp/Mats/ Assets/Settings/ 2>/dev/null; }
same(){ churn; [ "$(git rev-parse HEAD)" = "$COMMIT" ] && [ -z "$(changes)" ] || fail 2 "the checkout changed during the run, pass $n does not count"; }
close_player(){ [ -z "$PLAYERJOB" ] || kill "$PLAYERJOB" 2>/dev/null; PLAYERJOB=""; }
close_editor(){
  [ -n "$EDITOR" ] || return 0
  timeout 60 unity close "$ROOTW" --discard > /dev/null 2>&1
  for _ in $(seq 20); do runs "$EDITOR" || { EDITOR=""; return 0; }; sleep 3; done
  hidden -Command "Stop-Process -Id $EDITOR -Force"; sleep 5 # the one this script opened, and it hangs
  runs "$EDITOR" && return 1; EDITOR=""
}
fail(){ local code=$1; shift; say "STOP: $*"; [ -n "$WATCH" ] && touch "$WATCH.stop"; close_player; close_editor; exit "$code"; }

# The watcher looks every 5 s: at the focus, and whether the process still runs. <name> <process id> <seconds it has run>
watch(){ WATCH="$PASS/$1.focus"; rm -f "$WATCH"*; hidden -File "$TOOLS/focus.ps1" -Id "$2" -Watch "$WATCH" & WATCHER=$!; }
watched(){
  touch "$WATCH.stop"; wait "$WATCHER" 2>/dev/null # its last look counts too
  local looks; looks=$(tr -dc 0-9 < "$WATCH.looks" 2>/dev/null)
  if [ $DRY = no ]; then
    [ $(( ${looks:-0} * 6 + 20 )) -ge "$2" ] || fail 5 "$1: the focus was looked at only ${looks:-0} times in $2 s"
    [ -s "$WATCH" ] && fail 5 "$1: another window was in front $(wc -l < "$WATCH") times, first $(head -1 "$WATCH" | tr -d '\r')"
    echo "$1 $looks" >> "$PASS/focused"
  fi
  WATCH=""
}

# Runs tests and waits by the status file, so nothing is asked of the Editor while it times. <name> <seconds> <filter…>
tests(){
  local name=$1 cap=$2 from began status=""; shift 2
  rm -f Temp/pipeline_test_status.json Temp/TestResults.xml Temp/PerformanceTestResults.json
  from=$(( $(wc -c < Logs/editor.log) + 1 ))
  [ $DRY = yes ] || hidden -File "$TOOLS/focus.ps1" -Id "$EDITOR" > /dev/null || fail 5 "$name: the Editor does not get the focus"
  began=$(date +%s); watch "$name" "$EDITOR"
  cmd 60 test run --mode editor "$@" --async-tests true --timeout "$cap" > "$PASS/$name.start.log" || fail 7 "$name did not start, see $PASS/$name.start.log"
  until [ -n "$status" ]; do
    sleep 5
    status=$(grep -oE '"(status|state)" *: *"(completed|error|cancelled)"' Temp/pipeline_test_status.json 2>/dev/null | head -1 | grep -oE 'completed|error|cancelled')
    [ -e "$WATCH.gone" ] && fail 7 "$name: the Editor is gone, see Logs/editor.log"
    [ $(( $(date +%s) - began )) -lt "$cap" ] || fail 7 "$name took longer than $cap s"
  done
  watched "$name" $(( $(date +%s) - began )); sleep 3
  tail -c +$from Logs/editor.log | grep -viE 'token|bearer|authorization' > "$PASS/$name.log"
  [ "$status" = completed ] || fail 7 "$name ended with $status"
  cp Temp/TestResults.xml "$PASS/$name.xml" && cp Temp/PerformanceTestResults.json "$PASS/$name.json" || fail 7 "$name left no results"
  python "$REPORT" check "$PASS/$name.xml" || fail 7 "$name has a failed test"
  local bad; bad=$(grep -E 'HashMap is full|Burst error|error CS[0-9]|Crash!!!' "$PASS/$name.log" | sort -u | head -3)
  [ -z "$bad" ] || fail 7 "$name: $bad"
}

# Runs the player to its end. <name> <seconds> <arguments…>
player(){
  local name=$1 cap=$2 full=1 code=0 job id began; shift 2
  [ $DRY = yes ] && full=0
  alone 0 || fail 3 "an Editor is open"
  MSYS_NO_PATHCONV=1 "$GAME/Infinitile.exe" -screen-width 1920 -screen-height 1080 -screen-fullscreen $full -logFile "$(cygpath -w "$PASS/$name.log")" "$@" < /dev/null &
  job=$!; PLAYERJOB=$job; began=$(date +%s); sleep 5
  id=$(cat "/proc/$job/winpid" 2>/dev/null) && [ -n "$id" ] || fail 9 "$name: the player ended at once, see $PASS/$name.log"
  if [ $DRY = no ]; then
    hidden -File "$TOOLS/focus.ps1" -Id "$id" > /dev/null || { sleep 5; hidden -File "$TOOLS/focus.ps1" -Id "$id" > /dev/null; } || { fail 5 "$name: the player does not get the focus"; }
  fi
  watch "$name" "$id"
  timeout "$cap" tail --pid=$job -f /dev/null || { fail 9 "$name took longer than $cap s"; }
  wait $job || code=$?
  PLAYERJOB=""
  watched "$name" $(( $(date +%s) - began - 15 ))
  [ $code = 0 ] || fail 9 "$name ended with code $code, see $PASS/$name.log"
}

[ -z "$(changes)" ] || { changes; echo "STOP: the checkout has changes: the result must belong to a commit"; exit 2; }
alone 0 || fail 3 "an Editor is open"
hidden -Command 'if (Get-Process "Unity Hub" -ErrorAction SilentlyContinue) { exit 0 } exit 1' || fail 3 "the Unity Hub is not running"
COMMIT=$(git rev-parse HEAD)
[ -z "$PINNED" ] || [ -f "$PINNED" ] || fail 1 "no list at $PINNED"
CALL="$COMMIT only=$ONLY everyday=$EVERYDAY dry=$DRY pinned=$([ -z "$PINNED" ] || md5sum < "$PINNED" | cut -c1-32)"
[ ! -f "$OUT/call" ] || [ "$(cat "$OUT/call")" = "$CALL" ] || fail 1 "$OUT holds passes of another commit or other options; take a new folder"
echo "$CALL" > "$OUT/call"; echo "$COMMIT" > "$OUT/commit"
mkdir -p $LISTS; rm -f $LISTS/pinned.json; [ -z "$PINNED" ] || cp "$PINNED" $LISTS/pinned.json || fail 1 "the list cannot be copied"
trap 'rm -f '"$LISTS"'/pinned.json; [ -n "$WATCH" ] && touch "$WATCH.stop"; close_player; churn' EXIT

# The run keeps its player in its own folder: another build in Builds/Mono meanwhile changes nothing.
if [ $PLAYER = yes ] && [ ! -f "$GAME/build-info.txt" ]; then
  say "building the player"; mkdir -p Builds/Mono; n=1; same; alone 0 || fail 3 "an Editor is open"; rm -f Builds/Mono/Infinitile.exe
  MSYS_NO_PATHCONV=1 timeout 3000 "/c/Program Files/Unity/Hub/Editor/$UNITY/Editor/Unity.exe" -batchmode -quit -projectPath "$ROOTW" -executeMethod Engine.Editor.Build.GoalRunPlayerBuild.BuildFromCommandLine \
    -goalrunBackend Mono -logFile "$(cygpath -w "$OUT/build.log")" < /dev/null > /dev/null 2>&1 && [ -f Builds/Mono/Infinitile.exe ] || fail 9 "the player was not built, see $OUT/build.log"
  churn; rm -rf "$GAME.part"; mkdir "$GAME.part" && cp -r Builds/Mono/. "$GAME.part" && rm -rf "$GAME.part"/*_DoNotShip "$GAME.part"/*_ButDontShipItWithYourBuild && mv "$GAME.part" "$GAME" || fail 9 "the player cannot be copied to $GAME"
fi

editor_half(){
  rm -rf "$PASS"; mkdir -p "$PASS" Logs; START=$(date +%s)
  say "pass $n of $PASSES: opening the Editor"
  sleep 20 # what the last Editor left running ends first
  alone 0 || fail 3 "an Editor is open"
  same
  MSYS_NO_PATHCONV=1 timeout 620 unity open "$ROOTW" --editor-version "$UNITY" --until-ready --timeout 600 --args "-logFile $ROOTW\\Logs\\editor.log" > "$PASS/open.log" 2>&1
  EDITOR=$(eval_ 'return System.Diagnostics.Process.GetCurrentProcess().Id.ToString();')
  [[ $EDITOR =~ ^[0-9]+$ ]] || { EDITOR=""; fail 4 "the Editor does not answer; close it by hand"; }
  ready=no; for _ in $(seq 30); do [ "$(eval_ 'return UnityEditor.EditorApplication.isCompiling || UnityEditor.EditorApplication.isUpdating ? "busy" : "idle";')" = idle ] && { ready=yes; break; }; sleep 10; done
  [ $ready = yes ] || fail 4 "the Editor is not ready, see Logs/editor.log"
  WORKERS=$(eval_ 'return Unity.Jobs.LowLevel.Unsafe.JobsUtility.JobWorkerCount.ToString();')
  [[ $WORKERS =~ ^[0-9]+$ ]] || fail 4 "the Editor does not answer"
  echo "$WORKERS" > "$OUT/workers"
  # Burst can stay off after a start without a word, and code it has not compiled yet runs managed: the second run of a
  # test that makes chunks takes about a second with Burst and half a minute without.
  burst=99; for _ in 1 2 3; do burst=$(cmd 200 test run --mode editor --filter ShippedVolcanoChunks --timeout 180 | grep -oE 'Passed +[0-9]+' | grep -oE '[0-9]+$' | head -1); [ "${burst:-99}" -le 5 ] && break; done
  [ "${burst:-99}" -le 5 ] || fail 6 "Burst is off (${burst:-no} s for the test that makes chunks)"
  alone 1 || fail 3 "another Editor is open"
  cpu "$PASS/others-before"; T=$(date +%s)
  say "pass $n: the suite"
  if [ -n "$ONLY" ]; then tests suite 600 --filter "FullPerfSuite.Row(\"$ONLY\")" --include-explicit true; else tests suite 3600 --filter PerfFull --filter-type category --include-explicit true; fi
  cp $LISTS/samples.json "$PASS/samples.json" || fail 7 "no chunk list"
  if [ $EVERYDAY = yes ]; then say "pass $n: the everyday benchmarks"; tests everyday 1800 --filter Engine.Tests.Performance; fi
  cpu "$PASS/others-after"; others others $(( $(date +%s) - T ))
  alone 1 || fail 3 "another Editor was opened meanwhile"
  close_editor || fail 4 "the Editor does not close"
  same; date +%Y-%m-%dT%H:%M:%S > "$OUT/date"; touch "$PASS/done"
  say "pass $n: the Editor is through in $(( ($(date +%s) - START) / 60 )) min. Other programs used $(cat "$PASS/others"), most of it $(cat "$PASS/others-top")"
}

player_half(){
  local list extra=(); list=$(cygpath -w "$PASS/samples.json"); [ $DRY = yes ] && extra=(-perftour-short)
  rm -rf "$PASS/tour" "$PASS/goal.txt"; [ ! -f "$PASS/focused" ] || sed -i '/^goal\|^tour/d' "$PASS/focused"
  sleep 10; same; cpu "$PASS/others-player-before"; T=$(date +%s)
  if [ -z "$ONLY" ]; then say "pass $n: the goal run"; player goal 900 -goalrun -goalrun-draw 12 -goalrun-out "$(cygpath -w "$PASS/goal.txt")"; fi
  say "pass $n: the tour"; player tour 5400 -perftour "$list" -perftour-out "$(cygpath -w "$PASS/tour")" ${extra[@]+"${extra[@]}"}
  cpu "$PASS/others-player-after"; others others-player $(( $(date +%s) - T )); alone 0 || fail 3 "an Editor was opened meanwhile"
  python "$REPORT" check-player "$PASS" $([ -z "$ONLY" ] || echo --only) $([ $DRY = no ] || echo --dry) || fail 9 "the player's half of pass $n does not count"
  same; date +%Y-%m-%dT%H:%M:%S > "$OUT/date"; touch "$PASS/player-done"
  say "pass $n: the player is through. Other programs used $(cat "$PASS/others-player"), most of it $(cat "$PASS/others-player-top")"
}

for n in $(seq "$PASSES"); do
  PASS="$OUT/pass$n"
  [ -f "$PASS/done" ] && say "pass $n: the Editor's half is there already" || editor_half
  if [ $PLAYER = yes ]; then [ -f "$PASS/player-done" ] && say "pass $n: the player's half is there already" || player_half; fi
done

python - "$OUT" "$DRY" "$PINNED" "$ONLY" "$PASSES" "$(git branch --show-current)" "$PLAYER" <<'P' || exit 8
import json, os, sys
out, dry, pinned, only, passes, branch, player = sys.argv[1:]
text = lambda name: open(os.path.join(out, name), encoding="utf-8", errors="replace").read().strip()
checks = [f"Pass {n}, {half}: other programs used {text(f'pass{n}/{name}')}." for n in range(1, int(passes) + 1)
          for half, name in [("Editor", "others")] + ([("game", "others-player")] if player == "yes" else [])]
if dry == "no":
    looks = sum(int(line.split()[1]) for n in range(1, int(passes) + 1) for line in text(f"pass{n}/focused").splitlines())
    checks.insert(0, f"The measured window had the focus at every one of {looks} looks, one every 5 s.")
json.dump({"date": text("date"), "commit": text("commit"), "branch": branch, "workers": int(text("workers")), "passes": int(passes), "only": only, "dry": dry == "yes", "player": player == "yes",
           "pinned": bool(pinned), "checks": checks}, open(os.path.join(out, "run.json"), "w", encoding="utf-8"), indent=1)
P
if [ $DRY = yes ] || [ -n "$ONLY" ]; then
  rm -rf "$OUT/try"; python "$REPORT" collect "$OUT" --out "$OUT/try" || exit 8
  python "$REPORT" report "$OUT"/try/*.json --alone; [ $? -le 1 ] || exit 8
  say "a try: no result in the repo"; exit 0
fi
RESULT=$(python "$REPORT" collect "$OUT" | tr -d '\r'); [ -f "$RESULT" ] || exit 8
python "$REPORT" report "$RESULT" --html "$OUT/report.html"; [ $? -le 1 ] || exit 8
say "result: $RESULT, page: $OUT/report.html"

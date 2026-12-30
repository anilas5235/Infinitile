# The part of run.sh behind --game: a finished game at another picture size, no Editor and no build. run.sh reads this file.
#
# 1. The goal run at draw distance 12: standing and two flights.
# 2. The tour through all places of an earlier result, the same eyes and flights, at draw distance 12.
# 3. The ten slowest of them again at draw distance 16.
# 4. When less than 45 min are gone: the five slowest of 2 and of 3 a second time, each in a fresh game.
#
# About 40 min. Every part has its own start of the game. When something disturbs one, for example another window in front,
# the run stops there and goes on with the missing parts, up to three times; the same command does it later too. The picture has to be as large as asked for and on the main monitor; that is looked at after every part, first after 2 min.
# The result goes to Docs/Performance/player, apart from the results of the suite: nothing is ever compared with it.
MANY=10 AGAIN=5 LAST_START=2700
REPORT="$TOOLS/game_report.py" PREFS="$(pwd -W)/$LISTS/window-before.json" EYES="" OWN=Infinitile # one place for all runs: a run that was killed is cleaned up by the next
[ -f "$GIVEN/Infinitile.exe" ] || fail 1 "no Infinitile.exe in $GIVEN"
[ -f "$PLACES" ] || fail 1 "--places wants a result of the suite"
[[ $BUILT =~ ^[0-9a-f]{40}$ ]] || fail 1 "--commit wants the whole sha the game was built from"
GAME=$(cd "$GIVEN" && pwd -W) PASS=$OUT
WINDOW=(-monitor 1 "${WINDOW[@]}")
[ $DRY = no ] || STARTER=(python "$TOOLS/../quiet_unity.py" --editor --unity)
[ "$(games)" = 0 ] || fail 3 "the game is open"
CALL="game $(cat "$GAME/Infinitile.exe" "$GAME"/*_Data/Managed/Engine*.dll "$GAME"/*_Data/level0 | md5sum | cut -c1-32) commit=$BUILT size=$SIZE only=$ONLY dry=$DRY places=$(md5sum < "$PLACES" | cut -c1-32)"
[ ! -f "$OUT/call" ] || [ "$(cat "$OUT/call")" = "$CALL" ] || fail 1 "$OUT holds a run of another game or other options; take a new folder"
echo "$CALL" > "$OUT/call"

prefs(){ hidden -File "$TOOLS/window_prefs.ps1" -Game "$GAME" "$@"; }
# The game writes its window into the registry when it ends, so its end is waited for.
tidy(){
  [ -z "$WATCH" ] || touch "$WATCH.stop"
  close_player; [ -z "$EYES" ] || kill "$EYES" 2>/dev/null
  for _ in $(seq 10); do [ "$(games)" = 0 ] && break; sleep 1; done
  prefs -Restore "$PREFS" || say "the window values of the game were not put back: they are in $PREFS"
}
mkdir -p "$LISTS"; prefs -Save "$PREFS" && [ -f "$PREFS" ] || fail 9 "the window values of the game cannot be saved"
trap tidy EXIT
trap 'exit 130' INT TERM HUP

# <name> <what it is> <seconds> <arguments…>
part(){
  local name=$1 what=$2 cap=$3 began; shift 3
  [ ! -f "$OUT/$name.done" ] || { say "$what: there already"; return; }
  say "$what"; rm -rf "${OUT:?}/${name:?}"; rm -f "$OUT/$name.gpu.csv" "$OUT/$name.window.json"; mkdir -p "$OUT/$name"; sleep 5
  cpu "$OUT/$name-others-before"; began=$(date +%s)
  python "$TOOLS/game_watch.py" "$OUT/$name" "$OUT/$name/tour.json" & EYES=$!
  player "$name" "$cap" "$@"
  for _ in $(seq 10); do kill -0 $EYES 2>/dev/null || break; sleep 1; done; kill $EYES 2>/dev/null; EYES=""
  cpu "$OUT/$name-others-after"; others "$name-others" $(( $(date +%s) - began ))
  alone 0 || alone 0 || alone 0 || fail 3 "$what: a Unity was opened meanwhile" # one look can fail by itself
  python "$REPORT" check "$OUT" "$name" "$SIZE" $([ $DRY = no ] || echo --dry) || fail 9 "$what does not count"
  touch "$OUT/$name.done"; say "$what is through. Other programs used $(cat "$OUT/$name-others"), most of it $(cat "$OUT/$name-others-top")"
}
# <name> <draw distance> <what it is>; its places are in <name>.places
tour(){
  local short=(); [ $DRY = no ] || short=(-perftour-short)
  part "$1" "$3" 5400 -perftour "$(cygpath -w "$OUT/$1.places")" -perftour-out "$(cygpath -w "$OUT/$1")" -perftour-draw "$2" ${short[@]+"${short[@]}"}
}
places(){ [ -f "$OUT/$1.done" ] || python "$REPORT" places "$PLACES" "$OUT/$1.places" "${@:2}" || fail 1 "no list of places for $1"; }

[ -n "$ONLY" ] || part goal "the goal run" 900 -goalrun -goalrun-draw 12 -goalrun-out "$(cygpath -w "$OUT/goal/goal.txt")"
places tour12 --only "$ONLY"
tour tour12 12 "the tour at draw distance 12"
places tour16 --slowest $MANY "$OUT/tour12"
tour tour16 16 "the slowest places at draw distance 16"
for draw in 12 16; do
  [ $SECONDS -lt $LAST_START ] || { say "no second look at draw distance $draw: the time is up"; continue; }
  places again$draw --slowest $AGAIN "$OUT/tour$draw"
  tour again$draw $draw "a second look at draw distance $draw"
done
FOLDER="$TOOLS/../../Performance/player"; [ $DRY = no ] && [ -z "$ONLY" ] || FOLDER="$OUT/try"
python "$REPORT" collect "$OUT" "$PLACES" "$BUILT" "$SIZE" "$FOLDER" $([ $DRY = no ] || echo --dry) || exit 8

---
name: playtest-screenshots
description: Load before you take in-game screenshots in this project, make a shot sheet for the owner, or move the player or camera to a spot in Play mode. It covers the shot runner (a JSON shot list in Docs/Tools/shots or the notes, `shots <list>` in the console or one `ShotRunner.Run` eval, PNGs plus manifest.json), the console commands pose, look, hud, shot, shots, mode, time, tp, locate and goto, contact sheets with Docs/Tools/shot_sheet.py, the agent review before the owner's look, finding biome spots, and the hand recipe for odd cases. For films of something that moves see `new-animation` (process.md) and its recorder. For a search for faults all over the world (a world tour) see `world-tour`, which writes its lists itself. For the in-game test wall of new voxels see `new-voxel`; for template gardens, `new-template`.
---

# In-game shots

You need your own Editor and an Editor slot (`editor-queue-timing`), and the `unity-cli` rules apply. Take shots
**after** the tests (`unity-tests`), because a Play session before a test run has led to crashes. UI and
in-game behaviour are the owner's to judge. List what they should look at, and never claim that something works
in the game.

The way to take shots is the **shot runner** (DEC-897…899): write a shot list, start it with one eval, wait for
its `manifest.json`, build the sheets, have an agent review them, then show the owner. The hand recipe at the end
is only for what a list cannot do.

## 1. Write a shot list

A JSON file. Reusable lists (tours of the shipped seed, the test-wall views) go in `Docs/Tools/shots/<name>.json`
in the repo (`ShotListTests` reads every one); one-off lists go in your notes folder.

```json
{
  "name": "cone-terraces",
  "seed": 1337,
  "width": 1920, "height": 1080,
  "defaults": { "time": 12.5, "fov": 0, "hud": false },
  "spots": [
    { "name": "cone-east", "at": [1840, 300, -512],
      "shots": [ { "name": "wide", "pos": [1790, 300, -560], "yaw": 45, "pitch": 20 } ],
      "orbit": { "target": [1840, 240, -512], "distance": 70, "yaws": 8, "pitches": [12, 45] } },
    { "name": "plain", "shots": [ { "pos": [2400, 220, 100], "yaw": 270, "pitch": 8, "time": 18 } ] }
  ]
}
```

- **pos is the eye** (the camera), not the feet. Yaw 0 looks to +z (north), 90 to +x (east); a positive pitch
  looks down, at most ±80 (the player's look limit).
- **Spots.** The world loads around the player, so the runner moves the eye to a spot's `at` (default: its first
  shot) once and waits there until the world is built, then takes every shot of the spot without waiting again.
  Put shots that lie close together (within ~200 blocks) in one spot; a far place is its own spot. A shot whose
  chunk is not loaded makes the runner wait again where it is, once; if that wait gives up too, the shot is
  taken as it is and the spot is marked `timedOut`.
- **Orbit:** `yaws` views evenly round the `target` from `distance`, at each pitch of `pitches` (or one `pitch`),
  starting at `startYaw` (default 0). Shot names become `orbit_y045_p12` (`p-10` for a camera below the target).
  The eye sits `distance · sin(pitch)` above the target, and nothing checks the line of sight. Put the target on
  the surface (the water surface at sea level 127), sample the ground on the circle (`TrySampleColumn`, "Finding
  spots") and keep the eye 20+ blocks above it; over forest use pitch 50+. On 2026-12-20, pitch 25 at distance 60
  put one hills view inside a hill and six jungle views in the canopy; pitch 40 / 55 fixed both.
- **Values per shot:** `time` (hours, default 12.5; the clock stays frozen), `fov` (0 = the camera's own), `hud`
  (true closes the console and takes a screen capture at the Game view's size with the HUD in it; false, the
  default, renders the camera straight into a `width` × `height` texture). Set them in `defaults` of the list, of a spot, in an `orbit` or on a
  shot; the inner one wins.
- **seed:** the run does not start on a world with another seed (it never changes the seed). Leave it out only for
  lists that do not depend on the world (the test wall).
- Names (list, spots, shots) may have letters, digits, `-` and `_`; they become folder and file names. Windows
  device names (`CON`, `NUL`, `COM1` …) are refused, and so are the spot names `overview` and `sheets`, which
  the sheet builder uses. Do not name a list file `stop.json` or `status.json`: `shots stop` and `shots status`
  are the subcommands (give the path instead). Positions must lie within ±1 000 000.
- **Fog** limits the view to about 200–300 blocks, so stand 20–60 blocks above the ground you want to show.

## 2. Run it

```bash
cd "<worktree>"
E() { timeout 20 unity cmd eval -- "$1" 2>&1 | grep -viE 'token|bearer|authorization' | grep -v '^$' | tail -1 | cut -c1-300; }
OUT="<notes folder>/<topic>/run1"                     # absolute, forward slashes, no spaces; never Assets/ or Temp/ for keeps
timeout 60 unity cmd scene open --path Assets/Scenes/SampleScene.unity > /dev/null 2>&1   # a fresh Editor may show an empty scene
timeout 60 unity cmd editor.playmode start > /dev/null 2>&1   # also turns Run In Background on until Play mode ends
for i in $(seq 36); do [ "$(E 'return Engine.Scripts.Commands.CommandConsole.Active != null ? "up" : "no";')" = up ] && break; sleep 5; done
E "return Engine.Scripts.Shots.ShotRunner.Run(\"<list path or name>\", \"$OUT\");"   # prints "Shooting N shots at M spots into …" or why not
until [ -f "$OUT/manifest.json" ]; do sleep 10; done   # with the watchdog running (below); a spot gives up after 90 s
E 'return Engine.Scripts.Shots.ShotRunner.Status;'      # "done 30/30 shots in 95.2 s: …", or what timed out or failed
python Docs/Tools/shot_sheet.py "$OUT"                  # sheets/<spot>.jpg + sheets/overview.jpg, wait and render per spot
timeout 60 unity cmd editor.playmode stop > /dev/null 2>&1
git checkout -- ProjectSettings/                        # Play mode rewrites some ProjectSettings files
```

- The Editor for pictures runs on the desktop nobody sees: `python Docs/Tools/quiet_unity.py --editor -logFile …`
  (`unity-cli`, "Without the screen and the focus"), never `unity open`. Only a timing may take the screen and the focus, and only
  when the owner has agreed; `unity open` is for an Editor the owner wants to look into.
- Start `watch-editor.ps1 -Mode health` in the background and hidden before Play mode (`unity-cli`, "Fail fast":
  Bash tool, `-WindowStyle Hidden`), so a frozen Play session trips within minutes. Bound the manifest wait too
  (about 2 min per spot plus 1 s per shot).
- The runner needs nothing else: it waits for the player to be released, switches to Spectator, freezes the clock
  at the shot's time, hides the HUD, and at the end puts mode, clock, HUD and view back. It works with the Editor
  out of focus. `ShotRunner.Status` says what it is doing; `ShotRunner.Stop()` (or `shots stop`) ends a run with a
  manifest of what was taken.
- **Ready** means the world has taken the new focus, all three stages (data, light, mesh) sleep and no
  partition waits for the renderer, for 10 frames and 0.3 s (`VoxelWorld.PipelineIdle`, DEC-898). A spot that is
  not ready after 90 s is shot anyway and marked `timedOut` in the manifest and red on the sheet: retake it, never
  hand it on unmarked.
- `manifest.json` lists per spot the wait (`waitMs`, `timedOut`) and per shot the file, eye, yaw, pitch, fov,
  time, `taken`, `renderMs` and any error. Quote the timings in your notes or PR.
- Never write shots into `Assets/` or a tracked `Screenshots/` folder. `Temp/` is wiped when the Editor restarts,
  so give `ShotRunner.Run` a notes-folder path.

## 3. Review before the owner

Before any owner look round, an independent agent looks at the sheets first (owner, 2026-12-19): a read-only
Opus subagent or reviewer session gets the sheets, the list and what the owner picked so far for the topic, and
judges the shots against those picks, the terrain look goals and the Kenney tile style. Fix or flag what it finds
(shafts, floating or leaking water, seams, empty areas, colour clashes, a broken earlier pick, timed-out spots),
then show the owner the sheets with the reviewer's verdict.

Hand the owner a short `.md` table in the notes folder: sheet, spot, what it shows, what they should judge, and
what is not in the picture and why (no flora yet, fog, time of day), so they do not judge a missing feature as a
bug. A screenshot is evidence for the owner's review, not a sign-off.

## 4. Console commands (also for the owner)

**T** or **/** opens the console. Agents cannot type into it (neither simulated text nor `KeyDownEvent` reaches
the UI Toolkit TextField); from a shell use `ShotRunner.Run`, or
`Engine.Scripts.Commands.CommandConsole.Active.Submit("<line>")` in an eval for any command line.

| Command | What it does |
|---|---|
| `pose x y z [yaw] [pitch]` | puts the **eye** at x y z (`~` relative to the eye; whole x and z go to the block's middle); yaw and pitch stay when left out; `back` returns |
| `look [yaw] [pitch]` | turns the view, or shows it |
| `hud [on\|off]` | hides everything but the console, or shows it again |
| `shot [name]` | one 1920 × 1080 picture of the view, no HUD, into `Temp/shots/single/` |
| `shots <list> [folder]`, `shots stop`, `shots status` | runs a list (a path, or a name in `Docs/Tools/shots`; `stop` and `status` are taken), stops it, says how far it is |
| `mode walk\|fly\|spectator`, `time <h>\|freeze\|run` | movement mode (also while the player is held), time of day |
| `tp x y z`, `locate <target>`, `goto <target>`, `mark`, `where`, `draw` | feet teleport, finding biomes, rivers, cave mouths, peaks; `help` lists everything |
| `borders off\|chunks\|partitions [rings]` | lines along the borders of chunks or partitions round the camera, as many to each side as the number says |
| `detail [what] [blocks\|none]`, `detail mark on\|off`, `detail reset` | from how far on leaves, plants, water, caustics and smoke stand still or get simpler; `mark` colours it |

Paths in console arguments cannot have spaces.

## 5. Finding spots

Spawn (0, 0) is under water with the shipped settings.

- **Sample the biome map** in one eval, for example a 49 × 49 grid at stride 96 (under 5 s):
  `Engine.Scripts.World.VoxelWorld.Instance.TrySampleColumn(x, z, out var s)` gives the hard biome, the height and
  the climate values of a column. Put the eye 20–60 blocks over the column's height.
- **`locate <target>`** finds the nearest biome, river, cave mouth or highest peak (`help locate` lists the
  targets): `CommandConsole.Active.Submit("locate Desert")`, then read the last console line.
- **Free views without trying:** `Docs/Tools/world_tour/lists.py` (`world-tour`) finds eyes that really see a place, out of
  chunks written to disk.
- **World report:** the explicit report tests write tour lists, for example
  `unity cmd test run --mode editor --filter Engine.Tests.EditMode.WorldReportTests.RiverReport_FiveSeeds --include-explicit true`
  writes `Temp/world-report/rivers.txt`.

## 6. The hand recipe (odd cases only)

A film of numbered frames at a fixed time step (wind, water, particles) has its own recorder and tools: `new-animation`,
[process.md](../new-animation/process.md), section 4. For anything else a list cannot do (a moving camera, a menu open, a voxel edit between two shots), pose by eval and read
every pose back before you capture:

```bash
FIND="var m = UnityEngine.Object.FindFirstObjectByType<Player.PlayerControllerManager>(); var pm = UnityEngine.Object.FindFirstObjectByType<Player.PlayerManager>();"
SPEC=Player.PlayerControllerManager.MovementMode.Spectator
E "$FIND m.SwitchMovementMode($SPEC, true); return \"setup \" + m.RequestedMode;"
E "Engine.Scripts.Commands.CommandConsole.Active.Submit(\"pose 190 232 880 270 8\"); return \"posed\";"
sleep 22   # or poll Engine.Scripts.World.VoxelWorld.Instance.PipelineIdle
E "$FIND return (pm.PlayerEnabled && m.Mode == $SPEC ? \"OK \" : \"BAD \") + m.Mode + \" \" + UnityEngine.Camera.main.transform.position;"
# only on OK:
timeout 60 unity cmd capture game_view --source camera --width 1920 --height 1080 --output-path "Temp/shots/s01.png" > /dev/null 2>&1
```

- **Held player.** `PlayerManager` holds the player (`PlayerEnabled` false, `m.Mode` reads `None`) until the
  ground under it is ready: at the start of Play mode, after a draw-distance change, a `Regenerate` or a walking
  teleport. A mode switched to while held waits in `m.RequestedMode` and applies on release, and a spectator is
  released at its pose (no move to the spawn ground, no set-down). Before that fix (2026-12-19) a switch during the
  hold was overwritten by Walking and the player fell out of the air.
- **Spectator** flies through blocks. A *walking* player that is teleported is held until the voxel data under it is
  loaded.
- **Daylight:** `time 12.5` and `time freeze` in the console, or `DayNightCycle.Speed = 0`, `TimeOfDay = 12.5`. For
  a lighting-neutral look the V6a tours disabled `DayNightCycle` and called
  `Engine.Scripts.Render.VoxelLightingGlobals.Set(1f, UnityEngine.Color.white, 0.75f)`. Liquid fog comes from
  `UnderwaterFogFeature` (a URP renderer feature), not from RenderSettings.
- **Blocks set by console or eval are lost when their chunk unloads.** Go to the spot first, then build there.
- **Fog values changed by an eval** show only after `VoxelPostProcessHandler._airFogColumn` is reset: the fog is kept per column.
- **The player still edits blocks in a shot session.** The left mouse button and Enter break, the right button
  places. Do not click into the Game view or press Enter while it has focus. If a hole shows up anyway, turn the
  editor off: `UnityEngine.Object.FindFirstObjectByType<Player.VoxelEditor>().enabled = false;` (the end of a hold
  turns it on again).
- Keep each eval short (5 s main-thread limit), one pose per eval. Exit Play mode restores every runtime change.
  Never recompile C# during Play mode.

| Capture (pipeline 1.0.0) | Command |
|---|---|
| Clean world shot, no HUD | `unity cmd capture game_view --source camera --width 1920 --height 1080 --output-path <path>` |
| What the Game window shows | `unity cmd capture game_view --output-path <path>` (source `screen`, the default) |
| With the UI Toolkit HUD | eval `UnityEngine.ScreenCapture.CaptureScreenshot("<abs path>")`. For the inventory, `SendMessage("SetInventory", true)` on the UIDocument object |

A Play session in an unfocused Editor can freeze (`Time.frameCount` stops) and `game_view` then returns a stale
frame; `editor.playmode start` turns Run In Background on, which fixes that. The runner's camera render does not
depend on the Game view at all.

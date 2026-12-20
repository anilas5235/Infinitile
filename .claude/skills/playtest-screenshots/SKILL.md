---
name: playtest-screenshots
description: Load before you enter Play mode in this project's Editor from the shell to take in-game screenshots, run a world tour, build a shot sheet for the owner, or move the player or camera to a spot. It covers spectator mode (G), teleporting, the in-game console (`tp`, `locate`, `goto`), hiding the HUD, freezing daylight, `unity cmd capture game_view`, and finding biome spots. For new voxels and the in-game test wall, use `new-voxel`; for template gardens and template review shots, `new-template`.
---

# Play-tests and screenshots

You need your own Editor and an Editor slot (`editor-queue-timing`), and the `unity-cli` rules apply. Take shots
**after** the test tiers (`unity-tests`), because a Play session before a test run has led to crashes. UI and
in-game behaviour are the owner's to judge. List what they should look at, and never claim that something works
in the game.

## The loop

Start `watch-editor.ps1 -Mode health` in the background and hidden before Play mode (`unity-cli`, "Fail fast":
Bash tool, `-WindowStyle Hidden`), and wrap
every call below in `timeout 60` (`timeout 20` for evals), so a frozen Play session trips within minutes.

```bash
cd "<worktree>"
E() { timeout 20 unity cmd eval -- "$1" 2>&1 | grep -viE 'token|bearer|authorization' | grep -v '^$' | tail -1 | cut -c1-200; }
PCM=Player.PlayerControllerManager; SPEC=$PCM.MovementMode.Spectator
FIND="var m = UnityEngine.Object.FindFirstObjectByType<$PCM>(); var pm = UnityEngine.Object.FindFirstObjectByType<Player.PlayerManager>();"
timeout 60 unity cmd scene open --path Assets/Scenes/SampleScene.unity > /dev/null 2>&1   # a fresh Editor may show an empty scene
timeout 60 unity cmd editor.playmode start > /dev/null 2>&1   # also turns Run In Background on until Play mode ends

# 1. Wait until the player is released (the ground under the spawn is ready), 3 min at most. Never a fixed sleep.
ready=no; for i in $(seq 36); do
  [ "$(E "$FIND return pm != null && pm.PlayerEnabled ? \"ready\" : \"held\";")" = ready ] && { ready=yes; break; }
  sleep 5; done
[ $ready = yes ] || { echo "ABORT: player never released, read the log"; }   # stop here, do not shoot

# 2. Set-up: HUD off, noon, spectator. The answer must say Spectator.
E "var h = UnityEngine.GameObject.Find(\"HUD\"); if (h != null) h.SetActive(false);
   var d = UnityEngine.Object.FindFirstObjectByType<Engine.Scripts.Render.DayNightCycle>(); if (d != null) { d.Speed = 0; d.TimeOfDay = 12.5f; }
   $FIND m.SwitchMovementMode($SPEC, true); return \"setup \" + m.Mode;"

# 3. One shot: pose, wait for the chunks, read the pose back, capture only if it is Spectator at the pose.
shot() {   # shot <name> <x> <y> <z> <yaw> <pitch>
  local P="new UnityEngine.Vector3($2f, $3f, $4f)" c
  E "$FIND m.SwitchMovementMode($SPEC); m.transform.position = $P; m.transform.rotation = UnityEngine.Quaternion.Euler(0, $5f, 0);
     UnityEngine.Object.FindFirstObjectByType<Player.LookController>().SetPitch($6f); return \"posed\";" > /dev/null
  sleep 22                                             # chunks around the new spot
  c=$(E "$FIND bool ok = pm.PlayerEnabled && m.Mode == $SPEC && (m.transform.position - $P).magnitude < 0.01f;
         return (ok ? \"OK \" : \"BAD \") + m.Mode + \" \" + m.transform.position + (pm.PlayerEnabled ? \"\" : \" held\");")
  case "$c" in
    OK*) timeout 60 unity cmd capture game_view --source camera --width 1920 --height 1080 --output-path "Temp/shots/$1.png" > /dev/null 2>&1
         echo "$1 $c" ;;
    *)   echo "ABORT $1: ${c:-no answer}"; return 1 ;;   # no shot: fix the cause, never hand it on
  esac
}
shot s01_ridge_from190_232_880_lookW 190 232 880 270 8

timeout 60 unity cmd editor.playmode stop > /dev/null 2>&1
cp Temp/shots/*.png "<notes folder or scratchpad>/"   # Temp/ is wiped when the Editor restarts
git checkout -- ProjectSettings/                      # Play mode rewrites some ProjectSettings files
```

- **Spectator mode** flies through blocks and has no CharacterController that snaps back. In the game, **G**
  cycles walking → flying → spectator. From the shell, use `SwitchMovementMode(Spectator, true)` as above.
  Teleporting a *walking* player without it makes the body snap back or fall through colliders that are not
  built yet, and logs "Move called on inactive controller".
- **Held player.** `PlayerManager` holds the player (`PlayerEnabled` false, `m.Mode` reads `None`) until the
  ground under it is ready: at the start of Play mode, after a draw-distance change, a `Regenerate` or a walking
  teleport. A mode switched to while held waits in `m.RequestedMode` and applies on release, and a spectator is
  released at its pose (no move to the spawn ground, no set-down). Before the fix (PR on 2026-12-19) a switch
  during the hold was overwritten by Walking on release and the player fell out of the air. Still wait for
  `PlayerEnabled` and read every pose back: a shot whose check says `BAD` or `held` is not taken.
- **Pose:** the position goes on the `PlayerControllerManager` transform and the yaw on its rotation. Yaw 0
  looks to +z (north), 90 to +x (east). Pitch goes through `LookController.SetPitch(deg)`, and positive looks down.
  Write the pose into the file name or the sheet: `s01_<what>_from<x>_<y>_<z>_look<dir>.png`.
- **Daylight:** freeze it (`Speed = 0`, `TimeOfDay = 12.5`), otherwise shots go dark during a tour. For a
  lighting-neutral look the V6a tours disabled `DayNightCycle` and called
  `Engine.Scripts.Render.VoxelLightingGlobals.Set(1f, UnityEngine.Color.white, 0.75f)`.
- **Fog** limits the view to about 200–300 blocks, so stand 20–60 blocks above the ground you want to show. Liquid
  fog comes from `UnderwaterFogFeature` (a URP renderer feature), not from RenderSettings.
- **Exit Play mode** restores every runtime change (HUD, time, player). Never recompile C# during Play mode.
- Keep each eval short (5 s main-thread limit), with one pose per eval.
- **The player still edits blocks in a shot session.** The left mouse button and Enter break, the right button
  places, and each fixed step acts on the looked-at block while the button is held. Do not click into the Game
  view or press Enter while it has focus. Before PR #204, a press that was cancelled
  instead of released (a focus change resets the device) kept breaking: the block in front of the camera
  vanished a few seconds after a pose, once the teleport hold let go. If a hole shows up anyway, turn the editor
  off in the pose eval: `UnityEngine.Object.FindFirstObjectByType<Player.VoxelEditor>().enabled = false;`. The
  end of a teleport hold turns it on again, so set it again after each pose.

## Capture commands (pipeline 1.0.0)

| Want | Command |
|---|---|
| Clean world shot, no HUD | `unity cmd capture game_view --source camera --width 1920 --height 1080 --output-path <path>` |
| What the Game window shows | `unity cmd capture game_view --output-path <path>` (source `screen`, the default) |
| Shot with the UI Toolkit HUD | in Play mode, eval `UnityEngine.ScreenCapture.CaptureScreenshot("<abs path>")`. For the inventory, `SendMessage("SetInventory", true)` on the UIDocument object |

- `--output-path` is absolute or relative to the project root. Keep it **outside `Assets/`** (use `Temp/shots/`)
  so no `.meta` is made and nothing is imported. Never write shots into `Assets/` or a tracked `Screenshots/`
  folder.
- `unity cmd screenshot` (which wrote to `Temp/pipeline-screenshots/`) and `capture_game_view` were 0.8.0 names.
  Pipeline 1.0.0 has neither.
- A Play session in an unfocused Editor can freeze (`Time.frameCount` stops) and return a stale frame.
  `editor.playmode start` turns Run In Background on, which fixes that. An older package needs the eval
  `UnityEngine.Application.runInBackground = true;` once after entering Play mode.

## Finding spots

The old Forest (216, 424) and Plains (4, 140, 562) spots come from the v1 generator and are stale. Find spots on
the current master:

- **Sample the biome map** in one eval, for example a 49 × 49 grid at stride 96 (under 5 s):
  `Engine.Scripts.World.VoxelWorld.Instance.TrySampleColumn(x, z, out var s)` gives the hard biome, the height and
  the climate values of a column.
- **World report:** the explicit report tests write tour lists, for example
  `unity cmd test run --mode editor --filter Engine.Tests.EditMode.WorldReportTests.RiverReport_FiveSeeds --include-explicit true`
  writes `Temp/world-report/rivers.txt`.
- **In-game console** (for the owner, or for checking a target name): **T** or **/** opens it. Commands: `help`,
  `clear`, `teleport x y z` (alias `tp`, `~` means relative), `setvoxel x y z std:Name`, `locate <target>` and
  `goto <target>` (nearest biome, river, cave mouth or highest peak; `help locate` lists the targets). Agents
  cannot type into it: neither simulated text nor `KeyDownEvent` reaches the UI Toolkit TextField. Set the pose by
  eval as above, or teleport with
  `new Player.PlayerCommands(UnityEngine.Object.FindFirstObjectByType<Player.PlayerManager>()).Teleport(new UnityEngine.Vector3(x, y, z))`.
- Spawn (0, 0) is under water with the shipped settings.

## Handing shots to the owner

- Put the PNGs in the coordinator notes folder of your task (for example `overnight-2026-11-29/<topic>/`), with a
  short `.md` table: file, pose, what it shows, and what the owner should judge.
- Say what is not in the picture and why (no flora yet, fog, time of day), so the owner does not judge a missing
  feature as a bug.
- A screenshot is evidence for the owner's review. It is not a sign-off.

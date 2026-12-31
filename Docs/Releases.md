# Releases

Infinitile is published as GitHub releases on
[anilas5235/Infinitile](https://github.com/anilas5235/Infinitile/releases). Each release has a Windows x64 and a Linux
x64 player. Both are release builds (not development builds) using the Mono scripting backend. Versions follow
`major.minor.patch`, tags are `vX.Y.Z`, and the first release under this scheme is `v1.0.0`. The earlier tags `v0.2`
and `v0.3.0` were made by hand.

| Piece | Where |
|---|---|
| Workflow (GitHub Actions, GameCI) | `.github/workflows/release.yml` |
| Build method (Unity, batch mode) | `Assets/Engine/Editor/Build/ReleaseBuild.cs` |
| Next version, release notes, packing | `Tools/Release/next-version.sh`, `compose-notes.sh`, `package.sh` |
| Local fallback (this PC) | `Tools/Release/release-local.sh` |

## Release in work

The coordinator keeps this block true from the first step of "Before a release" on, and empties it when the release is out.

**2.0.0** (`major`), state of 2026-12-30:

- **Until it is out, only documents, skills, helper scripts and what the owner picks for 2.0 go into `master`.** A change to the game means:
  tests again for what it touches, and a new dry run.
- Done on `1e126019`: comparison with the last measured commit ([Performance](Performance/README.md)), world tour, the owner's tour in the
  player of its dry run.
- Done on `825dd7d3`: the build measured in 4K, all 61 places reach 120 fps at p95
  ([result](Performance/player/2026-12-30-825dd7d3-3840x2160.md)). After it only the reset arrows of the Graphics page came in (PR 339).
- Done on `d3a4f2bc`, the release state: all tests, benchmarks and gates (GREEN in the daily log), dry run (made on the branch of PR 339, the
  same files) and start check.
- Open: the README (PR 341), the owner's go.
- Waits until after it: the world dump test (PR 328; its text says what goes with it).

## Which number goes up

The owner picks the bump each time a release is started:

- **major**: a change that breaks what players already have (saved worlds or settings that no longer load, controls
  that work differently), or a milestone the owner names as one (2.0.0).
- **minor**: new things to play or see, such as new biomes, blocks, menus or gameplay features.
- **patch**: fixes, tuning and performance work, with nothing new to play.

When a release has both, the bigger one wins. The workflow takes the highest `vX.Y.Z` tag and raises the chosen
number. A lower number resets to 0, so `1.4.2` + minor gives `1.5.0`.

Every run writes the computed version as the heading of its summary and as a notice. Check it in a dry run before
publishing.

Releases stay few (owner, 2026-11-17): small PRs ride along with the next real release. An agent proposes a release
only when there is a feature-sized reason or the owner asks.

## Releases so far

| Tag | Date | Release | What it brought |
|---|---|---|---|
| `v1.1.0` | 2026-11-21 | Infinitile 1.1.0 (Latest) | command console, biome colours, new water look, cut-out leaves, Badlands and biome-size tuning, smoother chunk loading, Unity 6000.3.28f1 (PRs #73–#82) |
| `v1.0.0` | 2026-11-17 | Infinitile 1.0.0 | first release of this pipeline, Windows and Linux players: the v1 world generator with ten biomes, flora, caves, light, inventory, frame budget (PR #71) |
| `v0.3.0` | 2026-05-28 | v0.3 | GPU render and mesh pipeline (PR #20), made by hand |
| `v0.3` | 2026-02-19 | none | tag only (PR #19, split chunks) |
| `v0.2` | 2025-11-16 | v0.2 | made by hand (PR #13) |

`gh release list` and `git tag` show the current state; add a row here with each release.

## One-time setup: Unity secrets (owner)

The build on GitHub uses the owner's Unity Personal licence. Only the owner adds these three secrets, and they never
go into a file, a commit or a chat.

1. Open the repository on GitHub: **Settings → Secrets and variables → Actions → New repository secret**.
2. Name `UNITY_LICENSE`. Open `C:\ProgramData\Unity\Unity_lic.ulf` in Notepad, select all, copy, paste it as the
   value and save. This file exists once Unity Hub has activated the Personal licence on this PC.
3. Name `UNITY_EMAIL`: the e-mail address of the Unity account.
4. Name `UNITY_PASSWORD`: the password of the Unity account.

When the three are there, a pull request that changes the release pipeline builds both players as a check. Without
them, that check is skipped with a warning, and a release run stops with an error. If Unity renews or replaces the
licence (for example after you sign in again in the Hub, or when activation fails in the build log), copy the new
`Unity_lic.ulf` into `UNITY_LICENSE` again. If the account has two-factor sign-in and activation fails, the
[GameCI activation page](https://game-ci.com/docs/github/activation) explains what to do.

## Before a release

In this order. A fix that changes the game after step 2: `select_tests.py --tested <tested commit>` on master says which tests run
again, and the dry run is made new.

1. **A world tour** when the world changed (skill `world-tour`). It finds things, and the owner picks what is fixed before the release.
   Nothing that costs the PC alone starts before those fixes are merged.
2. **Everything green on the release commit:** `select_tests.py --big` (tests) and `--big --timing` (benchmarks and gates, needs the
   owner's yes and the PC alone). `editor_queue.py show` prints the last daily runs: one must say GREEN for this commit (skill `unity-tests`).
3. **Cost against the last measured commit:** `perf_suite/compare.sh` with the rows in [Performance/README.md](Performance/README.md),
   "Before a release". The result goes into its table. After a big change, the full suite instead.
4. **Dry run on GitHub** (`gh workflow run release.yml --ref master -f bump=<patch, minor or major> -f dry_run=true`): the version is right, both players are packed, both have their Burst library.
5. **Start check** of the Windows player of the dry run, on a desktop nobody sees. `gh run list --workflow release.yml` gives the id; unpack
   the zip that comes:
   ```bash
   gh run download <id> -n release-windows-x64 -D <folder>
   python Docs/Tools/quiet_unity.py --minutes 1 --editor --unity "<folder>/Infinitile.exe" -logFile "<folder>/../start-check.log"
   ```
   It ends itself after the minute with exit code 124. The log must show the world being built and no exception.
6. **The owner's tour** in that same player.
7. **Texts:** the highlights (below), the README with its pictures, the version logs of the specs.
8. **The owner's go** for exactly this version and bump. Then start the release, look at the finished page, and add the row to the
   table above.

**A big release** is `bump=major` with a hand-written text as the highlights and `pr_list=false`: the list of all PRs would bury it.
End that text with the link to all changes (`…/compare/<last tag>...<new tag>`).

## Making a release

Releases are made from `master` and published straight away as **Latest**.

### On GitHub (the normal way)

1. **Actions → Release → Run workflow** on branch `master`.
2. Pick **bump** (patch / minor / major).
3. **highlights** (optional): a short Markdown text shown above the PR list. The web form takes one line; several
   lines work through `gh` (see below).
4. **pr_list**: on by default. It appends GitHub's list of the pull requests merged since the last release.
5. **dry_run**: on means build and pack only, with no tag and no release. The archives stay downloadable from the run
   for 7 days. The run summary starts with the version the run computed (for example `# v1.0.0`).

Packing fails if a player has no Burst library: `Infinitile_Data/Plugins/x86_64/lib_burst_generated.dll` on Windows,
`lib_burst_generated.so` on Linux. Both players are cross-built on the Linux runner, where a Burst compile failure is
only a warning. Without that library the jobs would run as slow managed code.

Nobody has started the Linux player on a Linux machine yet. Until then the release text says so. The first try is a start, a flight
and `-goalrun`.

From a terminal, with highlights drafted in a file:

```bash
gh workflow run release.yml --ref master -f bump=minor -f highlights="$(cat highlights.md)"
```

The run takes about 15–40 minutes: two build jobs run in parallel, and the first run has no Library cache yet. Then
the release `vX.Y.Z` "Infinitile X.Y.Z" appears with:

- `Infinitile-X.Y.Z-windows-x64.zip`: unpack it and start `Infinitile.exe`.
- `Infinitile-X.Y.Z-linux-x64.tar.gz`: `tar -xzf …`, then start `./Infinitile.x86_64`.

Each archive holds one folder `Infinitile-X.Y.Z-<platform>/`. The `*_DoNotShip` and `*_ButDontShipItWithYourGame`
folders are left out. Beside the game lies `THIRD-PARTY-NOTICES.txt` from the root of the repository, the license texts of
the fonts and libraries in the game (DEC-1281). `package.sh` stops when it is missing. **Look at it again when a package, a
font or the Unity version changes:** what the player holds stands in its `Infinitile_Data/Managed` and `ScriptingAssemblies.json`,
the texts in `LICENSE*` and `Third Party Notices.md` of each folder in `Library/PackageCache`, some only at the top of a shader.

### Highlights (how an agent drafts them)

1. The agent lists what was merged since the last release:
   `gh pr list --state merged --base master --limit 1000 --search "merged:>$(gh release view --json publishedAt --jq .publishedAt)"`.
2. It writes three to six player-facing bullets into a Markdown file outside the repo.
3. The owner reads them and gives the bump and the go for that exact version.
4. The agent runs the `gh workflow run` line above with that file.

A heading `## Highlights` is added unless the text starts with its own heading. For a big release such as `1.0.0`,
a hand-written summary as the highlights with `-f pr_list=false` can read better than the long PR list.

### On this PC (fallback)

Use this when GitHub Actions cannot build, for example when the licence is broken or the runners are down. Run it
in Git Bash, in a checkout of `master` that matches `origin/master`, with the Unity Editor **closed** on that
checkout:

```bash
Tools/Release/release-local.sh minor --highlights highlights.md
```

The script:

1. Computes the version the same way as the workflow.
2. Builds both players with the project's Unity version, read from `ProjectSettings/ProjectVersion.txt` (6000.3.28f1
   on 2026-12-09), from the Hub folder; `UNITY_EXE` overrides it. Unity starts through `Docs/Tools/quiet_unity.py` (needs
   Python) on a desktop of its own, so a build opens no window and never takes the keyboard focus. If you stop the script, its Unity stops too.
3. Puts back the project settings and render pipeline assets that the batch build re-saved.
4. Packs the players and shows the notes.
5. Asks before `gh release create` (`--yes` skips the question). Add `--dry-run` to build and pack without publishing.

Archives, notes and Unity logs land in `Builds/Release/<version>/`, which is gitignored. Expect the PC to be busy
for about 10–20 minutes, because each target switch re-imports.

## Version in the game

`PlayerSettings.bundleVersion` is `dev` in the repository. `ReleaseBuild` sets it to `X.Y.Z` for the build only, so a
release player reads its version as `Application.version`. The Editor and other builds (for example the goal-run
player) read `dev`. The Esc menu shows it in its bottom left corner.

The product is called **Infinitile** (company `anilas5235`), so the player is `Infinitile.exe` / `Infinitile.x86_64`.
Where the player keeps its data:

| | Windows | Linux |
|---|---|---|
| Settings and inventory (PlayerPrefs) | registry `HKCU\Software\anilas5235\Infinitile` | `~/.config/unity3d/anilas5235/Infinitile/prefs` |
| `Player.log` and `persistentDataPath` | `%USERPROFILE%\AppData\LocalLow\anilas5235\Infinitile\` | `~/.config/unity3d/anilas5235/Infinitile/` |

The Editor's own PlayerPrefs sit at `HKCU\Software\Unity\UnityEditor\anilas5235\Infinitile`.

The rename from `DefaultCompany/voxel-game` to `anilas5235/Infinitile` resets the earlier dev settings and the
inventory/hotbar once. Nothing under the old name is carried over.

## When something goes wrong

- **Activation fails** in the Build step: the secrets are missing or the licence has changed. See the one-time setup
  above.
- **No space left on device**: the "Free disk space" step frees about 20 GB. If the project grows, set
  `large-packages: true` there, which takes a few minutes longer.
- **The build fails in Unity**: open the job's Build step. The Unity log is inline, and `[ReleaseBuild]` lines give
  the result. A local `--dry-run` with the same version reproduces it on this PC.
- **The tag exists already**: `next-version.sh` refuses to reuse a version. Pick the next bump, or delete the stray
  tag (owner only).
- **Workflow run without a release**: a pull-request run and `dry_run` never publish. Only a run of `master` with
  `dry_run` off does.

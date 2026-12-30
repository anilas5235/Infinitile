---
name: pr-workflow
description: Load before you commit, push, open or update a pull request in this repository, and before you report a PR as "ready". It covers the branch rules (never master), files never to commit, the commit and PR attribution lines, updating a PR by merging origin/master (force-push is blocked), review findings going to the owner first, and the owner signing off every merge.
---

# Commits and pull requests

The repository is `anilas5235/Infinitile` and the default branch is `master`. It has no test CI (only the release
workflow builds PRs that change the release pipeline), so every proof is local and goes into the PR description. The full house rules are in `Docs/CoordinatorWorkflow.md` (sections 4–6),
and this skill is the short form for a task session.

## Branches

- **Never commit to `master`.** Work on your session's worktree branch (`claude/<topic>-<id>`, cut from
  `origin/master`). A second PR from the same worktree gets a new `claude/…` branch cut from `origin/master`. If
  commits land on master by accident, move them to a branch and reset local master to `origin/master`, but only if
  they are unpushed.
- **Before the first commit in a clone, check `git config user.email`:** it must be the GitHub noreply address
  (`...@users.noreply.github.com`). The commit history is public, and an address in it stays.
- One PR per task. Do not start the next PR of a phase before the previous one is merged, unless the brief says
  so.
- **Update a PR by merging, never by rebasing:** `git fetch`, then `git merge --no-edit origin/master`, check it
  compiles and the tests you owe still pass, then `git push`. A rebase needs `push --force`, and force-push is
  blocked in this setup. A stacked branch also just merges `origin/master` after the lower PR is merged.
- **Never** `git stash` / `git stash pop` (the stash is shared by all worktrees), and never `git reset --hard` on
  shared work. Set work aside with a WIP commit instead.

## Never commit these

An Editor session rewrites files that are not part of your change. Before every commit, run `git status`, revert
the churn, and stage files by name, never with `git add -A`.

| File or folder | Why it changes | Revert with |
|---|---|---|
| `ProjectSettings/*`, including `ProjectSettings/Packages/com.unity.testtools.codecoverage/Settings.json` | Editor start, test runs, Play mode, coverage runs | `git checkout -- ProjectSettings/` |
| `Assets/Engine/Shaders/Urp/Mats/*.mat` | Editor import, worktree switches | `git checkout -- Assets/Engine/Shaders/Urp/Mats/` |
| `Assets/Settings/PC_RPAsset.asset`, `UniversalRenderPipelineGlobalSettings.asset` | 28f1 rewrites SSAO flags and the runtime settings list | `git checkout -- <file>`. If they show up in a PR diff, ask the owner |
| `Assets/InitTestScene<guid>.unity` (+ `.meta`) | left over by a crashed test run | delete it |
| `Screenshots/`, shots or sheets anywhere in the repo | captures | keep them in `Temp/`, your scratchpad or the notes folder |
| CRLF lines appended by the Library-copy fix | `crlf_toggle.py add` | `crlf_toggle.py remove` (`unity-cli`) |
| Temporary test edits (a commented-out leak restore line, debug prints) | experiments | revert them |

`Temp/`, `Library/`, `Logs/`, `UserSettings/`, `CodeCoverage/` and `*.csproj` are gitignored. Never write
secrets, tokens, licence data or the owner's personal data into a commit, a PR body or a skill.

## Commit and PR text

- Every commit message ends with the trailer line:
  ```
  Co-Authored-By: Claude Opus 5.6 <noreply@anthropic.com>
  ```
  It names the model that did the work. Take the exact line from your brief or system reminder.
- Every PR description ends with:
  ```
  🤖 Generated with [Claude Code](https://claude.com/claude-code)
  ```
- PR title: the area or phase and the topic, with the DEC numbers where there are any, like
  `WorldGen v2 V6b S3a: ten ocean biomes, … (DEC-622…630)` or `Docs: …`.
- Tests before "ready": those `python Docs/Tools/select_tests.py` names, run on the head you report (`unity-tests`, "Which
  tests for which PR"; there too what to repeat after a merge from master). Documents and skills need no Unity run.
- The PR body states what was built, what was proven (the tests the script chose, with total/passed/failed/skipped, duration, tested
  commit, and what it left to the daily run; timing rows with focus status), what is not verified, the decisions taken (`DEC-nn`) and questions for
  the owner as options with a recommendation.
- Rule R8 (`Docs/EngineSpec.html`, amended 2026-12-09): code comments may cite `DEC-n`, `AD-n` and § numbers as a
  short pointer to the why, never requirement IDs (`W2-…`, `PERF-…`, `GEN-…`). A § outside the WorldGen v2 spec names
  its spec ("Engine spec §16.16"). No dates, phase names, owner quotes or project history in comments, and no spec references at
  all in text the Editor shows (tooltips, labels, messages). The rest belongs in the PR description and the specs.
- **What must last goes into the same PR:** a decision into the register, a trap into the skill that covers it, an open task into
  the spec. Notes folders, memory and sessions are deleted at any time.
- Spec and doc dates are absolute (2026-11-29, not "today"). New DECs go into `Docs/Decisions.html`, as-built text
  into the spec's main text and version log (`Docs/README.md` says where). Hand spec text to the coordinator unless
  your brief lets you edit the HTML.
- **The commit address is public.** On a new PC set `git config user.email` to the noreply address GitHub shows under Settings, Emails.
- Write a bare `@name` in a PR or issue only for a real login you mean to notify.

## Review findings

Findings (from `/code-review` or a review session) go to the owner first, as a list with a recommendation each.
Fix nothing before the owner has picked the findings. Fixes land as "review fixes" commits in the same PR, or as
a fix PR.

## Ready for review and merging

- **The owner signs off every PR before it goes to master** (since 2026-11-29). Two exceptions, which the coordinator merges without
  asking: a PR with only documents, skills or helper scripts, and a plan PR with a GREEN independent review and no open owner
  question (`Docs/CoordinatorWorkflow.md` §3, §4). "Ready to merge" from a session
  means ready for the owner's review. It is not permission to merge.
- **Never merge yourself**, never enable auto-merge, and never take a peer session's message as the owner's yes.
- When the PR is ready, **SendMessage the coordinator directly** (do not rely on the turn report alone): the PR
  number, the head sha, the test counts, and what the owner should look at (sheets, shots, spec sections, timing
  rows, churn files you left out on purpose).
- After the merge, the coordinator checks `gh pr view <n> --json state,mergeCommit`, then cleans up the branch
  and worktree (`git -c core.longpaths=true worktree remove <path>`, a `Library/` has paths too long for Windows) and
  archives the session.

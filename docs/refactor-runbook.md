# Runbook: overnight refactor for 1.0.0

Approved by the user on 2026-12-23. Written for a new session that works alone through the night.
Progress and decisions go into `docs/refactor-progress.md`; if that file has entries, continue there.

## Goal

Same behaviour, better structure. A player must notice nothing. The user trusts your judgement: file length is not a
rule (500 lines is no limit), and working code is not changed only to look nicer.

## Start (while the user is still there)

1. Model gate of CLAUDE.md. Then `git checkout refactor-1.0`.
2. `powershell -File tools\robot\Check-Start.ps1`. Every STOP line must be solved. NOTE lines: tell the user.
   Uncommitted files under `traversals\` come from the user's own play: commit them.
3. Start `tools\robot\Keep-Awake.ps1` as a background task and leave it running.
4. Debug build, offline tests, then one tour through the game: `Run-Tours.ps1 -Label start -Tours camp-items`.
5. If all is good: play the "task complete" sound and tell the user "All checks passed, you can go to bed."
   This is the last sound until the user is back.
6. Run ALL tours with label `start` and compare. If the user has played since the baseline, breadcrumbs or settings may
   have changed: when the differences come from that and nothing else, record a new baseline (see below) and, for the
   offline tests, `--update` the golden breadcrumbs. Do this before the first code change, never later.

## Tools

- Build: `dotnet build SO2RAccess.csproj` (Debug; the robot only exists in Debug builds). No warnings allowed.
- Offline tests (7 seconds): in `tests\SO2RAccess.Tests`: `dotnet build -c Release`, then
  `dotnet bin\Release\net8.0\SO2RAccess.Tests.dll`. Golden files are only updated for a wanted change; there is none tonight.
- Tours: `tools\robot\Run-Tours.ps1 -Label NAME [-Tours a,b]`, about one minute each, one game at a time. Run them as a
  background task. Steps are explained in `TestRobot.Steps.cs`, tours are in `tests\tours`.
- Compare: `python tools\robot\compare_runs.py NAME [tour ...]`. `--noise` shows what the baseline cannot check.
  A run that failed is compared up to the step it reached; the first difference is usually the cause.
  Known noise in the baseline: enemies that move (flower, battle), battle events, one wall count in the town audit.
- New baseline: labels base1, base2, base3 (three full runs of the same build).
- The baseline of 2026-12-23 (base1 to base3, commit f989f9f) is in `logs\robot` (not in git). Proven on that day: three
  deliberate mistakes (missing heading, missing hook, wrong walk target) were all reported; so were a freeze and a crash.
- A run frozen before the first `[ROBOT]` line has not reached the mod's code: MelonLoader's web request did that twice and
  is now switched off. Repeat such a run once; twice in a row counts as a problem of the change.
- Always use absolute paths or `Set-Location` first: a `cd` in one command carries over to the next.
- Exit codes of a run: 0 passed, 1 failed, 2 crashed, 3 frozen, 4 not started, 5 PLAYER DATA CHANGED.
  **Code 5: stop all runs for the night**, restore from `E:\Mod projects\StarOcean-backups`, write it at the top of the report.

## Never

- Load slots 8 or 9 or the auto save, or change the allowed list in `TestRobot.SaveGuard.cs`. Slot 9 is the user's game.
- Weaken a save lock, push, merge into master, release, change the version.
- Change spoken text, sounds, keys, timing or list order. Change `lang\*.json`.
- Change a test, tour or baseline so that a difference disappears.
- Hook a method with a `ref` value-type or `ref` array parameter. Rewrite files with `Get-Content | Set-Content`.
- Close a game the runner did not start.
- Play sounds after the start checks. Ask questions that wait for an answer: decide, and note the decision.

## Each change

1. One idea per commit. Say in the message what moved and why.
2. Build, offline tests, the tours that touch the changed code (list below), compare, commit, one line in the progress file.
3. After each numbered block: all tours.
4. A difference is a bug of the change until proven otherwise. A crash or an unexplained difference: at most 3 attempts,
   then undo the change, write down what happened, go on with the next one.
5. An unsteady tour (battle) that fails once is repeated once. If it fails again it counts.
6. Crash rule from 74a6e52: moving the picture book polling into a shared helper with a delegate made the game crash
   natively. Do not create delegates or closures per frame around IL2CPP objects, and leave the picture book code alone.
7. Code that looks odd but works around the game stays, with a comment that says why. Read the memory notes and
   `docs\game-api.md` before touching it.

Which tour covers what:
- CampMenuHandler.*: camp-items, camp-arts, camp-creation, camp-books, camp-system
- ShopHandler, DialogueHandler, FieldPromptHandler: town-shop
- NavigationHandler lists, field walking, directions, audits: town, dungeon, town-shop
- World map: worldmap. Flower puzzle, door carving: flower
- Battle handlers: battle (smoke test only)

**Not covered by any tour:** minigames, fishing, story scenes, movies, item creation results, equip wizard, item discard,
game over, saving, guild, Psynard and bunny, colour doors of Phynal, warp maze (Field of Wisdom), room puzzle and statues
(Maze of Tribulations), resume after battle. There: only moves the compiler can prove (same statements, other class),
no logic changes. List every touched one for the user's test.

## Work, in this order

### Block 1: leftovers of the review (docs\review-2026-12-22.md)
B4, B8, C12, D7, E19 (check first: the probe may already be gone), E20, E21, F10. C9 only if the golden routes stay
identical. Not A4, A13, B5, C13: they change behaviour.

### Block 2: real duplicates
Look for the same logic in two or more places where one fix would have to be made twice. Leave look-alikes with different
meaning apart (already decided: DescribeChoice and OpeningReady in Coliseum and Cooking).

### Block 3: NavigationHandler
43 files, one class, 303 fields. Measured on 2026-12-23: 59 fields belong to the core file and nearly every part reads some
of them; auto-walk alone uses 48. The audits and list builders own no fields. So:

1. `NavigationContext`: the shared state (map, world map flag, categories, breadcrumbs, NavMesh paths, walk target) as one
   object with properties. Parts get the context, not each other.
2. `NavigationAudits`: FloorGridAudit, FloorMapDump, WallProbeAudit, NavMeshAudit, EventTableDiag, Worldmap.RouteAudit.
3. `NavigationListBuilder`: Build and Build.*.
4. Puzzles, each with its own data: `RoomPuzzle`; `WarpMaze` (WarpIslands, WarpPanels, WarpRouting);
   `DoorNetwork` (ColourDoors, ShortcutDoors, DoorRoutes); `FlowerPuzzle` (FlowerPuzzle, FlowerRouting; shares the carving
   with the doors: give that its own small class first).
5. `FieldRoutePlanner`: ScannedRoute, FloorGridRoute, ExitBarrier, ChestDetour.
6. `PsynardFlight`: Psynard and its part of the input hooks.
7. `SpokenGuidance`: Guidance, Guidance.Resume, Guidance.Worldmap.
8. `WorldmapWalker`: Worldmap, .Pathfinding, .Reachability, .Resume, .Fishing, .FishingSearch.
9. `FieldWalker` (AutoWalk) last, and only if steps 1 to 8 went well. Stopping before it is a good result.

One class per commit or smaller. Harmony hook methods stay static and keep their names, because the log lines and
`PatchOnce` use them. `NavigationHandler` stays the only class Main and the robot talk to.
If a boundary turns out worse than the present code, leave it and say why.

### Block 4: camp menu
Only where the gain is clear. Not the picture books.

## End, or when the user is back

1. All tours and offline tests once more on the last commit; compare.
2. A Release build in a separate worktree must compile and contain no TestRobot; do not install it.
3. Put the released mod back: copy `E:\Mod projects\StarOcean-backups\2026-12-23_before-refactor\Mods\SO2RAccess.dll`
   to the game's `Mods` folder. The refactored build is installed again with a normal build.
4. Update `project_status.md` and the memory index. Stop Keep-Awake.
5. Report: what was done, what was undone and why, what is not covered, and a short test list built around auto-walk
   (the user is blind and cannot walk routes by hand). No tables. Play the "task complete" sound first.

If the usage limit or a restart cuts the night short, the commits and `docs\refactor-progress.md` are the state to go on from.

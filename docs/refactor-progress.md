# Refactor progress

Newest entry last. One line per commit: what, tours run, result. Undone changes with the reason.


Start: all tours (label start) match the baseline, except one enemy line in battle at a step already known as unsteady. Baseline kept.

## Block 1
- B4, B8, C12, E20: log-only work, the second route sweep and the skill learning poll no longer run without need. Tours camp-system, camp-arts, worldmap, flower: same. The colour doors of Phynal are in no tour (user test).
- D7: a grid bake (developer only) stops when sealing or entrance clearing fails. Not run in the game.
- E21: quest and mission window share one search, at most twice a second (`UiFinder.FindGameWindow`). Tour camp-system: same.
- C9: wall clearance in one byte per cell. Offline route times: Expel 3.35 to 2.84 s, Nede 2.42 to 1.99 s, routes identical, about 37 MB more memory. The review note was wrong that only two thresholds matter: the exact value feeds a penalty, so it is kept exactly.
- E19: nothing to do, the probe left with ReviewProbes. F10: nothing to do, since review batch 3 `UiFinder` finds closed windows too.

## Block 2
- Shared now: `FlatGeometry`, `Compass`, `GraphSearch` (breadcrumbs and floor grid), `EmbeddedText`, `StoreRouteVia` (bridges and warp panels), `ForgetBattleSkillScreen`. The offline test project got the new files and one stand-in function (Clamp01); no check was changed. All tours: same, except chance events (5 Fol found on the way in town-shop, a paralysis in battle); both repeated with the next step.
- Left apart on purpose: quest and mission status texts (different words), picture books (crash rule), stairs and door lists, the fish collector screens, keyboard and gamepad key names: they look alike, but a shared version would only hide the differences.

## Block 3
- Step 1, `NavigationContext`, `NavItem`, `NavCategory`: only moves. Tours town-shop, town, dungeon, worldmap same. Flower: one enemy stood at another spot (the compare tool ignores numbers but not a minus sign). Battle: another enemy was targeted and a vegetable was picked up with a full bag. The battle tour differs in lines like these on almost every run, also before any change (run `start`); each line was checked by hand, none comes from the code.
- Step 2, `NavigationAudits`, `BodySweep`, `EventTableLog`: only moves. Tours town, dungeon, worldmap, flower (all with audits): same.
- Step 2b, `NavMeshPaths`: only moves. Tours dungeon, flower same; town: "Arrived at Fishing spot. Lavender x1", a herb picked up while arriving (the arrival line is joined with what was just spoken, as before); town runs again with the next step.
- Step 3, `NavigationListBuilder`, `MapNames`: only moves. Tours town, dungeon, flower, town-shop same; worldmap: a weak enemy walked into the player during the list ("EXP 24. 27 Fol", the game's own popup); worldmap runs again with the next step.
- Step 4a, `WarpMaze`: only moves. No tour covers a warp maze, so it is on the test list. Tours town, dungeon, worldmap, flower (run with 4b): same.
- Step 4b, `RoomPuzzle`: only moves, not covered by a tour, on the test list.
- Step 4c, `PuzzleWalls`: only moves. From here each step is a saved snapshot, built and tested in a separate checkout. Tours dungeon, flower, town: same.
- Step 4d, `DoorNetwork`: only moves. Tours dungeon, town same; flower: "Meat, none gained, already holding 20", a pickup with a full bag. Phynal is not covered by a tour, on the test list.
- Step 4e, `FlowerPuzzle`: only moves. Tours dungeon, town same; flower: one enemy at another spot and a pickup with a full bag, everything about bridges, barriers and routes same.
- Step 5, `FieldRoutePlanner`: only moves. Tours dungeon, flower, town: same.
- Step 6a, `PsynardFlight`: only moves. Tours worldmap, town: same. The flight itself is in no tour, on the test list.
- Step 6b, `SpokenGuidance`: only moves. Tours town, dungeon, town-shop: same. Directions resuming after a battle are on the test list.
- Step 6c, `WorldmapWalker`: only moves. Tour worldmap: same. Bunny, fishing stands and resume after a battle are on the test list.
- Step 7, `FieldWalker`: moves, plus one method per group of resets. Tour town same; dungeon and flower: a pickup with a full bag ("Rose Hip", "Daze Bomb"), gone in the next run with the same walker.
- Step 8, names and `InjectedInput`. All 11 tours: same, except battle at an unsteady step ("Opera, Possessed.", a status effect by chance). All text strings and numbers in the code compared with the state before Block 3: only one log line changed its class name.

## Block 4
- `ItemCreationMenu`: only moves and names. All five camp tours: same. Results of a creation and skill learning are on the test list.
- The spoken texts of battle skills moved to `CampMenuHandler.BattleSkillText.cs` (same class, second file). Left alone: the picture books (crash rule), the party and status screens (they lean on the camp menu's own state).
- `docs/navigation-structure.md`: which class does what, and where the old files went. `docs/game-api.md` and `docs/worldmap-pathfinding.md` name the new files.

## End
- All 11 tours on the last code commit: passed. Nine same. Battle: other enemies and status effects by chance, also on the repeat, as before any change. Dungeon: an item found while walking.
- The found items were checked, because dungeon runs had none in 24 runs before `FieldWalker` and 5 in 12 since. Test with 36 walks per game start, old build (before `FieldWalker`) and new: with the same random seed both find the same items on the same walks (3, 6, 28, 35); together 10 items in 72 walks (old), 7 in 72 (new). So it is the game's own chance roll while walking, not the mod. Seeds and test tour were temporary and are gone.
- Release version compiled in a separate checkout: 0 warnings, no test robot inside, not installed. Game folder: released v0.7.2 again.
- Nothing was undone.

# Structure of the navigation and camp menu code (since the refactor, December 2026)

## Rules

- `NavigationHandler` is the only class that `Main`, the debug hotkeys and the test robot talk to. It owns the list keys,
  the start and stop of a walk, the beacons, the map change and the Harmony hooks.
- The other parts are separate classes. Each holds a `NavigationContext` (`_ctx`) and reaches the others through it:
  `_ctx.Planner`, `_ctx.Walker`, and so on. State that several parts need lives in the context, everything else in its part.
- Harmony hooks are static methods in `NavigationHandler.Patches.cs`. What they inject into the game is in `InjectedInput`.
- No delegates or closures per frame around game (IL2CPP) objects: that crashed the game before (commit 74a6e52).

## Which part does what (name in the context, class)

- `Audits`, `NavigationAudits`: debug checks on F11 (floor grid, NavMesh, walls, world map routes, floor map file).
- `Paths`, `NavMeshPaths`: asking Unity for a path and judging it (partial, crosses a wall, wrong floor).
- `Builder`, `NavigationListBuilder`: fills the navigation list. One file per kind of target.
- `Warps`, `WarpMaze`: warp panels and lettered islands (Field of Wisdom).
- `Rooms`, `RoomPuzzle`: the red rooms in the Maze of Tribulations.
- `Walls`, `PuzzleWalls`: walls a puzzle can open, carved into the NavMesh.
- `Doors`, `DoorNetwork`: colour, switch, lever, shortcut and one-way doors (Phynal, Maze of Tribulations), and routes over them.
- `Flowers`, `FlowerPuzzle`: the bridges in the Field of Love.
- `Planner`, `FieldRoutePlanner`: finds the way on field maps: NavMesh, breadcrumbs, scanned floor, exits, chests.
- `Walker`, `FieldWalker`: walks the player on field maps each frame, crowds, resume after a battle.
- `Worldmap`, `WorldmapWalker`: the same for the world map, with fishing stands. `WorldmapWalker.Pocket.cs` proves that a
  spot closed in by rocks cannot be left on foot. `WorldmapGridGround` adds ground the shipped grids lack.
- `Flight`, `PsynardFlight`: flying to a target on the Psynard.
- `Guide`, `SpokenGuidance`: spoken directions, on field maps and the world map.
- Camp menu: `CampMenuHandler` for the menu itself, `ItemCreationMenu` for item creation, super specialties and skill learning.
- Small shared helpers: `NavItem`, `NavCategory`, `MapNames`, `BodySweep`, `FlatGeometry`, `Compass`, `GraphSearch`,
  `EmbeddedText`, `EventTableLog`.

## Old file names in older notes

- `NavigationHandler.Build*.cs`, `NavigationHandler.Crossings.cs`: now `NavigationListBuilder.*.cs`
- `NavigationHandler.FloorGridAudit`, `FloorMapDump`, `NavMeshAudit`, `WallProbeAudit`, `Worldmap.RouteAudit`: now `NavigationAudits.*.cs`
- `NavigationHandler.EventTableDiag.cs`: now `EventTableLog.cs`
- `NavigationHandler.WarpIslands`, `WarpPanels`, `WarpRouting`: now `WarpMaze.*.cs`
- `NavigationHandler.RoomPuzzle.cs`: now `RoomPuzzle.cs`
- `NavigationHandler.ColourDoors`, `ShortcutDoors`, `DoorRoutes`: now `DoorNetwork.*.cs`
- `NavigationHandler.FlowerPuzzle`, `FlowerRouting`: now `FlowerPuzzle.*.cs`
- `NavigationHandler.ScannedRoute`, `FloorGridRoute`, `ExitBarrier`, `ChestDetour`: now `FieldRoutePlanner.*.cs`
- `NavigationHandler.Psynard.cs`: now `PsynardFlight.cs`
- `NavigationHandler.Guidance*.cs`: now `SpokenGuidance.*.cs`
- `NavigationHandler.Worldmap*.cs`: now `WorldmapWalker.*.cs`
- The walking part of `NavigationHandler.cs` and `NavigationHandler.AutoWalk.cs`: now `FieldWalker.*.cs`
- `CampMenuHandler.ItemCreation*.cs`, `CampMenuHandler.SuperSpecialty.cs`: now `ItemCreationMenu.*.cs`

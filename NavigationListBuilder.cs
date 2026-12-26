using Il2CppGame;
using MelonLoader;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using static SO2RAccess.Compass;
using static SO2RAccess.NavCategory;

namespace SO2RAccess
{
    /// <summary>
    /// Fills the navigation list: scans the map for people, chests, exits, doors and all the rest,
    /// names them, sorts them by distance and marks or drops what cannot be reached.
    /// </summary>
    internal sealed partial class NavigationListBuilder
    {
        private readonly NavigationContext _ctx;

        /// <summary>Works on the shared navigation state in <paramref name="ctx"/>.</summary>
        public NavigationListBuilder(NavigationContext ctx) => _ctx = ctx;

        /// <summary>
        /// Scans the field and populates the category lists. Speaks only on
        /// failure ("not on a field" / "no items"); success is silent so both
        /// the gamepad open and the modeless rebuild can choose their own
        /// announcements. Records which map and when the list was built.
        /// Returns true when at least one item was found.
        /// </summary>
        internal bool BuildList()
        {
            try
            {
                var fm = FieldManager.Instance;
                if (fm == null)
                {
                    ScreenReader.Say(Loc.Get("nav_not_in_field"));
                    return false;
                }

                // The psynard counts: while flying there is no control player,
                // the mount itself is where the party is.
                if (!FieldState.TryGetControlPosition(out Vector3 playerPos))
                {
                    ScreenReader.Say(Loc.Get("nav_not_in_field"));
                    return false;
                }

                FieldmapID mapID     = fm.currentFieldmapID;
                _ctx.IsWorldmap = fm.IsWorldmap();
                var sw = System.Diagnostics.Stopwatch.StartNew();

                // Active warp panels are walls for every reachability test below.
                _ctx.Warps.RefreshWarpState(fm);
                // Closed flower-puzzle barriers likewise (FlowerPuzzle.Objects.cs).
                _ctx.Flowers.RefreshFlowerPuzzle(fm, announce: false);
                _ctx.Rooms.RefreshRoomPuzzle(fm); // RoomPuzzle.cs
                _ctx.Panels.Refresh(fm); // PanelPathPuzzle.cs

                BuildPhases.Clear();
                _buildPhaseEnd = 0;
                MarkBuildPhase(sw, "wall state");

                // Forget the stable numbers when entering a new map — numbers
                // restart from 1 in distance order there. A battle keeps the
                // map ID, so numbers survive fights.
                if (_ctx.ListBuiltMapID != mapID)
                {
                    _ctx.StableNumbers.Clear();
                    DebugLogger.LogState($"NAV numbering: reset for new map {mapID}.");
                }

                // Start from nothing. The builders each clear their own category
                // EXCEPT Interactables (fishing spots and interactable objects are
                // appended by two builders); closing the list used to clear it
                // for them, and once the list was kept across closes (2026-09-06)
                // the interactables piled up on every rebuild — on fields too.
                for (int i = 0; i < CAT_COUNT; i++) _ctx.Categories[i].Clear();

                DebugLogger.LogState(
                    $"NAV scan start. map={mapID} worldmap={_ctx.IsWorldmap} " +
                    $"playerPos=({playerPos.x:F1},{playerPos.y:F1},{playerPos.z:F1})");

                if (_ctx.IsWorldmap)
                {
                    // World map: locations (from game data), fishing spots,
                    // nearby chests/enemies, and the undiscovered landmarks the
                    // game places there (six on Expel). Skip NPCs, exits, events,
                    // save points, stairs, doors, warps — these are either
                    // absent or redundant with Locations.
                    BuildWorldmapLocations(playerPos, fm.WorldmapID);
                    BuildChests(playerPos);
                    BuildEnemies(playerPos);
                    BuildMarkers(fm.FieldLocationPointList, playerPos);
                    BuildFishingSpots(playerPos);
                    _ctx.Flight.BuildParkedPsynard(playerPos); // PsynardFlight.cs
                    LogWorldmapObjectSurvey(fm);
                }
                else
                {
                    // Field map: full scan as before.
                    BuildNpcs(playerPos, mapID);
                    MarkBuildPhase(sw, "npcs");
                    BuildChests(playerPos);
                    MarkBuildPhase(sw, "chests");
                    BuildExits(playerPos);
                    BuildCrossings(mapID, playerPos); // NavigationListBuilder.Crossings.cs
                    MarkBuildPhase(sw, "exits");
                    BuildMarkers(fm.FieldLocationPointList, playerPos);
                    BuildEvents(playerPos);
                    MarkBuildPhase(sw, "markers+events");
                    EventTableLog.LogSubEventTable(mapID); // debug-only: all stages + unlock conditions
                    BuildSavePoints(fm.FieldSavePointList, playerPos);
                    BuildFishingSpots(playerPos);
                    MarkBuildPhase(sw, "saves+fishing");
                    BuildEnemies(playerPos);
                    MarkBuildPhase(sw, "enemies");
                    BuildStairs(fm.FieldStairsList, playerPos);
                    BuildDoors(fm.FieldDoorList, playerPos);
                    MarkBuildPhase(sw, "stairs+doors");
                    // One scan of the game's gimmick list feeds the climb points
                    // and every other interactable kind (Interactables, Stairs,
                    // Warp Points, Doors) — after the builders that clear those
                    // categories.
                    var gimmickHits = CollectGimmickHits(fm);
                    BuildClimbPoints(gimmickHits, mapID, playerPos);
                    BuildGimmicks(gimmickHits, playerPos);
                    MarkBuildPhase(sw, "gimmicks");
                    _ctx.Flowers.BuildFlowerPuzzle(playerPos);
                    _ctx.Doors.BuildColourDoors(playerPos);
                    _ctx.Rooms.BuildPuzzleRooms(playerPos);
                    _ctx.Panels.BuildPanels(playerPos);
                    MarkBuildPhase(sw, "puzzle doors");
                }

                int totalItems = 0;
                for (int i = 0; i < CAT_COUNT; i++) totalItems += _ctx.Categories[i].Count;

                DebugLogger.LogState(
                    $"NAV list built. npcs={_ctx.Categories[CAT_NPC].Count} " +
                    $"chests={_ctx.Categories[CAT_CHEST].Count} " +
                    $"exits={_ctx.Categories[CAT_EXIT].Count} " +
                    $"markers={_ctx.Categories[CAT_MARKER].Count} " +
                    $"events={_ctx.Categories[CAT_EVENT].Count} " +
                    $"saves={_ctx.Categories[CAT_SAVE].Count} " +
                    $"enemies={_ctx.Categories[CAT_ENEMY].Count} " +
                    $"stairs={_ctx.Categories[CAT_STAIRS].Count} " +
                    $"doors={_ctx.Categories[CAT_DOOR].Count} " +
                    $"warps={_ctx.Categories[CAT_WARP].Count} " +
                    $"interactables={_ctx.Categories[CAT_INTERACTABLE].Count} " +
                    $"locations={_ctx.Categories[CAT_LOCATION].Count} " +
                    $"in {sw.ElapsedMilliseconds} ms");

                _ctx.ListBuiltMapID = mapID;
                _ctx.ListBuiltTime  = Time.time;
                _ctx.ListBuiltTravelMode = _ctx.IsWorldmap ? WorldmapTravel.CurrentMode() : WorldmapTravelMode.Foot;

                if (totalItems == 0)
                {
                    ScreenReader.Say(Loc.Get("nav_no_items"));
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                MelonLogger.Error($"NavigationListBuilder.BuildList: {ex.Message}");
                return false;
            }
        }

        /// <summary>Milliseconds per part of the last list build, for the debug log.</summary>
        internal readonly List<string> BuildPhases = new List<string>();

        private long _buildPhaseEnd;

        /// <summary>Notes how long the part of the list build that just ended took.</summary>
        private void MarkBuildPhase(System.Diagnostics.Stopwatch timer, string name)
        {
            if (!Main.DebugMode) return;
            long now = timer.ElapsedMilliseconds;
            BuildPhases.Add($"{name} {now - _buildPhaseEnd}");
            _buildPhaseEnd = now;
        }

        /// <summary>
        /// Sorts items by distance and removes those unreachable via NavMesh.
        /// Items with IsCounterNpc=true are never removed (they are behind
        /// counters but the game still allows interaction); they are only marked
        /// "no path" when <see cref="FieldRoutePlanner.IsCounterInReach"/> says the partial path
        /// ends far from them.
        /// If ALL items would be filtered out, the NavMesh is likely broken at the
        /// player's position (disconnected island / gap). In that case, keep
        /// everything — showing extra items is better than showing nothing.
        /// With <paramref name="keepUnreachable"/> the unreachable items stay
        /// listed, marked <see cref="NavItem.Unreachable"/> and labelled
        /// "…, no path" (chests, pickup points, contact points: a first visit to a
        /// dungeon floor the NavMesh does not connect is walked by hand, and the
        /// beacon and spoken directions need the target to exist for that).
        /// <paramref name="numbering"/> lists (plain key, numbered key) pairs: rows that
        /// share a plain label are numbered by distance here, after the unreachable ones
        /// are gone but BEFORE "(above)" or "path blocked" is added, because the numbering
        /// recognises a row by its plain label.
        /// </summary>
        internal void SortAndFilterUnreachable(List<NavItem> items, Vector3 playerPos,
            bool keepUnreachable = false, params (string Key, string NumberedKey)[] numbering)
        {
            void NumberRows()
            {
                foreach (var (key, numberedKey) in numbering)
                    NumberDuplicateLabels(items, key, numberedKey);
            }

            items.Sort((a, b) => a.Distance.CompareTo(b.Distance));

            // Reachability is decided by IsReachable() (complete NavMesh path,
            // else a recorded traversal route).
            var unreachableIndices = new List<int>();
            for (int i = items.Count - 1; i >= 0; i--)
            {
                if (items[i].IsCounterNpc)
                {
                    // Counters are never removed (the game allows talking over
                    // the counter), but one whose partial path ends far from
                    // it is on another island: say "no path" instead of
                    // letting auto-walk promise an arrival.
                    if (!_ctx.Planner.IsCounterInReach(playerPos, items[i].Position, out float gap))
                    {
                        var counter = items[i];
                        DebugLogger.LogState(
                            $"NAV: counter '{counter.Label}' out of reach — partial path ends " +
                            $"{gap:F1} m from it (limit {FieldRoutePlanner.CounterReachRadius} m) — kept, marked.");
                        MarkUnreachable(ref counter, playerPos);
                        items[i] = counter;
                    }
                    continue;
                }

                if (!_ctx.Planner.IsReachable(playerPos, items[i].Position)
                    && !(items[i].ScanForWay && _ctx.Planner.HasScannedWay(playerPos, items[i].Position)))
                    unreachableIndices.Add(i);
            }

            // If every non-counter item would be removed, the player is likely on a
            // disconnected NavMesh fragment — skip filtering entirely.
            int nonCounterCount = 0;
            for (int i = 0; i < items.Count; i++)
                if (!items[i].IsCounterNpc) nonCounterCount++;

            if (keepUnreachable)
            {
                NumberRows();
                foreach (int i in unreachableIndices)
                {
                    var item = items[i];
                    DebugLogger.LogState(
                        $"NAV: no path to '{item.Label}' at dist={item.Distance:F1} " +
                        $"pos=({item.Position.x:F1},{item.Position.y:F1},{item.Position.z:F1}) — kept, marked.");
                    MarkUnreachable(ref item, playerPos);
                    items[i] = item;
                }
            }
            else if (_ctx.Warps.WarpIslands != null)
            {
                // Warp maze: what is on this island behind an active panel stays
                // listed; everything on another island goes, even when nothing
                // else is left (being cut off is normal here, not a NavMesh fault).
                NumberRows();
                foreach (int i in unreachableIndices)
                {
                    var item = items[i];
                    if (_ctx.Warps.OnPlayersIsland(playerPos, item.Position))
                    {
                        MarkUnreachable(ref item, playerPos);
                        items[i] = item;
                    }
                    else
                        items.RemoveAt(i);
                }
            }
            else if (unreachableIndices.Count > 0 && unreachableIndices.Count >= nonCounterCount)
            {
                DebugLogger.LogState(
                    $"NAV: all {unreachableIndices.Count} non-counter items unreachable — " +
                    "keeping them (auto-walk will report unreachable on attempt)");
                // Kept because the NavMesh may be at fault, but a closed door on
                // the way is a known reason and must be said (Phynal 8F switch,
                // 2026-12-22: the only row of its category, so it had no warning).
                NumberRows();
                foreach (int i in unreachableIndices)
                {
                    var item = items[i];
                    string blocked = _ctx.Doors.BlockedByDoorsLabel(item.Label, playerPos, item.Position);
                    if (blocked == null) continue;
                    item.Unreachable = true;
                    item.ArrivalLabel ??= item.Label;
                    item.Label = blocked;
                    items[i] = item;
                }
            }
            else
            {
                // Remove genuinely unreachable items (indices already in descending order).
                foreach (int i in unreachableIndices)
                {
                    DebugLogger.LogState(
                        $"NAV: filtered unreachable '{items[i].Label}' at dist={items[i].Distance:F1} " +
                        $"pos=({items[i].Position.x:F1},{items[i].Position.y:F1},{items[i].Position.z:F1})");
                    items.RemoveAt(i);
                }
                NumberRows();
            }

            // Label items on different floors with "(above)" or "(below)" so the user
            // knows before selecting. Uses the same test as auto-walk.
            LabelFloorDifferences(items, playerPos);
        }

        /// <summary>
        /// Marks a listed item as unreachable. The label gets ", no path", except
        /// in a maze with known islands, where <see cref="WarpMaze.IslandPlace"/> says
        /// more when the item is spoken, and behind locked colour doors, where
        /// the label names those doors (DoorNetwork.Routes.cs).
        /// </summary>
        private void MarkUnreachable(ref NavItem item, Vector3 playerPos)
        {
            item.Unreachable = true;
            string letter = _ctx.Warps.IslandLetterAt(item.Position);
            if (letter == null)
            {
                item.ArrivalLabel ??= item.Label;
                item.Label = _ctx.Doors.BlockedByDoorsLabel(item.Label, playerPos, item.Position)
                             ?? Loc.Get("nav_label_nopath", item.Label);
            }
            else
                DebugLogger.LogState($"NAV:ISLAND '{item.Label}' is on island {letter}.");
        }

        /// <summary>
        /// Appends "(above)" or "(below)" to item labels when the target is on a
        /// different floor (see <see cref="FieldRoutePlanner.IsOnTargetLevel"/>).
        /// Helps the user understand vertical positioning before attempting auto-walk.
        /// </summary>
        private void LabelFloorDifferences(List<NavItem> items, Vector3 playerPos)
        {
            for (int i = 0; i < items.Count; i++)
            {
                float yDiff = items[i].Position.y - playerPos.y;
                if (!_ctx.Planner.IsOnTargetLevel(playerPos.y, items[i].Position))
                {
                    var item = items[i];
                    item.ArrivalLabel ??= item.Label;
                    item.Label = Loc.Get(
                        yDiff > 0 ? "nav_label_above" : "nav_label_below",
                        item.Label);
                    items[i] = item;
                }
            }
        }

        /// <summary>
        /// Tells things with the same name apart by where they lie among each
        /// other (Phynal 2F has two doors to 3F and three to 1F): along the
        /// direction they are spread most, the two outer ones get their side
        /// ("..., West side"), the one between two others "middle". Independent
        /// of where the player stands, so the name stays the same on the way and
        /// on every visit (numbers by distance swapped the two Phynal 4F switches
        /// depending on the stairs taken, 2026-12-22). Of more than three, the
        /// inner ones keep the plain name; with <paramref name="numberedKey"/>
        /// all of them get a number in fixed map order instead.
        /// </summary>
        internal static void NameSameItemsBySide(List<NavItem> items, string numberedKey = null)
        {
            var groups = new Dictionary<string, List<int>>();
            for (int i = 0; i < items.Count; i++)
            {
                if (!groups.TryGetValue(items[i].Label, out var members))
                    groups[items[i].Label] = members = new List<int>();
                members.Add(i);
            }

            foreach (var members in groups.Values)
            {
                if (members.Count < 2) continue;
                float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
                foreach (int i in members)
                {
                    Vector3 p = items[i].Position;
                    minX = Mathf.Min(minX, p.x); maxX = Mathf.Max(maxX, p.x);
                    minZ = Mathf.Min(minZ, p.z); maxZ = Mathf.Max(maxZ, p.z);
                }
                bool alongX = maxX - minX > maxZ - minZ;
                Vector3 axis = alongX ? Vector3.right : Vector3.forward;
                members.Sort((a, b) => Vector3.Dot(items[a].Position, axis).CompareTo(Vector3.Dot(items[b].Position, axis)));

                for (int m = 0; m < members.Count; m++)
                {
                    var item = items[members[m]];
                    if (members.Count > 3 && numberedKey != null)
                        item.Label = Loc.Get(numberedKey, item.Label, m + 1);
                    else if (m == 0 || m == members.Count - 1)
                        item.Label = Loc.Get("nav_exit_side", item.Label,
                            GetCompassDirection(Vector3.zero, m == 0 ? -axis : axis));
                    else if (members.Count == 3)
                        item.Label = Loc.Get("nav_exit_middle", item.Label);
                    items[members[m]] = item;
                }
            }
        }

        /// <summary>
        /// When more than one item carries the plain label for <paramref name="key"/>,
        /// relabels them "label 1", "label 2"... in list order using <paramref name="nKey"/>.
        /// </summary>
        private static void NumberDuplicateLabels(List<NavItem> items, string key, string nKey)
        {
            string plain = Loc.Get(key);
            int count = items.FindAll(it => it.Label == plain).Count;
            if (count < 2) return;

            int n = 1;
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].Label != plain) continue;
                var item = items[i];
                item.Label = Loc.Get(nKey, n++);
                items[i] = item;
            }
        }

        /// <summary>
        /// Gets or assigns the stable number of an item within a numbering group
        /// ("chests", "fishing", "gather" — one sequence each, so a category that
        /// holds two kinds of things does not interleave their numbers).
        /// First time an identity is seen on this map: the next FREE number
        /// (one more than the numbers already handed out, never a loop counter
        /// that could repeat a number already in use). Afterwards: the same
        /// number, for as long as the map stays loaded — through battles, from
        /// every side of the map, whatever the item's state. The map change
        /// reset lives in the list builder. Same design as the Eiyuden mod.
        /// </summary>
        internal int GetStableNumber(string group, NavItem item)
        {
            string identity = item.Identity ?? PositionKey(item.Position);
            if (!_ctx.StableNumbers.TryGetValue(group, out var numbers))
            {
                numbers = new Dictionary<string, int>();
                _ctx.StableNumbers[group] = numbers;
            }

            if (!numbers.TryGetValue(identity, out int number))
            {
                number = numbers.Count + 1;
                numbers[identity] = number;
                DebugLogger.LogState(
                    $"NAV numbering: {group} '{identity}' = {number} ({numbers.Count} known on this map)");
            }
            return number;
        }

        /// <summary>
        /// Position rounded to half a metre: the identity of anything that does
        /// not move, stable across the field being rebuilt after a battle.
        /// </summary>
        internal static string PositionKey(Vector3 p) =>
            $"{Mathf.RoundToInt(p.x * 2f)},{Mathf.RoundToInt(p.y * 2f)},{Mathf.RoundToInt(p.z * 2f)}";
    }
}

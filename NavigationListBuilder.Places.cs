using Il2CppGame;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using static SO2RAccess.NavCategory;

namespace SO2RAccess
{
    internal sealed partial class NavigationListBuilder
    {
        /// <summary>
        /// Scans for treasure chests and labels each by opened/unopened status.
        /// All chests on a map share ONE number sequence, handed out in distance
        /// order the first time each chest is seen: opening "Unopened chest 3"
        /// turns it into "Opened chest 3" and no other chest is ever called 3.
        /// (Separate opened/unopened sequences used to collide the moment a
        /// chest changed state — two "Opened chest 1" in the same list.)
        /// </summary>
        internal void BuildChests(Vector3 playerPos)
        {
            _ctx.Categories[CAT_CHEST].Clear();

            var found = UnityEngine.Object.FindObjectsOfType<FieldTreasureBox>();
            var items = new List<NavItem>();
            for (int i = 0; found != null && i < found.Length; i++)
            {
                var chest = found[i];
                if (chest == null) continue;

                Vector3 pos   = chest.transform.position;
                float   dist  = Vector3.Distance(playerPos, pos);

                // World map: skip distant chests (they're likely across ocean/mountains).
                if (_ctx.IsWorldmap && dist > WorldmapWalker.WorldmapChestMaxDistance) continue;

                // Use PascalCase property (IsAcquired) not backing field (isAcquired).
                // IL2CPP backing fields can return stale/wrong values for distant objects.
                bool isOpened = chest.IsAcquired;

                // The save flag that records "opened" is unique per chest and
                // survives the field being rebuilt after a battle. 0 = no flag
                // (some scripted chests): fall back to the resting position.
                int flag = chest.Flag;

                items.Add(new NavItem
                {
                    Label         = isOpened
                        ? Loc.Get("nav_chest_opened")
                        : Loc.Get("nav_chest_unopened"),
                    Distance      = dist,
                    Position      = pos,
                    LiveTransform = chest.transform,
                    Consumed      = isOpened,
                    Identity      = flag > 0 ? "chest:" + flag : null,
                });
            }
            AddFarChests(items, playerPos); // NavigationListBuilder.FarTargets.cs

            // Number first, then mark the ones without a path: the "no path" and
            // floor suffixes wrap the numbered name.
            items.Sort((a, b) => a.Distance.CompareTo(b.Distance));
            for (int i = 0; i < items.Count; i++)
            {
                var item      = items[i];
                int stableNum = GetStableNumber("chests", item);

                item.Label = item.Consumed
                    ? Loc.Get("nav_chest_opened_n",   stableNum)
                    : Loc.Get("nav_chest_unopened_n", stableNum);
                items[i] = item;
            }

            SortAndFilterUnreachable(items, playerPos, keepUnreachable: true);
            NamePlacesNearby(items);

            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                DebugLogger.LogGameValue("NAV:CHEST",
                    $"[{item.Label}] dist={item.Distance:F1} id={item.Identity ?? PositionKey(item.Position)}");
            }

            _ctx.Categories[CAT_CHEST].AddRange(items);
        }

        /// <summary>
        /// Scans for map exits and labels each by icon type and destination.
        /// DOOR = "Building entrance to [dest]", GATE = "Town gate to [dest]".
        /// Destinations resolved via game data (ConstFieldParameter + TextManager).
        /// </summary>
        private void BuildExits(Vector3 playerPos)
        {
            _ctx.Categories[CAT_EXIT].Clear();

            var found = UnityEngine.Object.FindObjectsOfType<FieldMapjumpCollision>();
            if (found == null)
            {
                DebugLogger.LogState("NAV:EXITDIAG: FindObjectsOfType<FieldMapjumpCollision> returned null.");
                _ctx.ListExitCount = 0;
                return;
            }

            // Compared with the scene for a while after a map load: exits are
            // created late (NavigationHandler.MapSettle.cs).
            _ctx.ListExitCount = found.Length;
            DebugLogger.LogState($"NAV:EXITDIAG: {found.Length} FieldMapjumpCollision in scene.");

            var items = new List<NavItem>();
            foreach (var exit in found)
            {
                if (exit == null) continue;
                try
                {
                    Vector3    pos      = exit.transform.position;
                    float      dist     = Vector3.Distance(playerPos, pos);
                    string     icon     = exit.iconType.ToString();
                    FieldmapID destId   = exit.fieldmapID;
                    string     destName = MapNames.ResolveMapName(destId);
                    string     typeLabel = icon == "GATE"
                        ? Loc.Get("nav_exit_gate")
                        : Loc.Get("nav_exit_door");
                    string     label    = Loc.Get("nav_exit_with_dest", typeLabel, destName);

                    items.Add(new NavItem { Label = label, Distance = dist, Position = pos, ScanForWay = true });

                    // DIAGNOSTIC (debug-only): log BOTH icon fields raw. The red "!"
                    // story marker is MapIconType.SCENARIO_EVENT and may ride on the
                    // exit's subIconType (overlaid on a GATE/DOOR) — which the label
                    // logic above ignores. This reveals whether a story-objective exit
                    // is being shown as a plain entrance.
                    string subIcon;
                    try { subIcon = exit.subIconType.ToString(); }
                    catch { subIcon = "?"; }
                    // The trigger box the exit barrier tests (PathCrossesMapExit).
                    var trigger = exit.GetComponent<Collider>();
                    string box = trigger == null
                        ? "no collider on the exit object"
                        : $"min=({trigger.bounds.min.x:F1},{trigger.bounds.min.y:F1},{trigger.bounds.min.z:F1}) "
                          + $"max=({trigger.bounds.max.x:F1},{trigger.bounds.max.y:F1},{trigger.bounds.max.z:F1})";
                    DebugLogger.LogGameValue("NAV:EXIT",
                        $"[{label}] dest={destId} dist={dist:F1} pos=({pos.x:F1},{pos.y:F1},{pos.z:F1}) "
                        + $"iconType={icon} subIconType={subIcon} trigger {box}");
                }
                catch (Exception ex)
                {
                    DebugLogger.LogState($"NAV:EXIT error: {ex.Message}");
                }
            }

            NameSameItemsBySide(items);

            // In a warp maze the exits are landmarks: listed with their island.
            // Behind a locked colour door likewise: listed, marked "no path".
            SortAndFilterUnreachable(items, playerPos, keepUnreachable: _ctx.Warps.WarpIslands != null || _ctx.Doors.HasLockableDoors);

            _ctx.Categories[CAT_EXIT].AddRange(items);
        }

        /// <summary>
        /// Scans for save points on the current field map.
        /// Labels as "Save point" or "Recovery save point" based on IsRecovery.
        /// Uses FieldManager.FieldSavePointList (game-managed list).
        /// </summary>
        private void BuildSavePoints(
            Il2CppSystem.Collections.Generic.List<FieldSavePoint> list,
            Vector3 playerPos)
        {
            _ctx.Categories[CAT_SAVE].Clear();
            if (list == null) return;

            var items = new List<NavItem>();

            for (int i = 0; i < list.Count; i++)
            {
                var sp = list[i];
                if (sp == null) continue;

                Vector3 pos  = sp.transform.position;
                float   dist = Vector3.Distance(playerPos, pos);

                bool recovery = false;
                try { recovery = sp.IsRecovery; }
                catch (Exception ex) { DebugLogger.LogState($"NAV BuildSavePoints: IsRecovery error: {ex.Message}"); }

                string label = recovery
                    ? Loc.Get("nav_save_recovery")
                    : Loc.Get("nav_save");

                items.Add(new NavItem
                {
                    Label         = label,
                    Distance      = dist,
                    Position      = pos,
                    LiveTransform = sp.transform,
                });

                DebugLogger.LogGameValue("NAV:SAVE",
                    $"recovery={recovery} dist={dist:F1}");
            }

            SortAndFilterUnreachable(items, playerPos, false,
                ("nav_save", "nav_save_n"), ("nav_save_recovery", "nav_save_recovery_n"));

            _ctx.Categories[CAT_SAVE].AddRange(items);
        }

        /// <summary>
        /// Builds the fishing spot entries of the Interactables category.
        /// Fields scan live FieldFishingWaterPlace objects and drop unreachable
        /// ones; the world map has NONE (its spots are painted into the game's
        /// native world grid data), so spots come from the baked stands of the
        /// ConstFishingWaterPlaceParameter database there, and a proven-unreachable
        /// stand stays listed with the same per-mode suffix towns get. Both paths
        /// share numbering and the stand/face-water arrival contract.
        /// </summary>
        private void BuildFishingSpots(Vector3 playerPos)
        {
            var items = _ctx.IsWorldmap
                ? CollectWorldmapFishingSpots(playerPos)
                : CollectFieldFishingSpots(playerPos);
            if (items.Count == 0) return;

            if (_ctx.IsWorldmap)
                items.Sort((a, b) => a.Distance.CompareTo(b.Distance));
            else
                SortAndFilterUnreachable(items, playerPos);

            // Mark them for the beacon system, number them if there are several,
            // then annotate the proven-unreachable ones (world map only).
            bool bunny = _ctx.IsWorldmap && WorldmapTravel.CurrentMode() == WorldmapTravelMode.Bunny;
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                item.Kind = InteractableKind.Fishing;
                if (items.Count > 1)
                {
                    item.Label = Loc.Get("nav_fishing_n", GetStableNumber("fishing", item));
                    item.ArrivalLabel = item.Label;
                }
                if (item.Unreachable)
                    item.Label = Loc.Get(bunny ? "nav_wm_unreachable_bunny" : "nav_wm_unreachable_foot", item.Label);
                items[i] = item;
            }

            _ctx.Categories[CAT_INTERACTABLE].AddRange(items);

            foreach (var item in items)
                DebugLogger.LogGameValue("NAV:FISHING",
                    $"[{item.Label}] dist={item.Distance:F1} pos={item.Position}");
        }

        /// <summary>
        /// Collects field-map fishing spots from live FieldFishingWaterPlace
        /// objects. Walk target is the nearest NavMesh point to the collider
        /// center (the water's edge); the center itself becomes the
        /// face-on-arrival point.
        /// </summary>
        private List<NavItem> CollectFieldFishingSpots(Vector3 playerPos)
        {
            var items = new List<NavItem>();

            var found = UnityEngine.Object.FindObjectsOfType<FieldFishingWaterPlace>();
            if (found == null) return items;

            foreach (var spot in found)
            {
                if (spot == null) continue;

                var col = spot.boxCollider;
                if (col == null) continue;

                Bounds bounds = col.bounds;
                Vector3 center = bounds.center;

                // Walk target: nearest NavMesh point to the collider center.
                // This puts the player at the water's edge (close enough to interact).
                Vector3 walkTarget;
                if (NavMesh.SamplePosition(center, out NavMeshHit hit, 10f, NavMesh.AllAreas))
                    walkTarget = hit.position;
                else
                    walkTarget = spot.transform.position;

                float dist = Vector3.Distance(playerPos, walkTarget);

                DebugLogger.LogGameValue("NAV:FISHING:BUILD",
                    $"center={center} walkTarget={walkTarget} " +
                    $"bounds=({bounds.size.x:F2},{bounds.size.y:F2},{bounds.size.z:F2}) " +
                    $"dist={dist:F1}");

                items.Add(new NavItem
                {
                    Label         = Loc.Get("nav_fishing"),
                    Distance      = dist,
                    Position      = walkTarget,
                    // Face the water center on arrival, but don't track
                    // LiveTransform — the collider center is off NavMesh
                    // and would cause arrival distance to be too large.
                    FacePosition  = center,
                    // No identity: the water place's resting position names it.
                });
            }

            return items;
        }

        /// <summary>
        /// Scans for stairs on the current field map.
        /// Labels as "Stairs up" or "Stairs down" based on isUpperStage.
        /// Uses FieldManager.FieldStairsList (game-managed list).
        /// </summary>
        private void BuildStairs(
            Il2CppSystem.Collections.Generic.List<FieldStairs> list,
            Vector3 playerPos)
        {
            _ctx.Categories[CAT_STAIRS].Clear();
            if (list == null) return;

            var items = new List<NavItem>();

            for (int i = 0; i < list.Count; i++)
            {
                var stairs = list[i];
                if (stairs == null) continue;

                Vector3 pos  = stairs.transform.position;
                float   dist = Vector3.Distance(playerPos, pos);

                bool isUp = false;
                try { isUp = stairs.isUpperStage; }
                catch (Exception ex)
                {
                    DebugLogger.LogState($"NAV BuildStairs: isUpperStage error: {ex.Message}");
                }

                string label = isUp
                    ? Loc.Get("nav_stairs_up")
                    : Loc.Get("nav_stairs_down");

                items.Add(new NavItem
                {
                    Label         = label,
                    Distance      = dist,
                    Position      = pos,
                    LiveTransform = null,
                });

                DebugLogger.LogGameValue("NAV:STAIRS",
                    $"isUp={isUp} dist={dist:F1}");
            }

            SortAndFilterUnreachable(items, playerPos, false,
                ("nav_stairs_up", "nav_stairs_up_n"), ("nav_stairs_down", "nav_stairs_down_n"));

            _ctx.Categories[CAT_STAIRS].AddRange(items);
        }

        /// <summary>
        /// Scans for stone doors on the current field map.
        /// Only includes doors with seType == StoneDoor.
        /// Labels as "Stone door, open" or "Stone door, closed" based on doorState.
        /// Uses FieldManager.FieldDoorList (game-managed list).
        /// </summary>
        private void BuildDoors(
            Il2CppSystem.Collections.Generic.List<FieldDoor> list,
            Vector3 playerPos)
        {
            _ctx.Categories[CAT_DOOR].Clear();
            if (list == null) return;

            var items = new List<NavItem>();

            for (int i = 0; i < list.Count; i++)
            {
                var door = list[i];
                if (door == null) continue;

                try
                {
                    if (door.seType != FieldDoor.DoorSeType.StoneDoor) continue;
                }
                catch (Exception ex)
                {
                    DebugLogger.LogState($"NAV BuildDoors: seType error: {ex.Message}");
                    continue;
                }

                Vector3 pos  = _ctx.Doors.AutomaticDoorTarget(door, playerPos);
                float   dist = Vector3.Distance(playerPos, pos);

                bool isOpen = false;
                try { isOpen = door.doorState == FieldDoor.State.Open; }
                catch (Exception ex)
                {
                    DebugLogger.LogState($"NAV BuildDoors: doorState error: {ex.Message}");
                }

                string label = isOpen
                    ? Loc.Get("nav_door_stone_open")
                    : Loc.Get("nav_door_stone_closed");

                items.Add(new NavItem
                {
                    Label         = label,
                    Distance      = dist,
                    Position      = pos,
                    LiveTransform = null,
                });

                DebugLogger.LogGameValue("NAV:DOOR",
                    $"isOpen={isOpen} dist={dist:F1}");
            }

            SortAndFilterUnreachable(items, playerPos, false,
                ("nav_door_stone_open", "nav_door_stone_open_n"),
                ("nav_door_stone_closed", "nav_door_stone_closed_n"));

            _ctx.Categories[CAT_DOOR].AddRange(items);
        }
    }
}

using Il2CppGame;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

namespace SO2RAccess
{
    public partial class NavigationHandler
    {
        #region Colour-locked doors (FieldGimmick11) — Phynal

        // Phynal, 2026-12-22 (log logs/2026-12-22_phynal_stuck.log): doors locked
        // by colour, opened from a control panel on another floor. The NavMesh
        // runs straight through them, so everything behind a locked door was
        // listed as reachable and auto-walk ground into the door. Here:
        //   - the doors come from the game's own placement table plus the live
        //     objects, so a door without a live object is still listed,
        //   - a locked door that really blocks is carved and tested like a
        //     flower-bridge barrier (UpdatePuzzleCarvers, PathCrossesClosedBarrier),
        //   - shortcut doors (scene objects "ev_shortcutdoor_NN", no gimmick) are
        //     treated the same; their state is whether the doorway is blocked.
        // Do NOT test routes for walls in general here: the automatic doors
        // (FieldDoor) are solid until the player walks up to them, so such a test
        // marked nearly everything "no path" (log 2026-12-22 13:07).
        // Fairness: colour and locked/open are visible on screen. Which panel
        // opens a door stays in the debug log.

        /// <summary>How far to each side of a door its two test points lie.</summary>
        private const float ColourDoorSideOffset = 2.5f;

        /// <summary>Width of the box carved across a locked doorway.</summary>
        private const float ColourDoorCarveWidth = 7f;

        /// <summary>Height of that box.</summary>
        private const float ColourDoorCarveHeight = 3f;

        /// <summary>A live door this close to a table entry is the same door.</summary>
        private const float ColourDoorMatchDistance = 1.5f;

        /// <summary>After a map load the doors get this long to take their state before changes are spoken.</summary>
        private const float ColourDoorSettleTime = 2f;

        /// <summary>A lamp this close to a colour panel belongs to it (1 m apart on Phynal 4F).</summary>
        private const float ColourPanelLampDistance = 3f;

        /// <summary>Name prefix of the scene objects that are shortcut doors.</summary>
        private const string ShortcutDoorPrefix = "ev_shortcutdoor";

        /// <summary>One colour-locked door as read this poll.</summary>
        private sealed class ColourDoor
        {
            public string  Key;
            public Vector3 Position;
            /// <summary>Colour door: the game's own state. Shortcut door: the doorway is blocked.</summary>
            public bool    Locked;
            /// <summary>A shortcut door: no colour, spoken as closed instead of locked.</summary>
            public bool    Shortcut;
            /// <summary>Loc keys of every colour it asks for; empty when unknown.</summary>
            public List<string> ColourKeys = new List<string>();
            /// <summary>The same colours as one bit per slot, for the route search.</summary>
            public int     ColourBits;
            /// <summary>The colours switched on for this door's panel group, to notice a change.</summary>
            public string  Setting;
            /// <summary>The wall handed to the carvers and route tests.</summary>
            public FlowerBarrier Wall;
            /// <summary>Raw evidence for the log.</summary>
            public string  Detail;
        }

        /// <summary>The walkable points on both sides of a door, found once per map visit.</summary>
        private sealed class ColourDoorSides
        {
            public Vector3 A;
            public Vector3 B;
        }

        private readonly List<ColourDoor> _colourDoors = new List<ColourDoor>();
        private readonly Dictionary<string, ColourDoorSides> _colourDoorSides = new Dictionary<string, ColourDoorSides>();
        private readonly List<EventObjectMarker> _shortcutMarkers = new List<EventObjectMarker>();
        private readonly Dictionary<string, Vector3> _shortcutCentres = new Dictionary<string, Vector3>();
        private FieldmapID _colourDoorMap = FieldmapID.INVALID;
        private float _colourDoorMapSince;
        private bool _colourCarveRebuildPending;
        private string _colourSetting = "";

        /// <summary>True on a map with colour-locked doors.</summary>
        private bool HasColourDoors => _colourDoors.Count > 0;

        /// <summary>True while at least one of them is locked.</summary>
        private bool AnyColourDoorLocked => _colourDoors.Exists(d => d.Locked);

        /// <summary>
        /// Re-reads the colour-locked doors of the current map. Called by
        /// <see cref="RefreshFlowerPuzzle"/> before the carvers are updated, so
        /// both puzzles share one poll and one carver pool.
        /// </summary>
        private void RefreshColourDoors(FieldManager fm, FieldmapID map, bool announce)
        {
            if (map != _colourDoorMap)
            {
                _colourDoorMap = map;
                _colourDoorMapSince = Time.unscaledTime;
                _colourDoorSides.Clear();
                _shortcutMarkers.Clear();
                _shortcutCentres.Clear();
                _colourDoors.Clear();
            }

            var old = new List<ColourDoor>(_colourDoors);
            _colourDoors.Clear();
            try
            {
                if (!fm.IsWorldmap())
                {
                    ReadColourDoors(fm, map);
                    ReadShortcutDoors(search: !announce);
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:DOOR11 read failed: {ex.Message}");
            }

            if (announce && Time.unscaledTime - _colourDoorMapSince > ColourDoorSettleTime)
                AnnounceColourDoorChanges(old);

            // The rows quote the setting, also when no door on this floor changes.
            string setting = string.Join("|", _colourDoors.ConvertAll(d => d.Setting ?? ""));
            if (announce && setting != _colourSetting) _listForceRebuild = true;
            _colourSetting = setting;

            // Carving takes effect a moment after the carvers move, so a list
            // built in that moment is built once more.
            if (announce && _colourCarveRebuildPending
                && Time.unscaledTime > _puzzleCarveChangedAt + CarveSettleTime)
            {
                _colourCarveRebuildPending = false;
                _listForceRebuild = true;
            }
        }

        /// <summary>Fills the door list from the live objects and the placement table.</summary>
        private void ReadColourDoors(FieldManager fm, FieldmapID map)
        {
            var parameters = ParameterManager.Instance;
            var user = parameters?.UserParameter;
            var table = parameters?.GetGimmick11DoorParameterList(map);

            var live = new List<FieldGimmick11Door>();
            var list = fm.FieldGimmickManager?.FieldGimmickList;
            if (list != null)
                for (int i = 0; i < list.Count; i++)
                {
                    var door = list[i]?.TryCast<FieldGimmick11Door>();
                    if (door != null) live.Add(door);
                }

            int rows = table?.Count ?? 0;
            for (int i = 0; i < rows; i++)
            {
                var row = table[i];
                if (row == null) continue;
                Vector3 pos = row.Position;
                int match = live.FindIndex(d => HorizontalDistance(d.transform.position, pos) < ColourDoorMatchDistance);
                FieldGimmick11Door door = null;
                if (match >= 0)
                {
                    door = live[match];
                    live.RemoveAt(match);
                }
                AddColourDoor(pos, row.Direction, row, door, parameters, user);
            }
            foreach (var door in live)
                AddColourDoor(door.transform.position, door.transform.eulerAngles.y, null, door, parameters, user);
        }

        /// <summary>
        /// Adds the map's shortcut doors. The scene is searched only when a list
        /// is built (<paramref name="search"/>) or the known objects are gone (a
        /// battle reloads the scene), never on every poll. The middle of the
        /// door's colliders is its position; the object's own pivot is unproven.
        /// </summary>
        private void ReadShortcutDoors(bool search)
        {
            if (search || _shortcutMarkers.Exists(m => m == null))
            {
                _shortcutMarkers.Clear();
                var found = UnityEngine.Object.FindObjectsOfType<EventObjectMarker>();
                for (int i = 0; found != null && i < found.Length; i++)
                    if (found[i] != null && found[i].name.StartsWith(ShortcutDoorPrefix, StringComparison.Ordinal))
                        _shortcutMarkers.Add(found[i]);
            }

            foreach (var marker in _shortcutMarkers)
            {
                if (marker == null) continue;
                if (!_shortcutCentres.TryGetValue(marker.name, out Vector3 centre))
                {
                    if (!search || !TryShortcutDoorCentre(marker, out centre)) continue;
                    _shortcutCentres[marker.name] = centre;
                }
                float yaw = marker.transform.eulerAngles.y;
                var door = new ColourDoor
                {
                    Key = "shortcut:" + marker.name, Position = centre, Shortcut = true, Locked = true,
                };
                door.Wall   = BuildColourDoorWall(door, yaw, out string note);
                door.Locked = door.Wall.Closed;
                door.Detail = $"shortcut '{marker.name}' centre=({centre.x:F1},{centre.y:F1},{centre.z:F1}) yaw={yaw:F0} {note}";
                _colourDoors.Add(door);
            }
        }

        /// <summary>Middle of the door's solid wall colliders at floor height; false when it has none.</summary>
        private static bool TryShortcutDoorCentre(EventObjectMarker marker, out Vector3 centre)
        {
            centre = marker.transform.position;
            var boxes = marker.GetComponentsInChildren<BoxCollider>(true);
            Bounds? all = null;
            for (int i = 0; i < boxes.Length; i++)
            {
                var box = boxes[i];
                if (box == null || box.isTrigger || box.gameObject.layer != BarrierWallLayer
                    || box.bounds.size == Vector3.zero) continue;
                if (all == null) { all = box.bounds; continue; }
                var sum = all.Value;
                sum.Encapsulate(box.bounds);
                all = sum;
            }
            if (all == null)
            {
                DebugLogger.LogState($"NAV:DOOR11 shortcut '{marker.name}' has no wall collider yet.");
                return false;
            }
            centre = new Vector3(all.Value.center.x, all.Value.min.y, all.Value.center.z);
            return true;
        }

        /// <summary>
        /// Adds one door. The live object's own open state wins; a door that is
        /// only in the table is judged by its colour flags (open when every
        /// colour it asks for is switched). It becomes a wall only when it is
        /// locked AND the wall probe finds the doorway blocked, so a wrong state
        /// can never close off a way that is really open.
        /// </summary>
        private void AddColourDoor(Vector3 pos, float yaw, ConstGimmick11DoorParameter row,
            FieldGimmick11Door live, ParameterManager parameters, UserParameter user)
        {
            var wanted = row?.SwitchFlag;
            int slots = wanted?.Count ?? 0;
            int gimmickID = row != null ? row.GimmickID : live.GimmickID;
            var flags = parameters?.GetGimmick11Parameter(gimmickID)?.ScenarioFlag;

            var slotText = new List<string>();
            var colours = new List<int>();
            bool allSwitched = true;
            for (int i = 0; i < slots; i++)
            {
                bool need = wanted[i];
                bool on = user != null && flags != null && i < flags.Count && user.GetScenarioFlag(flags[i]);
                slotText.Add($"{i}:{(need ? "needs" : "-")}/{(on ? "on" : "off")}");
                if (!need) continue;
                colours.Add(i);
                allSwitched &= on;
            }
            bool flagOpen = colours.Count > 0 && allSwitched;
            bool open = live != null ? live.isOpened : flagOpen;

            var doorEntry = new ColourDoor
            {
                Key       = "door11:" + PositionKey(pos),
                Position  = pos,
                Locked    = !open,
            };
            foreach (int slot in colours)
            {
                doorEntry.ColourBits |= 1 << slot;
                string colourKey = ColourKeyForSlot(slot, slots);
                if (colourKey != null) doorEntry.ColourKeys.Add(colourKey);
            }
            doorEntry.Setting = string.Join(",", slotText);
            doorEntry.Wall = BuildColourDoorWall(doorEntry, yaw, out string wallNote);
            doorEntry.Detail =
                $"id={gimmickID} pos=({pos.x:F1},{pos.y:F1},{pos.z:F1}) yaw={yaw:F0} table={row != null} " +
                $"live={live != null} isOpened={(live != null ? live.isOpened.ToString() : "-")} flagOpen={flagOpen} " +
                $"colorFlag={(live != null ? live.ColorFlag.ToString() : "-")} slots=[{string.Join(" ", slotText)}] {wallNote}";
            _colourDoors.Add(doorEntry);
        }

        /// <summary>
        /// The colour of a slot in the door's switch list. The enum is INVALID,
        /// RED, BLUE, YELLOW, GREEN: a list of four starts at red, a list of
        /// five at INVALID. Any other length is unknown and stays unspoken.
        /// </summary>
        private static string ColourKeyForSlot(int slot, int slots)
        {
            if (slots != 4 && slots != 5) return null;
            switch ((FieldGimmick11ColorType)(slots == 4 ? slot + 1 : slot))
            {
                case FieldGimmick11ColorType.RED:    return "nav_colour_red";
                case FieldGimmick11ColorType.BLUE:   return "nav_colour_blue";
                case FieldGimmick11ColorType.YELLOW: return "nav_colour_yellow";
                case FieldGimmick11ColorType.GREEN:  return "nav_colour_green";
                default:                             return null;
            }
        }

        /// <summary>The door's wall across the doorway, closed only when the doorway is physically blocked.</summary>
        private FlowerBarrier BuildColourDoorWall(ColourDoor door, float yaw, out string note)
        {
            var wall = new FlowerBarrier { Name = door.Key, Centre = door.Position, Rotation = Quaternion.identity };
            var sides = FindColourDoorSides(door, yaw);
            if (sides == null)
            {
                note = "sides=none (never a wall)";
                return wall;
            }

            Vector3 through = new Vector3(sides.B.x - sides.A.x, 0f, sides.B.z - sides.A.z);
            float len = through.magnitude;
            wall.Rotation = Quaternion.LookRotation(through / len, Vector3.up);
            wall.Size     = new Vector3(ColourDoorCarveWidth, ColourDoorCarveHeight, BarrierMinCarveThickness);
            wall.HasBox   = true;

            var probe = WallProbe.ProbeDirection(sides.A, through, len, describe: true);
            bool blocked = probe.HasObstacle && probe.Distance < len - WallAuditSlack;
            wall.Closed = door.Locked && blocked;
            note = $"sides=({sides.A.x:F1},{sides.A.z:F1})/({sides.B.x:F1},{sides.B.z:F1}) " +
                   $"probe={(blocked ? $"blocked by '{probe.Collider ?? "?"}' at {probe.Distance:F1}" : "clear")} wall={wall.Closed}";
            return wall;
        }

        /// <summary>
        /// The two floor points the doorway connects: along the door's facing,
        /// else across it, whichever the NavMesh walks straight. Found before
        /// the door is carved and kept for the visit. Null when neither works.
        /// </summary>
        private ColourDoorSides FindColourDoorSides(ColourDoor door, float yaw)
        {
            if (_colourDoorSides.TryGetValue(door.Key, out var known)) return known;
            var path = new NavMeshPath();
            foreach (float turn in new[] { 0f, 90f })
            {
                Vector3 axis = Quaternion.Euler(0f, yaw + turn, 0f) * Vector3.forward;
                if (!NavMesh.SamplePosition(door.Position + axis * ColourDoorSideOffset, out NavMeshHit a, 1f, NavMesh.AllAreas)
                    || !NavMesh.SamplePosition(door.Position - axis * ColourDoorSideOffset, out NavMeshHit b, 1f, NavMesh.AllAreas))
                    continue;
                Vector3 pa = a.position, pb = b.position;
                NavMesh.CalculatePath(pa, pb, NavMesh.AllAreas, path);
                if (path.status != NavMeshPathStatus.PathComplete) continue;
                var corners = CopyCorners(path);
                float length = 0f;
                for (int i = 1; i < corners.Length; i++) length += HorizontalDistance(corners[i - 1], corners[i]);
                float straight = HorizontalDistance(pa, pb);
                if (straight < ColourDoorSideOffset || length > straight * BridgeDetourFactor) continue;
                var sides = new ColourDoorSides { A = pa, B = pb };
                _colourDoorSides[door.Key] = sides;
                return sides;
            }
            return null;
        }

        /// <summary>Speaks each door that opened or locked since the previous read on this map.</summary>
        private void AnnounceColourDoorChanges(List<ColourDoor> old)
        {
            var spoken = new List<string>();
            var names = ColourDoorNames();
            foreach (var door in _colourDoors)
            {
                var before = old.Find(d => d.Key == door.Key);
                if (before == null || before.Locked == door.Locked) continue;
                DebugLogger.LogState($"NAV:DOOR11 locked {before.Locked} -> {door.Locked}: {door.Detail}");
                spoken.Add(Loc.Get(!door.Locked ? "nav_barrier_opened"
                    : door.Shortcut ? "nav_barrier_now_closed" : "nav_colour_door_now_locked", names[door.Key]));
            }
            if (spoken.Count == 0) return;
            _listForceRebuild = true;
            ScreenReader.Say(string.Join(" ", spoken), interrupt: false);
        }

        /// <summary>
        /// Door key → spoken name: "Door, red". Doors that would sound the same
        /// get their side of the floor, never a number by distance.
        /// </summary>
        private Dictionary<string, string> ColourDoorNames()
        {
            var items = _colourDoors.ConvertAll(door => new NavItem
            {
                Identity = door.Key,
                Position = door.Position,
                Label    = door.ColourKeys.Count == 0
                    ? Loc.Get("nav_gimmick_door")
                    : string.Join(", ", Loc.Get("nav_gimmick_door"), ColourNames(door)),
            });
            NameSameItemsBySide(items, "nav_name_n");
            var names = new Dictionary<string, string>();
            foreach (var item in items) names[item.Identity] = item.Label;
            return names;
        }

        /// <summary>True when a colour panel stands within reach of this lamp.</summary>
        private static bool HasColourPanelNear(Il2CppSystem.Collections.Generic.List<FieldGimmickBase> list, Vector3 lamp)
        {
            for (int i = 0; i < list.Count; i++)
            {
                var panel = list[i]?.TryCast<FieldGimmick11>();
                if (panel != null && panel.gameObject.activeInHierarchy
                    && HorizontalDistance(panel.transform.position, lamp) < ColourPanelLampDistance)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Position key → label of every colour panel: "Switch, East side, set
        /// to yellow". All panels of a group share ONE setting (Phynal 4F: red on
        /// the west panel switched the east panel's yellow off), so the colour
        /// alone cannot tell two panels apart; the side does.
        /// </summary>
        private Dictionary<string, string> ColourPanelLabels(List<GimmickHit> hits)
        {
            var labels = new Dictionary<string, string>();
            var items  = new List<NavItem>();
            var states = new List<string>();
            foreach (var hit in hits)
            {
                var panel = hit.TypeName == "FieldGimmick11" ? hit.Obj.TryCast<FieldGimmick11>() : null;
                if (panel == null) continue;
                items.Add(new NavItem { Label = Loc.Get("nav_switch"), Position = hit.Pos });
                states.Add(ColourPanelState(panel.GimmickID));
                DebugLogger.LogState(
                    $"NAV:DOOR11 panel id={panel.GimmickID} pos=({hit.Pos.x:F1},{hit.Pos.z:F1}) {states[states.Count - 1]}");
            }
            NameSameItemsBySide(items, "nav_name_n");
            for (int i = 0; i < items.Count; i++)
                labels[PositionKey(items[i].Position)] = string.Join(", ", items[i].Label, states[i]);
            return labels;
        }

        /// <summary>The colours a panel group has switched on: "set to yellow", or "no color set".</summary>
        private static string ColourPanelState(int gimmickID)
        {
            var parameters = ParameterManager.Instance;
            var user  = parameters?.UserParameter;
            var flags = parameters?.GetGimmick11Parameter(gimmickID)?.ScenarioFlag;
            var on = new List<string>();
            for (int i = 0; user != null && flags != null && i < flags.Count; i++)
            {
                if (!user.GetScenarioFlag(flags[i])) continue;
                string key = ColourKeyForSlot(i, 4);   // slots 0-3 = red, blue, yellow, green (proven)
                if (key != null) on.Add(Loc.Get(key));
                else DebugLogger.LogState($"NAV:DOOR11 panel {gimmickID}: slot {i} of {flags.Count} is on, colour unknown.");
            }
            return on.Count == 0 ? Loc.Get("nav_panel_none") : Loc.Get("nav_panel_set", string.Join(", ", on));
        }

        /// <summary>
        /// Adds the doors to the Doors category with colour and state. A locked
        /// door's row leads to the reachable side of the doorway. Must run after
        /// the builders that clear the category.
        /// </summary>
        private void BuildColourDoors(Vector3 playerPos)
        {
            if (!HasColourDoors) return;
            var items = new List<NavItem>();
            var ordered = new List<ColourDoor>(_colourDoors);
            ordered.Sort((a, b) => HorizontalDistance(playerPos, a.Position).CompareTo(HorizontalDistance(playerPos, b.Position)));
            var names = ColourDoorNames();
            foreach (var door in ordered)
            {
                Vector3 pos = BarrierTarget(door.Wall, playerPos);
                items.Add(new NavItem
                {
                    Kind     = InteractableKind.Door,
                    Label    = string.Join(", ", names[door.Key],
                                   Loc.Get(!door.Locked ? "nav_barrier_open"
                                       : door.Shortcut ? "nav_barrier_closed" : "nav_colour_door_locked")),
                    Position = pos,
                    Distance = Vector3.Distance(playerPos, pos),
                    Identity = door.Key,
                });
                DebugLogger.LogState($"NAV:DOOR11 [{items[items.Count - 1].Label}] {door.Detail}");
            }
            SortAndFilterUnreachable(items, playerPos, keepUnreachable: true);
            _categories[CAT_DOOR].AddRange(items);
        }

        /// <summary>
        /// Reachability on a map with locked doors: a complete NavMesh path or a
        /// recorded route that passes no closed door.
        /// </summary>
        private bool IsReachableAroundColourDoors(Vector3 playerPos, Vector3 targetPos)
        {
            if (HasCompleteNavMeshPath(playerPos, targetPos)
                && !PathCrossesClosedBarrier(CopyCorners(_navPath), out _))
                return true;
            return UseTraversal() && _traversal.FindPath(playerPos, targetPos, out var route)
                && route != null && !PathCrossesClosedBarrier(route, out _)
                && !BreadcrumbsEndBehindLockedDoor(route, playerPos, targetPos);
        }

        #endregion
    }
}

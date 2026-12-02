using Il2CppGame;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

namespace SO2RAccess
{
    public partial class NavigationHandler
    {
        #region Warp maze islands

        /// <summary>How far (m) a point of interest may be from the NavMesh and still be placed on it.</summary>
        private const float IslandSnapRadius = 2.5f;

        /// <summary>The current map's islands; null when the map is not a warp maze.</summary>
        private IslandMap _islands;

        /// <summary>Map the island check last ran for (once per map; battles keep the ID, so they keep the islands).</summary>
        private FieldmapID _islandsCheckedFor = FieldmapID.INVALID;

        /// <summary>The player's island at the last list build or warp; 0 = unknown.</summary>
        private int _playerIsland;

        private readonly NavMeshPath _islandPath = new NavMeshPath();

        /// <summary>Map-exit trigger boxes (expanded): a path through one leaves the map, so it joins no islands.</summary>
        private List<Bounds> _islandExitZones = new List<Bounds>();

        /// <summary>How many map-exit triggers existed when the islands were last computed.</summary>
        private int _islandExitCount;

        /// <summary>
        /// Start of every field list build: on the first build of a map, finds
        /// out whether it is a warp maze (it has FieldGimmick09 warp panels) and
        /// if so computes its islands; then places the player. Islands are
        /// static geometry, so they are kept until another map is entered, with
        /// one exception: the game spawns the map-exit triggers a moment AFTER
        /// the field is free (log 2026-12-02: 0 at the build right on entry, 3
        /// at the next), so a first build that early knew no exits — no exit row
        /// had an island and nothing refused a walk to an exit on another island.
        /// When more exits exist than at the last computation, the islands are
        /// computed again (numbers stay the same: exits do not count towards
        /// them, see <see cref="IslandMap.Compute"/>).
        /// </summary>
        private void UpdateIslands(FieldManager fm, FieldmapID mapID, Vector3 playerPos)
        {
            if (_islandsCheckedFor != mapID)
            {
                _islandsCheckedFor = mapID;
                _islands = null;
                _playerIsland = 0;
                if (IsWarpMaze(fm)) _islands = ComputeIslands(fm, mapID, LiveExits());
            }
            else if (_islands != null)
            {
                var exits = LiveExits();
                if (exits.Count > _islandExitCount)
                {
                    DebugLogger.LogState(
                        $"NAV:ISLAND {mapID}: map exits appeared ({_islandExitCount} → {exits.Count}), recomputing.");
                    _islands = ComputeIslands(fm, mapID, exits) ?? _islands;
                }
            }
            if (_islands == null) return;
            _playerIsland = PlayerIslandAt(playerPos);
            DebugLogger.LogState($"NAV:ISLAND player on island {_playerIsland} of {_islands.Count}.");
        }

        /// <summary>True when the map has warp panels (FieldGimmick09) — the only maps islands are spoken on.</summary>
        private static bool IsWarpMaze(FieldManager fm)
        {
            var list = fm.FieldGimmickManager?.FieldGimmickList;
            for (int i = 0; list != null && i < list.Count; i++)
            {
                var kind = InteractableRegistry.Classify(list[i], out _);
                if (kind == InteractableKind.WarpPanel || WarpPanels.IsColoured(kind)) return true;
            }
            return false;
        }

        /// <summary>
        /// Computes the islands from every static point of interest: gimmicks
        /// (panels, switches…), object-type NPCs (signs, switches) and their
        /// placement entries (pressed switches), chests, the given exits and
        /// save points. The mod's own NPC carving is switched off meanwhile, so
        /// it cannot split an island. About 40 ms, logged.
        /// </summary>
        private IslandMap ComputeIslands(FieldManager fm, FieldmapID mapID, List<FieldMapjumpCollision> exits)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            _islandExitCount = exits.Count;
            var points = GatherIslandPoints(fm, mapID, exits);
            _islandExitZones = ExitZones(exits);
            bool wasSuppressed = _carverPool.Suppressed;
            _carverPool.Suppress(true);
            try
            {
                var map = IslandMap.Compute(points, SnapToNavMesh, IslandsConnected);
                DebugLogger.LogState(
                    $"NAV:ISLAND {mapID}: {map.Count} islands from {points.Count} points, {exits.Count} exits " +
                    $"({map.Skipped} off the NavMesh, left out) in {sw.ElapsedMilliseconds} ms.");
                return map;
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:ISLAND compute failed for {mapID}: {ex.Message}");
                return null;
            }
            finally
            {
                _carverPool.Suppress(wasSuppressed);
            }
        }

        /// <summary>
        /// Every static point of interest as (where its row stands, where its
        /// island is judged, whether it is an exit). Exits are judged at their
        /// arrival spot (see <see cref="ExitAnchor"/>); an exit without one is
        /// left out rather than risk joining the islands on both sides of its
        /// doorway.
        /// </summary>
        private List<(Vector3 Lookup, Vector3 Place, bool IsExit)> GatherIslandPoints(
            FieldManager fm, FieldmapID mapID, List<FieldMapjumpCollision> exits)
        {
            var points = new List<(Vector3, Vector3, bool)>();
            void Add(Vector3 p) => points.Add((p, p, false));
            try
            {
                var gimmicks = fm.FieldGimmickManager?.FieldGimmickList;
                for (int i = 0; gimmicks != null && i < gimmicks.Count; i++)
                    if (gimmicks[i] != null && InteractableRegistry.Classify(gimmicks[i], out _) != InteractableKind.None)
                        Add(gimmicks[i].transform.position);

                foreach (var npc in UnityEngine.Object.FindObjectsOfType<FieldNpcCharacter>())
                    if (npc != null && IsInteractableNpcType(npc.npcType)) Add(npc.transform.position);

                var npcParams = TryGetNpcParams(mapID);
                for (int i = 0; npcParams != null && i < npcParams.Count; i++)
                    if (npcParams[i] != null && IsInteractableNpcType(npcParams[i].NpcType)) Add(npcParams[i].Position);

                foreach (var chest in UnityEngine.Object.FindObjectsOfType<FieldTreasureBox>())
                    if (chest != null) Add(chest.transform.position);

                foreach (var exit in exits)
                {
                    Vector3 pos = exit.transform.position;
                    Vector3? anchor = ExitAnchor(mapID, exit.fieldmapID, pos);
                    if (anchor.HasValue) points.Add((pos, anchor.Value, true));
                }

                var saves = fm.FieldSavePointList;
                for (int i = 0; saves != null && i < saves.Count; i++)
                    if (saves[i] != null) Add(saves[i].transform.position);
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:ISLAND point gathering failed: {ex.Message}");
            }
            return points;
        }

        /// <summary>
        /// The walkable spot on this map's side of an exit, already on the
        /// NavMesh: where the far map's door back to this map puts the player
        /// (<see cref="ArrivalSpot"/>). An exit trigger itself stands IN the
        /// doorway, and judging it there joined the islands on both sides of the
        /// labyrinth's middle door (log 2026-12-01: the middle sign and Switch 6
        /// behind the door shared an island while the arrival spot had its own).
        /// The table's arrival spot is tried as it is, then at the door's own
        /// height (the table's height has not been seen in a log yet). Null
        /// (logged) when the table has no such door or neither spot is near the
        /// NavMesh; the exit is then left out of the islands.
        /// </summary>
        private static Vector3? ExitAnchor(FieldmapID mapID, FieldmapID destination, Vector3 exitPos)
        {
            string where = $"NAV:ISLAND exit to {destination} at ({exitPos.x:F1},{exitPos.z:F1})";
            Vector3? arrival = ArrivalSpot(mapID, destination, exitPos);
            if (!arrival.HasValue)
            {
                DebugLogger.LogState($"{where}: no arrival spot in the exit table — left out.");
                return null;
            }

            Vector3 a = arrival.Value;
            Vector3? onMesh = SnapToNavMesh(a) ?? SnapToNavMesh(new Vector3(a.x, exitPos.y, a.z));
            DebugLogger.LogState($"{where}: arrival ({a.x:F1},{a.y:F1},{a.z:F1}) → " + (onMesh.HasValue
                ? $"NavMesh ({onMesh.Value.x:F1},{onMesh.Value.y:F1},{onMesh.Value.z:F1})."
                : "off the NavMesh at both heights — left out."));
            return onMesh;
        }

        /// <summary>
        /// Where the far map's door back to this map puts the player: its
        /// <c>ToPosition</c> nearest the exit, within 10 m, from the static exit
        /// table. Null when the table has no such door.
        /// </summary>
        private static Vector3? ArrivalSpot(FieldmapID mapID, FieldmapID destination, Vector3 exitPos)
        {
            try
            {
                var layouts = ParameterManager.Instance?.GetMapjumpLayoutParameter(destination);
                Vector3? best = null;
                float bestDistance = 10f;
                for (int i = 0; layouts != null && i < layouts.Count; i++)
                {
                    var l = layouts[i];
                    if (l == null || l.ToFieldmapID != mapID) continue;
                    float d = FlatDistance(l.ToPosition, exitPos);
                    if (d >= bestDistance) continue;
                    bestDistance = d;
                    best = l.ToPosition;
                }
                return best;
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:ISLAND exit table read failed: {ex.Message}");
                return null;
            }
        }

        /// <summary>The given exits' trigger boxes, grown by the same margin the auto-walk exit barrier uses.</summary>
        private static List<Bounds> ExitZones(List<FieldMapjumpCollision> exits)
        {
            var zones = new List<Bounds>();
            try
            {
                foreach (var exit in exits)
                {
                    var col = exit.GetComponent<Collider>();
                    if (col == null) continue;
                    var b = col.bounds;
                    b.Expand(MapExitBarrierMargin * 2f);
                    zones.Add(b);
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:ISLAND exit zones failed: {ex.Message}");
            }
            return zones;
        }

        /// <summary>The nearest NavMesh point within <see cref="IslandSnapRadius"/>; null when there is none.</summary>
        private static Vector3? SnapToNavMesh(Vector3 position) =>
            NavMesh.SamplePosition(position, out NavMeshHit hit, IslandSnapRadius, NavMesh.AllAreas)
                ? hit.position
                : (Vector3?)null;

        /// <summary>
        /// Two NavMesh points share an island when a complete path joins them
        /// without passing through a map exit (the labyrinth's NavMesh runs
        /// through its middle doorway into the area behind it, log 2026-12-01).
        /// No exit box is exempt: points of interest never stand in one (exits
        /// are judged at their arrival spot).
        /// </summary>
        private bool IslandsConnected(Vector3 a, Vector3 b) => PathStaysOnIsland(a, b, exemptEnd: false);

        /// <summary>
        /// The same test for the player (<paramref name="b"/>), who may stand in
        /// a doorway right after arriving: the exit box around them is exempt.
        /// </summary>
        private bool PlayerConnected(Vector3 a, Vector3 b) => PathStaysOnIsland(a, b, exemptEnd: true);

        private bool PathStaysOnIsland(Vector3 a, Vector3 b, bool exemptEnd)
        {
            if (!NavMesh.CalculatePath(a, b, NavMesh.AllAreas, _islandPath)) return false;
            if (_islandPath.status != NavMeshPathStatus.PathComplete) return false;

            var corners = CopyCorners(_islandPath);
            foreach (var zone in _islandExitZones)
            {
                if (exemptEnd && zone.Contains(b)) continue;
                for (int i = 0; i + 1 < corners.Length; i++)
                {
                    float length = Vector3.Distance(corners[i], corners[i + 1]);
                    int steps = Mathf.Max(1, Mathf.CeilToInt(length / 0.75f));
                    for (int s = 0; s <= steps; s++)
                        if (zone.Contains(Vector3.Lerp(corners[i], corners[i + 1], (float)s / steps))) return false;
                }
            }
            return true;
        }

        /// <summary>The player's island now (last known island tried first); 0 when unknown or not a warp maze.</summary>
        private int PlayerIslandAt(Vector3 playerPos)
        {
            if (_islands == null) return 0;
            try
            {
                return _islands.IslandOf(playerPos, SnapToNavMesh, PlayerConnected, _playerIsland);
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:ISLAND player placement failed: {ex.Message}");
                return 0;
            }
        }

        /// <summary>
        /// For <see cref="SortAndFilterUnreachable"/>: in a warp maze, labels an
        /// item whose island is known "…, this island" or "…, island N" (a warp
        /// panel then adds where it leads), keeps the same label without the
        /// island in <see cref="NavItem.RouteLabel"/>, marks the item
        /// unreachable when it is not on the player's island, and returns true
        /// so it skips the path test and is always kept. False = not handled.
        /// </summary>
        private bool TryApplyIsland(ref NavItem item)
        {
            if (!HasIslands) return false;
            int island = _islands.IslandAt(item.Position);
            if (island == 0) return false;

            bool mine = island == _playerIsland;
            string name = item.Label;
            string onIsland = mine
                ? Loc.Get("nav_island_this", name)
                : Loc.Get("nav_island_n", name, island);
            if (item.WarpDestination.HasValue)
            {
                name     = WarpLeadsLabel(name, item.Position, item.WarpDestination.Value);
                onIsland = WarpLeadsLabel(onIsland, item.Position, item.WarpDestination.Value);
            }
            item.Island      = island;
            item.Unreachable = !mine;
            item.Label       = onIsland;
            item.RouteLabel  = name;
            return true;
        }

        /// <summary>True on a warp maze whose islands are known (field maps only).</summary>
        private bool HasIslands => _islands != null && _islands.Count >= 2 && !_isWorldmap;

        /// <summary>
        /// Adds where a warp panel leads: "…, leads East to island 5", "…, leads
        /// West to this island" when it lands on the player's island, "…,
        /// shortcut North" when it lands on its own island (a few maze pairs are
        /// also joined on foot, the long way round: 92 m for an 8 m hop, walked
        /// trail 2026-12-02; "island 6, leads North to island 6" sounded like a
        /// bug, user request), or just "…, leads East" when the landing island
        /// is unknown. The direction is from the panel to its landing spot, in
        /// the field's camera-relative compass (North = stick up), like every
        /// spoken direction. Fair to say: a sighted player sees the partner
        /// panel across the gap (screenshot 2026-12-01). The label is returned
        /// unchanged outside a warp maze.
        /// </summary>
        private string WarpLeadsLabel(string label, Vector3 panelPos, Vector3 destination)
        {
            if (!HasIslands) return label;
            string direction = GetCompassDirection(panelPos, destination);
            int landing = _islands.IslandAt(destination);
            if (landing == 0) return Loc.Get("nav_warp_leads", label, direction);
            if (landing == _islands.IslandAt(panelPos)) return Loc.Get("nav_warp_shortcut", label, direction);
            return landing == _playerIsland
                ? Loc.Get("nav_warp_leads_this", label, direction)
                : Loc.Get("nav_warp_leads_island", label, direction, landing);
        }

        /// <summary>
        /// Auto-walk and spoken directions: refuses a target on another island
        /// than the player's, saying so ("Cannot walk there: Red panel, island 7,
        /// leads East to island 6. You are on island 2."). Returns true when refused.
        /// </summary>
        private bool RefuseOtherIsland(NavItem item, Vector3 playerPos)
        {
            if (_islands == null || item.Island == 0 || _isWorldmap) return false;
            _playerIsland = PlayerIslandAt(playerPos);
            if (_playerIsland == 0 || _playerIsland == item.Island) return false;

            ScreenReader.Say(Loc.Get("nav_island_refuse", item.Label, _playerIsland));
            DebugLogger.LogState(
                $"NAV:ISLAND refused '{item.Label}': target island {item.Island}, player island {_playerIsland}.");
            return true;
        }

        /// <summary>"Island 7." for the player's island after a warp; null when not a warp maze or unknown.</summary>
        private string IslandLandingLine(Vector3 playerPos)
        {
            if (_islands == null) return null;
            _playerIsland = PlayerIslandAt(playerPos);
            return _playerIsland > 0 ? Loc.Get("nav_island_landed", _playerIsland) : null;
        }

        #endregion
    }
}

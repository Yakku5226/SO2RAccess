using Il2CppGame;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace SO2RAccess
{
    public partial class NavigationHandler
    {
        #region Warp panel colour watch

        /// <summary>Seconds between reads of the last-used panel colour (one native call each).</summary>
        private const float WarpPanelPollSeconds = 0.25f;

        /// <summary>True when the last field list build found red or yellow warp panels.</summary>
        private bool _mapHasColouredPanels;

        /// <summary>Map the watch below was primed on; a list built for another map primes it again silently.</summary>
        private FieldmapID _warpWatchMap = FieldmapID.INVALID;

        /// <summary>Last-used panel colour seen by the previous poll.</summary>
        private InteractableKind _warpWatchLastUsed = InteractableKind.None;

        private float _warpWatchNextPoll;

        /// <summary>
        /// Every frame from <see cref="Update"/>: on a map with coloured warp
        /// panels, notices a warp by the game's last-used colour changing
        /// (every warp writes it, see <see cref="WarpPanels"/>) and says at once
        /// where the player landed, then which colour is now switched on
        /// ("Island 7. Yellow panels active."). The game writes the colour after
        /// moving the player (log 2026-12-01: at that moment the player already
        /// stood at the destination), so no wait is needed — waiting for a jump
        /// delayed every announcement by 3 s. A walk or directions still running
        /// were cut short by an unplanned warp and are stopped, said last. The
        /// list is marked stale, so the island, "inactive" marks and beacons
        /// follow at once. Entering the map is said by <see cref="UpdateMazeEntry"/>,
        /// which primes this watch; a battle keeps the map and the colour, so
        /// coming back from one says nothing.
        /// </summary>
        private void UpdateWarpPanelWatch()
        {
            if (!_mapHasColouredPanels || _isWorldmap) return;
            if (Time.time < _warpWatchNextPoll) return;
            _warpWatchNextPoll = Time.time + WarpPanelPollSeconds;

            var lastUsed = WarpPanels.LastUsedKind();
            if (_warpWatchMap != _listBuiltMapID)
            {
                PrimeWarpWatch(lastUsed);
                return;
            }
            if (lastUsed == _warpWatchLastUsed) return;
            _warpWatchLastUsed = lastUsed;
            MarkListStale();

            var parts = IslandAndColourParts(WarpPanels.ActiveKind(), out Vector3 now);
            if (_isAutoWalking)
            {
                CancelAutoWalk();
                parts.Add(Loc.Get("nav_warp_walk_stopped"));
            }
            if (_guideActive)
            {
                StopGuidance("warped");
                parts.Add(Loc.Get("nav_warp_guide_stopped"));
            }

            DebugLogger.LogState(
                $"NAV:WARP last-used colour now {lastUsed} (raw {WarpPanels.DescribeLastUsed()}); " +
                $"player at ({now.x:F1},{now.z:F1}) island={_playerIsland}; list marked stale.");
            if (parts.Count > 0) ScreenReader.Say(string.Join(" ", parts), interrupt: false);
        }

        /// <summary>Starts watching for warps on the current list's map, from the colour used last.</summary>
        private void PrimeWarpWatch(InteractableKind lastUsed)
        {
            _warpWatchMap      = _listBuiltMapID;
            _warpWatchLastUsed = lastUsed;
            DebugLogger.LogState($"NAV:WARP watch primed on {_listBuiltMapID}: last used {lastUsed}.");
        }

        /// <summary>
        /// "Island 7." and "Yellow panels active." for where the player stands
        /// now (the line said after a warp and on entering a maze); a part is
        /// left out when unknown. <paramref name="now"/> is the player's
        /// position, for the log.
        /// </summary>
        private List<string> IslandAndColourParts(InteractableKind active, out Vector3 now)
        {
            var parts = new List<string>();
            if (TryGetPlayerPosition(out now))
            {
                string island = IslandLandingLine(now);
                if (island != null) parts.Add(island);
            }
            string colour = WarpPanels.ActiveAnnouncement(active);
            if (colour != null) parts.Add(colour);
            return parts;
        }

        #endregion

        #region Maze entry

        /// <summary>Map whose entry line is still owed (INVALID = none): set on every map change, cleared after one try.</summary>
        private FieldmapID _mazeEntryMap = FieldmapID.INVALID;

        /// <summary>True once the field was busy (loading) after the map change: the new scene is in place when it is free again.</summary>
        private bool _mazeEntrySawBusy;

        /// <summary>When the map ID changed (Time.time).</summary>
        private float _mazeEntryChangedAt;

        /// <summary>
        /// Fallback wait (s) when no busy spell follows the map change. The map
        /// ID changes BEFORE the old scene is gone (log 2026-12-01: map change at
        /// 21.94, new scene loaded 22.41, field free 22.91), so a scan at once
        /// could read the old map's objects.
        /// </summary>
        private const float MazeEntrySettleSeconds = 2f;

        /// <summary>
        /// From the map-change check: the warp watch belongs to the old map, so
        /// it stops until the new map's list says it has coloured panels (it
        /// used to keep polling on the next map with the old islands), and the
        /// new map owes its entry line. Battles keep the map ID and never get here.
        /// </summary>
        private void ResetWarpMazeForMap(FieldmapID map)
        {
            _mapHasColouredPanels = false;
            _warpWatchMap         = FieldmapID.INVALID;
            _mazeEntryMap         = map;
            _mazeEntrySawBusy     = false;
            _mazeEntryChangedAt   = Time.time;
        }

        /// <summary>
        /// Every frame from <see cref="Update"/>: the first time the field is
        /// free after the loading pause that follows entering a map with red and
        /// yellow warp panels (through a door or by loading a save), says where
        /// the player starts, the same
        /// line as after a warp: "Island 16. Red panels active." (user request
        /// 2026-12-02: a sighted player sees the lit panels; a blind one could
        /// piece it together from the list and the sign at the door, but not
        /// everyone would think to). Queued behind the map name. The list is
        /// built here when no beacon has built it yet (all cues off). Any other
        /// map only clears the debt, at the cost of one gimmick scan.
        /// </summary>
        private void UpdateMazeEntry()
        {
            if (_mazeEntryMap == FieldmapID.INVALID) return;
            if (!FieldState.IsFieldFree())
            {
                _mazeEntrySawBusy = true;
                return;
            }
            if (!_mazeEntrySawBusy && Time.time - _mazeEntryChangedAt < MazeEntrySettleSeconds) return;
            if (!MapSettled) return;   // the exits (and so their islands) exist only then
            FieldmapID map = _mazeEntryMap;
            _mazeEntryMap = FieldmapID.INVALID;   // one try per entry

            var fm = FieldManager.Instance;
            if (fm == null || fm.currentFieldmapID != map || fm.IsWorldmap() || !IsWarpMaze(fm)) return;
            if (!EnsureListReady(allowRefresh: false, fromUser: false))
            {
                DebugLogger.LogState($"NAV:WARP entry {map}: list build failed, nothing said.");
                return;
            }
            if (!_mapHasColouredPanels) return;

            var lastUsed = WarpPanels.LastUsedKind();
            PrimeWarpWatch(lastUsed);

            // The panels themselves are the truth once the map has settled; the
            // last-used colour is the fallback (it is all the watch can use the
            // instant a warp lands).
            var fromPanels = SwitchedOnPanelColour();
            var active = fromPanels != InteractableKind.None ? fromPanels : WarpPanels.ActiveKind();
            var parts = IslandAndColourParts(active, out Vector3 now);

            DebugLogger.LogState(
                $"NAV:WARP entry {map}: player at ({now.x:F1},{now.z:F1}) island={_playerIsland}; " +
                $"switched-on panels {fromPanels}, last used {lastUsed} (raw {WarpPanels.DescribeLastUsed()}).");
            if (parts.Count > 0) ScreenReader.Say(string.Join(" ", parts), interrupt: false);
        }

        /// <summary>
        /// The colour of the switched-on panels, read from the panels
        /// themselves; None when no coloured panel is on, or both colours are
        /// (not seen in the game, so not guessed at).
        /// </summary>
        private static InteractableKind SwitchedOnPanelColour()
        {
            var found = InteractableKind.None;
            try
            {
                var list = FieldManager.Instance?.FieldGimmickManager?.FieldGimmickList;
                for (int i = 0; list != null && i < list.Count; i++)
                {
                    var gimmick = list[i];
                    if (gimmick == null) continue;
                    var kind = InteractableRegistry.Classify(gimmick, out _);
                    if (!WarpPanels.IsColoured(kind)) continue;
                    if (!gimmick.gameObject.activeInHierarchy || WarpPanels.IsSwitchedOff(gimmick)) continue;
                    if (found == InteractableKind.None) found = kind;
                    else if (found != kind) return InteractableKind.None;
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:WARP switched-on colour read failed: {ex.Message}");
                return InteractableKind.None;
            }
            return found;
        }

        #endregion

        #region Switched-on panels in the way

        /// <summary>
        /// Body margin (m) added around a panel trigger: the player's capsule is
        /// 1 m wide (collider 1.0 × 1.7 × 1.0, log 2026-12-01), so it touches the
        /// trigger half a metre before its centre crosses the edge.
        /// </summary>
        private const float PanelBodyMargin = 0.5f;

        /// <summary>Panel trigger size (m) when the collider cannot be read (measured 3.5 × 3.5).</summary>
        private static readonly Vector3 PanelTriggerFallback = new Vector3(3.5f, 1f, 3.5f);

        /// <summary>Route sampling step (m) for the panel test.</summary>
        private const float PanelRouteStep = 0.25f;

        /// <summary>
        /// Auto-walk and spoken directions, after the route is computed: when
        /// it runs over a switched-on warp panel other than the destination,
        /// refuses and names that panel ("Cannot walk to Switch 6. Active panel
        /// in the way: Yellow panel, leads East to island 12." — both without
        /// "this island", the route never leaves it). The labyrinth corridors are
        /// 4 m wide and a panel trigger is 3.5 m, so there is no way past one —
        /// stepping on it is the only way on, and that is the player's choice,
        /// not a side effect of a walk (user report 2026-12-01: a walk to a
        /// panel 40 m away fired a red panel a few steps in). Switched-off
        /// panels are safe to cross and do not count. Returns true when refused.
        /// </summary>
        private bool RefuseRouteOverActivePanel(NavItem item, Vector3 target)
        {
            if (!_mapHasColouredPanels || _isWorldmap || _pathCorners == null || _pathCorners.Length < 2)
                return false;
            if (!TryFindActivePanelOnRoute(_pathCorners, target, out var found))
                return false;

            Vector3 panelPos = found.Position;
            string panel = PanelName(found.Kind, panelPos, found.Destination);
            string targetName = item.RouteLabel ?? item.Label;
            ScreenReader.Say(Loc.Get("nav_route_panel_in_way", targetName, panel));
            DebugLogger.LogState(
                $"NAV:WARP refused '{targetName}': route crosses active {panel} at ({panelPos.x:F1},{panelPos.z:F1}).");
            return true;
        }

        /// <summary>
        /// The first switched-on warp panel along the route (its trigger grown
        /// by the body margin), skipping the destination and a panel the route
        /// starts on. False when the route crosses none.
        /// </summary>
        private static bool TryFindActivePanelOnRoute(Vector3[] corners, Vector3 target, out PanelZone found)
        {
            found = default;
            var zones = ActivePanelZones(corners[0], target);
            if (zones.Count == 0) return false;

            for (int i = 0; i + 1 < corners.Length; i++)
            {
                float length = Vector3.Distance(corners[i], corners[i + 1]);
                int steps = Mathf.Max(1, Mathf.CeilToInt(length / PanelRouteStep));
                for (int s = 0; s <= steps; s++)
                {
                    Vector3 p = Vector3.Lerp(corners[i], corners[i + 1], (float)s / steps);
                    foreach (var zone in zones)
                    {
                        if (!zone.Bounds.Contains(new Vector3(p.x, zone.Bounds.center.y, p.z))) continue;
                        found = zone;
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>A switched-on panel's trigger box (grown by the body margin), position, kind and landing spot.</summary>
        private struct PanelZone
        {
            public Bounds           Bounds;
            public Vector3          Position;
            public InteractableKind Kind;
            public Vector3?         Destination;
        }

        /// <summary>Trigger boxes of the switched-on panels, minus the destination and any the route starts on.</summary>
        private static List<PanelZone> ActivePanelZones(Vector3 start, Vector3 target)
        {
            var zones = new List<PanelZone>();
            try
            {
                var list = FieldManager.Instance?.FieldGimmickManager?.FieldGimmickList;
                for (int i = 0; list != null && i < list.Count; i++)
                {
                    var gimmick = list[i];
                    if (gimmick == null) continue;
                    var kind = InteractableRegistry.Classify(gimmick, out _);
                    if (kind != InteractableKind.WarpPanel && !WarpPanels.IsColoured(kind)) continue;
                    if (!gimmick.gameObject.activeInHierarchy || WarpPanels.IsSwitchedOff(gimmick)) continue;

                    Vector3 pos = gimmick.transform.position;
                    if (FlatDistance(pos, target) < 1f) continue;   // the destination itself

                    var col = gimmick.GetComponent<Collider>();
                    var bounds = col != null ? col.bounds : new Bounds(pos, PanelTriggerFallback);
                    bounds.Expand(new Vector3(PanelBodyMargin * 2f, 0f, PanelBodyMargin * 2f));
                    if (bounds.Contains(new Vector3(start.x, bounds.center.y, start.z))) continue;
                    zones.Add(new PanelZone
                    {
                        Bounds = bounds, Position = pos, Kind = kind,
                        Destination = WarpPanels.DestinationOf(gimmick),
                    });
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:WARP panel zones failed: {ex.Message}");
            }
            return zones;
        }

        /// <summary>
        /// The panel as the list names it, without its island (it is on the
        /// route, so on the player's island): "Yellow panel, leads East to
        /// island 12"; an uncoloured panel keeps its stable number ("Warp
        /// panel 3"), from the same per-map sequence the list uses.
        /// </summary>
        private string PanelName(InteractableKind kind, Vector3 position, Vector3? destination)
        {
            var info = InteractableRegistry.Info(kind);
            string name;
            if (info == null)
                name = Loc.Get("nav_warp_panel");
            else if (info.Numbered)
                name = Loc.Get(info.NumberedLabelKey,
                    GetStableNumber(info.NumberGroup, new NavItem { Position = position }));
            else
                name = Loc.Get(info.LabelKey);
            return destination.HasValue ? WarpLeadsLabel(name, position, destination.Value) : name;
        }

        #endregion
    }
}

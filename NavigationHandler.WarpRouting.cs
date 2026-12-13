using Il2CppGame;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

namespace SO2RAccess
{
    public partial class NavigationHandler
    {
        #region Warp routing — active warp panels are walls

        // Field of Wisdom (MF_0036_02A), 2026-09-28: a warp panel fills a whole
        // corridor tile and fires the moment the player steps on it (logged
        // triggers up to 2.2 m from the centre). Routes that crossed an ACTIVE
        // panel warped the player away mid-walk (6 walks in one session). So on a
        // two-colour warp map every active panel is a wall for route planning:
        //   - mod-owned NavMeshObstacle boxes carve the active panels out of the
        //     NavMesh (NavMesh routes go round them, or honestly fail),
        //   - every finished route is checked against the panels (catches a route
        //     computed before a new carve took effect),
        //   - recorded breadcrumb routes are not used there (a trail walked over a
        //     then-inactive panel would lead straight across it later),
        //   - a panel the player CHOSE is the exception: the route goes to its
        //     edge, then onto it.
        // Inactive panels do nothing when stepped on and stay walkable.

        /// <summary>At most this many active panels are carved (Field of Wisdom: 41).</summary>
        private const int WarpCarverCap = 48;

        /// <summary>Half the panel tile's width when its collider cannot be read (4 m tiles).</summary>
        private const float DefaultWarpHalfSize = 2f;

        /// <summary>How far outside the panel's edge the approach point to a chosen panel lies.</summary>
        private const float WarpApproachMargin = 0.8f;

        /// <summary>Spacing of the points tested along a route for panel crossings.</summary>
        private const float WarpCrossingStep = 0.4f;

        private NavMeshCarverPool _warpCarvers;
        private readonly List<Vector3> _activeWarpPanels = new List<Vector3>();
        private float _warpHalfSize = DefaultWarpHalfSize;
        private bool _warpHalfSizeRead;
        private FieldmapID _warpStateMap = FieldmapID.INVALID;

        /// <summary>True on a map whose warp panels come in two colours that take turns.</summary>
        private bool _warpTwoColour;

        /// <summary>The colour the next warp can use on a two-colour map; null otherwise.</summary>
        private FieldGimmick09PanelColor? _activeWarpColour;

        /// <summary>
        /// Re-reads the warp panels of the current map: whether they use two
        /// colours, which colour is active, and parks the carvers on the active
        /// panels. Called at every list build and after every warp. On any other
        /// map (or the world map) the carvers are removed.
        /// </summary>
        private void RefreshWarpState(FieldManager fm)
        {
            var previous = new List<Vector3>(_activeWarpPanels);
            _activeWarpPanels.Clear();
            _warpTwoColour = false;
            _activeWarpColour = null;

            FieldmapID map = FieldmapID.INVALID;
            try
            {
                map = fm.currentFieldmapID;
                if (map != _warpStateMap) _warpHalfSizeRead = false;
                _warpStateMap = map;

                var panels = new List<FieldGimmick09>();
                var list = fm.IsWorldmap() ? null : fm.FieldGimmickManager?.FieldGimmickList;
                if (list != null)
                    for (int i = 0; i < list.Count; i++)
                    {
                        var panel = list[i]?.TryCast<FieldGimmick09>();
                        if (panel != null && panel.gameObject.activeInHierarchy) panels.Add(panel);
                    }

                bool yellow = panels.Exists(p => p.PanelColor == FieldGimmick09PanelColor.Color_01);
                bool red    = panels.Exists(p => p.PanelColor == FieldGimmick09PanelColor.Color_02);
                _warpTwoColour = yellow && red;
                if (_warpTwoColour)
                {
                    _activeWarpColour = ActiveWarpColour();
                    if (!_warpHalfSizeRead) ReadWarpHalfSize(panels[0]);
                    EnsureWarpIslands(map, panels);   // before the carving below
                    if (_activeWarpColour.HasValue)
                        foreach (var panel in panels)
                            if (panel.PanelColor == _activeWarpColour.Value)
                                _activeWarpPanels.Add(panel.transform.position);
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:WARP state read failed: {ex.Message}");
            }

            if (SamePositions(previous, _activeWarpPanels)) return;
            if (_activeWarpPanels.Count > 0 && _warpCarvers == null)
                _warpCarvers = new NavMeshCarverPool(WarpCarverCap)
                {
                    CarveOnlyStationary = false,
                    BoxSize = new Vector3(_warpHalfSize * 2f, 2f, _warpHalfSize * 2f),
                };
            _warpCarvers?.SetPositions(_activeWarpPanels);
            DebugLogger.LogState(
                $"NAV:WARP carving {_activeWarpPanels.Count} active panels on {map} " +
                $"(two colours={_warpTwoColour}, active={_activeWarpColour?.ToString() ?? "none"}, " +
                $"half size {_warpHalfSize:F1} m).");
        }

        /// <summary>
        /// Reads the panel tile's half width from its collider, once per map;
        /// keeps <see cref="DefaultWarpHalfSize"/> when there is none.
        /// </summary>
        private void ReadWarpHalfSize(FieldGimmick09 panel)
        {
            _warpHalfSizeRead = true;
            try
            {
                var collider = panel.GetComponentInChildren<Collider>(true);
                if (collider == null)
                {
                    DebugLogger.LogState($"NAV:WARP panel has no collider, half size stays {_warpHalfSize:F1} m.");
                    return;
                }
                Vector3 ext = collider.bounds.extents;
                float half = Mathf.Max(ext.x, ext.z);
                DebugLogger.LogState($"NAV:WARP panel collider {collider.GetIl2CppType().Name} extents=({ext.x:F2},{ext.y:F2},{ext.z:F2}).");
                if (half >= 0.5f && half <= 4f) _warpHalfSize = half;
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:WARP collider read failed: {ex.Message}");
            }
        }

        private static bool SamePositions(List<Vector3> a, List<Vector3> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if ((a[i] - b[i]).sqrMagnitude > 0.01f) return false;
            return true;
        }

        /// <summary>True when <paramref name="p"/> stands on the tile of the active panel at <paramref name="centre"/>.</summary>
        private bool OnWarpTile(Vector3 p, Vector3 centre) =>
            Mathf.Abs(p.x - centre.x) <= _warpHalfSize && Mathf.Abs(p.z - centre.z) <= _warpHalfSize;

        /// <summary>The active panel whose tile holds <paramref name="p"/>, if any.</summary>
        private bool ActiveWarpPanelAt(Vector3 p, out Vector3 centre)
        {
            foreach (var panel in _activeWarpPanels)
                if (OnWarpTile(p, panel)) { centre = panel; return true; }
            centre = default;
            return false;
        }

        /// <summary>
        /// True when the route steps onto an active panel other than the one it
        /// is heading for (the panel holding <paramref name="target"/>).
        /// </summary>
        private bool PathCrossesActiveWarp(Vector3[] corners, Vector3 target, out Vector3 panel)
        {
            panel = default;
            if (_activeWarpPanels.Count == 0 || corners == null) return false;
            bool exempt = ActiveWarpPanelAt(target, out Vector3 targetPanel);
            for (int i = 1; i < corners.Length; i++)
            {
                Vector3 a = corners[i - 1], b = corners[i];
                int steps = Mathf.Max(1, Mathf.CeilToInt(HorizontalDistance(a, b) / WarpCrossingStep));
                for (int s = 0; s <= steps; s++)
                {
                    Vector3 p = Vector3.Lerp(a, b, s / (float)steps);
                    if (!ActiveWarpPanelAt(p, out Vector3 hit)) continue;
                    if (exempt && (hit - targetPanel).sqrMagnitude < 0.01f) continue;
                    panel = hit;
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// The walkable point just outside a chosen active panel from which the
        /// player can step onto it: the sides of the tile, nearest to the
        /// player first, the first one a complete NavMesh path reaches. False
        /// when no side is reachable (the returned point is then the nearest
        /// side, for an honest "cannot reach").
        /// </summary>
        private bool WarpApproachPoint(Vector3 playerPos, Vector3 centre, out Vector3 approach)
        {
            float off = _warpHalfSize + WarpApproachMargin;
            var sides = new List<Vector3>
            {
                centre + new Vector3(off, 0f, 0f), centre + new Vector3(-off, 0f, 0f),
                centre + new Vector3(0f, 0f, off), centre + new Vector3(0f, 0f, -off),
            };
            sides.Sort((a, b) => HorizontalDistance(a, playerPos).CompareTo(HorizontalDistance(b, playerPos)));
            approach = sides[0];

            var scratch = new NavMeshPath();
            foreach (var side in sides)
            {
                if (!NavMesh.SamplePosition(side, out NavMeshHit hit, 1.0f, NavMesh.AllAreas)) continue;
                if (ActiveWarpPanelAt(hit.position, out _)) continue;
                if (TryFindCompletePath(playerPos, hit.position, scratch)
                    && !PathCrossesActiveWarp(CopyCorners(scratch), hit.position, out _))
                {
                    approach = hit.position;
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Route to a chosen active panel: to its reachable edge, then one
        /// straight step onto the centre (the only crossing allowed). Leaves the
        /// route in <see cref="_pathCorners"/> like <see cref="CalculateAndStorePathCore"/>.
        /// </summary>
        private bool RouteOntoWarpPanel(Vector3 playerPos, Vector3 centre, bool allowPartial)
        {
            WarpApproachPoint(playerPos, centre, out Vector3 approach);
            if (!CalculateAndStorePathCore(playerPos, approach, allowPartial)) return false;

            var corners = new Vector3[_pathCorners.Length + 1];
            Array.Copy(_pathCorners, corners, _pathCorners.Length);
            corners[corners.Length - 1] = centre;
            _pathCorners = corners;
            _pathTargetAtCalc = centre;
            DebugLogger.LogState(
                $"NAV:WARP route onto the panel at ({centre.x:F1},{centre.z:F1}) via its edge ({approach.x:F1},{approach.z:F1}).");
            return true;
        }

        /// <summary>
        /// Reachability on a two-colour warp map: a complete NavMesh route that
        /// steps on no other active panel; a chosen active panel counts when one
        /// of its edges is reachable that way.
        /// </summary>
        private bool IsReachableAroundWarps(Vector3 playerPos, Vector3 targetPos)
        {
            if (ActiveWarpPanelAt(targetPos, out Vector3 centre))
                return WarpApproachPoint(playerPos, centre, out _);
            return TryFindCompletePath(playerPos, targetPos, _navPath)
                && !PathCrossesActiveWarp(CopyCorners(_navPath), targetPos, out _);
        }

        #endregion
    }
}

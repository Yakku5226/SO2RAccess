using System;
using UnityEngine;
using UnityEngine.AI;
using static SO2RAccess.FlatGeometry;

namespace SO2RAccess
{
    /// <summary>
    /// Finds the way on field maps: over the NavMesh, over recorded breadcrumbs or over the scanned floor,
    /// around chests and never through a map exit by accident. Walking the route is not its work.
    /// </summary>
    internal sealed partial class FieldRoutePlanner
    {
        private readonly NavigationContext _ctx;

        /// <summary>Works on the shared navigation state in <paramref name="ctx"/>.</summary>
        public FieldRoutePlanner(NavigationContext ctx) => _ctx = ctx;

        /// <summary>
        /// Set when a walk got stuck on a NavMesh path: from then on this walk
        /// computes its route from the recorded breadcrumbs first and falls back
        /// to the NavMesh only when the breadcrumbs have no route. Event copies
        /// of a map (MF_0019_30C, Bowman's house) ship a NavMesh that does not
        /// match their walls, so "path found" walks into a counter there while
        /// the player's own recorded walk goes round it. Cleared on walk start,
        /// resume and cancel.
        /// </summary>
        internal bool PreferTraversalRoute;

        /// <summary>
        /// Max horizontal distance from a counter NPC at which the end of its
        /// partial path still counts as "in reach" (the game lets the player talk
        /// across the counter). Farther means the path ended somewhere else,
        /// e.g. on a disconnected island, and must not be announced as arrival.
        /// </summary>
        internal const float CounterReachRadius = 4.0f;

        /// <summary>Margin (m) added to map-exit collider bounds for the hard barrier.</summary>
        private const float MapExitBarrierMargin = 0.5f;

        /// <summary>
        /// Longest allowed gap between the player and the first breadcrumb, and
        /// between the last breadcrumb and the target, for a recorded route to
        /// count as proven. Breadcrumbs lie about 1.5 m apart, so anything longer
        /// is a stretch nobody walked.
        /// </summary>
        internal const float MaxProvenGap = 2.0f;

        /// <summary>
        /// True when recorded traversals can drive reachability/pathfinding for
        /// the current target (field/dungeon map with breadcrumb data).
        /// </summary>
        internal bool UseTraversal() =>
            !_ctx.IsWorldmap && _ctx.Traversal != null && _ctx.Traversal.HasData
            // A trail walked over a then-inactive warp panel would later lead
            // straight across it while it is active (WarpMaze.Routing.cs).
            && !_ctx.Warps.WarpTwoColour
            // Recorded trails cross flower bridges and once-open barriers; the
            // island routes replace them there (FlowerPuzzle.Routes.cs).
            && !_ctx.Flowers.HasFlowerPuzzle;

        internal bool IsReachable(Vector3 playerPos, Vector3 targetPos)
        {
            // World map: connected-region compare for the current travel
            // mode (replaces the old straight-line CalcHeight ocean check,
            // which false-hid chests behind lake fingers).
            if (_ctx.IsWorldmap)
                return _ctx.Worldmap.WorldmapModeRegionReachable(playerPos, targetPos);

            // Two-colour warp maps: active panels are walls (WarpMaze.Routing.cs).
            if (_ctx.Warps.WarpTwoColour)
                return _ctx.Warps.IsReachableAroundWarps(playerPos, targetPos);

            // Flower-bridge map: closed barriers are walls (FlowerPuzzle.Objects.cs).
            if (_ctx.Flowers.HasFlowerPuzzle)
                return _ctx.Flowers.IsReachableAroundBarriers(playerPos, targetPos);

            // Colour-locked doors are walls (DoorNetwork.Colour.cs).
            if (_ctx.Doors.HasColourDoors)
                return _ctx.Doors.IsReachableAroundColourDoors(playerPos, targetPos);

            // Reliable, in priority order: a complete NavMesh path (towns and
            // connected areas), then a recorded traversal route (dungeons the
            // player has actually walked).
            if (_ctx.Paths.HasCompleteNavMeshPath(playerPos, targetPos))
                return true;
            if (UseTraversal() && _ctx.Traversal.IsReachable(playerPos, targetPos))
                return true;
            return false;
        }

        /// <summary>
        /// Counter NPCs stand behind a counter, so their own position is off the
        /// NavMesh and a complete path is not expected. They count as reachable
        /// when the partial NavMesh path ends within <see cref="CounterReachRadius"/>
        /// of them (the auto-walk arrival uses the same radius). A partial path
        /// that ends far away means the NPC is on another island — e.g. the
        /// Field of Wisdom switches, only reachable through warp panels.
        /// </summary>
        internal bool IsCounterInReach(Vector3 playerPos, Vector3 npcPos, out float endGap)
        {
            endGap = -1f;
            if (_ctx.IsWorldmap || IsReachable(playerPos, npcPos)) return true;
            try
            {
                if (!_ctx.Paths.SampleNavMeshFloorAware(playerPos, out NavMeshHit playerHit)
                    || !_ctx.Paths.SampleNavMeshFloorAware(npcPos, out NavMeshHit npcHit))
                    return true; // cannot judge — keep the old behaviour
                var path = new NavMeshPath();
                NavMesh.CalculatePath(playerHit.position, npcHit.position,
                    NavMesh.AllAreas, path);
                if (path.status == NavMeshPathStatus.PathInvalid) return false;
                var corners = path.corners;
                if (corners.Length == 0) return false;
                Vector3 end = corners[corners.Length - 1];
                endGap = HorizontalDistance(end, npcPos);
                return endGap <= CounterReachRadius
                    && Mathf.Abs(end.y - npcPos.y) <= NavigationHandler.ArrivalVerticalTolerance;
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV: IsCounterInReach error: {ex.Message}");
                return true;
            }
        }

        /// <summary>
        /// The Loc key explaining why the last route calculation failed:
        /// it would leave the area, step on an active warp panel, needs a
        /// crossing over water (world map), or simply found no way.
        /// </summary>
        internal string PathFailKey(bool onWorldmap)
        {
            if (onWorldmap && WorldmapPathfinder.LastGridMissing) return "nav_wm_grid_missing";
            if (_ctx.LastPathBlockedByExit) return "nav_autowalk_route_exits";
            if (_ctx.LastPathBlockedByWarp) return "nav_autowalk_route_warp";
            if (!onWorldmap && _ctx.Doors.AnyColourDoorLocked)
                return _ctx.Doors.OnlyClosedDoorsShut ? "nav_autowalk_route_closed_door" : "nav_autowalk_route_locked_door";
            if (_ctx.LastPathBlockedByBarrier) return "nav_autowalk_route_barrier";
            if (onWorldmap && WorldmapPathfinder.LastNoPathWasDisconnected) return "nav_autowalk_no_land_route";
            return "nav_autowalk_unreachable";
        }

        /// <summary>
        /// Calculates a NavMesh path from the player to the target and populates
        /// <see cref="NavigationContext.PathCorners"/> and <see cref="NavigationContext.PathCornerIndex"/>.
        /// Returns true if a usable path was found.
        /// When <paramref name="allowPartial"/> is true, a partial path is accepted
        /// — the player walks as close as the NavMesh allows (e.g. to a counter).
        /// When <paramref name="isCounter"/> is true the recorded-traversal route is
        /// skipped: a counter NPC must use the partial NavMesh path that stops right
        /// in front of the counter, not a breadcrumb route that won't line up there.
        /// <paramref name="skipComfortTier"/> (world map only) skips the comfort-
        /// clearance pathfinder pass — valid ONLY when a previous computation for
        /// the SAME goal already fell back to the floor tier (see
        /// WorldmapPathfinder.FindPath).
        /// </summary>
        internal bool CalculateAndStorePath(Vector3 playerPos, Vector3 targetPos,
            bool allowPartial = false, bool isCounter = false,
            bool skipComfortTier = false)
        {
            if (TryStayOnStretch(playerPos, targetPos)) return true; // FieldRoutePlanner.Scanned.cs
            _ctx.LastPathUnverified = false;
            _ctx.LastPathEndsOverLedge = false;
            bool ok = CalculateAndStorePathCore(playerPos, targetPos, allowPartial,
                isCounter, skipComfortTier);
            if (ok)
            {
                // A walk that only now has to leave the proven way says so.
                if (_ctx.LastPathUnverified && _ctx.IsAutoWalking && !UnverifiedSpoken)
                {
                    UnverifiedSpoken = true;
                    ScreenReader.Say(Loc.Get("nav_guide_unverified_switch"), interrupt: false);
                }
                return true;
            }

            // Disconnection safety net: if carving markers are active and no path was
            // found, the carved holes may have sealed the only lane. Retry once on the
            // un-carved mesh so NPC-aware pathing can never make a reachable target
            // unreachable — worst case equals the pre-carving behavior.
            if (!_ctx.IsWorldmap && _ctx.Walker.CarverPool.ActiveCount > 0 && !_ctx.Walker.CarverPool.Suppressed)
            {
                _ctx.Walker.CarverPool.Suppress(true);
                try
                {
                    if (CalculateAndStorePathCore(playerPos, targetPos, allowPartial, isCounter))
                    {
                        DebugLogger.LogState(
                            "NAV carve: route was blocked by carving — recomputed on the un-carved mesh.");
                        return true;
                    }
                }
                finally { _ctx.Walker.CarverPool.Suppress(false); }
            }

            // Last resort for a walk: every NavMesh route leaves the area
            // (FieldRoutePlanner.Exits.cs).
            if (!_ctx.IsWorldmap && BreadcrumbsAfterExitRefusal && _ctx.LastPathBlockedByExit)
                return TryBreadcrumbsAfterExitRefusal(playerPos, targetPos, isCounter);
            return false;
        }

        /// <summary>
        /// Core NavMesh/traversal path computation (unchanged behavior). Wrapped by
        /// <see cref="CalculateAndStorePath"/> which adds the carving disconnection fallback.
        /// </summary>
        internal bool CalculateAndStorePathCore(Vector3 playerPos, Vector3 targetPos,
            bool allowPartial = false, bool isCounter = false,
            bool skipComfortTier = false)
        {
            // World map has no NavMesh — use the game's A* pathfinder instead.
            if (_ctx.IsWorldmap)
                return _ctx.Worldmap.WorldmapCalculateAndStorePath(playerPos, targetPos,
                    skipComfortTier: skipComfortTier);

            // A chosen active warp panel: route to its edge, then onto it
            // (WarpMaze.Routing.cs).
            if (_ctx.Warps.WarpTwoColour && _ctx.Warps.ActiveWarpPanelAt(targetPos, out Vector3 warpCentre))
                return _ctx.Warps.RouteOntoWarpPanel(playerPos, warpCentre, allowPartial);

            // A chosen flower bridge: to its near end, then straight across
            // (FlowerPuzzle.Objects.cs).
            if (_ctx.Flowers.IsBridgeCrossing(targetPos, out Vector3 bridgeNear))
                return _ctx.Flowers.RouteAcrossBridge(playerPos, targetPos, bridgeNear, allowPartial);

            // Standing on a bridge span mid-route: finish crossing, never turn back.
            if (_ctx.Flowers.TryFinishCrossing(playerPos, targetPos, allowPartial))
                return true;

            Vector3[] corners;
            bool fromTraversal = false;
            int unverifiedFrom = -1;
            _ctx.LastPathBlockedByExit = false;
            _ctx.LastPathBlockedByWarp = false;
            _ctx.LastPathBlockedByBarrier = false;
            PathBentAroundChests = false;
            PathAvoidsPanels = false;
            _ctx.LastPathWasPartial = false;
            _ctx.LastPathFromTraversal = false;

            // Flower-bridge map, target on another island: over the fewest
            // bridges (FlowerPuzzle.Routes.cs). Same island: the NavMesh below, which
            // has every bridge carved out.
            if (_ctx.Flowers.HasFlowerPuzzle && _ctx.Flowers.TryIslandRoute(playerPos, targetPos, out var islandCorners))
            {
                corners = islandCorners;
            }
            // A chosen puzzle room next door, when the shortest way would cut
            // through a third room (RoomPuzzle.cs).
            else if (!isCounter && _ctx.Rooms.TryRoomRoute(playerPos, targetPos, out var roomCorners))
            {
                corners = roomCorners;
            }
            // 0. After a stuck on a NavMesh path: the recorded route first, when
            //    there is a proven one (see PreferTraversalRoute).
            else if (PreferTraversalRoute && !isCounter && UseTraversal() &&
                TryProvenTraversalRoute(playerPos, targetPos, out var tcPreferred))
            {
                corners = tcPreferred;
                fromTraversal = true;
            }
            // 1. A COMPLETE NavMesh path (towns / connected areas) — smooth and
            //    reliable. Probe around the player to beat NavMesh fragmentation.
            else if (_ctx.Paths.TryFindCompletePath(playerPos, targetPos, _ctx.NavPath))
            {
                corners = NavMeshPaths.CopyCorners(_ctx.NavPath);
                // 1b. A complete NavMesh path that runs through a wall face is a
                //     NavMesh that lies about this map (Krosse event copy,
                //     2026-09-23: its only link to the inn went through a closed
                //     door). When a recorded route exists, take that instead: it
                //     was really walked, so this can only swap to a proven route.
                if (!isCounter && UseTraversal() && NavMeshPaths.NavMeshPathCrossesWall(corners, out string blocker)
                    && TryProvenTraversalRoute(playerPos, targetPos, out var tcWall))
                {
                    DebugLogger.LogState(
                        $"NAV: NavMesh path crosses {blocker} - taking the recorded breadcrumb route instead.");
                    corners = tcWall;
                    fromTraversal = true;
                }
                // 1c. It ends on the floor under (or over) the target: an exit up
                //     a stairway without NavMesh was pinned to the ground below it
                //     (Maze of Tribulations B2, 2026-12-23).
                else if (!isCounter && corners.Length > 0
                    && !IsOnTargetLevel(corners[corners.Length - 1].y, targetPos)
                    && TryRightFloorRoute(playerPos, targetPos, corners[corners.Length - 1].y,
                        out var rightFloor, out bool walked, out unverifiedFrom))
                {
                    corners = rightFloor;
                    fromTraversal = walked;
                    _ctx.LastPathUnverified = !walked;
                }
            }
            // 2. A recorded traversal route (dungeons the player has walked). The
            //    waypoints are real walked positions, so the route is walkable.
            //    Skipped for counter NPCs: in a town with breadcrumbs a counter would
            //    otherwise route over recorded paths that don't stop at the counter
            //    front — it must use the partial NavMesh path below instead.
            else if (!isCounter && UseTraversal() &&
                     _ctx.Traversal.FindPath(playerPos, targetPos, out var tc) && tc != null
                     && !_ctx.Doors.BreadcrumbsEndBehindLockedDoor(tc, playerPos, targetPos))
            {
                corners = tc;
                fromTraversal = true;
                // 2b. It only ends above the target: not a way there. The old
                //     route stays when the scan finds nothing better.
                if (EndsOverLedge(tc))
                {
                    _ctx.LastPathEndsOverLedge = true;
                    DebugLogger.LogState("NAV: the breadcrumb route ends on a ledge above the target.");
                    if (TryScannedRoute(playerPos, targetPos, out var overLedge, out unverifiedFrom))
                    {
                        corners = overLedge;
                        fromTraversal = false;
                        _ctx.LastPathEndsOverLedge = false;
                        _ctx.LastPathUnverified = true;
                    }
                }
            }
            // 3. Partial NavMesh path, only when allowed (e.g. counter NPCs).
            else
            {
                if (!allowPartial) return false;
                corners = null;
                if (_ctx.Paths.SampleNavMeshFloorAware(playerPos, out NavMeshHit playerHit)
                    && _ctx.Paths.SampleNavMeshFloorAware(targetPos, out NavMeshHit targetHit))
                {
                    NavMesh.CalculatePath(playerHit.position, targetHit.position,
                        NavMesh.AllAreas, _ctx.NavPath);
                    if (_ctx.NavPath.status != NavMeshPathStatus.PathInvalid)
                    {
                        corners = NavMeshPaths.CopyCorners(_ctx.NavPath);
                        _ctx.LastPathWasPartial = _ctx.NavPath.status == NavMeshPathStatus.PathPartial;
                    }
                }
                // 4. No proven way at all: a scanned stretch may fill the gap.
                if (!isCounter && EndsShortOf(corners, targetPos)
                    && TryScannedRoute(playerPos, targetPos, out var scanned, out unverifiedFrom))
                {
                    corners = scanned;
                    _ctx.LastPathWasPartial = false;
                    _ctx.LastPathUnverified = true;
                }
                if (corners == null) return false;
            }

            // The NavMesh does not know the chests (FieldRoutePlanner.Chests.cs). Recorded routes
            // were walked with the chests in place.
            if (!fromTraversal && !_ctx.LastPathUnverified)
                corners = AroundChests(corners, targetPos);

            // The floor map of the maze's B10: touch no panel but the chosen one.
            if (_ctx.Panels.TryRouteAroundPanels(corners, playerPos, targetPos, isCounter, out var offPanels))
            {
                corners = offPanels;
                PathAvoidsPanels = true;
            }

            // Hard map-exit barrier. NavMesh paths are tested whole; recorded
            // routes only on their unwalked final leg to the target.
            if (!_ctx.AutoWalkAllowExit && (fromTraversal
                    ? TraversalEndCrossesMapExit(corners, playerPos)
                    : PathCrossesMapExit(corners)))
            {
                _ctx.LastPathBlockedByExit = true;
                DebugLogger.LogState(
                    "NAV: path rejected — it would cross a map exit.");
                return false;
            }

            // Hard active-warp-panel barrier: stepping on one warps the player away.
            if (_ctx.Warps.PathCrossesActiveWarp(corners, targetPos, out Vector3 warpPanel))
            {
                _ctx.LastPathBlockedByWarp = true;
                DebugLogger.LogState(
                    $"NAV: path rejected — it would step on the active warp panel at " +
                    $"({warpPanel.x:F1},{warpPanel.z:F1}).");
                return false;
            }

            // Hard closed-barrier check: the NavMesh does not know the barriers,
            // and a recorded route may have been walked while one stood open.
            if (_ctx.Walls.PathCrossesClosedBarrier(corners, out string barrierName))
            {
                _ctx.LastPathBlockedByBarrier = true;
                DebugLogger.LogState(
                    $"NAV: path rejected — it would run through the closed barrier '{barrierName}'.");
                return false;
            }
            if (_ctx.Flowers.HasFlowerPuzzle) _ctx.Flowers.AnnounceBridgeCrossings(corners, targetPos);

            _unverifiedFromCorner = unverifiedFrom;
            StorePath(corners, targetPos, fromTraversal);
            return true;
        }

        /// <summary>
        /// A recorded route that may replace a COMPLETE NavMesh path. The graph
        /// snaps both ends to the nearest breadcrumb within 6 m and appends the
        /// exact target, so with few crumbs the "route" is one crumb plus a
        /// straight line (North City shops and library, 2026-09-27: walked into
        /// a display case for 30 s). Proven means: at least two distinct crumbs,
        /// both synthetic gaps short, and no wall across any leg.
        /// </summary>
        private bool TryProvenTraversalRoute(Vector3 playerPos, Vector3 targetPos,
            out Vector3[] corners)
        {
            corners = null;
            if (!_ctx.Traversal.FindPath(playerPos, targetPos, out var route) || route == null)
                return false;

            string reason = null;
            if (route.Length < 3)
                reason = "start and goal snap to the same breadcrumb";
            else if (HorizontalDistance(playerPos, route[0]) > MaxProvenGap)
                reason = $"first breadcrumb {HorizontalDistance(playerPos, route[0]):F1} m from the player";
            else if (HorizontalDistance(route[route.Length - 2], targetPos) > MaxProvenGap)
                reason = $"last breadcrumb {HorizontalDistance(route[route.Length - 2], targetPos):F1} m from the target";
            else
            {
                // Probe the walk as it will be driven: player → crumbs → target.
                var walked = new Vector3[route.Length + 1];
                walked[0] = playerPos;
                Array.Copy(route, 0, walked, 1, route.Length);
                if (NavMeshPaths.NavMeshPathCrossesWall(walked, out string blocker))
                    reason = $"it crosses {blocker}";
            }

            if (reason != null)
            {
                DebugLogger.LogState($"NAV: breadcrumb route not proven — {reason}.");
                return false;
            }
            corners = route;
            return true;
        }

        /// <summary>
        /// Stores the normal route to <paramref name="via"/> plus one straight last step to
        /// <paramref name="end"/>: onto a warp panel, across a flower bridge.
        /// </summary>
        internal bool StoreRouteVia(Vector3 playerPos, Vector3 via, Vector3 end, bool allowPartial)
        {
            if (!CalculateAndStorePathCore(playerPos, via, allowPartial)) return false;
            var corners = new Vector3[_ctx.PathCorners.Length + 1];
            Array.Copy(_ctx.PathCorners, corners, _ctx.PathCorners.Length);
            corners[corners.Length - 1] = end;
            _ctx.PathCorners = corners;
            _ctx.PathTargetAtCalc = end;
            return true;
        }

        /// <summary>Makes an accepted field route the current path.</summary>
        private void StorePath(Vector3[] corners, Vector3 targetPos, bool fromTraversal)
        {
            _ctx.PathCorners = corners;
            _ctx.PathCornerIndex = corners.Length > 1 ? 1 : 0;
            _ctx.PathRecalcTimer = 0f;
            _ctx.PathTargetAtCalc = targetPos;
            _ctx.LastPathFromTraversal = fromTraversal;

            _ctx.Walker.TrackPathStability(corners);
            LogPath(corners);
        }

        /// <summary>Logs the accepted path details.</summary>
        internal static void LogPath(Vector3[] corners)
        {
            if (!DebugLogger.Enabled) return;
            var sb = new System.Text.StringBuilder();
            sb.Append($"NAV path: {corners.Length} waypoints");
            for (int i = 0; i < corners.Length; i++)
                sb.Append($" [{i}]=({corners[i].x:F1},{corners[i].y:F1},{corners[i].z:F1})");
            DebugLogger.LogState(sb.ToString());
        }
    }
}

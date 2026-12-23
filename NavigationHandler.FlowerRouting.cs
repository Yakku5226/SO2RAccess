using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using static SO2RAccess.FlatGeometry;

namespace SO2RAccess
{
    public partial class NavigationHandler
    {
        #region Flower routing — barriers are walls, bridges only on purpose

        // Field of Love (FlowerPuzzle.cs): crossing a bridge blooms or withers
        // it, so a route must never cross one by accident (2026-09-28: a walk to
        // Bridge 10 walked back over Bridge 12 and withered it). Every bridge
        // span is carved out of the NavMesh like the closed barriers, which cuts
        // the map into islands. A plain NavMesh route therefore never touches a
        // bridge. When the target lies on another island, the route crosses the
        // fewest bridges that get there (breadth-first over the island graph),
        // and the player hears which ones before walking. A bridge the player
        // chose from the list is crossed straight, from its near end.

        /// <summary>Carvers for 5 barriers + 20 bridges, with room to spare.</summary>
        private const int PuzzleCarverCap = 32;

        /// <summary>Width of the box carved over a bridge span (bridge triggers are 5 m wide).</summary>
        private const float BridgeCarveWidth = 6f;

        /// <summary>Height of the bridge carve box, centred <see cref="BridgeCarveDrop"/> below the end markers.</summary>
        private const float BridgeCarveHeight = 4f;

        /// <summary>The end markers sit 2 m above the walkway; the carve box is centred 1 m below them.</summary>
        private const float BridgeCarveDrop = 1f;

        /// <summary>Half width of the span a route must not enter unless it means to cross.</summary>
        private const float BridgeSpanHalfWidth = 2.2f;

        /// <summary>Carving takes effect a frame or more after the carvers move; islands read sooner are provisional.</summary>
        private const float CarveSettleTime = 0.5f;

        /// <summary>A provisional island map is rebuilt at most this often.</summary>
        private const float IslandRebuildInterval = 0.25f;

        private float _puzzleCarveChangedAt;

        /// <summary>Target + crossed bridges of the last crossing warning, so a recalculation does not repeat it.</summary>
        private string _bridgeCrossingSpoken;

        // The island map: one representative point per island, and the islands
        // at both ends of every bridge.
        private readonly List<Vector3> _islandReps = new List<Vector3>();
        private readonly Dictionary<int, int[]> _bridgeIslands = new Dictionary<int, int[]>();
        private readonly Dictionary<int, Vector3[]> _bridgeEndsSnapped = new Dictionary<int, Vector3[]>();
        private readonly Dictionary<string, int> _islandOfPoint = new Dictionary<string, int>();
        private readonly Dictionary<string, int> _islandOfPlayer = new Dictionary<string, int>();
        private string _islandsKey;
        private float _islandsBuiltAt = -1f;
        private NavMeshPath _islandPath;

        #region Walls

        /// <summary>The box carved over a bridge's span, from one end's start to the other's.</summary>
        private static bool TryBridgeCarveBox(FlowerBridge bridge, out CarveBox box)
        {
            box = default;
            Vector3 axis = new Vector3(bridge.StartB.x - bridge.StartA.x, 0f, bridge.StartB.z - bridge.StartA.z);
            float len = axis.magnitude;
            if (len < 1f) return false;
            Vector3 centre = (bridge.StartA + bridge.StartB) * 0.5f;
            centre.y = Mathf.Min(bridge.StartA.y, bridge.StartB.y) - BridgeCarveDrop;
            box = new CarveBox
            {
                Centre   = centre,
                Rotation = Quaternion.LookRotation(axis / len, Vector3.up),
                Size     = new Vector3(BridgeCarveWidth, BridgeCarveHeight, len),
            };
            return true;
        }

        /// <summary>True when <paramref name="p"/> is inside the closed barrier's box (plus slack).</summary>
        private static bool InsideBarrier(FlowerBarrier barrier, Vector3 p)
        {
            Vector3 local = Quaternion.Inverse(barrier.Rotation) * (p - barrier.Centre);
            return Mathf.Abs(local.x) <= barrier.Size.x * 0.5f + BarrierCrossMargin
                && Mathf.Abs(local.z) <= barrier.Size.z * 0.5f + BarrierCrossMargin
                && Mathf.Abs(local.y) <= barrier.Size.y * 0.5f + NavMeshPaths.FloorChangeThreshold;
        }

        /// <summary>True when <paramref name="p"/> is on a bridge's span (between its end starts).</summary>
        private static bool InsideBridgeSpan(FlowerBridge bridge, Vector3 p)
        {
            Vector3 axis = new Vector3(bridge.StartB.x - bridge.StartA.x, 0f, bridge.StartB.z - bridge.StartA.z);
            float len = axis.magnitude;
            if (len < 1f) return false;
            axis /= len;
            Vector3 rel = new Vector3(p.x - bridge.StartA.x, 0f, p.z - bridge.StartA.z);
            float along = Vector3.Dot(rel, axis);
            float across = Mathf.Abs(rel.x * axis.z - rel.z * axis.x);
            return along >= 0f && along <= len && across <= BridgeSpanHalfWidth
                && Mathf.Abs(p.y - bridge.StartA.y) <= BridgeCarveHeight;
        }

        /// <summary>Every barrier of this map: the flower barriers and the colour-locked doors.</summary>
        private IEnumerable<FlowerBarrier> PuzzleBarriers()
        {
            foreach (var barrier in _flowerBarriers) yield return barrier;
            foreach (var door in _colourDoors) yield return door.Wall;
        }

        /// <summary>True when the route passes through a closed barrier or locked door; names it.</summary>
        private bool PathCrossesClosedBarrier(Vector3[] corners, out string barrierName)
        {
            barrierName = null;
            if (corners == null) return false;
            foreach (var barrier in PuzzleBarriers())
            {
                if (!barrier.Closed || !barrier.HasBox) continue;
                if (!RouteTouches(corners, p => InsideBarrier(barrier, p))) continue;
                barrierName = barrier.Name;
                return true;
            }
            return false;
        }

        /// <summary>The bridges (road IDs) whose span the route enters.</summary>
        private List<int> BridgesOnRoute(Vector3[] corners)
        {
            var roads = new List<int>();
            if (corners == null || !HasFlowerPuzzle) return roads;
            foreach (var bridge in _flowerBridges)
                if (RouteTouches(corners, p => InsideBridgeSpan(bridge, p)))
                    roads.Add(bridge.Road);
            return roads;
        }

        /// <summary>
        /// A route that steps on an active warp panel, runs through a closed
        /// barrier or crosses a flower bridge — the puzzle walls every fallback
        /// route (the unverified floor grid) must respect. Bridges are crossed
        /// only by the island routes, which say so first.
        /// </summary>
        private bool PathCrossesPuzzleWall(Vector3[] corners, Vector3 target) =>
            _ctx.Warps.PathCrossesActiveWarp(corners, target, out _) || PathCrossesClosedBarrier(corners, out _)
            || BridgesOnRoute(corners).Count > 0;

        #endregion

        #region Islands

        /// <summary>
        /// Makes sure the island map matches the carved walls. Returns false when
        /// this map has no bridges. Built right after a carve change the map is
        /// provisional (carving lags a frame) and is rebuilt once settled.
        /// </summary>
        private bool EnsureIslands()
        {
            if (!HasFlowerPuzzle || _flowerBridges.Count == 0) return false;
            float now = Time.unscaledTime;
            bool settled = _islandsBuiltAt >= _puzzleCarveChangedAt + CarveSettleTime;
            if (_islandsKey == _carvedBarrierKey
                && (settled || now - _islandsBuiltAt < IslandRebuildInterval))
                return true;

            if (_islandPath == null) _islandPath = new NavMeshPath();
            _islandReps.Clear();
            _bridgeIslands.Clear();
            _bridgeEndsSnapped.Clear();
            _islandOfPoint.Clear();
            _islandOfPlayer.Clear();
            var summary = new List<string>();
            foreach (var bridge in _flowerBridges)
            {
                Vector3 a = SnapFlowerPoint(bridge.EndA);
                Vector3 b = SnapFlowerPoint(bridge.EndB);
                _bridgeEndsSnapped[bridge.Road] = new[] { a, b };
                var islands = new[] { IslandOfEnd(a), IslandOfEnd(b) };
                _bridgeIslands[bridge.Road] = islands;
                summary.Add($"{bridge.Road}:{islands[0]}-{islands[1]}");
            }
            _islandsKey = _carvedBarrierKey;
            _islandsBuiltAt = now;
            DebugLogger.LogState(
                $"NAV:FLOWER islands {(now >= _puzzleCarveChangedAt + CarveSettleTime ? "settled" : "provisional")}: " +
                $"{_islandReps.Count} island(s), bridge road:island-island [{string.Join(" ", summary)}].");
            return true;
        }

        /// <summary>The island of a bridge end; a new island when no known one connects to it.</summary>
        private int IslandOfEnd(Vector3 p)
        {
            for (int r = 0; r < _islandReps.Count; r++)
                if (Connected(_islandReps[r], p)) return r;
            _islandReps.Add(p);
            return _islandReps.Count - 1;
        }

        /// <summary>
        /// A complete NavMesh path between two snapped points. The closed
        /// barriers and bridges are carved, so no second wall test is needed
        /// here (it ran for every list item and cost too much); the finished
        /// route is still checked in CalculateAndStorePathCore.
        /// </summary>
        private bool Connected(Vector3 a, Vector3 b)
        {
            NavMesh.CalculatePath(a, b, NavMesh.AllAreas, _islandPath);
            return _islandPath.status == NavMeshPathStatus.PathComplete;
        }

        /// <summary>The island holding a target, -1 when it is on none (or the map has no islands).</summary>
        private int IslandOf(Vector3 p)
        {
            string key = NavigationListBuilder.PositionKey(p);
            if (_islandOfPoint.TryGetValue(key, out int cached)) return cached;
            int island = -1;
            if (_ctx.Paths.SampleNavMeshFloorAware(p, out NavMeshHit hit))
                for (int r = 0; r < _islandReps.Count && island < 0; r++)
                    if (Connected(_islandReps[r], hit.position)) island = r;
            _islandOfPoint[key] = island;
            return island;
        }

        /// <summary>The player's island; probes around the player like any route start.</summary>
        private int IslandOfPlayer(Vector3 p)
        {
            string key = NavigationListBuilder.PositionKey(p);
            if (_islandOfPlayer.TryGetValue(key, out int cached)) return cached;
            int island = -1;
            for (int r = 0; r < _islandReps.Count && island < 0; r++)
                if (_ctx.Paths.TryFindCompletePath(p, _islandReps[r], _islandPath))
                    island = r;
            _islandOfPlayer[key] = island;
            return island;
        }

        /// <summary>
        /// The fewest bridges from one island to another (breadth-first), as
        /// (road, enter at end A) steps; empty on the same island, null when no
        /// chain of bridges connects them.
        /// </summary>
        private List<KeyValuePair<int, bool>> FindBridgeSteps(int from, int to)
        {
            var steps = new List<KeyValuePair<int, bool>>();
            if (from == to) return steps;
            var cameFrom = new Dictionary<int, KeyValuePair<int, KeyValuePair<int, bool>>>();
            var queue = new Queue<int>();
            queue.Enqueue(from);
            cameFrom[from] = default;
            while (queue.Count > 0)
            {
                int island = queue.Dequeue();
                if (island == to) break;
                foreach (var entry in _bridgeIslands)
                {
                    int[] ends = entry.Value;
                    if (ends[0] == ends[1]) continue;
                    int next;
                    bool enterA;
                    if (ends[0] == island) { next = ends[1]; enterA = true; }
                    else if (ends[1] == island) { next = ends[0]; enterA = false; }
                    else continue;
                    if (cameFrom.ContainsKey(next)) continue;
                    cameFrom[next] = new KeyValuePair<int, KeyValuePair<int, bool>>(island,
                        new KeyValuePair<int, bool>(entry.Key, enterA));
                    queue.Enqueue(next);
                }
            }
            if (!cameFrom.ContainsKey(to)) return null;
            for (int island = to; island != from; island = cameFrom[island].Key)
                steps.Insert(0, cameFrom[island].Value);
            return steps;
        }

        /// <summary>
        /// How many other bridges the player must cross to reach the point: 0 on
        /// the same island, <see cref="int.MaxValue"/> when unreachable. Without
        /// an island map: 0 for a complete barrier-free NavMesh path.
        /// </summary>
        private int BridgeHopsTo(Vector3 playerPos, Vector3 targetPos)
        {
            if (EnsureIslands())
            {
                int from = IslandOfPlayer(playerPos);
                int to = IslandOf(targetPos);
                if (from >= 0 && to >= 0)
                    return FindBridgeSteps(from, to)?.Count ?? int.MaxValue;
            }
            return _ctx.Paths.TryFindCompletePath(playerPos, targetPos, _ctx.NavPath)
                && !PathCrossesClosedBarrier(NavMeshPaths.CopyCorners(_ctx.NavPath), out _)
                ? 0 : int.MaxValue;
        }

        /// <summary>
        /// A route to a target on another island over the fewest bridges: the
        /// NavMesh to each bridge's near end, straight across, and on. False when
        /// the target is on the player's island (the plain NavMesh route already
        /// avoids every bridge) or no chain of bridges reaches it.
        /// </summary>
        private bool TryIslandRoute(Vector3 playerPos, Vector3 targetPos, out Vector3[] corners)
        {
            corners = null;
            if (!EnsureIslands()) return false;
            int from = IslandOfPlayer(playerPos);
            int to = IslandOf(targetPos);
            if (from < 0 || to < 0 || from == to) return false;
            var steps = FindBridgeSteps(from, to);
            if (steps == null) return false;

            var route = new List<Vector3> { playerPos };
            Vector3 cur = playerPos;
            foreach (var step in steps)
            {
                Vector3[] ends = _bridgeEndsSnapped[step.Key];
                Vector3 near = step.Value ? ends[0] : ends[1];
                Vector3 far  = step.Value ? ends[1] : ends[0];
                if (!AppendLeg(route, cur, near)) return false;
                route.Add(far);
                cur = far;
            }
            if (!AppendLeg(route, cur, targetPos)) return false;
            corners = route.ToArray();
            DebugLogger.LogState(
                $"NAV:FLOWER island route {from} -> {to} over {steps.Count} bridge(s): " +
                $"[{string.Join(", ", steps.ConvertAll(s => s.Key.ToString()))}].");
            return true;
        }

        /// <summary>Appends a complete NavMesh leg (without its first corner) to the route.</summary>
        private bool AppendLeg(List<Vector3> route, Vector3 from, Vector3 to)
        {
            if (!_ctx.Paths.TryFindCompletePath(from, to, _islandPath)) return false;
            var leg = NavMeshPaths.CopyCorners(_islandPath);
            for (int i = 1; i < leg.Length; i++) route.Add(leg[i]);
            return true;
        }

        #endregion

        #region Reachability and chosen crossings

        /// <summary>
        /// Reachability on the flower-bridge map: over the island map (any
        /// number of bridges, no closed barrier). A bridge's crossing target
        /// counts when its near end is reachable.
        /// </summary>
        private bool IsReachableAroundBarriers(Vector3 playerPos, Vector3 targetPos)
        {
            if (_bridgeNearEnds.TryGetValue(NavigationListBuilder.PositionKey(targetPos), out Vector3 near))
            {
                if (OnBridge(playerPos, near, targetPos)) return true;
                targetPos = near;
            }
            return BridgeHopsTo(playerPos, targetPos) < int.MaxValue;
        }

        /// <summary>True when the target is a bridge crossing chosen from the list; gives its near end.</summary>
        private bool IsBridgeCrossing(Vector3 targetPos, out Vector3 near) =>
            _bridgeNearEnds.TryGetValue(NavigationListBuilder.PositionKey(targetPos), out near);

        /// <summary>
        /// True when <paramref name="p"/> is on the bridge from <paramref name="near"/>
        /// to <paramref name="far"/>: past the near approach point, short of the far
        /// one, and within the bridge's width of its axis.
        /// </summary>
        private static bool OnBridge(Vector3 p, Vector3 near, Vector3 far)
        {
            Vector3 axis = new Vector3(far.x - near.x, 0f, far.z - near.z);
            float len = axis.magnitude;
            if (len < 0.5f) return false;
            axis /= len;
            Vector3 rel = new Vector3(p.x - near.x, 0f, p.z - near.z);
            float along = Vector3.Dot(rel, axis);
            float across = Mathf.Abs(rel.x * axis.z - rel.z * axis.x);
            return along > BridgeApproachMargin * 0.5f && along < len && across <= BridgeCorridorHalfWidth;
        }

        /// <summary>
        /// Route over a chosen bridge: to its near end, then straight across to
        /// the far side. Once the player is on the bridge (a recalculation mid
        /// crossing) the route is the straight rest of the way, never back.
        /// Leaves the route in <see cref="NavigationContext.PathCorners"/>.
        /// </summary>
        private bool RouteAcrossBridge(Vector3 playerPos, Vector3 far, Vector3 near, bool allowPartial)
        {
            if (OnBridge(playerPos, near, far))
            {
                StoreStraightRoute(playerPos, far);
                return true;
            }

            if (!StoreRouteVia(playerPos, near, far, allowPartial)) return false;
            DebugLogger.LogState(
                $"NAV:FLOWER route over the bridge from ({near.x:F1},{near.z:F1}) to ({far.x:F1},{far.z:F1}).");
            return true;
        }

        /// <summary>
        /// The player stands on a bridge span while a route is recalculated
        /// (mid-crossing on an island route): finish the crossing towards the end
        /// the current route was heading for, then route on from there. Turning
        /// back would wither or re-bloom the bridge.
        /// </summary>
        private bool TryFinishCrossing(Vector3 playerPos, Vector3 targetPos, bool allowPartial)
        {
            if (!HasFlowerPuzzle || !EnsureIslands()) return false;
            foreach (var bridge in _flowerBridges)
            {
                if (!InsideBridgeSpan(bridge, playerPos)) continue;
                if (!_bridgeEndsSnapped.TryGetValue(bridge.Road, out var ends)) return false;

                // Heading: the end nearest the next corner of the current route;
                // without one, the end nearest the target.
                Vector3 heading = targetPos;
                if (_ctx.PathCorners != null && _ctx.PathCorners.Length > 0)
                    heading = _ctx.PathCorners[Mathf.Clamp(_ctx.PathCornerIndex, 0, _ctx.PathCorners.Length - 1)];
                Vector3 exit = HorizontalDistance(ends[0], heading) <= HorizontalDistance(ends[1], heading)
                    ? ends[0] : ends[1];

                DebugLogger.LogState(
                    $"NAV:FLOWER on bridge road {bridge.Road} during a recalculation — finishing the crossing to ({exit.x:F1},{exit.z:F1}).");
                if (HorizontalDistance(exit, targetPos) < 0.5f || !CalculateAndStorePathCore(exit, targetPos, allowPartial))
                {
                    StoreStraightRoute(playerPos, exit);
                    return true;
                }
                var corners = new Vector3[_ctx.PathCorners.Length + 1];
                corners[0] = playerPos;
                Array.Copy(_ctx.PathCorners, 0, corners, 1, _ctx.PathCorners.Length);
                _ctx.PathCorners = corners;
                _ctx.PathCornerIndex = 1;
                return true;
            }
            return false;
        }

        private void StoreStraightRoute(Vector3 from, Vector3 to)
        {
            var straight = new[] { from, to };
            _ctx.PathCorners      = straight;
            _ctx.PathCornerIndex  = 1;
            _ctx.PathRecalcTimer  = 0f;
            _ctx.PathTargetAtCalc = to;
            _ctx.LastPathFromTraversal = false;
            LogPath(straight);
        }

        /// <summary>
        /// Before a walk that has to cross other bridges: "This route crosses
        /// Bridge 12." Said once per target and crossing set, so recalculations
        /// stay quiet.
        /// </summary>
        private void AnnounceBridgeCrossings(Vector3[] corners, Vector3 targetPos)
        {
            var roads = BridgesOnRoute(corners);
            string key = NavigationListBuilder.PositionKey(targetPos) + "|" + string.Join(",", roads);
            if (key == _bridgeCrossingSpoken) return;
            _bridgeCrossingSpoken = key;
            if (roads.Count == 0) return;

            var names = roads.ConvertAll(road =>
            {
                int? n = KnownStableNumber(BridgeNumberGroup, BridgeIdentity(road));
                return n.HasValue ? Loc.Get("nav_bridge_n", n.Value) : Loc.Get("nav_bridge_unnumbered");
            });
            DebugLogger.LogState($"NAV:FLOWER route crosses bridge road(s) [{string.Join(", ", roads)}].");
            ScreenReader.Say(Loc.Get("nav_route_crosses", string.Join(", ", names)), interrupt: false);
        }

        #endregion

        #endregion
    }
}

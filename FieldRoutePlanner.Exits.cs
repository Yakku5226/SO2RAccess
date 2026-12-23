using Il2CppGame;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.AI;
using static SO2RAccess.FlatGeometry;

namespace SO2RAccess
{
    // The map-exit barrier (no walk to a non-exit target may leave the area) and
    // the breadcrumb fallback for a NavMesh route that the barrier refused.
    internal sealed partial class FieldRoutePlanner
    {
        #region Map-exit barrier

        /// <summary>
        /// True if the given NavMesh path would carry the player THROUGH a
        /// map-exit trigger (FieldMapjumpCollision). Samples densely along each
        /// path segment and tests against every exit collider's bounds (expanded
        /// by <see cref="MapExitBarrierMargin"/>). Used as a hard barrier so a
        /// route to a non-exit target can never walk the player out of the area.
        /// </summary>
        private bool PathCrossesMapExit(Vector3[] corners)
        {
            if (corners == null || corners.Length < 2) return false;
            return PathCrossesMapExit(corners, corners[0], 0, 0f);
        }

        /// <summary>
        /// Exit check for a recorded breadcrumb route. The crumbs were really
        /// walked, but the final leg from the last crumb to the exact target is
        /// a straight line nobody walked, and it may run through a door
        /// (Princebridge University, 2026-12-13: "NPC 1" stands 6 m past the
        /// entrance, the route snapped to a crumb inside and walked out). Only
        /// that leg is tested, minus its first metre: the crumb itself is a
        /// real spot, and crumbs next to a door sit inside the margin.
        /// </summary>
        private bool TraversalEndCrossesMapExit(Vector3[] corners, Vector3 playerPos)
        {
            if (corners == null || corners.Length < 2) return false;
            return PathCrossesMapExit(corners, playerPos, corners.Length - 2, 1.0f);
        }

        /// <summary>
        /// Core of the exit check: tests the segments from
        /// <paramref name="firstSegment"/> on, skipping the first
        /// <paramref name="skipFirstMeters"/> of that segment. Zones containing
        /// <paramref name="start"/> (the player's position) are exempt.
        /// </summary>
        private bool PathCrossesMapExit(Vector3[] corners, Vector3 start,
            int firstSegment, float skipFirstMeters)
        {
            if (corners == null || corners.Length < 2) return false;
            try
            {
                var zones = CollectMapExitZones(MapExitBarrierMargin);
                if (zones.Count == 0) return false;

                // Exempt any exit zone the player is already standing in.
                // corners[0] is the player's current position; walking OUT of a
                // gate you are parked on (e.g. the town entrance you spawn on) is
                // the goal, not a "crossing". Only routing THROUGH a different gate
                // mid-journey should be blocked. Without this, opening nav while
                // standing on a gate makes every NavMesh route fail with
                // "Cannot reach ... without leaving the area" — see the Kurik
                // lighthouse case where the marker was rejected at the player's own
                // start position while an NPC 3 m away (routed via breadcrumbs,
                // which skip this check) was reachable.
                int exempted = zones.RemoveAll(z => z.Contains(start));
                if (exempted > 0)
                {
                    DebugLogger.LogState(
                        $"NAV: exit-barrier exempted {exempted} zone(s) at player " +
                        $"start ({start.x:F1},{start.y:F1},{start.z:F1}) — leaving a " +
                        "gate you are standing on is allowed.");
                    LogRouteThroughStartDoor(corners);
                }
                if (zones.Count == 0) return false;

                for (int i = Mathf.Max(0, firstSegment); i < corners.Length - 1; i++)
                {
                    Vector3 a = corners[i];
                    Vector3 b = corners[i + 1];
                    float segLen = Vector3.Distance(a, b);
                    float skip = i == firstSegment ? skipFirstMeters : 0f;
                    int steps = Mathf.Max(1, Mathf.CeilToInt(segLen / 0.75f));
                    for (int s = 0; s <= steps; s++)
                    {
                        float t = (float)s / steps;
                        if (t * segLen < skip) continue;
                        Vector3 p = Vector3.Lerp(a, b, t);
                        for (int z = 0; z < zones.Count; z++)
                        {
                            if (zones[z].Contains(p))
                            {
                                DebugLogger.LogState(
                                    $"NAV: path crosses map-exit zone at " +
                                    $"({p.x:F1},{p.y:F1},{p.z:F1}).");
                                return true;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV: PathCrossesMapExit error: {ex.Message}");
            }
            return false;
        }

        /// <summary>Exit trigger boxes last seen on <see cref="_knownExitMapId"/>, without margin.</summary>
        private readonly List<Bounds> _knownExitBoxes = new List<Bounds>();

        /// <summary>How far the feet may be above an exit's trigger box, or the head below it (m).</summary>
        private const float ExitLevelSlack = 0.25f;

        /// <summary>Height of the player's body (m).</summary>
        private const float PlayerBodyHeight = 1.6f;

        /// <summary>
        /// True when someone standing at height <paramref name="feetY"/> is on the
        /// target's level. An exit must also be touchable from there: the stairs from
        /// Maze of Tribulations B2 to B3 run under the room's floor, only 1.9 m down,
        /// and walks ended on top of them as "arrived" (2026-12-23). Checked against
        /// the walked routes at 102 known exits: only that one is affected.
        /// </summary>
        internal bool IsOnTargetLevel(float feetY, Vector3 target)
        {
            if (Mathf.Abs(target.y - feetY) >= NavMeshPaths.FloorChangeThreshold) return false;
            if (_ctx.IsWorldmap) return true;

            FieldmapID mapId = FieldManager.Instance?.currentFieldmapID ?? FieldmapID.INVALID;
            if (mapId != _knownExitMapId) CollectMapExitZones(0f);
            if (mapId != _knownExitMapId) return true;
            foreach (var box in _knownExitBoxes)
            {
                if (box.Contains(target))
                    return feetY <= box.max.y + ExitLevelSlack
                        && feetY + PlayerBodyHeight >= box.min.y - ExitLevelSlack;
            }
            return true;
        }

        /// <summary>Map the remembered exit boxes belong to.</summary>
        private FieldmapID _knownExitMapId = FieldmapID.INVALID;

        /// <summary>
        /// The trigger boxes of every map exit in the scene, grown by
        /// <paramref name="margin"/> metres on each side. Right after a battle the
        /// field is already playable while its exits do not exist yet, and a scan
        /// finding none used to mean "no door in the way": the resumed walk to the
        /// Field of Might tablet ran into Cavern 3 (twice, 2026-12-13). Doors do not
        /// move, so an empty scan falls back to the boxes last seen on this map.
        /// </summary>
        private List<Bounds> CollectMapExitZones(float margin)
        {
            var boxes = ScanMapExitBoxes();
            FieldmapID mapId = FieldManager.Instance?.currentFieldmapID ?? FieldmapID.INVALID;
            if (boxes.Count > 0)
            {
                _knownExitBoxes.Clear();
                _knownExitBoxes.AddRange(boxes);
                _knownExitMapId = mapId;
            }
            else if (_knownExitBoxes.Count > 0 && mapId != FieldmapID.INVALID
                && mapId == _knownExitMapId)
            {
                DebugLogger.LogState(
                    $"NAV: no exits in the scene yet — using the {_knownExitBoxes.Count} remembered on {mapId}.");
                boxes.AddRange(_knownExitBoxes);
            }
            else
            {
                DebugLogger.LogState($"NAV: exit check found no exits on {mapId}.");
            }

            for (int i = 0; i < boxes.Count; i++)
            {
                Bounds b = boxes[i];
                b.Expand(margin * 2f); // Expand() takes full size
                boxes[i] = b;
            }
            return boxes;
        }

        /// <summary>The exit trigger boxes present in the scene right now.</summary>
        private static List<Bounds> ScanMapExitBoxes()
        {
            var boxes = new List<Bounds>();
            var exits = UnityEngine.Object.FindObjectsOfType<FieldMapjumpCollision>();
            if (exits == null) return boxes;
            foreach (var exit in exits)
            {
                if (exit == null) continue;
                var col = exit.GetComponent<Collider>();
                if (col == null) continue;
                Bounds b = col.bounds;
                if (b.size == Vector3.zero) continue; // not set up yet
                boxes.Add(b);
            }
            return boxes;
        }

        /// <summary>Spacing (m) of the points <see cref="RouteTouches"/> tests along a route.</summary>
        private const float RouteTestStep = 0.3f;

        /// <summary>True when any point along the route (every <see cref="RouteTestStep"/>) passes the test.</summary>
        internal static bool RouteTouches(Vector3[] corners, Func<Vector3, bool> test)
        {
            for (int i = 1; i < corners.Length; i++)
            {
                Vector3 a = corners[i - 1], b = corners[i];
                int steps = Mathf.Max(1, Mathf.CeilToInt(HorizontalDistance(a, b) / RouteTestStep));
                for (int s = 0; s <= steps; s++)
                    if (test(Vector3.Lerp(a, b, s / (float)steps))) return true;
            }
            return false;
        }

        /// <summary>
        /// Debug only, changes nothing: the player starts next to a door, so the
        /// barrier ignored that door. Notes when the route then runs through the
        /// door's real trigger box (Field of Might Cavern 3, 2026-12-13: a walk to
        /// the stone tablet went into the cavern). Evidence for a stricter rule.
        /// </summary>
        private void LogRouteThroughStartDoor(Vector3[] corners)
        {
            if (!Main.DebugMode) return;
            var boxes = CollectMapExitZones(0f);
            if (RouteTouches(corners, p => boxes.Exists(z => z.Contains(p))))
                DebugLogger.LogState(
                    "NAV: START DOOR — this route runs through a real exit trigger; " +
                    "a stricter rule would have refused it.");
        }

        #endregion

        #region Breadcrumbs instead of a refused NavMesh route

        /// <summary>
        /// Lets <see cref="CalculateAndStorePath"/> try the breadcrumbs when every
        /// NavMesh route was refused at a map exit. True while a field walk is being
        /// planned, and afterwards only for a walk that started that way, so its own
        /// recalculations (stuck, detour) do not end in the refusal again.
        /// </summary>
        internal bool _breadcrumbsAfterExitRefusal;

        /// <summary>True when the last stored path came from this fallback.</summary>
        private bool _lastPathFromExitFallback;

        /// <summary>
        /// Plans the first route of a field walk (start or battle resume):
        /// the normal calculation, plus the breadcrumb fallback.
        /// </summary>
        internal bool PlanFieldWalk(Vector3 playerPos, Vector3 target, bool isCounter)
        {
            bool ok = false;
            _lastPathFromExitFallback = false;
            _breadcrumbsAfterExitRefusal = true;
            try
            {
                ok = CalculateAndStorePath(playerPos, target,
                    allowPartial: true, isCounter: isCounter);
            }
            finally
            {
                _breadcrumbsAfterExitRefusal = ok && _lastPathFromExitFallback;
            }
            return ok;
        }

        /// <summary>
        /// The NavMesh only knows a way through a map exit; the player may have
        /// walked a better one (Field of Might stone tablet, 2026-12-13). Takes the
        /// recorded route when it is proven (short gaps, no wall) and touches no
        /// exit anywhere along it. Otherwise the refusal stands.
        /// </summary>
        private bool TryBreadcrumbsAfterExitRefusal(Vector3 playerPos, Vector3 targetPos,
            bool isCounter)
        {
            if (isCounter || !UseTraversal()) return false;
            if (!TryProvenTraversalRoute(playerPos, targetPos, out var route)) return false;

            // Judge the walk as it will be driven: player → crumbs → target.
            var walked = new Vector3[route.Length + 1];
            walked[0] = playerPos;
            Array.Copy(route, 0, walked, 1, route.Length);

            if (TouchesAnyMapExit(walked))
            {
                DebugLogger.LogState(
                    "NAV: breadcrumb route ignored — it touches a map exit too.");
                return false;
            }
            if (_ctx.Warps.PathCrossesActiveWarp(route, targetPos, out _))
            {
                DebugLogger.LogState(
                    "NAV: breadcrumb route ignored — it crosses an active warp panel.");
                return false;
            }

            _ctx.LastPathBlockedByExit = false;
            _lastPathFromExitFallback = true;
            DebugLogger.LogState(
                "NAV: NavMesh only leads through a map exit - taking the recorded breadcrumb route instead.");
            StorePath(route, targetPos, fromTraversal: true);
            return true;
        }

        /// <summary>
        /// Strict exit test over a whole route: no point may lie in an exit trigger
        /// or within <see cref="MapExitBarrierMargin"/> of one. A door the player
        /// already stands beside is tested without the margin, so walking away from
        /// it passes and walking through it does not. An error counts as a touch.
        /// </summary>
        private bool TouchesAnyMapExit(Vector3[] walked)
        {
            try
            {
                var zones = CollectMapExitZones(MapExitBarrierMargin);
                Vector3 start = walked[0];
                zones.RemoveAll(z => z.Contains(start));
                zones.AddRange(CollectMapExitZones(0f));
                return RouteTouches(walked, p => zones.Exists(z => z.Contains(p)));
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV: TouchesAnyMapExit error: {ex.Message}");
                return true;
            }
        }

        #endregion
    }
}

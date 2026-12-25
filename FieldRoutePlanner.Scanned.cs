using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.AI;
using static SO2RAccess.FlatGeometry;

namespace SO2RAccess
{
    internal sealed partial class FieldRoutePlanner
    {
        // Maze of Tribulations B1 (log 2026-12-23_lever_door_full.log): the stairs
        // to B2 have no NavMesh and nobody had walked them, so auto-walk stopped on
        // the ledge above the exit. User decision 2026-12-23: auto-walk may follow
        // the floor scan, but ONLY when there is no proven way. So:
        //   - a complete NavMesh path and a recorded route always come first,
        //   - the proven way is used as far as it goes; the scan only fills the
        //     piece from there to the target,
        //   - every piece is checked for walls, steps and gaps (WallProbe),
        //   - the walk says "Unverified route" and stops at the first sign of
        //     being stuck instead of trying detours.
        // Walking it records breadcrumbs, which makes it a proven route.

        /// <summary>Longest unproven stretch auto-walk may follow (m).</summary>
        private const float ScannedMaxLength = 60f;

        /// <summary>Time limit for one search (ms); it runs within a single frame.</summary>
        private const float ScannedBudgetMs = 300f;

        /// <summary>Free room wanted on both sides of the line walked (m); given up when nothing is found with it.</summary>
        private const float ScannedSideRoom = 0.35f;

        /// <summary>Pieces in which a line is checked, so the check follows the slope (m).</summary>
        private const float ScannedPieceLength = 1.5f;

        /// <summary>Most scan cells tested for a proven way leading there.</summary>
        private const int ScannedMaxJoinTests = 200;

        /// <summary>A failed search for the same target is not repeated during a walk for this long (s).</summary>
        private const float ScannedRetryDelay = 30f;

        /// <summary>A search for a target that moved is not repeated during a walk for this long (s).</summary>
        private const float ScannedMovedDelay = 3f;

        /// <summary>A last leg dropping at least this much (m), steeper than 45 degrees, goes over a ledge.</summary>
        private const float LedgeMinDrop = 1.5f;

        /// <summary>First corner of the stored path that lies on the scanned stretch.</summary>
        private int _unverifiedFromCorner;

        /// <summary>This walk has already said that its route is unverified.</summary>
        internal bool UnverifiedSpoken;

        private Vector3[] _scannedStretch;
        private Vector3 _scannedTarget;
        private float _scannedAt = float.NegativeInfinity;

        /// <summary>True while auto-walk is on the part of its route nobody has walked yet.</summary>
        internal bool OnUnverifiedStretch =>
            _ctx.LastPathUnverified && _ctx.PathCorners != null && _ctx.PathCornerIndex >= _unverifiedFromCorner;

        /// <summary>Forgets the scanned stretch (map change, or it proved to be blocked).</summary>
        internal void ClearScannedStretch()
        {
            _scannedStretch = null;
            _scannedAt = float.NegativeInfinity;
            _listStretches.Clear();
        }

        /// <summary>
        /// True when a recorded route only comes near its target from above: the
        /// graph adds a straight line from the last breadcrumb, and that line
        /// falls over an edge.
        /// </summary>
        private static bool EndsOverLedge(Vector3[] route)
        {
            if (route == null || route.Length < 2) return false;
            Vector3 last = route[route.Length - 2], target = route[route.Length - 1];
            float drop = last.y - target.y;
            return drop >= LedgeMinDrop && drop > HorizontalDistance(last, target);
        }

        /// <summary>True when a partial path stops on another level or well short of the target.</summary>
        private bool EndsShortOf(Vector3[] corners, Vector3 target)
        {
            if (corners == null || corners.Length == 0) return true;
            Vector3 end = corners[corners.Length - 1];
            return !IsOnTargetLevel(end.y, target)
                || HorizontalDistance(end, target) > SpokenGuidance.GuidePartialShortMeters;
        }

        /// <summary>
        /// Keeps a walk on the stretch it is on. The breadcrumbs it is laying right
        /// now would otherwise count as a recorded route and swap the checked line
        /// for a straight one to the target.
        /// </summary>
        private bool TryStayOnStretch(Vector3 playerPos, Vector3 target)
        {
            if (!_ctx.IsAutoWalking || !OnUnverifiedStretch || _scannedStretch == null
                || Vector3.Distance(target, _scannedTarget) > 1f
                || !TryJoinStretch(playerPos, _scannedStretch, out var corners, out int from)
                || from != 1) return false;
            _unverifiedFromCorner = from;
            StorePath(corners, target, fromTraversal: false);
            return true;
        }

        /// <summary>
        /// The proven way as far as it goes plus a scanned stretch to the target.
        /// Called only when no proven way leads all the way. The search runs from
        /// the target outwards and ends at the first place a proven way reaches.
        /// </summary>
        private bool TryScannedRoute(Vector3 playerPos, Vector3 target,
            out Vector3[] corners, out int unverifiedFrom)
        {
            corners = null;
            unverifiedFrom = 0;
            // Islands that must be crossed by warp panel or bridge have their own routes.
            if (_ctx.IsWorldmap || _ctx.Warps.WarpTwoColour || _ctx.Flowers.HasFlowerPuzzle) return false;

            bool sameTarget = Vector3.Distance(target, _scannedTarget) <= 1f;
            if (_scannedStretch != null && sameTarget
                && TryJoinStretch(playerPos, _scannedStretch, out corners, out unverifiedFrom))
                return ScannedRouteAllowed(corners, target);

            float age = Time.unscaledTime - _scannedAt;
            if ((_ctx.IsAutoWalking || _ctx.Guide.GuideActive) && age < (sameTarget ? ScannedRetryDelay : ScannedMovedDelay))
                return false;

            _scannedTarget = target;
            _scannedAt = Time.unscaledTime;
            _scannedStretch = null;
            var stretch = SearchStretch(playerPos, target);
            if (stretch == null || !TryJoinStretch(playerPos, stretch, out corners, out unverifiedFrom)
                || !ScannedRouteAllowed(corners, target))
                return false;
            _scannedStretch = stretch;
            return true;
        }

        /// <summary>The unproven stretch from the nearest place a proven way reaches to the target; null when none.</summary>
        private Vector3[] SearchStretch(Vector3 playerPos, Vector3 target)
        {
            var grid = GetFloorGrid(playerPos);
            if (grid == null) return null;

            foreach (float room in new[] { ScannedSideRoom, 0f })
            {
                int tests = 0;
                if (!grid.TryStretchTo(target, ScannedMaxLength, ScannedBudgetMs,
                        (a, b) => IsLineWalkable(a, b, room),
                        node => tests++ < ScannedMaxJoinTests && TryProvenWayTo(playerPos, node, out _),
                        out var stretch, out float length, out string why))
                {
                    DebugLogger.LogState($"NAV scanned route: none with {room:F2} m side room: {why}.");
                    continue;
                }
                DebugLogger.LogState(
                    $"NAV scanned route: {length:F0} m unproven, side room {room:F2} m, {tests} place(s) tested, " +
                    string.Join(" ", Array.ConvertAll(stretch, p => $"({p.x:F1},{p.y:F1},{p.z:F1})")));
                return stretch;
            }
            return null;
        }

        /// <summary>A failed search for the list is repeated after this long (s): a door may have opened.</summary>
        private const float ListScanRetryDelay = 8f;

        /// <summary>Exit position → the stretch found for the list (null = none) and when.</summary>
        private readonly Dictionary<Vector3, (Vector3[] Stretch, float At)> _listStretches =
            new Dictionary<Vector3, (Vector3[] Stretch, float At)>();

        /// <summary>
        /// True when auto-walk could follow the floor scan to an exit no proven way reaches. Without this the
        /// list hid the stairs from Maze of Tribulations B5 to B6 (2026-12-24): they have no NavMesh and nobody
        /// had walked them. The way to the stairs must not run through a wall: the NavMesh does not know the
        /// sealed door before them, and behind it the exit stays unlisted.
        /// </summary>
        internal bool HasScannedWay(Vector3 playerPos, Vector3 target)
        {
            if (_ctx.IsWorldmap || _ctx.Warps.WarpTwoColour || _ctx.Flowers.HasFlowerPuzzle) return false;
            bool known = _listStretches.TryGetValue(target, out var found);
            if (!known || (found.Stretch == null && Time.unscaledTime - found.At > ListScanRetryDelay))
            {
                // The search takes a few hundred milliseconds: never during a walk.
                if (_ctx.IsAutoWalking || _ctx.Guide.GuideActive) return false;
                found = (SearchStretch(playerPos, target), Time.unscaledTime);
                _listStretches[target] = found;
            }
            if (found.Stretch == null || !TryJoinStretch(playerPos, found.Stretch, out var corners, out int from)) return false;

            var proven = new Vector3[from];
            Array.Copy(corners, proven, from);
            if (!NavMeshPaths.NavMeshPathCrossesWall(proven, out string blocker)) return true;
            DebugLogger.LogState($"NAV scanned route: the way to its start is closed by {blocker}.");
            return false;
        }

        /// <summary>
        /// A way to a target the NavMesh pinned to another level: a recorded route
        /// that arrives on the target's own level, else a scanned stretch that ends
        /// on a different floor than the NavMesh path did. False when neither
        /// exists; the NavMesh path then stays (the target may just hang high).
        /// </summary>
        private bool TryRightFloorRoute(Vector3 playerPos, Vector3 target, float pinnedY,
            out Vector3[] corners, out bool walked, out int unverifiedFrom)
        {
            unverifiedFrom = -1;
            walked = false;
            if (UseTraversal() && TryProvenTraversalRoute(playerPos, target, out corners)
                && Mathf.Abs(corners[corners.Length - 2].y - target.y) < LedgeMinDrop)
            {
                walked = true;
                return true;
            }
            if (!TryScannedRoute(playerPos, target, out corners, out unverifiedFrom)) return false;
            if (Mathf.Abs(corners[corners.Length - 2].y - pinnedY) >= 1f) return true;
            DebugLogger.LogState("NAV scanned route: it ends on the same floor as the NavMesh path, not used.");
            unverifiedFrom = -1;
            return false;
        }

        /// <summary>A scanned route respects map exits and closed doors like every other route.</summary>
        private bool ScannedRouteAllowed(Vector3[] corners, Vector3 target)
        {
            bool exit = !_ctx.AutoWalkAllowExit && PathCrossesMapExit(corners);
            if (!exit && !_ctx.Flowers.PathCrossesPuzzleWall(corners, target)) return true;
            DebugLogger.LogState($"NAV scanned route: rejected, it crosses {(exit ? "a map exit" : "a closed barrier")}.");
            return false;
        }

        /// <summary>
        /// The whole route for a known stretch: from where the player stands on it,
        /// else the proven way to its start followed by all of it.
        /// </summary>
        private bool TryJoinStretch(Vector3 playerPos, Vector3[] stretch,
            out Vector3[] corners, out int unverifiedFrom)
        {
            corners = null;
            unverifiedFrom = 1;
            for (int i = stretch.Length - 2; i >= 0; i--)
            {
                Vector3 a = stretch[i], ab = stretch[i + 1] - a;
                float flat = ab.x * ab.x + ab.z * ab.z;
                float t = flat < 0.0001f ? 0f
                    : Mathf.Clamp01(((playerPos.x - a.x) * ab.x + (playerPos.z - a.z) * ab.z) / flat);
                Vector3 on = a + ab * t;
                if (HorizontalDistance(playerPos, on) > 1f || Mathf.Abs(playerPos.y - on.y) > 1f) continue;
                corners = new Vector3[stretch.Length - i];
                corners[0] = playerPos;
                Array.Copy(stretch, i + 1, corners, 1, stretch.Length - i - 1);
                return true;
            }

            if (!TryProvenWayTo(playerPos, stretch[0], out var proven)) return false;
            corners = new Vector3[proven.Length + stretch.Length - 1];
            Array.Copy(proven, corners, proven.Length);
            Array.Copy(stretch, 1, corners, proven.Length, stretch.Length - 1);
            unverifiedFrom = proven.Length;
            return true;
        }

        /// <summary>
        /// A complete NavMesh path or a proven recorded route to a place on the
        /// floor, or the place is right next to the player.
        /// </summary>
        private bool TryProvenWayTo(Vector3 playerPos, Vector3 place, out Vector3[] corners)
        {
            corners = null;
            if (HorizontalDistance(playerPos, place) <= ScannedPieceLength
                && Mathf.Abs(playerPos.y - place.y) <= 1f && IsLineWalkable(playerPos, place, 0f))
            {
                corners = new[] { playerPos, place };
                return true;
            }
            if (NavMesh.SamplePosition(place, out NavMeshHit hit, 0.6f, NavMesh.AllAreas)
                && Mathf.Abs(hit.position.y - place.y) <= 0.5f
                && _ctx.Paths.TryFindCompletePath(playerPos, hit.position, _ctx.NavPath))
            {
                corners = NavMeshPaths.CopyCorners(_ctx.NavPath);
                return corners.Length > 0;
            }
            return UseTraversal() && _ctx.Traversal.HasNodeWithin(place, 1.2f, 0.6f)
                && TryProvenTraversalRoute(playerPos, place, out corners);
        }

        /// <summary>
        /// True when no wall, step or gap lies on the straight line between two
        /// floor points, also <paramref name="sideRoom"/> metres to each side.
        /// </summary>
        private static bool IsLineWalkable(Vector3 from, Vector3 to, float sideRoom)
        {
            Vector3 dir = new Vector3(to.x - from.x, 0f, to.z - from.z);
            float length = dir.magnitude;
            if (length < 0.05f) return true;
            dir /= length;
            Vector3 side = new Vector3(dir.z, 0f, -dir.x) * sideRoom;
            for (float at = 0f; at < length - 0.05f; at += ScannedPieceLength)
            {
                float piece = Mathf.Min(ScannedPieceLength, length - at);
                Vector3 start = Vector3.Lerp(from, to, at / length);
                for (int lane = -1; lane <= 1; lane++)
                {
                    if (lane != 0 && sideRoom <= 0f) continue;
                    var probe = WallProbe.ProbeDirection(start + side * lane, dir, piece);
                    if (probe.Test == WallProbe.Test.NoStart) return false;
                    if (probe.HasObstacle && probe.Distance < piece) return false;
                }
            }
            return true;
        }
    }
}

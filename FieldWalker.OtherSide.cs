using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using static SO2RAccess.FlatGeometry;
using static SO2RAccess.NavCategory;

namespace SO2RAccess
{
    // Two ways a walk used to push against something solid until it gave up, although there was a way:
    // the object itself stands in the way of the side it is used from (stone tablet of the maze's B7:
    // stopped 2 m to its right by its own stand, four walks, log 2026-12-25 12:20), and a door that
    // became a wall while the walk was under way (B7 one-way door, same log 11:09).
    internal sealed partial class FieldWalker
    {
        /// <summary>A walk stuck this close to an object tries its other sides (m).</summary>
        private const float OtherSideReach = 3.5f;

        /// <summary>Radius of the way around the object (m).</summary>
        private const float OtherSideRing = 2.6f;

        /// <summary>Distance from the object at which the new side ends; inside the arrival radius (m).</summary>
        private const float OtherSideStand = 1.1f;

        /// <summary>The object's own body must end this far from its middle on the new side (m).</summary>
        private const float OtherSideBody = 0.4f;

        /// <summary>Steps of the way around, and how many of them lead to the opposite side.</summary>
        private const float OtherSideStepDegrees = 22.5f;
        private const int OtherSideSteps = 8;

        /// <summary>Attempts per walk.</summary>
        private const int OtherSideMaxTries = 2;

        private int _otherSideTries;

        /// <summary>True while the walk follows a way around its object; recalculations would lead straight back.</summary>
        private bool _goingRoundTarget;

        /// <summary>The closed-door set the current route was last checked against.</summary>
        private string _routeWallKey;

        /// <summary>A new or ended walk: no attempts used, no wall change seen.</summary>
        private void ResetOtherSide()
        {
            _otherSideTries = 0;
            _goingRoundTarget = false;
            _routeWallKey = null;
        }

        /// <summary>
        /// Called when the walk is stuck. Near an object it looks for another side of it that is
        /// free to stand on and has a free way there, and makes that the route.
        /// </summary>
        private bool TryOtherSide(Vector3 playerPos)
        {
            if (_ctx.AutoWalkCategoryIndex != CAT_INTERACTABLE || _ctx.AutoWalkIsFishing || _ctx.AutoWalkIsCounter
                || _otherSideTries >= OtherSideMaxTries) return false;
            Vector3 target = _ctx.AutoWalkTarget;
            if (HorizontalDistance(playerPos, target) > OtherSideReach
                || !_ctx.Planner.IsOnTargetLevel(playerPos.y, target)) return false;
            _otherSideTries++;

            List<Vector3> best = null;
            foreach (int turn in new[] { 1, -1 })
            {
                var way = WayRound(playerPos, target, turn);
                if (way != null && (best == null || way.Count < best.Count)) best = way;
            }
            if (best == null)
            {
                DebugLogger.LogState($"NAV other side: no free side of '{_ctx.AutoWalkLabel}' found.");
                return false;
            }

            Vector3 end = best[best.Count - 1];
            DebugLogger.LogState(
                $"NAV other side: '{_ctx.AutoWalkLabel}' blocked from ({playerPos.x:F1},{playerPos.z:F1}), going round to " +
                $"({end.x:F1},{end.z:F1}) in {best.Count - 1} legs, try {_otherSideTries}.");
            _ctx.PathCorners = best.ToArray();
            _ctx.PathCornerIndex = 1;
            _ctx.PathTargetAtCalc = target;
            _goingRoundTarget = true;
            _isAvoidingObstacle = false;
            _pathFirstLegValid = false;
            _fieldStuckTimer = 0f;
            _fieldLastStuckCheckPos = playerPos;
            _spatialSensor.Reset();
            return true;
        }

        /// <summary>
        /// The way around the target in one direction up to the first free side, starting at the
        /// player; null when something else blocks it. The side the player is on is not offered.
        /// </summary>
        private static List<Vector3> WayRound(Vector3 playerPos, Vector3 target, int turn)
        {
            Vector3 outward = playerPos - target;
            outward.y = 0f;
            if (outward.sqrMagnitude < 0.01f) return null;
            outward.Normalize();

            var way = new List<Vector3> { playerPos };
            for (int step = 1; step <= OtherSideSteps; step++)
            {
                Vector3 dir = Quaternion.AngleAxis(turn * step * OtherSideStepDegrees, Vector3.up) * outward;
                if (!TryFloor(target + dir * OtherSideRing, out Vector3 ring)
                    || DoorNetwork.WallBetween(way[way.Count - 1], ring)) return null;
                way.Add(ring);
                if (step < 2 || !TryFloor(target + dir * OtherSideStand, out Vector3 stand)) continue;
                if (DoorNetwork.WallBetween(ring, target + dir * OtherSideBody)) continue;
                way.Add(stand);
                return way;
            }
            return null;
        }

        private static bool TryFloor(Vector3 at, out Vector3 floor)
        {
            bool found = NavMesh.SamplePosition(at, out NavMeshHit hit, 0.6f, NavMesh.AllAreas);
            floor = hit.position;
            return found && HorizontalDistance(floor, at) < 0.4f;
        }

        /// <summary>
        /// Plans again when a door on the rest of the route has become a wall since it was planned.
        /// Returns true when the walk was ended because no way is left.
        /// </summary>
        private bool RouteAroundNewWalls(Vector3 playerPos)
        {
            string key = _ctx.Walls.CarvedBarrierKey;
            if (key == _routeWallKey) return false;
            bool first = _routeWallKey == null;
            // The NavMesh follows a moment after the walls: wait for it, then look once.
            if (!first && Time.unscaledTime < _ctx.Walls.PuzzleCarveChangedAt + PuzzleWalls.CarveSettleTime) return false;
            _routeWallKey = key;
            if (first || _isAvoidingObstacle || _ctx.PathCorners == null
                || _ctx.PathCornerIndex >= _ctx.PathCorners.Length) return false;

            var rest = new Vector3[_ctx.PathCorners.Length - _ctx.PathCornerIndex + 1];
            rest[0] = playerPos;
            System.Array.Copy(_ctx.PathCorners, _ctx.PathCornerIndex, rest, 1, rest.Length - 1);
            if (!_ctx.Walls.PathCrossesClosedBarrier(rest, out string wall)) return false;

            if (_ctx.Planner.CalculateAndStorePath(playerPos, _ctx.AutoWalkTarget,
                    allowPartial: true, isCounter: _ctx.AutoWalkIsCounter))
            {
                DebugLogger.LogState(
                    $"NAV: '{wall}' closed on the route, planned again ({_ctx.PathCorners.Length} waypoints).");
                return false;
            }
            DebugLogger.LogState($"NAV: '{wall}' closed on the route and there is no other way.");
            ScreenReader.Say(Loc.Get(_ctx.Planner.PathFailKey(false), _ctx.AutoWalkLabel));
            _ctx.Nav.CancelAutoWalk();
            return true;
        }
    }
}

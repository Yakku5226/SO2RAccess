using Il2CppGame;
using System;
using UnityEngine;
using UnityEngine.AI;

namespace SO2RAccess
{
    /// <summary>
    /// Questions to the game's NavMesh: is there a complete path, which floor does a point belong to,
    /// does a path cut through a wall. Decides nothing about routes, that is the route planner's work.
    /// </summary>
    internal sealed partial class NavMeshPaths
    {
        private readonly NavigationContext _ctx;

        /// <summary>Works on the shared navigation state in <paramref name="ctx"/>.</summary>
        public NavMeshPaths(NavigationContext ctx) => _ctx = ctx;

        /// <summary>Max distance to snap a world position onto the NavMesh surface.</summary>
        private const float NavMeshSampleRadius = 5f;

        /// <summary>
        /// Minimum Y-position change (in world units) to count as a different
        /// level: drives "(above)/(below)" labels, partial-path honesty and the
        /// floor-grid ramp logic. Typical floor height in the game is ~4 units.
        /// (The old "Went upstairs/downstairs" announcement built on this was
        /// removed 2026-09-05 — it was an elevation heuristic, not stairs.)
        /// </summary>
        internal const float FloorChangeThreshold = 2.0f;

        /// <summary>
        /// Metres before the target within which a wall hit on the final leg is
        /// taken to be the target itself (NPC body, door frame), not a wall.
        /// </summary>
        private const float TargetBodyClearance = 1.0f;

        /// <summary>
        /// Probe offsets (XZ) around the player used to overcome NavMesh
        /// fragmentation: the player's exact spot can snap to a tiny disconnected
        /// sliver even when the main walkable mesh — and a full path — is a meter
        /// or two away. We try the exact spot first, then nearby points.
        /// </summary>
        private static readonly Vector3[] _completePathProbes =
        {
            Vector3.zero,
            new Vector3( 1.5f, 0f,  0f), new Vector3(-1.5f, 0f,  0f),
            new Vector3( 0f,   0f,  1.5f), new Vector3( 0f,   0f, -1.5f),
            new Vector3( 1.5f, 0f,  1.5f), new Vector3(-1.5f, 0f,  1.5f),
            new Vector3( 1.5f, 0f, -1.5f), new Vector3(-1.5f, 0f, -1.5f),
            new Vector3( 3f,   0f,  0f), new Vector3(-3f,   0f,  0f),
            new Vector3( 0f,   0f,  3f), new Vector3( 0f,   0f, -3f),
        };

        private enum ProbeStart : byte { Unknown, Usable, Rejected }

        private readonly ProbeStart[] _probeStartStates = new ProbeStart[_completePathProbes.Length];

        private readonly Vector3[] _probeStarts = new Vector3[_completePathProbes.Length];

        private Vector3 _probeStartsFrom;

        private int  _probeStartsFrame = -1;

        private bool _probeStartsWallChecked;

        /// <summary>
        /// Samples the NavMesh at <paramref name="pos"/> with floor-awareness.
        /// First tries the full <see cref="NavMeshSampleRadius"/>. If the result
        /// snaps to a different floor (Y differs by more than
        /// <see cref="FloorChangeThreshold"/>), retries with a tight radius (1.0)
        /// to stay on the correct floor's NavMesh surface.
        /// Returns false if no NavMesh point is found at all.
        /// </summary>
        internal bool SampleNavMeshFloorAware(Vector3 pos, out NavMeshHit hit)
        {
            // First try with tight radius to prefer the correct floor.
            if (NavMesh.SamplePosition(pos, out hit, 1.0f, NavMesh.AllAreas))
            {
                if (Mathf.Abs(hit.position.y - pos.y) <= FloorChangeThreshold)
                    return true;
            }

            // Tight radius missed — try full radius.
            if (!NavMesh.SamplePosition(pos, out hit, NavMeshSampleRadius, NavMesh.AllAreas))
                return false;

            // Log when the full-radius result is on a different elevation.
            // Use the sampled NavMesh position as-is — CalculatePath will
            // determine connectivity. Overriding Y creates a position off
            // the NavMesh surface, causing PathInvalid false negatives.
            if (Mathf.Abs(hit.position.y - pos.y) > FloorChangeThreshold)
            {
                DebugLogger.LogState(
                    $"NAV: SampleNavMesh floor difference " +
                    $"(requested Y={pos.y:F1}, sampled Y={hit.position.y:F1}). " +
                    "Using sampled NavMesh position for pathfinding.");
            }

            return true;
        }

        /// <summary>
        /// Tries hard to find a COMPLETE NavMesh path from the player to the
        /// target, leaving the result in <paramref name="result"/>. Because the
        /// dungeon NavMesh is fragmented, the player's exact position can snap to
        /// a disconnected sliver; so we probe several nearby points (same floor)
        /// and accept the first snap that yields a complete path. This turns many
        /// false "no route" cases into real, reliable walks. Returns false if no
        /// probe produces a complete path.
        /// </summary>
        internal bool TryFindCompletePath(Vector3 playerPos, Vector3 targetPos,
            NavMeshPath result)
        {
            if (!SampleNavMeshFloorAware(targetPos, out NavMeshHit targetHit))
                return false;

            for (int i = 0; i < _completePathProbes.Length; i++)
            {
                if (!TryGetProbeStart(playerPos, i, out Vector3 start)) continue;

                NavMesh.CalculatePath(start, targetHit.position,
                    NavMesh.AllAreas, result);
                if (result.status == NavMeshPathStatus.PathComplete)
                {
                    if (i != 0)
                        DebugLogger.LogState(
                            $"NAV: complete path found via probe offset " +
                            $"({_completePathProbes[i].x:F1},{_completePathProbes[i].z:F1}) " +
                            "— player was snapped to a disconnected sliver.");
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// The route start for one of the <see cref="_completePathProbes"/>, false when
        /// it is off the NavMesh, on another level or behind a wall. Remembered for the
        /// same position within one frame: a list refresh asks for every target it
        /// cannot reach, and on Phynal 6F (about 24 enemies behind locked doors) the
        /// repeated wall probes were a large part of a 160 ms refresh.
        /// </summary>
        private bool TryGetProbeStart(Vector3 playerPos, int index, out Vector3 start)
        {
            if (_probeStartsFrame != Time.frameCount || _probeStartsFrom != playerPos
                || _probeStartsWallChecked != _ctx.Doors.HasColourDoors)
            {
                _probeStartsFrame       = Time.frameCount;
                _probeStartsFrom        = playerPos;
                _probeStartsWallChecked = _ctx.Doors.HasColourDoors;
                Array.Clear(_probeStartStates, 0, _probeStartStates.Length);
            }

            if (_probeStartStates[index] == ProbeStart.Unknown)
            {
                bool usable = NavMesh.SamplePosition(playerPos + _completePathProbes[index],
                        out NavMeshHit hit, 1.5f, NavMesh.AllAreas)
                    // Keep the snap on the player's own level.
                    && Mathf.Abs(hit.position.y - playerPos.y) <= FloorChangeThreshold
                    // Locked-door maps: never start on the far side of a wall.
                    && !(_ctx.Doors.HasColourDoors && DoorNetwork.WallBetween(playerPos, hit.position));
                _probeStarts[index]      = hit.position;
                _probeStartStates[index] = usable ? ProbeStart.Usable : ProbeStart.Rejected;
            }
            start = _probeStarts[index];
            return _probeStartStates[index] == ProbeStart.Usable;
        }

        /// <summary>
        /// Returns true if a COMPLETE NavMesh path connects the two positions,
        /// probing around the player to overcome NavMesh fragmentation. When a
        /// complete path exists a normal single-path walk is correct. Returns
        /// false on partial/invalid paths or any error.
        /// </summary>
        internal bool HasCompleteNavMeshPath(Vector3 playerPos, Vector3 targetPos)
        {
            try
            {
                bool complete = TryFindCompletePath(playerPos, targetPos, _ctx.NavPath);
                if (complete)
                    DebugLogger.LogState(
                        "NAV: NavMesh path is COMPLETE — using direct walk.");
                return complete;
            }
            catch (Exception ex)
            {
                DebugLogger.LogState(
                    $"NAV: HasCompleteNavMeshPath error: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// True when a wall face stands across one of the path's segments, judged
        /// by the probe the wall tones use (field profile, gated by the F11 wall
        /// audit). Each segment is probed from its start over its own length in
        /// pieces no longer than the probe's reach, with the audit's slack so a
        /// corner cut close to a wall does not count. Names the first crossing.
        /// The last <see cref="TargetBodyClearance"/> of the final leg is never a
        /// crossing: that is the target's own body (an NPC's collider on L15 sat
        /// 0.3 m before Scholarwoman1b and Nedeman 2 on 2026-09-27 and threw away
        /// good routes).
        /// </summary>
        internal static bool NavMeshPathCrossesWall(Vector3[] corners, out string blocker)
        {
            blocker = null;
            if (corners == null || corners.Length < 2) return false;
            for (int i = 0; i < corners.Length - 1; i++)
            {
                bool finalLeg = i == corners.Length - 2;
                Vector3 p = corners[i], q = corners[i + 1];
                Vector3 dir = new Vector3(q.x - p.x, 0f, q.z - p.z);
                float len = dir.magnitude;
                if (len <= WallProbe.WallAuditSlack) continue;
                dir /= len;
                for (float offset = 0f; offset < len; offset += WallProbe.MaxRange)
                {
                    float piece = Mathf.Min(WallProbe.MaxRange, len - offset);
                    if (piece <= WallProbe.WallAuditSlack) break;
                    Vector3 from = Vector3.Lerp(p, q, offset / len);
                    var r = WallProbe.ProbeDirection(from, dir, piece, describe: true);
                    if (!r.HasObstacle || r.Distance >= piece - WallProbe.WallAuditSlack) continue;
                    if (finalLeg && len - (offset + r.Distance) < TargetBodyClearance) continue;
                    blocker = $"'{r.Collider ?? "?"}'/L{r.Layer} {r.Distance:F1} m into leg {i} " +
                              $"({p.x:F1},{p.y:F1},{p.z:F1})->({q.x:F1},{q.y:F1},{q.z:F1})";
                    return true;
                }
            }
            return false;
        }

        /// <summary>Copies an IL2CPP NavMeshPath corner array into a managed array.</summary>
        internal static Vector3[] CopyCorners(NavMeshPath path)
        {
            var il = path.corners;
            var arr = new Vector3[il.Length];
            for (int i = 0; i < il.Length; i++) arr[i] = il[i];
            return arr;
        }
    }
}

using Il2CppGame;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.AI;

namespace SO2RAccess
{
    // People and things in the way: carving them out of the NavMesh, noticing that this makes the route
    // flip to and fro, detours, and telling the player what blocks the way.
    internal sealed partial class FieldWalker
    {
        /// <summary>
        /// Clears all carve-oscillation (livelock) tracking state and lifts any carve
        /// suppression so the next walk starts clean. Called on walk start, resume, and cancel.
        /// </summary>
        private void ResetLivelockState()
        {
            _lastPathFirstLegDir     = Vector3.zero;
            _pathFirstLegValid       = false;
            _pathReversalCount       = 0;
            _livelockAnchored        = false;
            _walkBestApproach        = float.MaxValue;
            _carveSuppressedForBlock = false;
            _blockCommitDeadline     = 0f;
            _ctx.Planner._preferTraversalRoute    = false;
            _carverPool.Suppress(false);
        }

        /// <summary>
        /// Records the first-leg heading of each accepted path and counts how often it
        /// REVERSES between consecutive recalcs. Carve-oscillation (a goal walled in by
        /// near-only-carved NPCs) is the only case that keeps alternating the first-leg
        /// direction toward ↔ away; a legitimate long detour keeps one stable heading.
        /// Every accepted path funnels through CalculateAndStorePathCore, so this single
        /// instrument covers every recalc site. See <see cref="HandleCarveLivelock"/>.
        /// </summary>
        internal void TrackPathStability(Vector3[] corners)
        {
            if (_ctx.IsWorldmap) return;

            Vector3 dir = Vector3.zero;
            if (corners != null && corners.Length >= 2)
            {
                dir = corners[1] - corners[0];
                dir.y = 0f;
                dir = dir.sqrMagnitude > 1e-4f ? dir.normalized : Vector3.zero;
            }

            if (_pathFirstLegValid && dir != Vector3.zero && _lastPathFirstLegDir != Vector3.zero
                && Vector3.Dot(dir, _lastPathFirstLegDir) < PathReversalDot)
            {
                _pathReversalCount++;
                _livelockAnchored = true;
                DebugLogger.LogState($"NAV livelock: first-leg reversed, count={_pathReversalCount}.");
            }

            _lastPathFirstLegDir = dir;
            _pathFirstLegValid = dir != Vector3.zero;
        }

        /// <summary>
        /// Announces an auto-walk give-up. When a physically-blocking NPC sits in the
        /// forward cone toward the target, the player is told the destination is blocked
        /// by people; otherwise the generic "path blocked" message is used.
        /// </summary>
        private void AnnounceBlockedGiveUp(Vector3 playerPos)
        {
            bool people = IsBlockedByPersonAhead(playerPos);
            ScreenReader.Say(Loc.Get(
                people ? "nav_autowalk_blocked_people" : "nav_autowalk_stuck",
                _ctx.AutoWalkLabel));
            DebugLogger.LogState($"NAV give-up: blockedByPeople={people} label='{_ctx.AutoWalkLabel}'.");
            LogBlockerProbe(playerPos);
        }

        /// <summary>
        /// Debug only: names the colliders around the player at a give-up, with
        /// "front" = the direction the walk was heading. Answers "what is this
        /// invisible wall" from the log alone, e.g. an event-only block or furniture
        /// the NavMesh does not know about.
        /// </summary>
        private void LogBlockerProbe(Vector3 playerPos)
        {
            if (!Main.DebugMode) return;
            Vector3 heading = _ctx.PathCorners != null && _ctx.PathCornerIndex < _ctx.PathCorners.Length
                ? _ctx.PathCorners[_ctx.PathCornerIndex] - playerPos
                : _ctx.AutoWalkTarget - playerPos;
            heading.y = 0f;
            if (heading.sqrMagnitude < 0.001f) heading = Vector3.forward;
            try
            {
                var r = WallProbe.ProbeAround(playerPos, heading.normalized, 3f,
                    describe: true, WallProbe.Field);
                DebugLogger.LogState(
                    $"NAV give-up probe at ({playerPos.x:F1},{playerPos.y:F1},{playerPos.z:F1}) " +
                    $"heading ({heading.normalized.x:F2},{heading.normalized.z:F2}): " +
                    $"front {r[WallProbe.Front]} | right {r[WallProbe.Right]} | " +
                    $"behind {r[WallProbe.Behind]} | left {r[WallProbe.Left]}");
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV give-up probe error: {ex.Message}");
            }
        }

        /// <summary>
        /// True if a physically-blocking NPC is in the forward cone toward the target,
        /// within <see cref="BlockProbeRange"/>. Uses the game's own ground truth:
        /// <c>FieldNpcCharacter.isPlayerObstacle</c> (or a non-empty
        /// <c>obstacleEventFunction</c>, i.e. an NPC that fires an event when bumped).
        /// Same enumeration/filter pattern as <see cref="GatherCarveTargets"/>.
        /// </summary>
        private bool IsBlockedByPersonAhead(Vector3 playerPos)
        {
            try
            {
                Vector3 dir = _ctx.AutoWalkTarget - playerPos;
                dir.y = 0f;
                if (dir.sqrMagnitude < 1e-4f) return false;
                dir.Normalize();

                var found = UnityEngine.Object.FindObjectsOfType<FieldNpcCharacter>();
                if (found == null) return false;

                foreach (var npc in found)
                {
                    if (npc == null) continue;
                    if (npc.TryCast<FieldPlayer>() != null) continue;
                    if (npc.TryCast<FieldFollowCharacter>() != null) continue;
                    if (npc.TryCast<FieldEnemy>() != null) continue;

                    Vector3 to = npc.transform.position - playerPos;
                    to.y = 0f;
                    float d = to.magnitude;
                    if (d < 0.01f || d > BlockProbeRange) continue;
                    if (Vector3.Dot(dir, to / d) < BlockAheadCos) continue; // not ahead

                    bool blk = false;
                    string ev = null;
                    // PascalCase property does the IL2CPP runtime-invoke; the lowercase
                    // backing field can read stale (same rule as IsAcquired for chests).
                    try { blk = npc.IsPlayerObstacle; } catch { }
                    try { ev = npc.obstacleEventFunction; } catch { }
                    if (blk || !string.IsNullOrEmpty(ev))
                    {
                        DebugLogger.LogState(
                            $"NAV give-up: blocking NPC '{npc.name}' d={d:F1}m " +
                            $"isPlayerObstacle={blk} evt='{ev}'.");
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV blocked-ahead error: {ex.Message}");
            }
            return false;
        }

        /// <summary>
        /// Carve-oscillation (livelock) handler. Confirms the flip-flop (alternating
        /// first-leg reversals with no genuine approach to the target), then suppresses
        /// carving for the rest of the walk and commits to the un-carved (pre-carving)
        /// route so the player heads straight at the blockers and is told the destination
        /// is blocked. Returns true if the walk was ended this frame.
        /// Called every frame from the field auto-walk update loop.
        /// </summary>
        private bool HandleCarveLivelock(Vector3 playerPos)
        {
            try
            {
                // Already committed: walk the direct route until we wedge or time out.
                if (_carveSuppressedForBlock)
                {
                    bool wedged = ModSettings.WalkAssistEnabled && _spatialSensor.IsHardWedged;
                    if (wedged || Time.time >= _blockCommitDeadline)
                    {
                        AnnounceBlockedGiveUp(playerPos);
                        _ctx.Nav.CancelAutoWalk();
                        return true;
                    }
                    return false; // keep walking; normal arrival still fires upstream if the way is clear
                }

                // Own horizontal distance to the target — the loop's targetDist is
                // float.MaxValue for different-floor targets, which would neuter the
                // best-approach guard, so compute it here (XZ works on any floor).
                float ddx = _ctx.AutoWalkTarget.x - playerPos.x;
                float ddz = _ctx.AutoWalkTarget.z - playerPos.z;
                float targetDist = Mathf.Sqrt(ddx * ddx + ddz * ddz);

                // Detours legitimately change direction — never count those as reversals.
                if (_isAvoidingObstacle)
                {
                    _livelockAnchored = false;
                    _pathReversalCount = 0;
                    return false;
                }

                // Genuine progress = beating the best approach ever achieved this walk.
                // (The player keeps re-touching the blocker line at the same distance during
                // the oscillation, so only a NEW closest distance counts — a real detour keeps
                // beating it; a walled-in goal plateaus.)
                if (targetDist < _walkBestApproach - LivelockApproachEps)
                {
                    _walkBestApproach = targetDist;
                    _livelockAnchored = false;
                    _pathReversalCount = 0;
                    return false;
                }
                if (targetDist < _walkBestApproach) _walkBestApproach = targetDist;

                if (_livelockAnchored && _pathReversalCount >= LivelockMinReversals)
                {
                    DebugLogger.LogState(
                        $"NAV livelock CONFIRMED: reversals={_pathReversalCount}, " +
                        $"bestApproach={_walkBestApproach:F1}m (no improvement). " +
                        "Suppressing carvers, committing to the direct route.");

                    _carverPool.Suppress(true);
                    _carveSuppressedForBlock = true;
                    _blockCommitDeadline = Time.time + BlockCommitTimeout;
                    _pathFirstLegValid = false; // committed; stop reversal tracking

                    // Walk a STRAIGHT LINE at the target rather than recomputing a NavMesh
                    // path. Suppressing the carvers does NOT restore the carved mesh until
                    // the next frame, so an immediate recompute still returns the loop (the
                    // player would wander off around it). A direct 2-point path presses the
                    // player into the blockers; the game's own collision stops them there and
                    // the wedge/timeout give-up fires with the blocker right ahead.
                    _ctx.PathCorners = new[] { playerPos, _ctx.AutoWalkTarget };
                    _ctx.PathCornerIndex = 1;
                    _ctx.PathRecalcTimer = 0f;
                    // fall through and walk the committed straight-line route this frame.
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV livelock error: {ex.Message}");
            }
            return false;
        }

        /// <summary>
        /// Parks carving markers on the nearest standing NPCs around the player so the
        /// NavMesh routes around them. Throttled to <see cref="CarverRefreshInterval"/>.
        /// No-op (and clears carvers) when the NPC-aware setting is off or on the world map.
        /// </summary>
        private void UpdateFieldCarvers(Vector3 playerPos)
        {
            if (_ctx.IsWorldmap || !ModSettings.NpcAwarePathfindingEnabled)
            {
                if (_carverPool.ActiveCount > 0) _carverPool.DeactivateAll();
                return;
            }

            if (_carverPool.Suppressed) return; // positions would be ignored

            // Always throttled, also while no NPC is near: the scan covers the
            // whole scene. A walk starts with the timer full, so the first
            // placement is immediate.
            _carveRefreshTimer += Time.deltaTime;
            if (_carveRefreshTimer < CarverRefreshInterval) return;
            _carveRefreshTimer = 0f;

            GatherCarveTargets(playerPos, _carveScratch);
            _carverPool.SetPositions(_carveScratch);
        }

        /// <summary>
        /// Fills <paramref name="outPositions"/> with the nearest NPC body positions
        /// within <see cref="CarveBand"/> of the player (closest first, capped to the
        /// pool size). Excludes the player, party followers, enemies, and the auto-walk
        /// goal NPC (so we never carve the destination).
        /// </summary>
        private void GatherCarveTargets(Vector3 playerPos, List<Vector3> outPositions)
        {
            outPositions.Clear();
            try
            {
                var found = UnityEngine.Object.FindObjectsOfType<FieldNpcCharacter>();
                if (found == null) return;

                var cand = new List<(Vector3 pos, float d)>();
                float bandSq = CarveBand * CarveBand;
                foreach (var npc in found)
                {
                    if (npc == null) continue;
                    if (npc.TryCast<FieldPlayer>() != null) continue;
                    if (npc.TryCast<FieldFollowCharacter>() != null) continue;
                    if (npc.TryCast<FieldEnemy>() != null) continue;

                    Vector3 p = npc.transform.position;
                    float dSq = (p - playerPos).sqrMagnitude;
                    if (dSq > bandSq) continue;
                    // Don't carve the goal NPC (or anything sitting right on it).
                    if ((p - _ctx.AutoWalkTarget).sqrMagnitude < 1.0f) continue;

                    cand.Add((p, dSq));
                }

                cand.Sort((a, b) => a.d.CompareTo(b.d));
                int n = Math.Min(cand.Count, CarverCap);
                for (int i = 0; i < n; i++) outPositions.Add(cand[i].pos);
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV carve gather error: {ex.Message}");
            }
        }

        /// <summary>
        /// Attempts to find a walkable detour point on the NavMesh to route around
        /// an obstacle blocking the current path. Tries perpendicular directions
        /// (alternating left/right) at increasing distances.
        /// Returns true if a valid detour was found and avoidance mode is active.
        /// </summary>
        private bool TryStartObstacleAvoidance(Vector3 playerPos)
        {
            // Detours lead over the NavMesh, away from a scanned stretch.
            if (_ctx.Planner.OnUnverifiedStretch) return false;

            // Determine the direction we were heading toward.
            Vector3 headingDir;
            if (_ctx.PathCorners != null && _ctx.PathCornerIndex < _ctx.PathCorners.Length)
            {
                headingDir = _ctx.PathCorners[_ctx.PathCornerIndex] - playerPos;
            }
            else
            {
                headingDir = _ctx.AutoWalkTarget - playerPos;
            }
            headingDir.y = 0f;
            if (headingDir.sqrMagnitude < 0.001f)
                return false;
            headingDir.Normalize();

            // Snap the target onto NavMesh so CalculatePath can find it.
            // Without this, different-floor targets (Y far from NavMesh surface)
            // cause PathInvalid for every candidate, making detours always fail.
            if (!_ctx.Paths.SampleNavMeshFloorAware(_ctx.AutoWalkTarget, out NavMeshHit targetHit))
            {
                DebugLogger.LogState("NAV obstacle avoidance: target not on NavMesh.");
                return false;
            }
            Vector3 navTarget = targetHit.position;

            // Perpendicular direction (right of heading).
            Vector3 rightDir = new Vector3(headingDir.z, 0f, -headingDir.x);

            _avoidanceAttempt++;

            // Build candidate directions: alternate starting left/right,
            // include diagonal-backward options to handle corners.
            Vector3[] directions;
            if (_avoidanceAttempt % 2 == 1)
            {
                directions = new[]
                {
                    rightDir, -rightDir,
                    (-headingDir + rightDir).normalized,
                    (-headingDir - rightDir).normalized,
                    -headingDir
                };
            }
            else
            {
                directions = new[]
                {
                    -rightDir, rightDir,
                    (-headingDir - rightDir).normalized,
                    (-headingDir + rightDir).normalized,
                    -headingDir
                };
            }

            float[] distances = { 3f, 5f, 8f };

            foreach (var dir in directions)
            {
                foreach (var dist in distances)
                {
                    Vector3 candidate = playerPos + dir * dist;
                    if (!NavMesh.SamplePosition(candidate, out NavMeshHit hit, 2f, NavMesh.AllAreas))
                        continue;

                    // Verify a path exists from the detour point to the destination.
                    NavMesh.CalculatePath(hit.position, navTarget, NavMesh.AllAreas, _ctx.NavPath);
                    if (_ctx.NavPath.status == NavMeshPathStatus.PathInvalid)
                        continue;
                    if (_ctx.NavPath.status == NavMeshPathStatus.PathPartial
                        && !_ctx.AutoWalkIsCounter && !_ctx.AutoWalkDifferentFloor)
                        continue;

                    // Valid detour found.
                    _avoidanceDetourTarget = hit.position;
                    _isAvoidingObstacle = true;
                    _avoidanceStartTime = Time.time;
                    _fieldLastStuckCheckPos = playerPos;
                    _fieldStuckTimer = 0f;
                    _fieldStuckRecalcAttempted = false;
                    // A detour legitimately changes heading — don't let the next stored
                    // path's reversal vs the pre-detour heading count as oscillation.
                    _pathFirstLegValid = false;
                    _pathReversalCount = 0;
                    _livelockAnchored = false;

                    DebugLogger.LogState(
                        $"NAV obstacle avoidance: detour " +
                        $"{Vector3.Distance(playerPos, hit.position):F1}m away, " +
                        $"attempt {_avoidanceAttempt}");
                    return true;
                }
            }

            DebugLogger.LogState(
                $"NAV obstacle avoidance: no valid detour found " +
                $"(tested {directions.Length * distances.Length} candidates).");
            return false;
        }

        /// <summary>
        /// Debug log only: what stands in front of a player whose auto-walk made
        /// no progress, with its parents, so the log names the object to blame.
        /// </summary>
        private void LogStuckBlocker(Vector3 playerPos, Vector3 towards)
        {
            Vector3 dir = new Vector3(towards.x - playerPos.x, 0f, towards.z - playerPos.z);
            if (dir.sqrMagnitude < 0.0001f) return;
            dir.Normalize();
            var hits = Physics.RaycastAll(playerPos + Vector3.up * DoorNetwork.DoorwayBodyHeight, dir, StuckBlockerRange,
                ~0, QueryTriggerInteraction.Ignore);
            int count = hits?.Length ?? 0;
            DebugLogger.LogState(
                $"NAV:STUCK at ({playerPos.x:F1},{playerPos.y:F1},{playerPos.z:F1}) heading ({dir.x:F2},{dir.z:F2}): {count} solid hit(s) ahead.");
            for (int i = 0; i < count; i++)
            {
                var col = hits[i].collider;
                if (col == null) continue;
                var chain = new List<string>();
                for (var t = col.transform; t != null; t = t.parent) chain.Add(t.name);
                DebugLogger.LogState(
                    $"NAV:STUCK blocker at {hits[i].distance:F1} m, layer {col.gameObject.layer}: {string.Join(" < ", chain)}");
            }
        }
    }
}

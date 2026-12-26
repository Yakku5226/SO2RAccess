using Il2CppGame;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using static SO2RAccess.FlatGeometry;
using static SO2RAccess.NavCategory;

namespace SO2RAccess
{
    internal sealed partial class WorldmapWalker
    {
        #region World Map Constants

        /// <summary>Seconds between stuck checks during world map auto-walk.</summary>
        private const float WorldmapStuckCheckInterval = 2f;

        /// <summary>
        /// Minimum distance the player must move during a stuck check interval
        /// to be considered making progress. At 2s interval, 1.5m means
        /// minimum 0.75 m/s — well below full speed (6.5 m/s) but detects
        /// stuck states faster when following raw waypoints in tight areas.
        /// </summary>
        private const float WorldmapStuckMinMove = 1.5f;

        /// <summary>Max distance to show chests on the world map.</summary>
        internal const float WorldmapChestMaxDistance = 200f;

        /// <summary>Max distance to show enemies on the world map.</summary>
        internal const float WorldmapEnemyMaxDistance = 150f;

        // --- Tight-terrain following (cave-mouth / rocky pinch threading) ---
        // The grid pathfinder already routes correctly through body-width gaps; the
        // problem was EXECUTION — full-speed waypoint following overshoots the
        // gap-centered waypoints and clips the rocks, and stuck-recovery skip-ahead
        // jumps several metres through a rock. When the player is near obstacle walls
        // we slow down and stop skipping so the player tracks the grid's thread.

        /// <summary>
        /// Layers carrying world-map obstacle walls (Col_Obstacle): Obstacle (22) +
        /// CharaWall (23) — the layers the stuck dumps and SpatialSensor both use.
        /// (The pre-validate's WmObstacleLayerMask is layer 22 only; the rocks at the
        /// Krosse Cave mouth sit on BOTH, so the tight probe checks both.)
        /// </summary>
        private const int WmTightProbeMask = (1 << 22) | (1 << 23);

        /// <summary>
        /// Radius (m) to probe for nearby obstacle walls. Within this the player is
        /// threading tight terrain and switches to precise + slow following.
        /// </summary>
        private const float WmTightProbeRadius = 2.5f;

        /// <summary>
        /// Stick magnitude (fraction of full run) applied while tight, so the player
        /// tracks the 0.5 m gap-centered waypoints instead of overshooting into rocks.
        /// </summary>
        private const float WmTightSpeedScale = 0.5f;

        /// <summary>
        /// Skip-ahead max jump while tight — small, so stuck-recovery can only hop to
        /// an immediately-adjacent waypoint, never jump metres ahead through a rock.
        /// </summary>
        private const float WmTightSkipAheadMaxDist = 1.0f;

        /// <summary>How often (frames) to re-probe for nearby walls. Cheap throttle.</summary>
        private const int WmTightProbeIntervalFrames = 6;

        #endregion

        #region World Map State

        /// <summary>Timer for world map stuck detection during auto-walk.</summary>
        internal float _wmStuckTimer;

        /// <summary>Player position at the last stuck check, for distance comparison.</summary>
        internal Vector3 _wmLastStuckCheckPos;

        /// <summary>Timer for diagnostic logging — logs once per second.</summary>
        private float _wmDiagTimer;

        /// <summary>
        /// True when the player is currently near world-map obstacle walls (threading a
        /// cave mouth / rocky pinch). Drives precise + slow waypoint following. Refreshed
        /// by <see cref="UpdateTightTerrain"/> every <see cref="WmTightProbeIntervalFrames"/>.
        /// </summary>
        internal bool WmTightTerrain;

        /// <summary>Frame counter throttling the tight-terrain wall probe.</summary>
        internal int _wmTightProbeCounter;

        /// <summary>Waypoints from CalcHeight-based A* pathfinder.</summary>
        internal Vector3[] WmPathWaypoints;

        /// <summary>Current index into WmPathWaypoints.</summary>
        private int _wmPathIndex;

        /// <summary>Number of path recalculations attempted for the current auto-walk.</summary>
        private int _wmRecalcCount;

        /// <summary>
        /// Positions where the character got stuck due to physical obstacles
        /// invisible to CalcHeight. Passed to WorldmapPathfinder on recalculation
        /// so the A* routes around these areas.
        /// </summary>
        internal List<Vector3> WmBlockedPositions = new List<Vector3>();

        /// <summary>Maximum recalculation attempts before giving up.</summary>
        private const int WmMaxRecalcAttempts = 5;

        /// <summary>Targets farther than this (m) get a "Planning a route" notice before the (freezing) plan.</summary>
        private const float WmPlanningNoticeMeters = 40f;

        #region Battle Resume State

        /// <summary>True when auto-walk was interrupted by battle and should resume.</summary>
        internal bool WmResumeActive;

        /// <summary>Saved target position for battle resume.</summary>
        private Vector3 _wmResumeTarget;

        /// <summary>Saved target label for battle resume announcement.</summary>
        private string _wmResumeLabel;

        /// <summary>Saved category index for battle resume.</summary>
        private int _wmResumeCategoryIndex;

        /// <summary>Saved live transform for battle resume (may be null).</summary>
        private Transform _wmResumeTransform;

        /// <summary>
        /// Fishing identity carried across a battle resume. Without it the
        /// resumed walk skipped the bubble-confirmed arrival (proven 2026-08-29:
        /// a battle-interrupted fishing walk announced the old false early
        /// "Arrived" — the session's one false positive).
        /// </summary>
        private bool _wmResumeIsFishing;

        /// <summary>The walk led to the parked psynard, carried across a battle resume.</summary>
        private bool _wmResumeIsPsynard;

        /// <summary>Face position (water) carried across a battle resume.</summary>
        private Vector3? _wmResumeFacePosition;

        #endregion

        /// <summary>Distance at which the next waypoint is considered reached.</summary>
        private const float WmWaypointArrivalThreshold = 1.5f;

        /// <summary>
        /// Tighter arrival threshold used when consecutive waypoints are
        /// close together, indicating a narrow area where the player must
        /// follow raw A* waypoints precisely (0.5m cell spacing).
        /// </summary>
        private const float WmGapWaypointArrivalThreshold = 0.5f;

        /// <summary>
        /// If the distance to the NEXT waypoint from the current one is
        /// below this, we're in a narrow area and use the tight threshold.
        /// </summary>
        private const float WmGapDetectionDistance = 5.0f;

        /// <summary>
        /// How many waypoints ahead to check when attempting skip-ahead
        /// stuck recovery (player may have slid past current waypoint
        /// via native wall sliding).
        /// </summary>
        private const int WmSkipAheadLookahead = 5;

        /// <summary>
        /// Maximum distance to a future waypoint for skip-ahead to trigger.
        /// </summary>
        private const float WmSkipAheadMaxDist = 3.0f;

        /// <summary>
        /// Consecutive frames that IsFieldFree returned false on the world map.
        /// Used to tolerate brief terrain transition events without cancelling auto-walk.
        /// </summary>
        internal int WmFieldFreeFailCount;

        #endregion

        #region World Map Auto-Walk Update

        /// <summary>
        /// Per-frame update for world map auto-walk. Follows pre-computed waypoints
        /// from the CalcHeight-based A* pathfinder via left stick injection.
        /// The world map's native movement pipeline reads GetPlayerControlStick()
        /// (not GetLeftStick()), so both are hooked to inject synthetic stick input.
        /// Called from Update() when _ctx.IsWorldmap is true.
        /// </summary>
        internal void UpdateWorldmapAutoWalk(FieldPlayer player, Vector3 playerPos)
        {
            // If the target has a live transform (chest, enemy), update position.
            if (_ctx.AutoWalkTransform != null)
                _ctx.AutoWalkTarget = _ctx.AutoWalkTransform.position;

            // XZ distance to final target.
            float targetDx = _ctx.AutoWalkTarget.x - playerPos.x;
            float targetDz = _ctx.AutoWalkTarget.z - playerPos.z;
            float targetDist = Mathf.Sqrt(targetDx * targetDx + targetDz * targetDz);

            // The parked psynard: from beside it to its prompt (WorldmapWalker.Boarding.cs).
            if (UpdateBoarding(playerPos, targetDist)) return;

            // --- Arrival check at final target ---
            if (_ctx.AutoWalkCategoryIndex == CAT_LOCATION)
            {
                // Locations: arrive ONLY when the game shows THIS location's "Press X to enter"
                // prompt — i.e. the player has entered the location's enter-trigger ring (a
                // navigable EventCollision distinct from the physical wall) and can actually
                // enter. Each location's ring has its own size, so a fixed distance would stop
                // too early/late; the prompt is the per-location truth. The prompt must match
                // the target: a town merely passed en route must NOT count as arrival.
                if (EnterPromptMatchesTarget())
                {
                    ArriveAtWorldmapLocation("enter prompt shown");
                    return;
                }
            }
            else
            {
                // Fishing spots (world-map Interactables): the game's own
                // fishing prompt is the truth for "close enough to fish" —
                // arrive the moment it shows, even short of the walk target,
                // but only NEAR the target: the prompt can be up at the start
                // (2026-09-09: "Arrived at Fishing spot 2" in the same frame as
                // "Walking to", 16 m away, because the bubble was showing at
                // the Krosse gate). Stands are ≤ 5 m apart and the creep adds
                // ≤ 8 m, so 12 m covers every legitimate early bubble.
                // Do NOT re-face here: the prompt is up for the player's
                // CURRENT facing, and rotating could dismiss it.
                if (_ctx.AutoWalkCategoryIndex == CAT_INTERACTABLE &&
                    FieldPromptHandler.FishPromptShowing &&
                    // The creep / shore search left the stand on purpose (a remembered
                    // bubble can lie farther out), so any bubble during it is the arrival.
                    (targetDist <= WmFishBubbleArrivalMeters || WmFishCreepActive))
                {
                    WmFishCreepActive = false;
                    _ctx.Nav.StopAutoWalk();
                    _ctx.Nav.AnnounceArrival(Loc.Get("nav_autowalk_arrived", _ctx.AutoWalkLabel));
                    DebugLogger.LogState(
                        $"NAV auto-walk arrived at '{_ctx.AutoWalkLabel}' " +
                        "(fishing prompt shown).");
                    return;
                }

                // Creep phase: the stand is reached but the bubble hasn't
                // confirmed — keep inching toward the water. Checked before
                // the arrival gate because creeping toward the water can move
                // AWAY from the stand target. Success exits via the
                // FishPromptShowing branch above.
                if (WmFishCreepActive)
                {
                    UpdateFishCreep(player, playerPos);
                    return;
                }

                bool isInteractable = _ctx.AutoWalkCategoryIndex == CAT_CHEST
                    || _ctx.AutoWalkCategoryIndex == CAT_SAVE
                    || _ctx.AutoWalkCategoryIndex == CAT_INTERACTABLE;
                float arrivalRadius = isInteractable
                    ? NavigationHandler.InteractableArrivalRadius : NavigationHandler.AutoWalkArrivalRadius;

                if (targetDist <= arrivalRadius)
                {
                    // Fishing targets: "Arrived" without the bubble is a false
                    // arrival — the game's ~5m forward probe can miss from up to
                    // arrivalRadius short of the verified stand cell. Creep onto
                    // the stand and wait for the bubble instead of announcing here
                    // (WorldmapWalker.Fishing.cs).
                    if (_ctx.AutoWalkCategoryIndex == CAT_INTERACTABLE && _ctx.AutoWalkIsFishing)
                    {
                        // The game cannot fish from a mount: its player check
                        // throws on the bunny (log 2026-09-26 15:35, 85 errors
                        // in a second) and no bubble can ever show. Say so and
                        // stop here instead of creeping and sweeping for it.
                        if (WorldmapTravel.CurrentMode() != WorldmapTravelMode.Foot)
                        {
                            EndFishArrivalMounted();
                            return;
                        }
                        BeginFishCreep(player, playerPos, targetDist);
                        return;
                    }

                    // Face the FacePosition (water center for fishing spots)
                    // before stopping — the game only raises its fishing
                    // prompt when the player FACES the water, and unlike
                    // fields nothing else re-faces the player on arrival.
                    FaceAutoWalkFacePosition(player, playerPos);
                    _ctx.Nav.StopAutoWalk();
                    _ctx.Nav.LogNpcArrivalDiagnostics(player, playerPos, targetDist);

                    string arrivalMsg = Loc.Get("nav_autowalk_arrived", _ctx.AutoWalkLabel);
                    _ctx.Nav.AnnounceArrival(arrivalMsg);
                    DebugLogger.LogState($"NAV auto-walk arrived at '{_ctx.AutoWalkLabel}'.");
                    return;
                }
            }

            // --- Movement phase: follow CalcHeight A* waypoints ---
            InjectedInput.IsWalking = true;

            // Refresh tight-terrain state (near obstacle walls?) before stuck-recovery
            // and movement use it. Throttled internally.
            UpdateTightTerrain(playerPos);

            // Stuck detection: if no progress, try recalculating path.
            _wmStuckTimer += Time.deltaTime;
            if (_wmStuckTimer >= WorldmapStuckCheckInterval)
            {
                float movedDx = playerPos.x - _wmLastStuckCheckPos.x;
                float movedDz = playerPos.z - _wmLastStuckCheckPos.z;
                float movedSq = movedDx * movedDx + movedDz * movedDz;
                if (movedSq < WorldmapStuckMinMove * WorldmapStuckMinMove)
                {
                    // Skip-ahead recovery: the player may have slid past the
                    // current waypoint via native wall sliding. Check if any
                    // future waypoint is nearby and skip to it.
                    bool skippedAhead = false;
                    if (WmPathWaypoints != null &&
                        _wmPathIndex < WmPathWaypoints.Length - 1)
                    {
                        int maxSkip = Math.Min(WmSkipAheadLookahead,
                            WmPathWaypoints.Length - _wmPathIndex - 1);
                        // In tight terrain, only hop to an immediately-adjacent waypoint —
                        // a longer jump would aim the stick metres ahead, straight through
                        // the rock the skipped waypoints were routing around.
                        float skipMax = WmTightTerrain
                            ? WmTightSkipAheadMaxDist : WmSkipAheadMaxDist;
                        for (int skip = 1; skip <= maxSkip; skip++)
                        {
                            Vector3 futureWp = WmPathWaypoints[_wmPathIndex + skip];
                            float skipDx = futureWp.x - playerPos.x;
                            float skipDz = futureWp.z - playerPos.z;
                            float skipDist = Mathf.Sqrt(skipDx * skipDx + skipDz * skipDz);
                            if (skipDist < skipMax)
                            {
                                DebugLogger.LogState(
                                    $"NAV worldmap: skip-ahead from wp {_wmPathIndex} to " +
                                    $"{_wmPathIndex + skip} (dist={skipDist:F1}).");
                                _wmPathIndex += skip;
                                skippedAhead = true;
                                break;
                            }
                        }
                    }

                    if (skippedAhead)
                    {
                        _wmLastStuckCheckPos = playerPos;
                        _wmStuckTimer = 0f;
                    }
                    // Full recalculation if skip-ahead didn't help.
                    else if (_wmRecalcCount < WmMaxRecalcAttempts)
                    {
                        _wmRecalcCount++;

                        // Record the blocked area so the pathfinder avoids it.
                        // Mark both the player position AND the current waypoint —
                        // the obstacle is somewhere between them.
                        WmBlockedPositions.Add(playerPos);
                        if (WmPathWaypoints != null && _wmPathIndex < WmPathWaypoints.Length)
                            WmBlockedPositions.Add(WmPathWaypoints[_wmPathIndex]);
                        DebugLogger.LogState(
                            $"NAV worldmap: stuck (moved {Mathf.Sqrt(movedSq):F1}). " +
                            $"Marking ({playerPos.x:F1},{playerPos.z:F1}) as blocked. " +
                            $"Recalculating path (attempt {_wmRecalcCount}, " +
                            $"{WmBlockedPositions.Count} blocked zones).");

                        LogStuckSurroundings(playerPos);

                        // If we got stuck but THIS location's enter prompt is already up, the
                        // player is in the enter-trigger ring — announce arrival rather than
                        // recalculating. Distance alone never counts as arrival (the ring, not a
                        // fixed radius, defines "close enough to enter"); a genuine stuck short of
                        // the ring falls through to recalc/unreachable below.
                        if (_ctx.AutoWalkCategoryIndex == CAT_LOCATION &&
                            EnterPromptMatchesTarget())
                        {
                            ArriveAtWorldmapLocation("enter prompt shown (stuck)");
                            return;
                        }

                        // Mode re-queried per recalc: dismounting mid-walk
                        // makes the next recalc re-plan on the foot lane.
                        // Recalc goal: locations MUST re-plan to the stored
                        // ring point (WmPathGoal), never the town-centre
                        // symbol — the centre sits INSIDE the walls, so a
                        // centre-aimed re-plan always collapses to a
                        // wall-hugging floor route (proven by goal-cell
                        // clearance logs, 2026-07-10).
                        Vector3 recalcGoal =
                            _ctx.AutoWalkCategoryIndex == CAT_LOCATION
                                ? WmPathGoal : _ctx.AutoWalkTarget;
                        if (_wmRecalcCount >= PocketStuckProof && WorldmapTravel.CurrentMode() == WorldmapTravelMode.Foot
                            && IsEnclosedOnFoot(playerPos, WmRouteGoals(recalcGoal), alreadyStuck: true))
                        {
                            WorldmapPathfinder.LastNoPathWasDisconnected = true;
                            ScreenReader.Say(Loc.Get(_ctx.Planner.PathFailKey(true), _ctx.AutoWalkLabel));
                            _ctx.Nav.CancelAutoWalk();
                            return;
                        }
                        var newPath = WorldmapPathfinder.FindPath(
                            playerPos, WmRouteGoals(recalcGoal),
                            WorldmapTravel.CurrentMode(),
                            WmBlockedPositions);
                        if (newPath != null && newPath.Length > 0)
                        {
                            WmPathWaypoints = newPath;
                            _wmPathIndex = 0;
                            // The re-plan may end on another ring point.
                            if (_ctx.AutoWalkCategoryIndex == CAT_LOCATION)
                                WmPathGoal = newPath[newPath.Length - 1];
                            _wmLastStuckCheckPos = playerPos;
                            _wmStuckTimer = 0f;
                            DebugLogger.LogState(
                                $"NAV worldmap: recalculated with {newPath.Length} waypoints.");

                            // Log first 10 waypoints of recalculated path.
                            int logCount = Math.Min(newPath.Length, 10);
                            for (int i = 0; i < logCount; i++)
                            {
                                DebugLogger.LogState(
                                    $"NAV WM RECALC wp[{i}]=({newPath[i].x:F1},{newPath[i].y:F1},{newPath[i].z:F1})");
                            }
                        }
                        else
                        {
                            DebugLogger.LogState("NAV worldmap: recalc found no path.");
                            ScreenReader.Say(Loc.Get("nav_autowalk_unreachable", _ctx.AutoWalkLabel));
                            _ctx.Nav.CancelAutoWalk();
                            return;
                        }
                    }
                    else
                    {
                        DebugLogger.LogState(
                            $"NAV worldmap: stuck after {WmMaxRecalcAttempts} recalcs. Cancelling.");
                        ScreenReader.Say(Loc.Get("nav_autowalk_unreachable", _ctx.AutoWalkLabel));
                        _ctx.Nav.CancelAutoWalk();
                        return;
                    }
                }
                _wmLastStuckCheckPos = playerPos;
                _wmStuckTimer = 0f;
            }

            // --- Waypoint following ---
            if (WmPathWaypoints == null || WmPathWaypoints.Length == 0)
            {
                // No path — fall back to straight line toward target.
                Vector3 fallbackDir = new Vector3(
                    targetDx / targetDist, 0f, targetDz / targetDist);
                ApplyWorldmapMovement(fallbackDir);
                return;
            }

            // Advance past reached waypoints. Use tighter threshold when
            // consecutive waypoints are close (narrow CharaWall gaps) so the
            // player follows clearance-adjusted waypoints precisely.
            while (_wmPathIndex < WmPathWaypoints.Length)
            {
                Vector3 wp = WmPathWaypoints[_wmPathIndex];
                float wpDx = wp.x - playerPos.x;
                float wpDz = wp.z - playerPos.z;
                float wpDist = Mathf.Sqrt(wpDx * wpDx + wpDz * wpDz);

                // Check if next waypoint is close — indicates a narrow gap.
                float threshold = WmWaypointArrivalThreshold;
                if (_wmPathIndex + 1 < WmPathWaypoints.Length)
                {
                    Vector3 next = WmPathWaypoints[_wmPathIndex + 1];
                    float nextDx = next.x - wp.x;
                    float nextDz = next.z - wp.z;
                    float nextDist = Mathf.Sqrt(nextDx * nextDx + nextDz * nextDz);
                    if (nextDist < WmGapDetectionDistance)
                        threshold = WmGapWaypointArrivalThreshold;
                }

                if (wpDist <= threshold)
                {
                    _wmPathIndex++;
                    continue;
                }
                break;
            }

            // All waypoints consumed — head straight for target.
            if (_wmPathIndex >= WmPathWaypoints.Length)
            {
                Vector3 dirToTarget = targetDist > 0.01f
                    ? new Vector3(targetDx / targetDist, 0f, targetDz / targetDist)
                    : Vector3.forward;
                ApplyWorldmapMovement(dirToTarget);
                return;
            }

            // Walk toward current waypoint.
            Vector3 currentWp = WmPathWaypoints[_wmPathIndex];
            float cwDx = currentWp.x - playerPos.x;
            float cwDz = currentWp.z - playerPos.z;
            float cwDist = Mathf.Sqrt(cwDx * cwDx + cwDz * cwDz);

            Vector3 moveDir = cwDist > 0.01f
                ? new Vector3(cwDx / cwDist, 0f, cwDz / cwDist)
                : Vector3.forward;

            ApplyWorldmapMovement(moveDir);
            NavigationHandler.UpdateCameraFollow(moveDir);

            // Diagnostic logging — once per second.
            _wmDiagTimer += Time.deltaTime;
            if (_wmDiagTimer >= 1f)
            {
                _wmDiagTimer = 0f;
                DebugLogger.LogState(
                    $"NAV WM: wp={_wmPathIndex}/{WmPathWaypoints.Length} " +
                    $"wpDist={cwDist:F1} targetDist={targetDist:F1} " +
                    $"tight={WmTightTerrain} " +
                    $"speed={(WmTightTerrain ? WmTightSpeedScale : 1f):F2} " +
                    $"pos=({playerPos.x:F1},{playerPos.y:F1},{playerPos.z:F1})");
            }
        }

        /// <summary>
        /// Applies movement on the world map via stick injection, following the grid
        /// path's heading. Runs at full speed in open terrain; in tight terrain (near
        /// obstacle walls) the stick magnitude is scaled down (<see cref="WmTightSpeedScale"/>)
        /// so the player tracks the 0.5 m gap-centered waypoints precisely instead of
        /// overshooting and clipping the rocks at a cave mouth / pinch.
        /// </summary>
        private void ApplyWorldmapMovement(Vector3 moveDir)
        {
            Vector2 stick = NavigationHandler.WorldDirToCameraStick(moveDir);
            if (WmTightTerrain)
                stick *= WmTightSpeedScale;
            InjectedInput.Stick = stick;
        }

        /// <summary>
        /// Refreshes <see cref="WmTightTerrain"/>: true when a non-trigger obstacle wall
        /// (Col_Obstacle on layers 22/23) is within <see cref="WmTightProbeRadius"/> of the
        /// player. In tight terrain the follower slows down and stops skipping waypoints so
        /// it tracks the grid's gap-centered thread precisely (e.g. threading a cave mouth)
        /// instead of overshooting into rocks. Throttled to one probe every
        /// <see cref="WmTightProbeIntervalFrames"/> frames; keeps the last value on a probe
        /// failure. Logs each enter/leave transition for diagnostics.
        /// </summary>
        internal void UpdateTightTerrain(Vector3 playerPos)
        {
            if (++_wmTightProbeCounter < WmTightProbeIntervalFrames)
                return;
            _wmTightProbeCounter = 0;

            try
            {
                var hits = UnityEngine.Physics.OverlapSphere(
                    playerPos, WmTightProbeRadius, WmTightProbeMask);
                bool tight = false;
                int wallCount = 0;
                if (hits != null)
                {
                    for (int i = 0; i < hits.Length; i++)
                    {
                        var c = hits[i];
                        if (c == null || c.isTrigger) continue;
                        tight = true;
                        wallCount++;
                    }
                }

                if (tight != WmTightTerrain)
                    DebugLogger.LogState(
                        $"NAV WM tight-terrain {(tight ? "ENTER" : "LEAVE")} " +
                        $"(walls within {WmTightProbeRadius:F1}m={wallCount}) — " +
                        $"{(tight ? "slowing + no skip-ahead" : "full speed")}.");

                WmTightTerrain = tight;
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV WM tight-probe error: {ex.Message}");
            }
        }

        #endregion

        #region World Map Location Entry

        /// <summary>
        /// Rotates the player toward the walk's FacePosition (e.g. the water
        /// center of a fishing spot) if one is set. World-map arrivals need
        /// this explicitly: the game's fishing prompt only appears while the
        /// player faces the water, and nothing else re-faces the player here.
        /// </summary>
        private void FaceAutoWalkFacePosition(FieldPlayer player, Vector3 playerPos)
        {
            if (!_ctx.AutoWalkFacePosition.HasValue || player == null) return;
            Vector3 toFace = _ctx.AutoWalkFacePosition.Value - playerPos;
            toFace.y = 0f;
            if (toFace.sqrMagnitude > 0.01f)
                player.transform.rotation =
                    Quaternion.LookRotation(toFace.normalized, Vector3.up);
        }

        /// <summary>
        /// Ends world-map auto-walk at a location: stops movement and announces arrival.
        /// Does NOT enter the location — the player decides whether to enter and presses the
        /// game's own "X to enter" button themselves (the prompt is read on appearance). Shared
        /// by the distance/prompt arrival check and the stuck-recovery fallback.
        /// </summary>
        /// <param name="reason">Short diagnostic note on what triggered arrival.</param>
        private void ArriveAtWorldmapLocation(string reason)
        {
            _ctx.Nav.StopAutoWalk();
            _ctx.Nav.AnnounceArrival(Loc.Get("nav_autowalk_arrived", _ctx.AutoWalkLabel));
            DebugLogger.LogState(
                $"NAV auto-walk arrived at '{_ctx.AutoWalkLabel}' ({reason}).");
        }

        /// <summary>
        /// Plain place name behind each world map list label ("Phynal (Dungeon)" → "Phynal"),
        /// filled by the location builder. Lets a walk or directions that only carry the
        /// label, also across a battle, compare the real name with the enter prompt.
        /// </summary>
        internal static readonly Dictionary<string, string> PlaceNameByLabel = new();

        /// <summary>
        /// True only when the world-map "Press X to enter" prompt currently on screen belongs
        /// to the location we are auto-walking to. The prompt signal is global, so this guards
        /// against a town we merely pass (e.g. Krosse City) tripping arrival for a distant target
        /// (e.g. Mountain Palace).
        /// </summary>
        private bool EnterPromptMatchesTarget() => EnterPromptMatches(_ctx.AutoWalkLabel);

        /// <summary>
        /// The same test for any destination label (spoken directions use it too). The names
        /// must be equal: one place name can contain another ("Phynal" / "Phynal Pier").
        /// Containment only counts when the prompt is not the name of a different listed
        /// place, so a prompt worded slightly differently still ends the walk.
        /// </summary>
        internal static bool EnterPromptMatches(string label)
        {
            if (!FieldPromptHandler.EnterPromptShowing) return false;

            string prompt = FieldPromptHandler.EnterPromptLabel?.Trim();
            if (string.IsNullOrEmpty(prompt) || string.IsNullOrEmpty(label))
                return false;

            bool known = PlaceNameByLabel.TryGetValue(label, out string place);
            if (!known) place = label.Trim();
            if (string.Equals(place, prompt, StringComparison.OrdinalIgnoreCase)) return true;

            if (known)
            {
                foreach (string other in PlaceNameByLabel.Values)
                    if (string.Equals(other, prompt, StringComparison.OrdinalIgnoreCase)) return false;
            }
            return place.IndexOf(prompt, StringComparison.OrdinalIgnoreCase) >= 0
                || prompt.IndexOf(place, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        #endregion

        #region World Map Route Planning (shared by auto-walk and spoken directions)

        /// <summary>
        /// Picks the real walk target for a world map item and computes the route
        /// to it — shared by auto-walk and spoken directions so both aim at the
        /// same spot. Locations route to the enter-trigger RING (where the
        /// "Press X to enter" prompt fires), never the town-centre symbol inside
        /// the walls. Fishing spots already ARE their baked, game-verified stand
        /// (<see cref="WorldmapFishingStands"/>), so they plan one route like any
        /// other target — <c>FindPath</c> itself falls from the comfort tier to the
        /// 0.50 m floor tier when it must. Leaves the route in
        /// <see cref="WmPathWaypoints"/> / <see cref="WmPathGoal"/>. Requires
        /// <see cref="NavigationContext.IsWorldmap"/>.
        /// </summary>
        internal bool PlanWorldmapRoute(ref NavItem item, Vector3 playerPos, int categoryIndex,
            ref Vector3 walkTarget)
        {
            // A long route can freeze the game for a second or two (an A* over ~1M
            // cells). Say so first — the speech starts before the freeze, so the
            // wait is at least explained.
            Vector3 flat = item.Position - playerPos;
            flat.y = 0f;
            if (flat.magnitude > WmPlanningNoticeMeters)
                ScreenReader.Say(Loc.Get("nav_wm_planning"));

            if (categoryIndex == CAT_LOCATION)
                walkTarget = ComputeEnterTriggerTarget(item.Position, item.Locality, playerPos);
            else
                _wmGoalCandidates.Clear(); // exact targets plan to one point

            // An unproven fishing stand with a proven fallback is swept end to end:
            // failing here costs nothing, the proven stand is planned next.
            _wmSweepWholeRoute = item.IsFishing && item.FishingFallback.HasValue;
            // A proven stand whose proof swept nothing gets its goal zone swept now.
            _wmSweepGoalZoneStrict = item.IsFishing && !_wmSweepWholeRoute && item.FishingGridOnlyProof;
            bool planned = _ctx.Planner.CalculateAndStorePath(playerPos, walkTarget,
                allowPartial: true, isCounter: item.IsCounterNpc);
            _wmSweepWholeRoute = false;
            _wmSweepGoalZoneStrict = false;
            if (planned) return true;

            // Fishing: the listed stand is the nearest shore point, which may sit
            // at a cliff foot the bake never proved. Retarget ONCE to the lake's
            // nearest proven stand before anyone hears a refusal (user decision
            // 2026-09-09). The callers speak the refusal only if this fails too.
            if (!item.IsFishing || !item.FishingFallback.HasValue) return false;
            Vector3 fallback = item.FishingFallback.Value;
            DebugLogger.LogState(
                $"NAV WM fishing: nearest shore point ({item.Position.x:F1},{item.Position.z:F1}) " +
                $"refused — planning to the proven stand ({fallback.x:F1},{fallback.z:F1}), " +
                $"{HorizontalDistance(playerPos, fallback):F0} m away.");
            item.Position     = fallback;
            item.FacePosition = item.FishingFallbackFace;
            item.FishingFallback = null;
            item.FishingGridOnlyProof = item.FishingFallbackGridOnly;
            walkTarget = fallback;
            _wmSweepGoalZoneStrict = item.FishingFallbackGridOnly;
            bool fallbackPlanned = _ctx.Planner.CalculateAndStorePath(playerPos, walkTarget,
                allowPartial: true, isCounter: item.IsCounterNpc);
            _wmSweepGoalZoneStrict = false;
            return fallbackPlanned;
        }

        /// <summary>Debug log only: the colliders and the terrain around the spot where a walk got stuck.</summary>
        private void LogStuckSurroundings(Vector3 playerPos)
        {
            if (!DebugLogger.Enabled) return;
            try
            {
                var stuckColliders = UnityEngine.Physics.OverlapSphere(
                    playerPos, 5f);
                if (stuckColliders != null)
                {
                    foreach (var col in stuckColliders)
                    {
                        if (col == null || col.isTrigger) continue;
                        string cName = col.gameObject?.name ?? "?";
                        int cLayer = col.gameObject?.layer ?? -1;
                        string cTag = col.gameObject?.tag ?? "?";
                        // Get closest point on collider to player
                        Vector3 closest = col.ClosestPoint(playerPos);
                        float closestDist = Vector3.Distance(playerPos, closest);
                        DebugLogger.LogState(
                            $"NAV stuck collider: name=\"{cName}\" " +
                            $"layer={cLayer} tag=\"{cTag}\" " +
                            $"closestDist={closestDist:F2} " +
                            $"closest=({closest.x:F1},{closest.y:F1},{closest.z:F1}) " +
                            $"bounds={col.bounds.size}");
                    }
                }

                // Also log CalcHeight at player pos and toward target.
                float hHere = GameUtility.CalcHeight(playerPos, out bool sHere, 50f);
                Vector3 ahead = playerPos + (_ctx.AutoWalkTarget - playerPos).normalized * 3f;
                float hAhead = GameUtility.CalcHeight(ahead, out bool sAhead, 50f);
                DebugLogger.LogState(
                    $"NAV stuck terrain: here={hHere:F2}({(sHere ? "Y" : "N")}) " +
                    $"3m ahead={hAhead:F2}({(sAhead ? "Y" : "N")}) " +
                    $"diff={Mathf.Abs(hAhead - hHere):F2}");
            }
            catch { }
        }

        #endregion

        /// <summary>Fresh stuck and fishing state for a new walk on the world map.</summary>
        internal void ResetWorldmapWalkState(Vector3 playerPos)
        {
            _wmStuckTimer        = 0f;
            _wmLastStuckCheckPos = playerPos;
            WmTightTerrain      = false;
            _wmTightProbeCounter = 0;
            WmFishCreepActive   = false;
            WmBoardingActive    = false;
        }
    }
}

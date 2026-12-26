using Il2CppGame;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using static SO2RAccess.Compass;
using static SO2RAccess.NavCategory;

namespace SO2RAccess
{
    /// <summary>
    /// Walks the player along a route on field maps, frame by frame: arrival, being stuck, the crowd in the
    /// way, and going on after a battle. Starting and stopping a walk is shared with the world map (NavigationHandler).
    /// </summary>
    internal sealed partial class FieldWalker
    {
        private readonly NavigationContext _ctx;

        /// <summary>Works on the shared navigation state in <paramref name="ctx"/>.</summary>
        public FieldWalker(NavigationContext ctx) => _ctx = ctx;

        /// <summary>Distance threshold for advancing to the next path waypoint.
        /// Set to 0.8 to account for physics-based movement via input injection
        /// (the player won't hit waypoints as precisely as transform.position did).</summary>
        private const float WaypointArrivalThreshold = 0.8f;

        /// <summary>
        /// How far an NPC must move from the last path endpoint before triggering
        /// a path recalculation (avoids recalculating for minor movement).
        /// </summary>
        private const float PathRecalcDistanceThreshold = 3f;

        /// <summary>Seconds between stuck checks during field map auto-walk.</summary>
        private const float FieldStuckCheckInterval = 2f;

        /// <summary>
        /// Minimum distance the player must move during a field stuck check interval
        /// to be considered making progress. Below this, a path recalculation is attempted.
        /// </summary>
        private const float FieldStuckMinMove = 0.5f;

        /// <summary>
        /// Maximum seconds to spend walking toward a detour point before giving up
        /// and resuming normal pathfinding.
        /// </summary>
        private const float ObstacleAvoidanceTimeout = 8f;

        /// <summary>
        /// Distance at which the detour point is considered reached during obstacle avoidance.
        /// </summary>
        private const float DetourArrivalRadius = 1.5f;

        private const float CarverRefreshInterval = 0.25f; // reposition cadence (s)
        private const float CarveSettleDelay = 0.4f;       // wait before initial carved recalc (s)
        private const float CarvePeriodicInterval = 1.0f;  // re-route cadence while carving (s)
        private const float CarveBand = 7f;        // only carve NPCs within this radius of the player (m)

        // Carve-oscillation (livelock) detection. When an auto-walk target sits behind a
        // line of blocking NPCs (e.g. an event behind a row of soldiers), the near-only
        // carvers toggle as the player moves, so the planner flip-flops the route between
        // "straight at the goal" and a big "loop around the room" — the player paces back
        // and forth forever. A baked wall never toggles, so a legitimate long detour keeps
        // ONE stable first-leg heading and the player nets genuinely closer over time. The
        // oscillation is the only case that ALTERNATES the stored path's first-leg direction
        // while best-ever approach to the target never improves. See HandleCarveLivelock.
        private const float PathReversalDot = -0.25f;   // first-leg dot below this = a reversal (~>104 deg)
        private const float LivelockApproachEps = 1.5f; // best-approach must improve by this to count as progress (m)
        private const float BlockCommitTimeout = 3f;    // s to confirm the block after committing to the direct route
        private const float BlockProbeRange = 1.8f;     // m: blocking-NPC search radius for the give-up message
        private const float BlockAheadCos = 0.5f;       // forward cone (cos ~ 60 deg) for the give-up message

        /// <summary>
        /// True once the player has reached the target and "Arrived" has been announced.
        /// In proximity-lock mode the player stays glued to the NPC until the walk is cancelled.
        /// </summary>
        private bool _autoWalkArrived;
        /// <summary>
        /// True once the proximity-lock arrival message has been spoken for this walk.
        /// A wandering NPC drifts in and out of the arrival radius while being
        /// followed — the full "Arrived ..." message must not replay on every
        /// re-catch (spoke 6 times in 4s at the Cunning Fighter, 2026-08-30).
        /// </summary>
        private bool _autoWalkArrivalAnnounced;
        /// <summary>
        /// Path-exhaustion recalcs used on the current walk. A live-transform target
        /// (NPC) that moved since the path was computed gets the path recomputed to
        /// its current position instead of a false "Could not reach"; capped so a
        /// genuinely unreachable NPC still gets an honest refusal.
        /// </summary>
        private int _pathExhaustRecalcs;
        /// <summary>Maximum path-exhaustion recalcs per walk for moving targets.</summary>
        private const int MaxPathExhaustRecalcs = 2;
        /// <summary>
        /// Maximum number of obstacle avoidance attempts before giving up entirely.
        /// Prevents infinite stuck loops when the path is truly blocked (e.g. guards).
        /// </summary>
        private const int MaxAvoidanceAttempts = 3;

        /// <summary>Timer for field map stuck detection during auto-walk.</summary>
        private float _fieldStuckTimer;

        /// <summary>Player position at the last field stuck check, for distance comparison.</summary>
        private Vector3 _fieldLastStuckCheckPos;

        /// <summary>True if a recalculation was already attempted after getting stuck. Prevents infinite recalc loops.</summary>
        private bool _fieldStuckRecalcAttempted;

        /// <summary>True while the player is walking toward a detour point to avoid an obstacle.</summary>
        private bool _isAvoidingObstacle;

        /// <summary>World-space position of the detour point the player walks to during obstacle avoidance.</summary>
        private Vector3 _avoidanceDetourTarget;

        /// <summary>Time.time when obstacle avoidance started, for timeout.</summary>
        private float _avoidanceStartTime;

        /// <summary>Increments each avoidance attempt, alternating left/right detour direction.</summary>
        private int _avoidanceAttempt;

        // Soft spatial-awareness assist: nudges the auto-walk heading around
        // NPCs/clutter the NavMesh doesn't know about, without leaving the route.
        // See SpatialSensor.cs. Foundation for a future exploration mode.
        private readonly SpatialSensor _spatialSensor = new SpatialSensor();

        // NPC-aware field pathfinding: parks invisible carving NavMeshObstacles on
        // nearby standing NPCs so NavMesh.CalculatePath routes AROUND them (the game's
        // own A* does the work — no custom steering). See NavMeshCarverPool.cs.
        // CarveOnlyStationary=false → immediate carve, matching the proven F7 POC.
        internal readonly NavMeshCarverPool CarverPool =
            new NavMeshCarverPool(CarverCap) { CarveOnlyStationary = false };
        private float _carveRefreshTimer;
        // One-shot timestamp: recompute the path once after carvers have had time to
        // cut the mesh (the initial path is computed before they exist). 0 = disarmed.
        private float _carveForceRecalcAt;
        // Periodic carve-aware recalc so the path keeps bending around the crowd the
        // player is approaching (the forced recalc only saw the start-area crowd).
        private float _carvePeriodicTimer;
        // Bounded carve recalcs on hard-wedge before falling back to the physical detour.
        private int _carveWedgeRecalcs;

        // Carve-oscillation (livelock) state — see HandleCarveLivelock / TrackPathStability.
        private Vector3 _lastPathFirstLegDir;     // first-leg heading of the currently stored path
        private bool    _pathFirstLegValid;       // false until a usable first leg exists / after a detour
        private int     _pathReversalCount;       // alternating first-leg reversals in the current window
        private bool    _livelockAnchored;        // a reversal window is open
        private float   _walkBestApproach;        // smallest XZ dist-to-target this walk; improvement = real progress
        private bool    _carveSuppressedForBlock; // committed to the un-carved (pre-carving) route for this walk
        private float   _blockCommitDeadline;     // Time.time by which the block is confirmed or we give up

        private const int CarverCap = 12;          // max NPCs carved at once
        private const int MaxCarveWedgeRecalcs = 3;        // carve recalcs per walk before detour
        private const int   LivelockMinReversals = 3;   // alternating reversals to confirm oscillation
        /// <summary>True when a field auto-walk was interrupted and may resume.</summary>
        internal bool FieldResumePending;

        /// <summary>True once a battle was detected during the pending window.</summary>
        private bool _fieldResumeBattleSeen;

        /// <summary>
        /// Consecutive frames that IsFieldFree returned false during a field
        /// auto-walk. Tolerates brief flicker (event transitions, and the
        /// post-battle return settling) so a 1-frame blip doesn't cancel the walk
        /// — in particular, it must not re-cancel a freshly resumed walk.
        /// </summary>
        internal int FieldFreeFailCount;

        /// <summary>Seconds the field has been continuously free while pending.</summary>
        private float _fieldResumeFreeTimer;

        /// <summary>Saved auto-walk target snapshot for the resume.</summary>
        private Vector3 _fieldResumeTarget;
        private string _fieldResumeLabel;
        private int _fieldResumeCategoryIndex;
        private Transform _fieldResumeTransform;
        private Vector3? _fieldResumeFacePosition;
        private bool _fieldResumeIsCounter;
        private bool _fieldResumeIsFishing;
        private CrossingKind _fieldResumeCrossing;
        private FieldmapID _fieldResumeMapId;

        /// <summary>
        /// How long (seconds) the field may stay free without a battle appearing
        /// before a pending resume is discarded as a non-battle interruption.
        /// Long enough to cover the brief encounter-transition gap before the
        /// battle scene loads.
        /// </summary>
        internal const float FieldResumeDiscardDelay = 0.6f;

        private readonly List<Vector3> _carveScratch = new List<Vector3>(CarverCap);

        /// <summary>How far ahead of a stuck player the blocking object is looked for (m).</summary>
        private const float StuckBlockerRange = 2f;

        /// <summary>
        /// One frame of a walk on a field map. Moves the player by stick input only;
        /// errors are handled by the caller, which ends the walk and says so.
        /// </summary>
        internal void UpdateFieldWalk(FieldPlayer player, Vector3 playerPos)
        {
            // If the target has a live transform (NPC, chest, marker), update
            // the target position every frame so wandering NPCs are tracked.
            if (_ctx.AutoWalkTransform != null)
                _ctx.AutoWalkTarget = _ctx.AutoWalkTransform.position;

            // Keep carving markers parked on the nearby crowd so the NavMesh
            // (and therefore every CalculateAndStorePath below) routes around them.
            UpdateFieldCarvers(playerPos);

            // Initial carved recalc: the path was computed before the carvers cut
            // the mesh, so recompute once they've settled. Disarmed after firing.
            if (_carveForceRecalcAt > 0f && Time.time >= _carveForceRecalcAt)
            {
                _carveForceRecalcAt = 0f;
                if (CarverPool.ActiveCount > 0 && !_isAvoidingObstacle
                    && !_carveSuppressedForBlock
                    && _ctx.Planner.CalculateAndStorePath(playerPos, _ctx.AutoWalkTarget,
                            allowPartial: true, isCounter: _ctx.AutoWalkIsCounter))
                {
                    DebugLogger.LogState(
                        $"NAV carve: re-routed around {CarverPool.ActiveCount} NPCs "
                        + $"({_ctx.PathCorners.Length} waypoints).");
                }
            }

            // A door may turn into a wall on the way (FieldWalker.OtherSide.cs).
            if (RouteAroundNewWalls(playerPos)) return;

            // Periodic carve-aware recalc: re-bend the path around the crowd the
            // player is NOW near (the one-shot recalc above only saw the start crowd,
            // and the moving-NPC recalc below never fires for a stationary target).
            // Keeps the route around oncoming spectators BEFORE the player wedges.
            if (CarverPool.ActiveCount > 0 && ModSettings.NpcAwarePathfindingEnabled
                && !_isAvoidingObstacle && _carveForceRecalcAt == 0f
                && !_carveSuppressedForBlock && !_goingRoundTarget)
            {
                _carvePeriodicTimer += Time.deltaTime;
                if (_carvePeriodicTimer >= CarvePeriodicInterval)
                {
                    _carvePeriodicTimer = 0f;
                    if (_ctx.Planner.CalculateAndStorePath(playerPos, _ctx.AutoWalkTarget,
                            allowPartial: true, isCounter: _ctx.AutoWalkIsCounter))
                    {
                        DebugLogger.LogState(
                            $"NAV carve: periodic re-route around {CarverPool.ActiveCount} NPCs "
                            + $"({_ctx.PathCorners.Length} wp).");
                    }
                }
            }

            // --- Check arrival at the final target (not waypoint) ---
            // Use XZ distance for same-floor targets. For different-floor targets,
            // skip the proximity arrival check entirely — arrival is handled at
            // path end (when the partial path runs out) to avoid false positives
            // when the player is directly above/below the target.
            // Re-evaluate floor difference each frame: if the player has since
            // moved to the same floor (e.g. walked upstairs), re-enable proximity
            // arrival so NPCs on the now-same floor can be reached normally.
            // Distance guard: only re-enable when the player is far enough from
            // the target in XZ that the proximity arrival check won't fire
            // immediately. Without this, climbing stairs near a target causes
            // premature arrival (Y crosses threshold while XZ is already close).
            if (_ctx.AutoWalkDifferentFloor &&
                _ctx.Planner.IsOnTargetLevel(playerPos.y, _ctx.AutoWalkTarget))
            {
                float guardDx = _ctx.AutoWalkTarget.x - playerPos.x;
                float guardDz = _ctx.AutoWalkTarget.z - playerPos.z;
                float guardDist = Mathf.Sqrt(guardDx * guardDx + guardDz * guardDz);
                if (guardDist > NavigationHandler.AutoWalkArrivalRadius * 2f)
                {
                    _ctx.AutoWalkDifferentFloor = false;
                    DebugLogger.LogState(
                        $"NAV auto-walk: player now on same floor as target " +
                        $"(playerY={playerPos.y:F1}, targetY={_ctx.AutoWalkTarget.y:F1}). " +
                        "Re-enabling proximity arrival.");
                }
            }

            float targetDx   = _ctx.AutoWalkTarget.x - playerPos.x;
            float targetDz   = _ctx.AutoWalkTarget.z - playerPos.z;
            float targetDist = _ctx.AutoWalkDifferentFloor
                ? float.MaxValue   // never trigger proximity arrival for different floors
                : Mathf.Sqrt(targetDx * targetDx + targetDz * targetDz);

            // Direction toward the actual target (for facing and proximity-lock).
            Vector3 targetDir = targetDist > 0.01f
                ? new Vector3(targetDx / targetDist, 0f, targetDz / targetDist)
                : Vector3.forward;

            // Use a tighter arrival radius for interactable objects (chests, save points)
            // that require the player to be very close to trigger interaction.
            float arrivalRadius = _ctx.Panels.IsPanelTarget(_ctx.AutoWalkTarget) ? PanelPathPuzzle.PanelArrivalRadius
                : NavigationHandler.ApproachRadius(_ctx.AutoWalkCategoryIndex, _ctx.AutoWalkCrossing);
            // Announce arrival ONLY when genuinely at the real target — never
            // while standing on a different floor than the target.
            bool atTarget = targetDist <= arrivalRadius
                && Mathf.Abs(_ctx.AutoWalkTarget.y - playerPos.y) <= NavigationHandler.ArrivalVerticalTolerance
                && _ctx.Planner.IsOnTargetLevel(playerPos.y, _ctx.AutoWalkTarget);
            if (atTarget)
            {
                // Face toward FacePosition if set (e.g. water center), else target.
                Vector3 faceDir = targetDir;
                if (_ctx.AutoWalkFacePosition.HasValue)
                {
                    Vector3 toFace = _ctx.AutoWalkFacePosition.Value - playerPos;
                    toFace.y = 0f;
                    if (toFace.sqrMagnitude > 0.01f)
                        faceDir = toFace.normalized;
                }
                player.transform.rotation = Quaternion.LookRotation(faceDir, Vector3.up);

                // Only NPCs use proximity-lock (they wander, so the player
                // follows until manually cancelled). All other targets with
                // a LiveTransform (chests, save points, markers) fully stop
                // on arrival — same as static exits.
                bool useProximityLock = _ctx.AutoWalkTransform != null
                    && _ctx.AutoWalkCategoryIndex == CAT_NPC;

                if (!useProximityLock)
                {
                    // Non-NPC target — fully stop.
                    _ctx.Nav.StopAutoWalk();

                    // --- Diagnostic dump on non-NPC arrival ---
                    _ctx.Nav.LogNpcArrivalDiagnostics(player, playerPos, targetDist);

                    // For exit-type targets, add compass direction so the player
                    // knows which way to walk to pass through the exit.
                    // Field exits now trigger naturally via Unity colliders
                    // (input injection uses the game's own movement pipeline).
                    string arrivalMsg;
                    if (_ctx.AutoWalkCrossing == CrossingKind.Talk)
                    {
                        arrivalMsg = Loc.Get("nav_autowalk_arrived_crossing_talk", _ctx.AutoWalkLabel);
                    }
                    else if (_ctx.AutoWalkCrossing == CrossingKind.None
                        && IsExitCategory(_ctx.AutoWalkCategoryIndex))
                    {
                        string compass = GetCompassDirection(playerPos, _ctx.AutoWalkTarget);
                        arrivalMsg = Loc.Get("nav_autowalk_arrived_exit",
                            _ctx.AutoWalkLabel, compass);
                    }
                    else
                    {
                        arrivalMsg = Loc.Get("nav_autowalk_arrived", _ctx.AutoWalkLabel);
                    }

                    _ctx.Nav.AnnounceArrival(arrivalMsg);
                    DebugLogger.LogState($"NAV auto-walk arrived at '{_ctx.AutoWalkLabel}'.");
                    return;
                }

                // NPC — proximity-lock mode: stop injecting input and let
                // the player stand where the game's movement left them.
                // Face the NPC so interaction button works immediately.
                if (!_autoWalkArrived)
                {
                    _autoWalkArrived     = true;
                    InjectedInput.IsWalking = false;
                    InjectedInput.Stick = Vector2.zero;

                    // Announce (and dump diagnostics) only on the FIRST catch of
                    // this walk. A wandering NPC re-enters the radius every few
                    // steps while being followed — replaying the full message
                    // each time is pure noise (6× in 4s, 2026-08-30).
                    if (!_autoWalkArrivalAnnounced)
                    {
                        _autoWalkArrivalAnnounced = true;
                        _ctx.Nav.AnnounceArrival(Loc.Get("nav_autowalk_arrived_npc", _ctx.AutoWalkLabel));
                        DebugLogger.LogState($"NAV auto-walk proximity lock '{_ctx.AutoWalkLabel}'.");

                        // --- Diagnostic dump on NPC arrival ---
                        _ctx.Nav.LogNpcArrivalDiagnostics(player, playerPos, targetDist);
                    }
                    else
                    {
                        DebugLogger.LogState(
                            $"NAV auto-walk proximity re-lock '{_ctx.AutoWalkLabel}' (silent).");
                    }

                    // Face the NPC.
                    player.transform.rotation = Quaternion.LookRotation(targetDir, Vector3.up);
                }

                // Stay stopped — don't inject any input while in proximity-lock.
                // If the NPC wanders away, the approach phase re-activates below.
                return;
            }

            // --- Approach phase ---
            _autoWalkArrived     = false;
            InjectedInput.IsWalking = true;

            // --- Field map: waypoint-based approach ---

            // Safety check: if path data is missing, cancel.
            if (_ctx.PathCorners == null || _ctx.PathCorners.Length == 0)
            {
                DebugLogger.LogState("NAV auto-walk: no path corners, cancelling.");
                _ctx.Nav.CancelAutoWalk();
                return;
            }

            // --- Obstacle avoidance: walking toward detour point ---
            if (_isAvoidingObstacle)
            {
                float detourDx = _avoidanceDetourTarget.x - playerPos.x;
                float detourDz = _avoidanceDetourTarget.z - playerPos.z;
                float detourDist = Mathf.Sqrt(detourDx * detourDx + detourDz * detourDz);
                bool timedOut = Time.time - _avoidanceStartTime > ObstacleAvoidanceTimeout;

                if (detourDist < DetourArrivalRadius || timedOut)
                {
                    // Reached detour or timed out — recalculate path from here.
                    _isAvoidingObstacle = false;
                    _fieldLastStuckCheckPos = playerPos;
                    _fieldStuckTimer = 0f;
                    _fieldStuckRecalcAttempted = false;

                    bool allowPartial = _ctx.AutoWalkIsCounter || _ctx.AutoWalkDifferentFloor;
                    if (_ctx.Planner.CalculateAndStorePath(playerPos, _ctx.AutoWalkTarget, allowPartial,
                            isCounter: _ctx.AutoWalkIsCounter))
                    {
                        DebugLogger.LogState(
                            $"NAV obstacle avoidance {(timedOut ? "timed out" : "complete")}, " +
                            $"resumed with {_ctx.PathCorners.Length} waypoints.");
                    }
                    else
                    {
                        DebugLogger.LogState("NAV obstacle avoidance: recalc failed after detour.");
                        AnnounceBlockedGiveUp(playerPos);
                        _ctx.Nav.CancelAutoWalk();
                        return;
                    }
                }
                else
                {
                    // Walk toward the detour point.
                    Vector3 detourDir = new Vector3(
                        detourDx / detourDist, 0f, detourDz / detourDist);
                    InjectedInput.Stick = NavigationHandler.WorldDirToCameraStick(detourDir);
                    NavigationHandler.UpdateCameraFollow(detourDir);
                    return;
                }
            }

            // --- Carve-oscillation (livelock) detection ---
            // When the goal is walled in by near-only-carved NPCs the route flip-flops
            // and the player paces forever. Confirm that, then suppress carving and
            // commit to the direct route so the player is told the way is blocked.
            // (While committed, HandleCarveLivelock above owns the wedge/timeout give-up
            // and the carve recalc paths below are frozen via _carveSuppressedForBlock.)
            if (HandleCarveLivelock(playerPos)) return;

            // Wedged beside an object: its own body may be in the way, another side may be free.
            if (ModSettings.WalkAssistEnabled && _spatialSensor.IsHardWedged && TryOtherSide(playerPos)) return;

            // --- Sensor-driven fast escalation ---
            // If the adaptive walk-assist sidestep has provably failed (a body is
            // wedged ahead and the widened cap still made no progress), skip the
            // NavMesh recalc — it is blind to NPCs and would just return the same
            // route through the blocker — and go straight to a physical detour.
            if (ModSettings.WalkAssistEnabled && _spatialSensor.IsHardWedged
                && !_isAvoidingObstacle && !_carveSuppressedForBlock)
            {
                // With NPC-aware carving the recalc is NO LONGER blind — the blocker
                // is a hole in the NavMesh, so a recalc CAN route around it. Try that
                // first (smooth) and only fall back to the physical detour if carving
                // is off/unavailable or we've already retried it a few times.
                bool carveActive = ModSettings.NpcAwarePathfindingEnabled
                    && CarverPool.ActiveCount > 0;
                if (carveActive && _carveWedgeRecalcs < MaxCarveWedgeRecalcs
                    && _ctx.Planner.CalculateAndStorePath(playerPos, _ctx.AutoWalkTarget,
                           allowPartial: true, isCounter: _ctx.AutoWalkIsCounter))
                {
                    _carveWedgeRecalcs++;
                    _spatialSensor.Reset();          // give the new route a chance
                    _fieldStuckTimer = 0f;
                    _fieldLastStuckCheckPos = playerPos;
                    _fieldStuckRecalcAttempted = false;
                    DebugLogger.LogState(
                        $"NAV carve: hard wedge — re-routed around {CarverPool.ActiveCount} NPCs "
                        + $"({_ctx.PathCorners.Length} wp), carve-recalc {_carveWedgeRecalcs}.");
                }
                else if (_avoidanceAttempt >= MaxAvoidanceAttempts)
                {
                    DebugLogger.LogState(
                        "NAV walk-assist: hard wedge, max avoidance attempts reached. Cancelling.");
                    AnnounceBlockedGiveUp(playerPos);
                    _ctx.Nav.CancelAutoWalk();
                    return;
                }
                else if (TryStartObstacleAvoidance(playerPos))
                {
                    DebugLogger.LogState(
                        "NAV walk-assist: hard wedge — escalated to physical detour " +
                        "(carve recalc exhausted/off).");
                    _spatialSensor.Reset(); // clear wedge so it doesn't re-fire
                }
            }

            // --- Field map stuck detection ---
            _fieldStuckTimer += Time.deltaTime;
            if (_fieldStuckTimer >= FieldStuckCheckInterval)
            {
                float movedDx = playerPos.x - _fieldLastStuckCheckPos.x;
                float movedDz = playerPos.z - _fieldLastStuckCheckPos.z;
                float movedSq = movedDx * movedDx + movedDz * movedDz;

                if (movedSq < FieldStuckMinMove * FieldStuckMinMove)
                {
                    if (_ctx.Planner.OnUnverifiedStretch)
                    {
                        GiveUpUnverifiedWalk(playerPos);
                        return;
                    }
                    if (TryOtherSide(playerPos)) return;
                    _goingRoundTarget = false;
                    if (!_fieldStuckRecalcAttempted)
                    {
                        // First stuck detection: try recalculating from current position.
                        _fieldStuckRecalcAttempted = true;
                        DebugLogger.LogState(
                            $"NAV field stuck: moved {Mathf.Sqrt(movedSq):F2} in " +
                            $"{FieldStuckCheckInterval}s. Attempting recalc.");
                        if (_ctx.PathCorners != null && _ctx.PathCornerIndex < _ctx.PathCorners.Length)
                            LogStuckBlocker(playerPos, _ctx.PathCorners[_ctx.PathCornerIndex]);

                        // A NavMesh path that walks into a wall is a NavMesh that
                        // lies about this map. The breadcrumbs were really walked,
                        // so the rest of this walk trusts them first.
                        if (!_ctx.LastPathFromTraversal && !_ctx.Planner.PreferTraversalRoute
                            && !_ctx.AutoWalkIsCounter && _ctx.Planner.UseTraversal())
                        {
                            _ctx.Planner.PreferTraversalRoute = true;
                            DebugLogger.LogState(
                                "NAV field stuck on a NavMesh path: retrying on the recorded breadcrumb route.");
                        }

                        bool allowPartial = _ctx.AutoWalkIsCounter || _ctx.AutoWalkDifferentFloor;
                        if (_ctx.Planner.CalculateAndStorePath(playerPos, _ctx.AutoWalkTarget, allowPartial,
                                isCounter: _ctx.AutoWalkIsCounter))
                        {
                            DebugLogger.LogState(
                                $"NAV field stuck recalc OK: {_ctx.PathCorners.Length} waypoints" +
                                (_ctx.LastPathFromTraversal ? " (breadcrumb route)." : " (NavMesh)."));
                        }
                        else
                        {
                            DebugLogger.LogState("NAV field stuck recalc failed. Cancelling.");
                            AnnounceBlockedGiveUp(playerPos);
                            _ctx.Nav.CancelAutoWalk();
                            return;
                        }
                    }
                    else
                    {
                        // Committed to the un-carved route after a confirmed carve
                        // oscillation — the blockers are people, so give up here
                        // instead of detouring around them.
                        if (_carveSuppressedForBlock)
                        {
                            AnnounceBlockedGiveUp(playerPos);
                            _ctx.Nav.CancelAutoWalk();
                            return;
                        }

                        // Recalc didn't help — try obstacle avoidance detour.
                        // Give up after MaxAvoidanceAttempts to prevent infinite
                        // stuck loops (e.g. guards blocking the path).
                        if (_avoidanceAttempt >= MaxAvoidanceAttempts)
                        {
                            DebugLogger.LogState(
                                $"NAV field stuck: max avoidance attempts " +
                                $"({MaxAvoidanceAttempts}) reached. Cancelling.");
                            AnnounceBlockedGiveUp(playerPos);
                            _ctx.Nav.CancelAutoWalk();
                            return;
                        }

                        if (TryStartObstacleAvoidance(playerPos))
                        {
                            DebugLogger.LogState(
                                $"NAV field stuck after recalc — starting obstacle avoidance " +
                                $"(attempt {_avoidanceAttempt}).");
                        }
                        else
                        {
                            // No walkable detour found — give up.
                            DebugLogger.LogState(
                                $"NAV field stuck after recalc, no detour available. Cancelling.");
                            AnnounceBlockedGiveUp(playerPos);
                            _ctx.Nav.CancelAutoWalk();
                            return;
                        }
                    }
                }
                else
                {
                    // Making progress — reset the recalc flag.
                    // Do NOT reset _avoidanceAttempt here: a detour that moves
                    // the player slightly counts as "progress" but doesn't mean
                    // the path is unblocked. The counter resets on new auto-walks.
                    _fieldStuckRecalcAttempted = false;
                }

                _fieldLastStuckCheckPos = playerPos;
                _fieldStuckTimer = 0f;
            }

            // --- Recalculate path for moving NPCs ---
            if (_ctx.AutoWalkTransform != null)
            {
                _ctx.PathRecalcTimer += Time.deltaTime;
                if (_ctx.PathRecalcTimer >= NavigationHandler.PathRecalcInterval)
                {
                    _ctx.PathRecalcTimer = 0f;
                    // Re-route only when the target itself has moved since the
                    // path was computed. Comparing against the path's LAST
                    // CORNER instead killed every partial-path walk (chest on a
                    // ledge, marker up a cliff): the path end is always far from
                    // such a target, so the recalc — which then ran WITHOUT
                    // allowPartial — failed and spoke "Lost path" within a second.
                    float endDx = _ctx.AutoWalkTarget.x - _ctx.PathTargetAtCalc.x;
                    float endDz = _ctx.AutoWalkTarget.z - _ctx.PathTargetAtCalc.z;
                    float endDist = Mathf.Sqrt(endDx * endDx + endDz * endDz);

                    if (endDist > PathRecalcDistanceThreshold)
                    {
                        if (_ctx.Planner.CalculateAndStorePath(playerPos, _ctx.AutoWalkTarget,
                                allowPartial: true, isCounter: _ctx.AutoWalkIsCounter))
                        {
                            DebugLogger.LogState(
                                $"NAV path recalculated: {_ctx.PathCorners.Length} waypoints " +
                                $"(NPC moved {endDist:F1} units)");
                        }
                        else
                        {
                            ScreenReader.Say(Loc.Get("nav_autowalk_lost_path", _ctx.AutoWalkLabel));
                            _ctx.Nav.CancelAutoWalk();
                            return;
                        }
                    }
                }
            }

            // --- Follow the current waypoint ---
            // If the NavMesh path was fully traversed but the proximity
            // arrival check above didn't trigger, the target is beyond
            // the NavMesh edge.
            if (_ctx.PathCornerIndex >= _ctx.PathCorners.Length)
            {
                // Live-transform rescue: the target may simply have MOVED since
                // this path was computed (wandering NPC) — recompute to its
                // current position instead of a false "Could not reach" (proven
                // at the Lacuer Youth, 2026-08-30: NPC 4m from the stale goal).
                // The initial approach is capped so a genuinely unreachable NPC
                // still gets an honest refusal; the FOLLOW phase (after the
                // first catch) recalcs without a cap — short 2-corner paths to
                // a walker exhaust every few steps, and the stuck detector
                // already guards against chasing an unreachable target.
                if (_ctx.AutoWalkTransform != null
                    && (_autoWalkArrivalAnnounced
                        || _pathExhaustRecalcs < MaxPathExhaustRecalcs))
                {
                    if (!_autoWalkArrivalAnnounced) _pathExhaustRecalcs++;
                    bool rescued = false;
                    try
                    {
                        rescued = _ctx.Planner.CalculateAndStorePath(playerPos, _ctx.AutoWalkTarget,
                            allowPartial: true, isCounter: _ctx.AutoWalkIsCounter);
                    }
                    catch (Exception ex)
                    {
                        DebugLogger.LogState(
                            $"NAV auto-walk: exhaust-recalc error: {ex.Message}");
                    }
                    if (rescued)
                    {
                        DebugLogger.LogState(
                            $"NAV auto-walk: path exhausted for '{_ctx.AutoWalkLabel}' " +
                            $"but target moved — recomputed to live position " +
                            $"({_ctx.AutoWalkTarget.x:F1},{_ctx.AutoWalkTarget.z:F1}), " +
                            (_autoWalkArrivalAnnounced
                                ? "follow phase (uncapped)."
                                : $"attempt {_pathExhaustRecalcs} of {MaxPathExhaustRecalcs}."));
                        return;
                    }
                    DebugLogger.LogState(
                        $"NAV auto-walk: exhaust-recalc to live position failed " +
                        $"for '{_ctx.AutoWalkLabel}' — falling through to honest stop.");
                }

                // Path exhausted but proximity check didn't fire.
                // With input injection, event triggers and map exits fire
                // naturally via Unity colliders as the player walks through.
                // Just stop and announce — the game handles transitions.
                _ctx.Nav.StopAutoWalk();

                // Face toward FacePosition if set (e.g. water center), else target.
                Vector3 exhaustFaceDir = targetDir;
                if (_ctx.AutoWalkFacePosition.HasValue)
                {
                    Vector3 toFace = _ctx.AutoWalkFacePosition.Value - playerPos;
                    toFace.y = 0f;
                    if (toFace.sqrMagnitude > 0.01f)
                        exhaustFaceDir = toFace.normalized;
                }
                player.transform.rotation = Quaternion.LookRotation(exhaustFaceDir, Vector3.up);

                // Only claim arrival if the player is genuinely at the real
                // target. If the NavMesh path simply ran out short of it
                // (disconnected surface / different floor), say so honestly
                // instead of falsely reporting arrival.
                bool reallyArrived = IsAtRealTarget(playerPos,
                    out float exhHoriz, out float exhVert);
                int meters = Mathf.RoundToInt(exhHoriz);
                string compass = GetCompassDirection(playerPos, _ctx.AutoWalkTarget);
                if (reallyArrived)
                    _ctx.Nav.AnnounceArrival(Loc.Get("nav_autowalk_arrived", _ctx.AutoWalkLabel));
                else
                    _ctx.Nav.AnnounceArrival(CannotReachMessage(playerPos, exhHoriz, exhVert));
                Vector3 fwd = player.transform.forward;
                DebugLogger.LogState(
                    $"NAV auto-walk: path exhausted for '{_ctx.AutoWalkLabel}'. " +
                    $"reallyArrived={reallyArrived} vertGap={exhVert:F1}. " +
                    $"{meters}m {compass}. " +
                    $"player=({playerPos.x:F2},{playerPos.y:F2},{playerPos.z:F2}), " +
                    $"target=({_ctx.AutoWalkTarget.x:F2},{_ctx.AutoWalkTarget.y:F2},{_ctx.AutoWalkTarget.z:F2}), " +
                    $"facing=({fwd.x:F2},{fwd.y:F2},{fwd.z:F2}), " +
                    $"targetDir=({targetDir.x:F2},{targetDir.y:F2},{targetDir.z:F2})");
                return;
            }

            Vector3 waypoint = _ctx.PathCorners[_ctx.PathCornerIndex];
            float wpDx   = waypoint.x - playerPos.x;
            float wpDz   = waypoint.z - playerPos.z;
            float wpDist = Mathf.Sqrt(wpDx * wpDx + wpDz * wpDz);

            // Advance to the next waypoint if close enough to the current one.
            // Between chests each corner is really walked to, not cut (FieldRoutePlanner.Chests.cs).
            // Beside and on the floor panels of the maze's B10 every corner counts, the last one too.
            bool exactCorner = _ctx.Planner.PathAvoidsPanels || _ctx.Panels.IsPanelTarget(_ctx.AutoWalkTarget)
                || (_ctx.Planner.PathBentAroundChests && _ctx.PathCornerIndex < _ctx.PathCorners.Length - 1);
            if (wpDist <= (exactCorner ? FieldRoutePlanner.ChestWaypointThreshold : WaypointArrivalThreshold))
            {
                _ctx.PathCornerIndex++;
                if (_ctx.PathCornerIndex >= _ctx.PathCorners.Length)
                {
                    // Counter NPCs: the partial path ends at the counter, not
                    // the NPC. Stop and announce arrival — but only when the
                    // path really ended within reach. A partial path can also
                    // end on a different island (Field of Wisdom switches,
                    // 2026-09-28: "Arrived at Switch" 30 m away from it).
                    if (_ctx.AutoWalkIsCounter)
                    {
                        _ctx.Nav.StopAutoWalk();
                        // Face the NPC behind the counter.
                        Vector3 toNpc = _ctx.AutoWalkTarget - playerPos;
                        toNpc.y = 0f;
                        if (toNpc.sqrMagnitude > 0.01f)
                            player.transform.rotation =
                                Quaternion.LookRotation(toNpc.normalized, Vector3.up);

                        float counterVert = _ctx.AutoWalkTarget.y - playerPos.y;
                        float counterHoriz = toNpc.magnitude;
                        bool inReach = counterHoriz <= FieldRoutePlanner.CounterReachRadius
                            && Mathf.Abs(counterVert) <= NavigationHandler.ArrivalVerticalTolerance;
                        _ctx.Nav.AnnounceArrival(inReach
                            ? Loc.Get("nav_autowalk_arrived_npc", _ctx.AutoWalkLabel)
                            : CannotReachMessage(playerPos, counterHoriz, counterVert));
                        DebugLogger.LogState(
                            $"NAV auto-walk counter path ended for '{_ctx.AutoWalkLabel}': " +
                            $"inReach={inReach} horiz={counterHoriz:F1}m vert={counterVert:F1}m " +
                            $"(reach radius {FieldRoutePlanner.CounterReachRadius}m).");
                        return;
                    }

                    // Different floor: the partial path has ended short of a
                    // target on another level. This is NOT an arrival — be
                    // honest. (Only the rare case where the player genuinely
                    // ended up next to the target counts as arrival.)
                    if (_ctx.AutoWalkDifferentFloor)
                    {
                        _ctx.Nav.StopAutoWalk();

                        if (IsAtRealTarget(playerPos, out float dfHoriz,
                            out float dfVert))
                        {
                            _ctx.Nav.AnnounceArrival(
                                Loc.Get("nav_autowalk_arrived", _ctx.AutoWalkLabel));
                        }
                        else
                        {
                            int meters = Mathf.RoundToInt(dfHoriz);
                            string compass =
                                GetCompassDirection(playerPos, _ctx.AutoWalkTarget);
                            string key = dfVert > 0f
                                ? "nav_autowalk_cannot_reach_above"
                                : "nav_autowalk_cannot_reach_below";
                            // Floor-grid hint: does the map's floor shape
                            // offer a route, and where does it start climbing?
                            string hint = _ctx.Planner.FloorGridRouteHint(playerPos, _ctx.AutoWalkTarget, dfVert > 0f);
                            string message = Loc.Get(key, _ctx.AutoWalkLabel, meters.ToString(), compass);
                            _ctx.Nav.AnnounceArrival(hint.Length > 0 ? message + " " + hint : message);
                        }
                        DebugLogger.LogState(
                            $"NAV auto-walk partial path ended for '{_ctx.AutoWalkLabel}' " +
                            $"(playerY={playerPos.y:F1}, targetY={_ctx.AutoWalkTarget.y:F1}).");
                        return;
                    }

                    // Normal targets: will be caught by arrival check next frame.
                    // Stop injecting to let the game settle the player naturally.
                    InjectedInput.Stick = Vector2.zero;
                    return;
                }
                waypoint = _ctx.PathCorners[_ctx.PathCornerIndex];
                wpDx   = waypoint.x - playerPos.x;
                wpDz   = waypoint.z - playerPos.z;
                wpDist = Mathf.Sqrt(wpDx * wpDx + wpDz * wpDz);
            }

            // --- Input injection: set synthetic stick direction ---
            // Calculate world-space direction toward the current waypoint,
            // convert to camera-relative stick, and inject via GetLeftStick postfix.
            // The game's own movement pipeline handles physics, colliders,
            // animations, triggers, and party AI — no manual position setting.
            {
                Vector3 moveDir = wpDist > 0.01f
                    ? new Vector3(wpDx / wpDist, 0f, wpDz / wpDist)
                    : Vector3.forward;

                // Soft spatial-awareness assist: nudge the heading around nearby
                // NPCs/clutter that aren't in the NavMesh. The cap is gentle in
                // the open and widens when wedged, so the player keeps heading to
                // the same waypoint/destination. The target transform is excluded
                // so we never steer away from the NPC/chest we're walking toward.
                // The sensor logs its own throttled WALK-ASSIST diagnostic.
                if (ModSettings.WalkAssistEnabled)
                {
                    moveDir = _spatialSensor.Steer(playerPos, moveDir,
                        _ctx.AutoWalkTransform, out bool _);
                }

                Vector2 walkStick = NavigationHandler.WorldDirToCameraStick(moveDir);
                if (ModSettings.WalkAssistEnabled)
                    walkStick *= _spatialSensor.LastSpeedScale; // slow while threading a wedge
                InjectedInput.Stick = walkStick;

                // Camera follow: gently rotate camera to face the walking direction.
                NavigationHandler.UpdateCameraFollow(moveDir);
            }
        }

        /// <summary>A new or resumed walk: nothing has been reached or announced yet.</summary>
        internal void ResetArrival()
        {
            _autoWalkArrived          = false;
            _autoWalkArrivalAnnounced = false;
            _pathExhaustRecalcs       = 0;
        }

        /// <summary>
        /// Arms NPC-aware carving for a new walk: carvers are placed on the first field-update frame
        /// (UpdateFieldCarvers), then the path is recomputed once they've cut the mesh
        /// (the first path was computed on the un-carved mesh). World map excluded.
        /// </summary>
        internal void ArmForNewWalk()
        {
            _spatialSensor.Reset(); // fresh wedge/obstacle state for this walk

            _carveRefreshTimer  = CarverRefreshInterval; // first placement at once
            _carvePeriodicTimer = 0f;
            _carveWedgeRecalcs  = 0;
            _carveForceRecalcAt = (!_ctx.IsWorldmap && ModSettings.NpcAwarePathfindingEnabled)
                ? Time.time + CarveSettleDelay
                : 0f;

            // Fresh carve-oscillation (livelock) state for this walk.
            ResetLivelockState();
        }

        /// <summary>
        /// Closes the holes cut around people. They serve a running walk only; left behind
        /// they make targets look unreachable, and a new map must never inherit them.
        /// </summary>
        internal void RemoveCarvers() => CarverPool.DeactivateAll();

        /// <summary>The walk was cancelled: forgets everything about it.</summary>
        internal void ForgetWalk()
        {
            _autoWalkArrived           = false;
            _fieldStuckTimer           = 0f;
            _fieldStuckRecalcAttempted = false;
            _isAvoidingObstacle        = false;
            _avoidanceAttempt          = 0;
            _carveForceRecalcAt        = 0f;
            _carveRefreshTimer         = 0f;
            _carvePeriodicTimer        = 0f;
            _carveWedgeRecalcs         = 0;
            ResetOtherSide();
            // Clear livelock state + lift carve suppression so the next walk carves again.
            ResetLivelockState();
        }

        /// <summary>The walk ended at its target.</summary>
        internal void EndWalk()
        {
            _isAvoidingObstacle = false;
            RemoveCarvers();
            _spatialSensor.Reset();
        }

        /// <summary>Fresh stuck and obstacle state for a walk on a field map.</summary>
        internal void ResetFieldWalkState(Vector3 playerPos)
        {
            _fieldStuckTimer            = 0f;
            _fieldLastStuckCheckPos     = playerPos;
            _fieldStuckRecalcAttempted  = false;
            _isAvoidingObstacle         = false;
            _avoidanceAttempt           = 0;
            ResetOtherSide();
            // The sensor's stuck clock runs on through a battle: without this a resumed
            // walk counted as wedged at once and began with a detour (log 2026-12-23).
            _spatialSensor.Reset();
        }

        /// <summary>
        /// Ends a walk that got stuck on its scanned stretch: nothing vouches for
        /// that way, so it is given up at once and not offered again.
        /// </summary>
        private void GiveUpUnverifiedWalk(Vector3 playerPos)
        {
            DebugLogger.LogState(
                $"NAV scanned route: stuck on the unverified stretch, corner {_ctx.PathCornerIndex} of {_ctx.PathCorners.Length}. Stopping.");
            LogStuckBlocker(playerPos, _ctx.PathCorners[Mathf.Min(_ctx.PathCornerIndex, _ctx.PathCorners.Length - 1)]);
            LogBlockerProbe(playerPos);
            ScreenReader.Say(Loc.Get("nav_autowalk_unverified_stuck", _ctx.AutoWalkLabel));
            _ctx.Planner.ClearScannedStretch();
            _ctx.Nav.CancelAutoWalk();
        }

        /// <summary>
        /// Builds the honest "cannot reach {label}, N meters {compass}" message for
        /// the current auto-walk target, picking the above/below variant when the
        /// vertical gap exceeds <see cref="NavigationHandler.ArrivalVerticalTolerance"/>.
        /// </summary>
        private string CannotReachMessage(Vector3 playerPos, float horizDist, float vertGap)
        {
            string key = Mathf.Abs(vertGap) <= NavigationHandler.ArrivalVerticalTolerance
                ? "nav_autowalk_cannot_reach"
                : (vertGap > 0f ? "nav_autowalk_cannot_reach_above"
                                : "nav_autowalk_cannot_reach_below");
            return Loc.Get(key, _ctx.AutoWalkLabel,
                Mathf.RoundToInt(horizDist).ToString(),
                GetCompassDirection(playerPos, _ctx.AutoWalkTarget));
        }

        /// <summary>
        /// The SINGLE authority for "is the player actually AT the navigation
        /// target". Measures distance to the REAL final target — the chest/NPC
        /// itself, never a multi-segment bridge waypoint — in full 3D: within the
        /// arrival radius horizontally AND on the same vertical level. This is
        /// what prevents false "arrived" reports when a path stops short of, or
        /// above/below, the real target.
        /// </summary>
        /// <param name="playerPos">Current player position.</param>
        /// <param name="horizDist">Out: horizontal (XZ) distance to the real target.</param>
        /// <param name="vertGap">Out: signed vertical gap (target.y - player.y).</param>
        private bool IsAtRealTarget(Vector3 playerPos, out float horizDist, out float vertGap)
        {
            Vector3 real = _ctx.AutoWalkTarget;
            float dx = real.x - playerPos.x;
            float dz = real.z - playerPos.z;
            horizDist = Mathf.Sqrt(dx * dx + dz * dz);
            vertGap = real.y - playerPos.y;

            bool isInteractable = _ctx.AutoWalkCategoryIndex == CAT_CHEST
                || _ctx.AutoWalkCategoryIndex == CAT_SAVE
                || _ctx.AutoWalkCategoryIndex == CAT_INTERACTABLE;
            float radius = isInteractable
                ? NavigationHandler.InteractableArrivalRadius : NavigationHandler.AutoWalkArrivalRadius;

            return horizDist <= radius
                && Mathf.Abs(vertGap) <= NavigationHandler.ArrivalVerticalTolerance
                && _ctx.Planner.IsOnTargetLevel(playerPos.y, real);
        }
    }
}

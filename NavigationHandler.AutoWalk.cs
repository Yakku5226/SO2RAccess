using HarmonyLib;
using Il2CppGame;
using MelonLoader;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

namespace SO2RAccess
{
    public partial class NavigationHandler
    {
        #region Field Battle-Resume State

        // Mirrors the world map battle-resume (see NavigationHandler.Worldmap.cs),
        // but field maps get interrupted by many things that are NOT battles
        // (dialogue, cutscenes, menus). So a saved resume is only "pending" until
        // its cause is classified: it resumes after a battle, and is discarded for
        // every other interruption (see UpdateFieldResume / ResumeFieldAutoWalk).

        /// <summary>True when a field auto-walk was interrupted and may resume.</summary>
        private bool _fieldResumePending;

        /// <summary>True once a battle was detected during the pending window.</summary>
        private bool _fieldResumeBattleSeen;

        /// <summary>
        /// Consecutive frames that IsFieldFree returned false during a field
        /// auto-walk. Tolerates brief flicker (event transitions, and the
        /// post-battle return settling) so a 1-frame blip doesn't cancel the walk
        /// — in particular, it must not re-cancel a freshly resumed walk.
        /// </summary>
        private int _fieldFreeFailCount;

        /// <summary>Seconds the field has been continuously free while pending.</summary>
        private float _fieldResumeFreeTimer;

        /// <summary>Saved auto-walk target snapshot for the resume.</summary>
        private Vector3 _fieldResumeTarget;
        private string _fieldResumeLabel;
        private int _fieldResumeCategoryIndex;
        private Transform _fieldResumeTransform;
        private Vector3? _fieldResumeFacePosition;
        private bool _fieldResumeIsCounter;
        private FieldEventCollision _fieldResumeEventRef;
        private Bounds? _fieldResumeTriggerBounds;
        private bool _fieldResumeIsFishing;
        private FieldmapID _fieldResumeMapId;

        /// <summary>
        /// How long (seconds) the field may stay free without a battle appearing
        /// before a pending resume is discarded as a non-battle interruption.
        /// Long enough to cover the brief encounter-transition gap before the
        /// battle scene loads.
        /// </summary>
        private const float FieldResumeDiscardDelay = 0.6f;

        #endregion

        /// <summary>
        /// Starts auto-walking to the currently highlighted navigation item.
        /// Calculates a NavMesh path to the target and walks along waypoints via Update().
        /// Announces an error and aborts if no path can be found.
        /// Called by the walk key (ModKeys.NavAutoWalkToggle) and the gamepad
        /// overlay's stick-up gesture.
        /// </summary>
        public void AutoWalkTo()
        {
            if (!_isOpen) return;
            if (AnnounceReplacedSelection()) return;
            var cat = _categories[_currentCategoryIndex];
            if (cat.Count == 0 || _currentItemIndex >= cat.Count) return;

            // A new explicit walk supersedes any pending battle-resume.
            ClearFieldResume();

            var item = cat[_currentItemIndex];

            // Allow the hard map-exit barrier to be bypassed ONLY when the target
            // itself is an exit (the player explicitly wants to walk through it).
            _autoWalkAllowExit = IsExitCategory(_currentCategoryIndex);

            // Flying is kept apart from walking: a mounted party gets the flight
            // driver (NavigationHandler.Psynard.cs), never the route planner or
            // the walking stick injection.
            if (_isWorldmap && FieldState.IsRidingPsynard())
            {
                if (!FieldState.TryGetControlPosition(out Vector3 mountPos))
                {
                    ScreenReader.Say(Loc.Get("nav_not_in_field"));
                    return;
                }
                StartAutoFly(item, mountPos);
                return;
            }

            // Calculate a NavMesh path before committing to the walk.
            Vector3 playerPos;
            try
            {
                var p = FieldManager.Instance?.GetControlPlayer();
                if (p == null)
                {
                    ScreenReader.Say(Loc.Get("nav_not_in_field"));
                    return;
                }
                playerPos = p.transform.position;
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV AutoWalkTo: player fetch failed: {ex.Message}");
                ScreenReader.Say(Loc.Get("nav_not_in_field"));
                return;
            }

            // Cross-area routing is handled inside CalculateAndStorePath
            // (complete NavMesh path, else recorded traversal).
            // Accept partial NavMesh paths when the target is behind a barrier
            // (counter NPCs), on a different floor, or on a disconnected NavMesh
            // surface that passed IsReachable (e.g. nearby exit with small Y gap).
            // Always allow partial — IsReachable already filtered truly unreachable
            // targets. Refusing partial here would block items that passed the filter.
            // For world-map locations, walk to the enter-trigger RING (where the
            // "Press X to enter" prompt fires), not the location centre — so the
            // pathfinder keeps the model wall impassable and still reaches the entrance.
            Vector3 walkTarget = item.Position;
            // Live-transform targets (NPCs): path to where the target IS, not where
            // it stood when the list was built — a wandering NPC can be meters away
            // by the time the walk starts (proven: "Could not reach Youth" 2026-08-30).
            if (item.LiveTransform != null)
            {
                try { walkTarget = item.LiveTransform.position; }
                catch { /* destroyed transform — keep the list position */ }
            }
            // World map targets (entrance rings, fishing stands) are resolved and
            // routed by PlanWorldmapRoute, which spoken directions share.
            bool pathFound;
            try
            {
                pathFound = _isWorldmap
                    ? PlanWorldmapRoute(ref item, playerPos, _currentCategoryIndex, ref walkTarget)
                    : PlanFieldWalk(playerPos, walkTarget, item.IsCounterNpc);
            }
            catch (Exception ex)
            {
                // NavMesh API completely unavailable — announce and abort.
                DebugLogger.LogState($"NAV AutoWalkTo: NavMesh error: {ex.Message}");
                ScreenReader.Say(Loc.Get("nav_autowalk_no_navmesh"));
                return;
            }

            if (!pathFound)
            {
                ScreenReader.Say(Loc.Get(PathFailKey(_isWorldmap), item.Label));
                return;
            }

            // One navigation aid at a time: spoken directions would keep talking
            // over the walk's own announcements (and over the cannot-reach hint).
            StopGuidance("auto-walk started");
            ClearGuideResume();

            _autoWalkTarget        = walkTarget;
            _autoWalkLabel         = item.Label;
            LastAutoWalkTarget     = walkTarget;
            LastAutoWalkLabel      = item.Label;
            _autoWalkTransform     = item.LiveTransform; // may be null for exits
            _autoWalkIsCounter      = item.IsCounterNpc;
            _autoWalkEventRef       = item.EventRef;
            _autoWalkTriggerBounds  = item.TriggerBounds;
            _autoWalkFacePosition   = item.FacePosition;
            _autoWalkIsFishing      = item.IsFishing;
            _autoWalkCrossing       = item.Crossing;
            _autoWalkDifferentFloor = Mathf.Abs(item.Position.y - playerPos.y) >= FloorChangeThreshold;
            _autoWalkCategoryIndex = _currentCategoryIndex;
            _isAutoWalking       = true;
            _autoWalkArrived     = false;
            _autoWalkArrivalAnnounced = false;
            _pathExhaustRecalcs  = 0;
            _staticIsAutoWalking = true;

            // Initialize stuck detection.
            if (_isWorldmap)
            {
                _wmStuckTimer        = 0f;
                _wmLastStuckCheckPos = playerPos;
                _wmTightTerrain      = false;
                _wmTightProbeCounter = 0;
                _wmFishCreepActive   = false;
            }
            else
            {
                _fieldStuckTimer            = 0f;
                _fieldLastStuckCheckPos     = playerPos;
                _fieldStuckRecalcAttempted  = false;
                _isAvoidingObstacle         = false;
                _avoidanceAttempt           = 0;
            }

            // Close the list — the player is now running, not browsing. The
            // items stay so the beacons need not rebuild (see GamepadCloseNav).
            _isOpen = false;

            // Query the player's actual run speed (used for world map movement
            // and as a fallback). Field map movement is handled by the game's own
            // pipeline via GetLeftStick injection — no manual speed needed.
            try
            {
                var player = FieldManager.Instance?.GetControlPlayer();
                if (player != null)
                {
                    _autoWalkSpeed = player.GetMoveSpeed(true);
                    DebugLogger.LogState($"NAV auto-run: speed={_autoWalkSpeed:F1}");
                }
                else
                {
                    _autoWalkSpeed = 10.0f; // fallback if player unavailable
                }
            }
            catch (Exception ex)
            {
                _autoWalkSpeed = 10.0f;
                DebugLogger.LogState($"NAV AutoWalkTo: run setup failed: {ex.Message}");
            }

            _spatialSensor.Reset(); // fresh wedge/obstacle state for this walk

            // Arm NPC-aware carving: carvers are placed on the first field-update frame
            // (UpdateFieldCarvers), then the path is recomputed once they've cut the mesh
            // (the path above was computed on the un-carved mesh). World map excluded.
            _carveRefreshTimer  = CarverRefreshInterval; // first placement at once
            _carvePeriodicTimer = 0f;
            _carveWedgeRecalcs  = 0;
            _carveForceRecalcAt = (!_isWorldmap && ModSettings.NpcAwarePathfindingEnabled)
                ? Time.time + CarveSettleDelay
                : 0f;

            // Fresh carve-oscillation (livelock) state for this walk.
            ResetLivelockState();

            _unverifiedSpoken = !_isWorldmap && _lastPathUnverified;
            _walkStartMessage = Loc.Get(
                _unverifiedSpoken ? "nav_autowalk_start_unverified" : "nav_autowalk_start", item.Label);
            ScreenReader.Say(_walkStartMessage);
            if (item.IsFishing) WarnIfNoFishingSkill();
            DebugLogger.LogState(
                $"NAV auto-walk started. target={item.Label} " +
                $"pos=({item.Position.x:F1},{item.Position.y:F1},{item.Position.z:F1}) " +
                $"waypoints={_pathCorners.Length}");
        }

        /// <summary>
        /// Cancels an active auto-walk silently.
        /// Called by manual input, scene change, or when the field becomes busy.
        /// No announcement here — the "Arrived" message handles successful
        /// completion and movement-key cancel gestures (WASD, stick) need no
        /// confirmation. Exception: the deliberate cancel paths announce the cancel
        /// themselves, because there the cancel is a side effect the player may
        /// not intend (see NavigationHandler.List.cs).
        /// </summary>
        public void CancelAutoWalk()
        {
            // The movement-key / stick / scene-change cancel gestures reach a
            // flight through here too (Main sees one IsAutoWalking).
            CancelAutoFly();
            // Before the early return: a new map must never inherit holes.
            _carverPool.DeactivateAll();
            if (!_isAutoWalking) return;
            _isAutoWalking         = false;
            _autoWalkArrived       = false;
            _autoWalkIsCounter      = false;
            _autoWalkEventRef       = null;
            _autoWalkTriggerBounds  = null;
            _autoWalkIsFishing      = false;
            _autoWalkCrossing       = CrossingKind.None;
            _autoWalkDifferentFloor = false;
            _autoWalkCategoryIndex = 0;
            _autoWalkTransform     = null;
            _staticIsAutoWalking = false;
            _staticAutoWalkStickDir = Vector2.zero;
            _staticCameraStickX     = 0f;
            _wmDirectMoveActive     = false;
            _wmFishCreepActive      = false;
            _pathCorners                = null;
            _pathCornerIndex            = 0;
            _pathRecalcTimer            = 0f;
            _fieldStuckTimer            = 0f;
            _fieldStuckRecalcAttempted  = false;
            _isAvoidingObstacle         = false;
            _avoidanceAttempt           = 0;
            _isWorldmap                 = false;
            _carveForceRecalcAt         = 0f;
            _carveRefreshTimer          = 0f;
            _carvePeriodicTimer         = 0f;
            _carveWedgeRecalcs          = 0;
            _breadcrumbsAfterExitRefusal = false;
            // Clear livelock state + lift carve suppression so the next walk carves again.
            ResetLivelockState();
            DebugLogger.LogState("NAV auto-walk cancelled.");
        }

        #region Field Battle-Resume

        /// <summary>
        /// Returns true if a battle is currently active. Uses the same signal as
        /// the bonus gauge handler: BattleManager exists with a populated player list.
        /// </summary>
        private static bool IsBattleActive()
        {
            try
            {
                var bm = BattleManager.Instance;
                if (bm == null) return false;
                var players = bm.battlePlayerList;
                return players != null && players.Count > 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Snapshots the current field auto-walk target so it can be resumed after
        /// a battle. Must be called BEFORE <see cref="CancelAutoWalk"/> (which clears
        /// the live auto-walk fields). The resume only actually fires if a battle is
        /// detected during the pending window — see <see cref="UpdateFieldResume"/>.
        /// </summary>
        private void SaveFieldResume()
        {
            _fieldResumePending       = true;
            _fieldResumeBattleSeen    = false;
            _fieldResumeFreeTimer     = 0f;
            _fieldResumeTarget        = _autoWalkTarget;
            _fieldResumeLabel         = _autoWalkLabel;
            _fieldResumeCategoryIndex = _autoWalkCategoryIndex;
            _fieldResumeTransform     = _autoWalkTransform;
            _fieldResumeFacePosition  = _autoWalkFacePosition;
            _fieldResumeIsCounter     = _autoWalkIsCounter;
            _fieldResumeEventRef      = _autoWalkEventRef;
            _fieldResumeTriggerBounds = _autoWalkTriggerBounds;
            _fieldResumeIsFishing     = _autoWalkIsFishing;
            try { _fieldResumeMapId = FieldManager.Instance?.currentFieldmapID ?? FieldmapID.INVALID; }
            catch { _fieldResumeMapId = FieldmapID.INVALID; }
            DebugLogger.LogState(
                $"NAV field: interruption, saving potential resume for '{_autoWalkLabel}'.");
        }

        /// <summary>Clears a pending field resume without resuming.</summary>
        private void ClearFieldResume()
        {
            _fieldResumePending    = false;
            _fieldResumeBattleSeen = false;
            _fieldResumeFreeTimer  = 0f;
            _fieldResumeTransform  = null;
            _fieldResumeEventRef   = null;
        }

        /// <summary>
        /// Per-frame handler for a pending field auto-walk resume. Called from
        /// Update() while a resume is pending and auto-walk is not running.
        /// Classifies the interruption: if a battle becomes active it resumes once
        /// the battle ends and the field is free again; any other interruption
        /// (dialogue, cutscene, menu) is discarded after a short grace period.
        /// </summary>
        private void UpdateFieldResume()
        {
            try
            {
                if (IsBattleActive())
                {
                    _fieldResumeBattleSeen = true;
                    _fieldResumeFreeTimer = 0f;
                }

                if (!IsFieldFree())
                {
                    _fieldResumeFreeTimer = 0f;
                    return;
                }

                // Field is free again. Discard if the player left the original map
                // (e.g. a story warp after the fight) — resuming elsewhere is wrong.
                var fm = FieldManager.Instance;
                if (fm != null && _fieldResumeMapId != FieldmapID.INVALID
                    && fm.currentFieldmapID != _fieldResumeMapId)
                {
                    DebugLogger.LogState("NAV field resume: map changed, discarding.");
                    ClearFieldResume();
                    return;
                }

                if (_fieldResumeBattleSeen)
                {
                    // Battle finished and the field is usable again — resume.
                    ResumeFieldAutoWalk();
                    return;
                }

                // No battle seen yet. Wait out a short grace period (covers the
                // encounter-transition gap before the battle scene loads) before
                // concluding this was a non-battle interruption and dropping it.
                _fieldResumeFreeTimer += Time.deltaTime;
                if (_fieldResumeFreeTimer >= FieldResumeDiscardDelay)
                {
                    DebugLogger.LogState("NAV field resume: non-battle interruption, discarding.");
                    ClearFieldResume();
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV field resume error: {ex.Message}");
                ClearFieldResume();
            }
        }

        /// <summary>
        /// Restores the saved field auto-walk target, re-routes from the player's
        /// current position, and resumes walking with a spoken confirmation.
        /// </summary>
        private void ResumeFieldAutoWalk()
        {
            var fm = FieldManager.Instance;
            var player = fm?.GetControlPlayer();
            if (player == null) { ClearFieldResume(); return; }

            Vector3 playerPos = player.transform.position;

            // The live transform may have been destroyed during the battle —
            // fall back to the saved position.
            Vector3 target = _fieldResumeTarget;
            if (_fieldResumeTransform != null)
            {
                try { target = _fieldResumeTransform.position; }
                catch { _fieldResumeTransform = null; }
            }

            _autoWalkAllowExit = IsExitCategory(_fieldResumeCategoryIndex);

            bool pathFound;
            try
            {
                pathFound = PlanFieldWalk(playerPos, target, _fieldResumeIsCounter);
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV field resume: path error: {ex.Message}");
                ClearFieldResume();
                return;
            }

            if (!pathFound)
            {
                DebugLogger.LogState("NAV field resume: no path after battle, discarding.");
                ClearFieldResume();
                return;
            }

            _autoWalkTarget         = target;
            _autoWalkLabel          = _fieldResumeLabel;
            LastAutoWalkTarget      = target;
            LastAutoWalkLabel       = _fieldResumeLabel;
            _autoWalkTransform      = _fieldResumeTransform;
            _autoWalkIsCounter      = _fieldResumeIsCounter;
            _autoWalkEventRef       = _fieldResumeEventRef;
            _autoWalkTriggerBounds  = _fieldResumeTriggerBounds;
            _autoWalkFacePosition   = _fieldResumeFacePosition;
            _autoWalkIsFishing      = _fieldResumeIsFishing;
            _autoWalkDifferentFloor = Mathf.Abs(target.y - playerPos.y) >= FloorChangeThreshold;
            _autoWalkCategoryIndex  = _fieldResumeCategoryIndex;
            _isAutoWalking          = true;
            _autoWalkArrived        = false;
            _staticIsAutoWalking    = true;
            _isWorldmap             = false;

            _fieldStuckTimer            = 0f;
            _fieldLastStuckCheckPos     = playerPos;
            _fieldStuckRecalcAttempted  = false;
            _isAvoidingObstacle         = false;
            _avoidanceAttempt           = 0;
            ResetLivelockState();
            _carveRefreshTimer          = CarverRefreshInterval; // first placement at once

            try { _autoWalkSpeed = player.GetMoveSpeed(true); }
            catch { _autoWalkSpeed = 10.0f; }

            string label = _autoWalkLabel;
            ClearFieldResume();

            ScreenReader.Say(Loc.Get("nav_autowalk_resuming", label));
            DebugLogger.LogState($"NAV field auto-walk resumed after battle. target={label}");
        }

        #endregion

        /// <summary>The "Walking to X." line of the current walk, never replayed after its arrival.</summary>
        private string _walkStartMessage;

        /// <summary>
        /// Announces an arrival message. If another message was spoken within
        /// the last half second (e.g. a tutorial popup), the arrival is combined
        /// with that message so the user hears both: arrival first, then the
        /// interrupted message replayed after it. The walk's own start line is
        /// the one exception: a target one step away arrives within that window
        /// and used to read "Arrived at X. Walking to X." (log 2026-09-27).
        /// </summary>
        private void AnnounceArrival(string arrivalText)
        {
            string recent = ScreenReader.GetRecentMessage(ArrivalRecentWindow);
            if (recent != null && recent == _walkStartMessage) recent = null;
            if (recent != null)
            {
                ScreenReader.Say(arrivalText + " " + recent);
                DebugLogger.LogState(
                    $"NAV arrival combined with recent message: '{recent}'");
            }
            else
            {
                ScreenReader.Say(arrivalText);
            }
        }

        /// <summary>
        /// Returns true if the given category index is an exit-type target
        /// (exits, stairs, doors, warps) where a compass direction hint is useful.
        /// </summary>
        private static bool IsExitCategory(int categoryIndex) =>
            categoryIndex == CAT_EXIT     || categoryIndex == CAT_STAIRS ||
            categoryIndex == CAT_DOOR     || categoryIndex == CAT_WARP   ||
            categoryIndex == CAT_LOCATION;

        /// <summary>
        /// Converts a world-space direction vector into a camera-relative stick Vector2.
        /// The game interprets left stick input relative to camera orientation:
        /// stick Y+ = camera forward, stick X+ = camera right.
        /// Projects the world direction onto the camera's XZ-plane forward/right axes,
        /// then returns a normalized Vector2 (magnitude 1.0 = full run speed).
        /// </summary>
        private static Vector2 WorldDirToCameraStick(Vector3 worldDir)
        {
            var cam = Camera.main;
            if (cam == null)
            {
                // No camera — fall back to raw world direction.
                return new Vector2(worldDir.x, worldDir.z).normalized;
            }

            // Camera forward/right projected onto XZ plane.
            Vector3 camFwd = cam.transform.forward;
            camFwd.y = 0f;
            camFwd.Normalize();
            Vector3 camRight = cam.transform.right;
            camRight.y = 0f;
            camRight.Normalize();

            // Dot product gives the component along each camera axis.
            float stickY = worldDir.x * camFwd.x + worldDir.z * camFwd.z;   // forward component
            float stickX = worldDir.x * camRight.x + worldDir.z * camRight.z; // right component

            Vector2 stick = new Vector2(stickX, stickY);
            float mag = stick.magnitude;
            if (mag > 0.001f)
                stick /= mag; // normalize to magnitude 1.0 (full run)
            return stick;
        }

        /// <summary>
        /// Stops auto-walk input injection and clears the auto-walk state.
        /// Used at arrival points to cleanly end the walk.
        /// </summary>
        private void StopAutoWalk()
        {
            _isAutoWalking       = false;
            _staticIsAutoWalking = false;
            _staticAutoWalkStickDir = Vector2.zero;
            _staticCameraStickX  = 0f;
            _wmDirectMoveActive  = false;
            _wmFishCreepActive   = false;
            _isAvoidingObstacle  = false;
            _pathCorners         = null;
            _breadcrumbsAfterExitRefusal = false;
            // The holes around people serve a running walk only; left behind they
            // make targets look unreachable.
            _carverPool.DeactivateAll();
            _spatialSensor.Reset();
        }

        /// <summary>
        /// Localization keys for the eight compass directions, indexed by the
        /// sector returned from <see cref="CompassSector"/> (0 = North).
        /// </summary>
        private static readonly string[] _compassKeys =
        {
            "nav_dir_n",  "nav_dir_ne", "nav_dir_e",  "nav_dir_se",
            "nav_dir_s",  "nav_dir_sw", "nav_dir_w",  "nav_dir_nw",
        };

        /// <summary>
        /// Computes a compass direction string (e.g. "North", "South East")
        /// from the player toward the target.
        /// When <paramref name="worldRelative"/> is false (default, used on field maps),
        /// directions are camera-relative: "North" = camera forward = stick up.
        /// When true (used on the world map), directions are world-relative:
        /// "North" = Z+, "East" = X+, matching the fixed map orientation.
        /// </summary>
        private static string GetCompassDirection(Vector3 playerPos, Vector3 targetPos,
            bool worldRelative = false) =>
            CompassName(CompassSector(playerPos, targetPos, worldRelative));

        /// <summary>The localized name of a compass sector (0 = North, 7 = North West).</summary>
        private static string CompassName(int sector) =>
            Loc.Get(_compassKeys[((sector % 8) + 8) % 8]);

        /// <summary>
        /// Maps the bearing from the player to the target onto one of eight
        /// 45-degree compass sectors: 0 = North, 1 = North East, ... 7 = North West.
        /// See <see cref="GetCompassDirection"/> for what "North" means in each frame.
        /// </summary>
        private static int CompassSector(Vector3 playerPos, Vector3 targetPos,
            bool worldRelative = false) =>
            BearingToSector(CompassBearing(playerPos, targetPos, worldRelative));

        /// <summary>The compass sector (0 = North) a bearing in degrees falls in.</summary>
        private static int BearingToSector(float bearing) =>
            ((Mathf.RoundToInt(bearing / 45f) % 8) + 8) % 8;

        /// <summary>
        /// The bearing from the player to the target in degrees, 0 = North and
        /// 90 = East, in the frame described by <see cref="GetCompassDirection"/>.
        /// Kept separate from the sector so callers that need to know HOW FAR the
        /// bearing has swung (not just which word it lands on) can measure it.
        /// </summary>
        private static float CompassBearing(Vector3 playerPos, Vector3 targetPos,
            bool worldRelative = false)
        {
            float dx = targetPos.x - playerPos.x;
            float dz = targetPos.z - playerPos.z;

            if (!worldRelative)
            {
                // Project onto camera-relative axes so "North" = camera forward = stick up.
                var cam = Camera.main;
                if (cam != null)
                {
                    Vector3 camFwd = cam.transform.forward;
                    camFwd.y = 0f;
                    camFwd.Normalize();
                    Vector3 camRight = cam.transform.right;
                    camRight.y = 0f;
                    camRight.Normalize();

                    // forward component = how far "North" (camera forward) the exit is
                    float fwd   = dx * camFwd.x   + dz * camFwd.z;
                    // right component = how far "East" (camera right) the exit is
                    float right = dx * camRight.x  + dz * camRight.z;

                    dx = right;
                    dz = fwd;
                }
            }
            // else: world-relative — use raw dx/dz where Z+ = North, X+ = East.

            // Angle in degrees: 0 = North (forward), 90 = East (right).
            float angle = Mathf.Atan2(dx, dz) * Mathf.Rad2Deg;
            if (angle < 0f) angle += 360f;
            return angle;
        }

        /// <summary>
        /// Checks whether a complete NavMesh path exists between two world positions.
        /// Both positions are snapped to the nearest NavMesh surface within
        /// <see cref="NavMeshSampleRadius"/> before path calculation.
        /// Returns true as a fallback if NavMesh is unavailable (scene has none).
        /// </summary>
        /// <summary>
        /// Samples the NavMesh at <paramref name="pos"/> with floor-awareness.
        /// First tries the full <see cref="NavMeshSampleRadius"/>. If the result
        /// snaps to a different floor (Y differs by more than
        /// <see cref="FloorChangeThreshold"/>), retries with a tight radius (1.0)
        /// to stay on the correct floor's NavMesh surface.
        /// Returns false if no NavMesh point is found at all.
        /// </summary>
        private bool SampleNavMeshFloorAware(Vector3 pos, out NavMeshHit hit)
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

        /// <summary>
        /// Tries hard to find a COMPLETE NavMesh path from the player to the
        /// target, leaving the result in <paramref name="result"/>. Because the
        /// dungeon NavMesh is fragmented, the player's exact position can snap to
        /// a disconnected sliver; so we probe several nearby points (same floor)
        /// and accept the first snap that yields a complete path. This turns many
        /// false "no route" cases into real, reliable walks. Returns false if no
        /// probe produces a complete path.
        /// </summary>
        private bool TryFindCompletePath(Vector3 playerPos, Vector3 targetPos,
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

        private enum ProbeStart : byte { Unknown, Usable, Rejected }

        private readonly ProbeStart[] _probeStartStates = new ProbeStart[_completePathProbes.Length];
        private readonly Vector3[] _probeStarts = new Vector3[_completePathProbes.Length];
        private Vector3 _probeStartsFrom;
        private int  _probeStartsFrame = -1;
        private bool _probeStartsWallChecked;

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
                || _probeStartsWallChecked != HasColourDoors)
            {
                _probeStartsFrame       = Time.frameCount;
                _probeStartsFrom        = playerPos;
                _probeStartsWallChecked = HasColourDoors;
                Array.Clear(_probeStartStates, 0, _probeStartStates.Length);
            }

            if (_probeStartStates[index] == ProbeStart.Unknown)
            {
                bool usable = NavMesh.SamplePosition(playerPos + _completePathProbes[index],
                        out NavMeshHit hit, 1.5f, NavMesh.AllAreas)
                    // Keep the snap on the player's own level.
                    && Mathf.Abs(hit.position.y - playerPos.y) <= FloorChangeThreshold
                    // Locked-door maps: never start on the far side of a wall.
                    && !(HasColourDoors && WallBetween(playerPos, hit.position));
                _probeStarts[index]      = hit.position;
                _probeStartStates[index] = usable ? ProbeStart.Usable : ProbeStart.Rejected;
            }
            start = _probeStarts[index];
            return _probeStartStates[index] == ProbeStart.Usable;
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
        private static bool NavMeshPathCrossesWall(Vector3[] corners, out string blocker)
        {
            blocker = null;
            if (corners == null || corners.Length < 2) return false;
            for (int i = 0; i < corners.Length - 1; i++)
            {
                bool finalLeg = i == corners.Length - 2;
                Vector3 p = corners[i], q = corners[i + 1];
                Vector3 dir = new Vector3(q.x - p.x, 0f, q.z - p.z);
                float len = dir.magnitude;
                if (len <= WallAuditSlack) continue;
                dir /= len;
                for (float offset = 0f; offset < len; offset += WallProbe.MaxRange)
                {
                    float piece = Mathf.Min(WallProbe.MaxRange, len - offset);
                    if (piece <= WallAuditSlack) break;
                    Vector3 from = Vector3.Lerp(p, q, offset / len);
                    var r = WallProbe.ProbeDirection(from, dir, piece, describe: true);
                    if (!r.HasObstacle || r.Distance >= piece - WallAuditSlack) continue;
                    if (finalLeg && len - (offset + r.Distance) < TargetBodyClearance) continue;
                    blocker = $"'{r.Collider ?? "?"}'/L{r.Layer} {r.Distance:F1} m into leg {i} " +
                              $"({p.x:F1},{p.y:F1},{p.z:F1})->({q.x:F1},{q.y:F1},{q.z:F1})";
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Metres before the target within which a wall hit on the final leg is
        /// taken to be the target itself (NPC body, door frame), not a wall.
        /// </summary>
        private const float TargetBodyClearance = 1.0f;

        /// <summary>
        /// Longest allowed gap between the player and the first breadcrumb, and
        /// between the last breadcrumb and the target, for a recorded route to
        /// count as proven. Breadcrumbs lie about 1.5 m apart, so anything longer
        /// is a stretch nobody walked.
        /// </summary>
        private const float MaxProvenGap = 2.0f;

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
            if (!_traversal.FindPath(playerPos, targetPos, out var route) || route == null)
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
                if (NavMeshPathCrossesWall(walked, out string blocker))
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

        /// <summary>Distance in the XZ plane, ignoring height.</summary>
        private static float HorizontalDistance(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x, dz = a.z - b.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        /// <summary>Copies an IL2CPP NavMeshPath corner array into a managed array.</summary>
        private static Vector3[] CopyCorners(NavMeshPath path)
        {
            var il = path.corners;
            var arr = new Vector3[il.Length];
            for (int i = 0; i < il.Length; i++) arr[i] = il[i];
            return arr;
        }

        /// <summary>
        /// Returns true if a COMPLETE NavMesh path connects the two positions,
        /// probing around the player to overcome NavMesh fragmentation. When a
        /// complete path exists a normal single-path walk is correct. Returns
        /// false on partial/invalid paths or any error.
        /// </summary>
        private bool HasCompleteNavMeshPath(Vector3 playerPos, Vector3 targetPos)
        {
            try
            {
                bool complete = TryFindCompletePath(playerPos, targetPos, _navPath);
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

        private bool IsReachable(Vector3 playerPos, Vector3 targetPos)
        {
            // World map: connected-region compare for the current travel
            // mode (replaces the old straight-line CalcHeight ocean check,
            // which false-hid chests behind lake fingers).
            if (_isWorldmap)
                return WorldmapModeRegionReachable(playerPos, targetPos);

            // Two-colour warp maps: active panels are walls (WarpRouting.cs).
            if (_warpTwoColour)
                return IsReachableAroundWarps(playerPos, targetPos);

            // Flower-bridge map: closed barriers are walls (FlowerPuzzle.cs).
            if (HasFlowerPuzzle)
                return IsReachableAroundBarriers(playerPos, targetPos);

            // Colour-locked doors are walls (ColourDoors.cs).
            if (HasColourDoors)
                return IsReachableAroundColourDoors(playerPos, targetPos);

            // Reliable, in priority order: a complete NavMesh path (towns and
            // connected areas), then a recorded traversal route (dungeons the
            // player has actually walked).
            if (HasCompleteNavMeshPath(playerPos, targetPos))
                return true;
            if (UseTraversal() && _traversal.IsReachable(playerPos, targetPos))
                return true;
            return false;
        }

        /// <summary>
        /// The Loc key explaining why the last route calculation failed:
        /// it would leave the area, step on an active warp panel, needs a
        /// crossing over water (world map), or simply found no way.
        /// </summary>
        private string PathFailKey(bool onWorldmap)
        {
            if (_lastPathBlockedByExit) return "nav_autowalk_route_exits";
            if (_lastPathBlockedByWarp) return "nav_autowalk_route_warp";
            if (!onWorldmap && AnyColourDoorLocked)
                return OnlyClosedDoorsShut ? "nav_autowalk_route_closed_door" : "nav_autowalk_route_locked_door";
            if (_lastPathBlockedByBarrier) return "nav_autowalk_route_barrier";
            if (onWorldmap && WorldmapPathfinder.LastNoPathWasDisconnected) return "nav_autowalk_no_land_route";
            return "nav_autowalk_unreachable";
        }

        /// <summary>
        /// Counter NPCs stand behind a counter, so their own position is off the
        /// NavMesh and a complete path is not expected. They count as reachable
        /// when the partial NavMesh path ends within <see cref="CounterReachRadius"/>
        /// of them (the auto-walk arrival uses the same radius). A partial path
        /// that ends far away means the NPC is on another island — e.g. the
        /// Field of Wisdom switches, only reachable through warp panels.
        /// </summary>
        private bool IsCounterInReach(Vector3 playerPos, Vector3 npcPos, out float endGap)
        {
            endGap = -1f;
            if (_isWorldmap || IsReachable(playerPos, npcPos)) return true;
            try
            {
                if (!SampleNavMeshFloorAware(playerPos, out NavMeshHit playerHit)
                    || !SampleNavMeshFloorAware(npcPos, out NavMeshHit npcHit))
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
                    && Mathf.Abs(end.y - npcPos.y) <= ArrivalVerticalTolerance;
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV: IsCounterInReach error: {ex.Message}");
                return true;
            }
        }

        /// <summary>
        /// Calculates a NavMesh path from the player to the target and populates
        /// <see cref="_pathCorners"/> and <see cref="_pathCornerIndex"/>.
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
        private bool CalculateAndStorePath(Vector3 playerPos, Vector3 targetPos,
            bool allowPartial = false, bool isCounter = false,
            bool skipComfortTier = false)
        {
            if (TryStayOnStretch(playerPos, targetPos)) return true; // ScannedRoute.cs
            _lastPathUnverified = false;
            _lastPathEndsOverLedge = false;
            bool ok = CalculateAndStorePathCore(playerPos, targetPos, allowPartial,
                isCounter, skipComfortTier);
            if (ok)
            {
                // A walk that only now has to leave the proven way says so.
                if (_lastPathUnverified && _isAutoWalking && !_unverifiedSpoken)
                {
                    _unverifiedSpoken = true;
                    ScreenReader.Say(Loc.Get("nav_guide_unverified_switch"), interrupt: false);
                }
                return true;
            }

            // Disconnection safety net: if carving markers are active and no path was
            // found, the carved holes may have sealed the only lane. Retry once on the
            // un-carved mesh so NPC-aware pathing can never make a reachable target
            // unreachable — worst case equals the pre-carving behavior.
            if (!_isWorldmap && _carverPool.ActiveCount > 0 && !_carverPool.Suppressed)
            {
                _carverPool.Suppress(true);
                try
                {
                    if (CalculateAndStorePathCore(playerPos, targetPos, allowPartial, isCounter))
                    {
                        DebugLogger.LogState(
                            "NAV carve: route was blocked by carving — recomputed on the un-carved mesh.");
                        return true;
                    }
                }
                finally { _carverPool.Suppress(false); }
            }

            // Last resort for a walk: every NavMesh route leaves the area
            // (NavigationHandler.ExitBarrier.cs).
            if (!_isWorldmap && _breadcrumbsAfterExitRefusal && _lastPathBlockedByExit)
                return TryBreadcrumbsAfterExitRefusal(playerPos, targetPos, isCounter);
            return false;
        }

        /// <summary>
        /// Core NavMesh/traversal path computation (unchanged behavior). Wrapped by
        /// <see cref="CalculateAndStorePath"/> which adds the carving disconnection fallback.
        /// </summary>
        private bool CalculateAndStorePathCore(Vector3 playerPos, Vector3 targetPos,
            bool allowPartial = false, bool isCounter = false,
            bool skipComfortTier = false)
        {
            // World map has no NavMesh — use the game's A* pathfinder instead.
            if (_isWorldmap)
                return WorldmapCalculateAndStorePath(playerPos, targetPos,
                    skipComfortTier: skipComfortTier);

            // A chosen active warp panel: route to its edge, then onto it
            // (NavigationHandler.WarpRouting.cs).
            if (_warpTwoColour && ActiveWarpPanelAt(targetPos, out Vector3 warpCentre))
                return RouteOntoWarpPanel(playerPos, warpCentre, allowPartial);

            // A chosen flower bridge: to its near end, then straight across
            // (NavigationHandler.FlowerPuzzle.cs).
            if (IsBridgeCrossing(targetPos, out Vector3 bridgeNear))
                return RouteAcrossBridge(playerPos, targetPos, bridgeNear, allowPartial);

            // Standing on a bridge span mid-route: finish crossing, never turn back.
            if (TryFinishCrossing(playerPos, targetPos, allowPartial))
                return true;

            Vector3[] corners;
            bool fromTraversal = false;
            int unverifiedFrom = -1;
            _lastPathBlockedByExit = false;
            _lastPathBlockedByWarp = false;
            _lastPathBlockedByBarrier = false;
            _lastPathWasPartial = false;
            _lastPathFromTraversal = false;

            // Flower-bridge map, target on another island: over the fewest
            // bridges (FlowerRouting.cs). Same island: the NavMesh below, which
            // has every bridge carved out.
            if (HasFlowerPuzzle && TryIslandRoute(playerPos, targetPos, out var islandCorners))
            {
                corners = islandCorners;
            }
            // 0. After a stuck on a NavMesh path: the recorded route first, when
            //    there is a proven one (see _preferTraversalRoute).
            else if (_preferTraversalRoute && !isCounter && UseTraversal() &&
                TryProvenTraversalRoute(playerPos, targetPos, out var tcPreferred))
            {
                corners = tcPreferred;
                fromTraversal = true;
            }
            // 1. A COMPLETE NavMesh path (towns / connected areas) — smooth and
            //    reliable. Probe around the player to beat NavMesh fragmentation.
            else if (TryFindCompletePath(playerPos, targetPos, _navPath))
            {
                corners = CopyCorners(_navPath);
                // 1b. A complete NavMesh path that runs through a wall face is a
                //     NavMesh that lies about this map (Krosse event copy,
                //     2026-09-23: its only link to the inn went through a closed
                //     door). When a recorded route exists, take that instead: it
                //     was really walked, so this can only swap to a proven route.
                if (!isCounter && UseTraversal() && NavMeshPathCrossesWall(corners, out string blocker)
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
                    && Mathf.Abs(corners[corners.Length - 1].y - targetPos.y) >= FloorChangeThreshold
                    && TryRightFloorRoute(playerPos, targetPos, corners[corners.Length - 1].y,
                        out var rightFloor, out bool walked, out unverifiedFrom))
                {
                    corners = rightFloor;
                    fromTraversal = walked;
                    _lastPathUnverified = !walked;
                }
            }
            // 2. A recorded traversal route (dungeons the player has walked). The
            //    waypoints are real walked positions, so the route is walkable.
            //    Skipped for counter NPCs: in a town with breadcrumbs a counter would
            //    otherwise route over recorded paths that don't stop at the counter
            //    front — it must use the partial NavMesh path below instead.
            else if (!isCounter && UseTraversal() &&
                     _traversal.FindPath(playerPos, targetPos, out var tc) && tc != null
                     && !BreadcrumbsEndBehindLockedDoor(tc, playerPos, targetPos))
            {
                corners = tc;
                fromTraversal = true;
                // 2b. It only ends above the target: not a way there. The old
                //     route stays when the scan finds nothing better.
                if (EndsOverLedge(tc))
                {
                    _lastPathEndsOverLedge = true;
                    DebugLogger.LogState("NAV: the breadcrumb route ends on a ledge above the target.");
                    if (TryScannedRoute(playerPos, targetPos, out var overLedge, out unverifiedFrom))
                    {
                        corners = overLedge;
                        fromTraversal = false;
                        _lastPathEndsOverLedge = false;
                        _lastPathUnverified = true;
                    }
                }
            }
            // 3. Partial NavMesh path, only when allowed (e.g. counter NPCs).
            else
            {
                if (!allowPartial) return false;
                corners = null;
                if (SampleNavMeshFloorAware(playerPos, out NavMeshHit playerHit)
                    && SampleNavMeshFloorAware(targetPos, out NavMeshHit targetHit))
                {
                    NavMesh.CalculatePath(playerHit.position, targetHit.position,
                        NavMesh.AllAreas, _navPath);
                    if (_navPath.status != NavMeshPathStatus.PathInvalid)
                    {
                        corners = CopyCorners(_navPath);
                        _lastPathWasPartial = _navPath.status == NavMeshPathStatus.PathPartial;
                    }
                }
                // 4. No proven way at all: a scanned stretch may fill the gap.
                if (!isCounter && EndsShortOf(corners, targetPos)
                    && TryScannedRoute(playerPos, targetPos, out var scanned, out unverifiedFrom))
                {
                    corners = scanned;
                    _lastPathWasPartial = false;
                    _lastPathUnverified = true;
                }
                if (corners == null) return false;
            }

            // Hard map-exit barrier. NavMesh paths are tested whole; recorded
            // routes only on their unwalked final leg to the target.
            if (!_autoWalkAllowExit && (fromTraversal
                    ? TraversalEndCrossesMapExit(corners, playerPos)
                    : PathCrossesMapExit(corners)))
            {
                _lastPathBlockedByExit = true;
                DebugLogger.LogState(
                    "NAV: path rejected — it would cross a map exit.");
                return false;
            }

            // Hard active-warp-panel barrier: stepping on one warps the player away.
            if (PathCrossesActiveWarp(corners, targetPos, out Vector3 warpPanel))
            {
                _lastPathBlockedByWarp = true;
                DebugLogger.LogState(
                    $"NAV: path rejected — it would step on the active warp panel at " +
                    $"({warpPanel.x:F1},{warpPanel.z:F1}).");
                return false;
            }

            // Hard closed-barrier check: the NavMesh does not know the barriers,
            // and a recorded route may have been walked while one stood open.
            if (PathCrossesClosedBarrier(corners, out string barrierName))
            {
                _lastPathBlockedByBarrier = true;
                DebugLogger.LogState(
                    $"NAV: path rejected — it would run through the closed barrier '{barrierName}'.");
                return false;
            }
            if (HasFlowerPuzzle) AnnounceBridgeCrossings(corners, targetPos);

            _unverifiedFromCorner = unverifiedFrom;
            StorePath(corners, targetPos, fromTraversal);
            return true;
        }

        /// <summary>Makes an accepted field route the current path.</summary>
        private void StorePath(Vector3[] corners, Vector3 targetPos, bool fromTraversal)
        {
            _pathCorners = corners;
            _pathCornerIndex = corners.Length > 1 ? 1 : 0;
            _pathRecalcTimer = 0f;
            _pathTargetAtCalc = targetPos;
            _lastPathFromTraversal = fromTraversal;

            TrackPathStability(corners);
            LogPath(corners);
        }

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
            _preferTraversalRoute    = false;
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
        private void TrackPathStability(Vector3[] corners)
        {
            if (_isWorldmap) return;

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
                _autoWalkLabel));
            DebugLogger.LogState($"NAV give-up: blockedByPeople={people} label='{_autoWalkLabel}'.");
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
            Vector3 heading = _pathCorners != null && _pathCornerIndex < _pathCorners.Length
                ? _pathCorners[_pathCornerIndex] - playerPos
                : _autoWalkTarget - playerPos;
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
                Vector3 dir = _autoWalkTarget - playerPos;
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
                        CancelAutoWalk();
                        return true;
                    }
                    return false; // keep walking; normal arrival still fires upstream if the way is clear
                }

                // Own horizontal distance to the target — the loop's targetDist is
                // float.MaxValue for different-floor targets, which would neuter the
                // best-approach guard, so compute it here (XZ works on any floor).
                float ddx = _autoWalkTarget.x - playerPos.x;
                float ddz = _autoWalkTarget.z - playerPos.z;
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
                    _pathCorners = new[] { playerPos, _autoWalkTarget };
                    _pathCornerIndex = 1;
                    _pathRecalcTimer = 0f;
                    // fall through and walk the committed straight-line route this frame.
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV livelock error: {ex.Message}");
            }
            return false;
        }

        /// <summary>Logs the accepted path details.</summary>
        private static void LogPath(Vector3[] corners)
        {
            if (!DebugLogger.Enabled) return;
            var sb = new System.Text.StringBuilder();
            sb.Append($"NAV path: {corners.Length} waypoints");
            for (int i = 0; i < corners.Length; i++)
                sb.Append($" [{i}]=({corners[i].x:F1},{corners[i].y:F1},{corners[i].z:F1})");
            DebugLogger.LogState(sb.ToString());
        }

        #region NPC-aware carving

        private readonly List<Vector3> _carveScratch = new List<Vector3>(CarverCap);

        /// <summary>
        /// Parks carving markers on the nearest standing NPCs around the player so the
        /// NavMesh routes around them. Throttled to <see cref="CarverRefreshInterval"/>.
        /// No-op (and clears carvers) when the NPC-aware setting is off or on the world map.
        /// </summary>
        private void UpdateFieldCarvers(Vector3 playerPos)
        {
            if (_isWorldmap || !ModSettings.NpcAwarePathfindingEnabled)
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
                    if ((p - _autoWalkTarget).sqrMagnitude < 1.0f) continue;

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

        #endregion

        /// <summary>
        /// Attempts to find a walkable detour point on the NavMesh to route around
        /// an obstacle blocking the current path. Tries perpendicular directions
        /// (alternating left/right) at increasing distances.
        /// Returns true if a valid detour was found and avoidance mode is active.
        /// </summary>
        private bool TryStartObstacleAvoidance(Vector3 playerPos)
        {
            // Detours lead over the NavMesh, away from a scanned stretch.
            if (OnUnverifiedStretch) return false;

            // Determine the direction we were heading toward.
            Vector3 headingDir;
            if (_pathCorners != null && _pathCornerIndex < _pathCorners.Length)
            {
                headingDir = _pathCorners[_pathCornerIndex] - playerPos;
            }
            else
            {
                headingDir = _autoWalkTarget - playerPos;
            }
            headingDir.y = 0f;
            if (headingDir.sqrMagnitude < 0.001f)
                return false;
            headingDir.Normalize();

            // Snap the target onto NavMesh so CalculatePath can find it.
            // Without this, different-floor targets (Y far from NavMesh surface)
            // cause PathInvalid for every candidate, making detours always fail.
            if (!SampleNavMeshFloorAware(_autoWalkTarget, out NavMeshHit targetHit))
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
                    NavMesh.CalculatePath(hit.position, navTarget, NavMesh.AllAreas, _navPath);
                    if (_navPath.status == NavMeshPathStatus.PathInvalid)
                        continue;
                    if (_navPath.status == NavMeshPathStatus.PathPartial
                        && !_autoWalkIsCounter && !_autoWalkDifferentFloor)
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
        /// Computes camera follow stick input so the camera gently rotates
        /// to face the walking direction. Uses the cross product between
        /// the camera forward and the movement direction to determine
        /// which way to rotate.
        /// </summary>
        private static void UpdateCameraFollow(Vector3 worldMoveDir)
        {
            var cam = Camera.main;
            if (cam == null)
            {
                _staticCameraStickX = 0f;
                return;
            }

            Vector3 camFwd = cam.transform.forward;
            camFwd.y = 0f;
            camFwd.Normalize();

            // Cross product: positive when moveDir is to the right of camera forward.
            float cross = camFwd.x * worldMoveDir.z - camFwd.z * worldMoveDir.x;

            // Dead zone to prevent jitter when nearly aligned.
            if (Mathf.Abs(cross) < CameraFollowDeadZone)
            {
                _staticCameraStickX = 0f;
                return;
            }

            // Scale and clamp — negative because camera rotates opposite to stick.
            _staticCameraStickX = Mathf.Clamp(-cross * CameraFollowScale, -1f, 1f);
        }
    }
}

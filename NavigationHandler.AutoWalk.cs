using Il2CppGame;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.AI;
using static SO2RAccess.NavCategory;

namespace SO2RAccess
{
    public partial class NavigationHandler
    {
        /// <summary>
        /// Starts auto-walking to the currently highlighted navigation item.
        /// Calculates a NavMesh path to the target and walks along waypoints via Update().
        /// Announces an error and aborts if no path can be found.
        /// Called by the walk key (ModKeys.NavAutoWalkToggle) and the gamepad
        /// overlay's stick-up gesture.
        /// </summary>
        public void AutoWalkTo()
        {
            if (!_ctx.IsListOpen) return;
            if (AnnounceReplacedSelection()) return;
            var cat = _ctx.Categories[_ctx.CategoryIndex];
            if (cat.Count == 0 || _ctx.ItemIndex >= cat.Count) return;

            // A new explicit walk supersedes any pending battle-resume.
            _ctx.Walker.ClearFieldResume();
            _ctx.Worldmap.ClearWorldmapResume();

            var item = cat[_ctx.ItemIndex];

            // Allow the hard map-exit barrier to be bypassed ONLY when the target
            // itself is an exit (the player explicitly wants to walk through it).
            _ctx.AutoWalkAllowExit = IsExitCategory(_ctx.CategoryIndex);

            // Flying is kept apart from walking: a mounted party gets the flight
            // driver (PsynardFlight.cs), never the route planner or
            // the walking stick injection.
            if (_ctx.IsWorldmap && FieldState.IsRidingPsynard())
            {
                if (!FieldState.TryGetControlPosition(out Vector3 mountPos))
                {
                    ScreenReader.Say(Loc.Get("nav_not_in_field"));
                    return;
                }
                _ctx.Flight.StartAutoFly(item, mountPos);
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
                pathFound = _ctx.IsWorldmap
                    ? _ctx.Worldmap.PlanWorldmapRoute(ref item, playerPos, _ctx.CategoryIndex, ref walkTarget)
                    : _ctx.Planner.PlanFieldWalk(playerPos, walkTarget, item.IsCounterNpc);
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
                ScreenReader.Say(Loc.Get(_ctx.Planner.PathFailKey(_ctx.IsWorldmap), item.ArrivalLabel ?? item.Label));
                return;
            }

            // One navigation aid at a time: spoken directions would keep talking
            // over the walk's own announcements (and over the cannot-reach hint).
            _ctx.Guide.StopGuidance("auto-walk started");
            _ctx.Guide.ClearGuideResume();

            _ctx.AutoWalkTarget        = walkTarget;
            _ctx.AutoWalkLabel         = item.ArrivalLabel ?? item.Label;
            _ctx.AutoWalkTransform     = item.LiveTransform; // may be null for exits
            _ctx.AutoWalkIsCounter      = item.IsCounterNpc;
            _ctx.AutoWalkFacePosition   = item.FacePosition;
            _ctx.AutoWalkIsFishing      = item.IsFishing;
            _ctx.AutoWalkIsPsynard      = item.Kind == InteractableKind.Psynard;
            _ctx.AutoWalkCrossing       = item.Crossing;
            _ctx.AutoWalkDifferentFloor = !_ctx.Planner.IsOnTargetLevel(playerPos.y, item.Position);
            _ctx.AutoWalkCategoryIndex = _ctx.CategoryIndex;
            ActivateWalk();

            // Initialize stuck detection.
            if (_ctx.IsWorldmap)
                _ctx.Worldmap.ResetWorldmapWalkState(playerPos);
            else
                _ctx.Walker.ResetFieldWalkState(playerPos);

            // Close the list — the player is now running, not browsing. The
            // items stay so the beacons need not rebuild (see GamepadCloseNav).
            _ctx.IsListOpen = false;

            _ctx.Walker.ArmForNewWalk();

            _ctx.Planner.UnverifiedSpoken = !_ctx.IsWorldmap && _ctx.LastPathUnverified;
            _walkStartMessage = Loc.Get(
                _ctx.Planner.UnverifiedSpoken ? "nav_autowalk_start_unverified" : "nav_autowalk_start", item.Label);
            ScreenReader.Say(_walkStartMessage);
            if (!_ctx.IsWorldmap && _ctx.Panels.HasPuzzle && _ctx.Panels.LastRouteTouches > 0)
                ScreenReader.Say(Loc.Get("panel_route_touches", _ctx.Panels.LastRouteTouches), interrupt: false);
            if (item.IsFishing) WorldmapWalker.WarnIfNoFishingSkill();
            DebugLogger.LogState(
                $"NAV auto-walk started. target={item.Label} " +
                $"pos=({item.Position.x:F1},{item.Position.y:F1},{item.Position.z:F1}) " +
                $"waypoints={_ctx.PathCorners.Length}");
        }

        /// <summary>
        /// Switches the walk on with nothing remembered from an earlier one. Shared by
        /// a new walk and both battle resumes, so none of them can miss a reset.
        /// </summary>
        internal void ActivateWalk()
        {
            _ctx.IsAutoWalking            = true;
            _ctx.Walker.ResetArrival();
            InjectedInput.IsWalking      = true;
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
            _ctx.Flight.CancelAutoFly();
            // Before the early return: a new map must never inherit holes.
            _ctx.Walker.RemoveCarvers();
            if (!_ctx.IsAutoWalking) return;
            _ctx.IsAutoWalking         = false;
            _ctx.AutoWalkIsCounter      = false;
            _ctx.AutoWalkIsFishing      = false;
            _ctx.AutoWalkIsPsynard      = false;
            _ctx.AutoWalkCrossing       = CrossingKind.None;
            _ctx.AutoWalkDifferentFloor = false;
            _ctx.AutoWalkCategoryIndex = 0;
            _ctx.AutoWalkTransform     = null;
            InjectedInput.IsWalking = false;
            InjectedInput.Stick = Vector2.zero;
            InjectedInput.CameraX     = 0f;
            _ctx.Worldmap.WmFishCreepActive      = false;
            _ctx.Worldmap.WmBoardingActive       = false;
            _ctx.PathCorners                = null;
            _ctx.PathCornerIndex            = 0;
            _ctx.PathRecalcTimer            = 0f;
            _ctx.IsWorldmap                 = false;
            _ctx.Planner.BreadcrumbsAfterExitRefusal = false;
            _ctx.Walker.ForgetWalk();
            DebugLogger.LogState("NAV auto-walk cancelled.");
        }

        #region Field Battle-Resume

        /// <summary>
        /// Returns true if a battle is currently active. Uses the same signal as
        /// the bonus gauge handler: BattleManager exists with a populated player list.
        /// </summary>
        internal static bool IsBattleActive()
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
        internal void AnnounceArrival(string arrivalText)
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
        /// Converts a world-space direction vector into a camera-relative stick Vector2.
        /// The game interprets left stick input relative to camera orientation:
        /// stick Y+ = camera forward, stick X+ = camera right.
        /// Projects the world direction onto the camera's XZ-plane forward/right axes,
        /// then returns a normalized Vector2 (magnitude 1.0 = full run speed).
        /// </summary>
        internal static Vector2 WorldDirToCameraStick(Vector3 worldDir)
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
        internal void StopAutoWalk()
        {
            _ctx.IsAutoWalking       = false;
            InjectedInput.IsWalking = false;
            InjectedInput.Stick = Vector2.zero;
            InjectedInput.CameraX  = 0f;
            _ctx.Worldmap.WmFishCreepActive   = false;
            _ctx.Worldmap.WmBoardingActive    = false;
            _ctx.PathCorners         = null;
            _ctx.Planner.BreadcrumbsAfterExitRefusal = false;
            _ctx.Walker.EndWalk();
        }

        #region NPC-aware carving

        #endregion

        /// <summary>
        /// Computes camera follow stick input so the camera gently rotates
        /// to face the walking direction. Uses the cross product between
        /// the camera forward and the movement direction to determine
        /// which way to rotate.
        /// </summary>
        internal static void UpdateCameraFollow(Vector3 worldMoveDir)
        {
            var cam = Camera.main;
            if (cam == null)
            {
                InjectedInput.CameraX = 0f;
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
                InjectedInput.CameraX = 0f;
                return;
            }

            // Scale and clamp — negative because camera rotates opposite to stick.
            InjectedInput.CameraX = Mathf.Clamp(-cross * CameraFollowScale, -1f, 1f);
        }

    }
}

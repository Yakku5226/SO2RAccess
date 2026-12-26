using HarmonyLib;
using Il2CppGame;
using MelonLoader;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using static SO2RAccess.Compass;
using static SO2RAccess.NavCategory;

namespace SO2RAccess
{
    /// <summary>
    /// Field navigation system — Phase 2: audio navigation list + auto-walk.
    ///
    /// KEYBOARD (modeless — the list lives in the background, no open/close;
    /// defaults in ModKeys.cs)
    /// Left/right bracket — previous / next item within the current category.
    /// Minus / equals     — previous / next non-empty category (also refreshes a stale list).
    /// Backslash          — start auto-walking to the highlighted item, or cancel the walk.
    /// Each key silently (re)builds the list when it is absent or from another map.
    ///
    /// GAMEPAD (modifier = L2, ModKeys.NavModifier)
    /// Hold L2          — scan and open the list while held (field only, not in menus/battle).
    /// D-pad Up/Down    — switch category.
    /// D-pad Left/Right — move to previous / next item within category.
    /// L2 + LStick Up   — start auto-walking to the highlighted item.
    /// Release L2       — close the list silently.
    ///
    /// AUTO-WALK
    /// On activation: closes the list, announces "Walking to [label].", then injects
    /// synthetic left stick input via GetLeftStick() postfix so the game's own movement
    /// pipeline handles physics, colliders, animations, triggers, and party AI.
    /// Announces "Arrived at [label]." on arrival (within 1.8 units).
    /// Backslash cancels while walking. L2 press also cancels and reopens the list.
    ///
    /// Items are sorted by distance (closest first) within each category.
    /// Party members (distance less than 2 units) are filtered from the NPC list.
    /// NPC names are parsed from the ConstNpcParameter code name
    ///   (e.g. NPC_0003_01a_18_GIRL1 → "Girl 1").
    /// Chests share one stable number per map (first seen nearest = 1, kept through
    /// battles and state changes): Unopened chest 1 becomes Opened chest 1.
    /// Exits show the game's map name: "Building entrance to Arlia Village".
    ///   Names are resolved from ConstFieldParameter via TextManager at runtime.
    /// </summary>
    public partial class NavigationHandler
    {
        #region Constants

        /// <summary>Spoken name of the selected category in the active language.</summary>
        private string CurrentCategoryName => Loc.Get(CategoryNameKeys[_ctx.CategoryIndex]);

        /// <summary>
        /// Horizontal distance in world units at which auto-run considers the target reached.
        /// Set to 1.8 units — close enough to be within typical NPC conversation range.
        /// </summary>
        internal const float AutoWalkArrivalRadius = 1.8f;

        /// <summary>
        /// Tighter arrival radius for interactable objects (chests, save points).
        /// These require the player to be closer than NPCs to trigger interaction.
        /// </summary>
        internal const float InteractableArrivalRadius = 1.3f;

        /// <summary>
        /// Approach radius for NPCs — how close the walk TRIES to get before
        /// stopping. 1.2m: the one logged successful talk fired at 1.0m while
        /// stops at 1.74–1.80m left the action button dead for 10s of following
        /// (Cunning Fighter, 2026-08-30); NPC + player colliders make ~1.0m the
        /// physical minimum. Acceptance stays at AutoWalkArrivalRadius (1.8m) in
        /// IsAtRealTarget: when geometry (carve holes, colliders) exhausts the
        /// path between 1.2 and 1.8m, arrival is still honestly reported.
        /// </summary>
        internal const float NpcApproachRadius = 1.2f;

        /// <summary>
        /// Maximum vertical gap (world units) for the player to count as being on
        /// the target's level. Larger gaps mean the target is on a floor above or
        /// below, so arrival must NOT be announced.
        /// </summary>
        internal const float ArrivalVerticalTolerance = 2.0f;

        /// <summary>Seconds between path recalculations when following a moving NPC.</summary>
        internal const float PathRecalcInterval = 1.5f;

        /// <summary>
        /// How far back (in seconds) to check for a recently spoken message that
        /// the arrival announcement would interrupt.
        /// </summary>
        private const float ArrivalRecentWindow = 0.5f;

        /// <summary>
        /// Dead zone for camera follow stick injection. Below this cross-product magnitude,
        /// no camera rotation is applied (prevents jitter when already aligned).
        /// </summary>
        private const float CameraFollowDeadZone = 0.08f;

        /// <summary>
        /// Scale factor for camera follow stick. Higher = faster camera catch-up.
        /// Clamped to [-1, 1] after scaling.
        /// </summary>
        private const float CameraFollowScale = 1.5f;

        #endregion

        #region State

        /// <summary>The state shared with the other parts of the navigation.</summary>
        private readonly NavigationContext _ctx;

        /// <summary>
        /// True while the gamepad nav overlay (held L2 modifier) is active. Static so
        /// Harmony prefixes can read it to suppress game input (D-pad, L2 actions).
        /// </summary>
        internal static bool GamepadNavActive;

        private bool _fieldmapInitialized;

        /// <summary>Timer for periodic traversal autosave.</summary>
        private float _traversalSaveTimer;
        /// <summary>Scratch path for <see cref="VerifyBreadcrumbBridge"/> (never shares _ctx.NavPath).</summary>
        private NavMeshPath _bridgePath;
        /// <summary>Whether the navigation list is currently open.</summary>
        public bool IsListOpen => _ctx.IsListOpen;

        /// <summary>
        /// Whether the player is currently being auto-walked (or, mounted on the
        /// psynard, auto-flown) to a target. Main uses it for the cancel gestures.
        /// </summary>
        public bool IsAutoWalking => _ctx.IsAutoWalking || _ctx.Flight.FlyActive;

        /// <summary>F11: compares the scanned floor grid with the recorded breadcrumbs.</summary>
        public void RunFloorGridAudit(Vector3 playerPos) => _ctx.Audits.RunFloorGridAudit(playerPos);

        /// <summary>F11: compares the wall probe with the recorded breadcrumbs.</summary>
        public void RunWallProbeAudit(Vector3 playerPos) => _ctx.Audits.RunWallProbeAudit(playerPos);

        /// <summary>F11 on the world map: compares the wall probe with this session's trail.</summary>
        public void RunWorldmapWallProbeAudit(Vector3 playerPos) => _ctx.Audits.RunWorldmapWallProbeAudit(playerPos);

        /// <summary>F11: looks for NavMesh links that run through walls.</summary>
        public void RunNavMeshAudit(Vector3 playerPos) => _ctx.Audits.RunNavMeshAudit(playerPos);

        /// <summary>F7 on the world map: plans every route and checks it against the live collision.</summary>
        public void RunWorldmapRouteAudit() => _ctx.Audits.RunWorldmapRouteAudit();

        /// <summary>Debug: does the walk's check call this place on the world map closed in for a player on foot?</summary>
        internal bool IsEnclosedOnFoot(Vector3 at) => _ctx.Worldmap.IsEnclosedOnFoot(at, Array.Empty<Vector3>());

        /// <summary>Starts spoken directions to the selected item (nav menu, gamepad).</summary>
        public void GuideTo() => _ctx.Guide.GuideTo();

        /// <summary>Scene change: the guidance keeps what it needs to go on after a battle.</summary>
        public void OnSceneChangeGuidance() => _ctx.Guide.OnSceneChangeGuidance();

        #endregion

        #region Constructor

        public NavigationHandler()
        {
            _ctx = new NavigationContext(this);
            _ctx.Audits = new NavigationAudits(_ctx);
            _ctx.Paths = new NavMeshPaths(_ctx);
            _ctx.Builder = new NavigationListBuilder(_ctx);
            _ctx.Warps = new WarpMaze(_ctx);
            _ctx.Rooms = new RoomPuzzle(_ctx);
            _ctx.Panels = new PanelPathPuzzle(_ctx);
            _ctx.Walls = new PuzzleWalls(_ctx);
            _ctx.Doors = new DoorNetwork(_ctx);
            _ctx.Flowers = new FlowerPuzzle(_ctx);
            _ctx.Planner = new FieldRoutePlanner(_ctx);
            _ctx.Flight = new PsynardFlight(_ctx);
            _ctx.Guide = new SpokenGuidance(_ctx);
            _ctx.Worldmap = new WorldmapWalker(_ctx);
            _ctx.Walker = new FieldWalker(_ctx);
            _bridgePath = new NavMeshPath();
            _ctx.Traversal.BridgeVerifier = VerifyBreadcrumbBridge;
        }

        #endregion

        #region Patch Application

        /// <summary>
        /// Applies the Harmony patches, each one once per game session (PatchOnce), so it is
        /// safe to call at every scene load:
        /// - GetLeftStick postfix (injects synthetic stick input during auto-walk)
        /// - GetFieldCameraRightStick postfix (rotates camera to follow walk direction)
        /// - GameInputManager.IsDown prefix (suppresses D-pad/L2 actions when gamepad nav active)
        /// - GameInputManager.IsRepeat prefix (suppresses D-pad repeat)
        /// - GameInputManager.IsAnyButtonDown / IsAnyButtonRepeat prefix (mod menu open)
        /// - GameInputManager.GetDPad prefix (suppresses D-pad analog)
        /// - UIFieldFishingResultPresenter.Set postfix (announces the catch)
        /// </summary>
        public void ApplyPatches(HarmonyLib.Harmony harmony)
        {
            var actionParameter = new Type[] { typeof(GameInputManager.InputAction) };

            // Auto-walk and auto-fly stick injection. The world map reads
            // GetPlayerControlStick instead of GetLeftStick; its CallerCount(0) does not
            // matter, the hook still catches the native calls.
            PatchOnce(harmony, typeof(GameInputManager), "GetLeftStick", null,
                postfix: nameof(GetLeftStick_Postfix));
            PatchOnce(harmony, typeof(GameInputManager), "GetPlayerControlStick", null,
                postfix: nameof(GetPlayerControlStick_Postfix));
            PatchOnce(harmony, typeof(GameInputManager), "GetFieldCameraRightStick", null,
                postfix: nameof(GetFieldCameraRightStick_Postfix));

            // Input suppression while the nav overlay or the mod menu is open.
            PatchOnce(harmony, typeof(GameInputManager), "IsDown", actionParameter,
                prefix: nameof(IsDown_Prefix));
            PatchOnce(harmony, typeof(GameInputManager), "IsRepeat", actionParameter,
                prefix: nameof(IsRepeat_Prefix));
            PatchOnce(harmony, typeof(GameInputManager), "IsAnyButtonDown", null,
                prefix: nameof(AnyButton_Prefix));
            PatchOnce(harmony, typeof(GameInputManager), "IsAnyButtonRepeat", null,
                prefix: nameof(AnyButton_Prefix));
            PatchOnce(harmony, typeof(GameInputManager), "GetDPad", null,
                prefix: nameof(GetDPad_Prefix));

            // NOTE: InputManager.IsDown(InputKey) hooks were removed — CallerCount(0)
            // means native IL2CPP code bypasses the managed wrapper, so Harmony prefixes
            // never fire. Field shortcuts are now blocked via GameInputManager ShortCut actions.

            // Fishing result announcement — CallerCount(1), fires when result screen populates.
            PatchOnce(harmony, typeof(UIFieldFishingResultPresenter),
                nameof(UIFieldFishingResultPresenter.Set), null,
                postfix: nameof(FishingResultSet_Postfix),
                initializeFirst: typeof(UIFieldFishingResultListItemData));
        }

        /// <summary>Game methods whose hook is in place, as "Type.Method".</summary>
        private readonly HashSet<string> _appliedPatches = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>
        /// Attaches one hook, once per game session. ApplyPatches runs at every scene load
        /// and Harmony would add another copy each time, all of them running on every call.
        /// A hook that failed is not marked as done, so the next scene load tries it again.
        /// </summary>
        private void PatchOnce(HarmonyLib.Harmony harmony, Type target, string methodName,
            Type[] parameters, string prefix = null, string postfix = null, Type initializeFirst = null)
        {
            string name = $"{target.Name}.{methodName}";
            if (_appliedPatches.Contains(name)) return;

            try
            {
                System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(target.TypeHandle);
                if (initializeFirst != null)
                    System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(initializeFirst.TypeHandle);

                harmony.Patch(AccessTools.Method(target, methodName, parameters),
                    prefix: prefix == null ? null : new HarmonyMethod(typeof(NavigationHandler), prefix),
                    postfix: postfix == null ? null : new HarmonyMethod(typeof(NavigationHandler), postfix));
                _appliedPatches.Add(name);
                // MelonLogger: hooks attach long before debug mode can be switched on.
                MelonLoader.MelonLogger.Msg($"NavigationHandler: {name} hook attached.");
            }
            catch (Exception ex)
            {
                MelonLoader.MelonLogger.Error(
                    $"NavigationHandler: {name} hook failed, next scene load tries again: {ex.Message}");
            }
        }

        #endregion

        #region Update

        /// <summary>
        /// Per-frame update — moves the player along NavMesh waypoints toward the target.
        /// Follows the path calculated by AutoWalkTo(), advancing to the next waypoint
        /// when within <see cref="FieldWalker.WaypointArrivalThreshold"/>. For moving NPC targets,
        /// periodically recalculates the path when the NPC moves significantly.
        /// Announces arrival when within AutoWalkArrivalRadius of the final target.
        /// Must be called from Main.OnUpdate() every frame.
        /// </summary>
        public void Update()
        {
            CheckFieldmapChange();
            CheckTraversalRecording();
            UpdateMapSettle();        // NavigationHandler.MapSettle.cs

            // Resume auto-walk after a battle on the world map — only for battle
            // interruptions; menus and fast travel are discarded
            // (WorldmapWalker.Resume.cs).
            if (_ctx.Worldmap.WmResumeActive && !_ctx.IsAutoWalking)
                _ctx.Worldmap.UpdateWorldmapResume();

            // Resume auto-walk after a battle on a field map. Mirrors the world
            // map resume above, but only fires for battle interruptions — dialogue,
            // cutscenes, and menus are discarded (see UpdateFieldResume).
            if (_ctx.Walker.FieldResumePending && !_ctx.IsAutoWalking)
                _ctx.Walker.UpdateFieldResume();

            // Directions interrupted by a battle come back on their own.
            if (_ctx.Guide.GuideResumePending && !_ctx.Guide.GuideActive && !_ctx.IsAutoWalking)
                _ctx.Guide.UpdateGuideResume();

            // Spoken directions (SpokenGuidance.Field.cs). Never moves the
            // player — it only talks — so it runs alongside everything except an
            // auto-walk, which supersedes it.
            if (_ctx.Guide.GuideActive && !_ctx.IsAutoWalking)
                _ctx.Guide.GuidanceTick();

            // Psynard flight (PsynardFlight.cs) — separate from walking.
            _ctx.Flight.UpdateAutoFly();

            if (!_ctx.IsAutoWalking) return;

            // Cancel auto-walk if a dialogue, event, notification, or menu appeared.
            // On the world map, EventManager.IsRunning flickers true briefly at
            // terrain zone transitions. Tolerate up to 10 consecutive frames (~0.17s)
            // of IsFieldFree failure before actually cancelling.
            if (!IsFieldFree())
            {
                if (_ctx.IsWorldmap)
                {
                    _ctx.Worldmap.WmFieldFreeFailCount++;
                    if (_ctx.Worldmap.WmFieldFreeFailCount > 10)
                    {
                        // Save a potential resume (only fires if a battle
                        // caused the interruption — see UpdateWorldmapResume),
                        // then cancel.
                        _ctx.Worldmap.SaveWorldmapResume();
                        return;
                    }
                    // Brief interruption — skip this frame but don't cancel.
                    InjectedInput.Stick = Vector2.zero;
                    return;
                }
                // Field map: tolerate brief field-free flicker before treating it
                // as a real interruption. Event transitions blip non-free, and the
                // post-battle return to the field settles over several frames — a
                // 1-frame blip right after a resume must not re-cancel the walk.
                _ctx.Walker.FieldFreeFailCount++;
                if (_ctx.Walker.FieldFreeFailCount > 10)
                {
                    // Save a potential resume (only fires if a battle caused the
                    // interruption — see UpdateFieldResume), then cancel.
                    _ctx.Walker.SaveFieldResume();
                    CancelAutoWalk();
                    return;
                }
                // Brief interruption — skip this frame but don't cancel.
                InjectedInput.Stick = Vector2.zero;
                return;
            }
            _ctx.Worldmap.WmFieldFreeFailCount = 0;
            _ctx.Walker.FieldFreeFailCount = 0;

            try
            {
                var fm = FieldManager.Instance;
                if (fm == null) { CancelAutoWalk(); return; }

                var player = fm.GetControlPlayer();
                if (player == null) { CancelAutoWalk(); return; }

                Vector3 playerPos = player.transform.position;

                // World map: entirely separate auto-walk logic in WorldmapWalker.Walk.cs.
                if (_ctx.IsWorldmap)
                {
                    _ctx.Worldmap.UpdateWorldmapAutoWalk(player, playerPos);
                    return;
                }

                _ctx.Walker.UpdateFieldWalk(player, playerPos);
            }
            catch (Exception ex)
            {
                DebugLogger.LogState(
                    $"NAV auto-walk state: _pathCornerIndex={_ctx.PathCornerIndex}, " +
                    $"_pathCorners={(_ctx.PathCorners == null ? "null" : _ctx.PathCorners.Length.ToString())}, " +
                    $"_isWorldmap={_ctx.IsWorldmap}, _autoWalkTransform={(_ctx.AutoWalkTransform == null ? "null" : "set")}");
                // Never silent: the party stops, so the player must hear it, and a
                // player's log (debug off) must show why.
                MelonLogger.Error($"Auto-walk to '{_ctx.AutoWalkLabel}' stopped by an error: {ex}");
                string label = _ctx.AutoWalkLabel;
                CancelAutoWalk();
                ScreenReader.Say(Loc.Get("nav_autowalk_cancelled", label));
            }
        }

        /// <summary>
        /// How close to a target counts as arrived on a field map, shared by auto-walk
        /// and spoken directions: people must be close enough to talk to, and a walk-in
        /// crossing only starts inside its trigger.
        /// </summary>
        internal static float ApproachRadius(int categoryIndex, CrossingKind crossing)
        {
            if (crossing == CrossingKind.Talk) return NpcApproachRadius;
            if (crossing == CrossingKind.WalkIn) return NavigationListBuilder.CrossingArrivalRadius;
            if (categoryIndex == CAT_CHEST || categoryIndex == CAT_SAVE || categoryIndex == CAT_INTERACTABLE)
                return InteractableArrivalRadius;
            return categoryIndex == CAT_NPC ? NpcApproachRadius : AutoWalkArrivalRadius;
        }

        /// <summary>
        /// Logs detailed diagnostic info when arriving at a target.
        /// Dumps game contactDistance/conversationDistance for nearby NPCs,
        /// party member positions, and all FieldObject distances.
        /// </summary>
        internal void LogNpcArrivalDiagnostics(FieldPlayer player, Vector3 playerPos, float targetDist)
        {
            if (!DebugLogger.Enabled) return; // three scene scans, only for the log

            try
            {
                DebugLogger.LogState(
                    $"NAV ARRIVAL DIAG: label='{_ctx.AutoWalkLabel}' " +
                    $"player=({playerPos.x:F2},{playerPos.y:F2},{playerPos.z:F2}) " +
                    $"target=({_ctx.AutoWalkTarget.x:F2},{_ctx.AutoWalkTarget.y:F2},{_ctx.AutoWalkTarget.z:F2}) " +
                    $"distXZ={targetDist:F2} " +
                    $"cat={_ctx.AutoWalkCategoryIndex} counter={_ctx.AutoWalkIsCounter} " +
                    $"liveTransform={(_ctx.AutoWalkTransform != null ? "yes" : "no")}");

                // Dump contactDistance for all nearby FieldObjects
                var fieldObjects = UnityEngine.Object.FindObjectsOfType<FieldObject>();
                if (fieldObjects != null)
                {
                    foreach (var fo in fieldObjects)
                    {
                        if (fo == null) continue;
                        float foDist = Vector3.Distance(playerPos, fo.transform.position);
                        if (foDist > 10f) continue; // only nearby
                        try
                        {
                            float contactDist = fo.ContactDistance;
                            DebugLogger.LogState(
                                $"NAV ARRIVAL DIAG FieldObj: '{fo.name}' " +
                                $"pos=({fo.transform.position.x:F2},{fo.transform.position.y:F2},{fo.transform.position.z:F2}) " +
                                $"distToPlayer={foDist:F2} contactDistance={contactDist:F2}");
                        }
                        catch
                        {
                            DebugLogger.LogState(
                                $"NAV ARRIVAL DIAG FieldObj: '{fo.name}' distToPlayer={foDist:F2} (contactDist read failed)");
                        }
                    }
                }

                // Dump NPC-specific data: conversationDistance from ConstNpcParameter
                var npcs = UnityEngine.Object.FindObjectsOfType<FieldNpcCharacter>();
                if (npcs != null)
                {
                    foreach (var npc in npcs)
                    {
                        if (npc == null) continue;
                        float npcDist = Vector3.Distance(playerPos, npc.transform.position);
                        if (npcDist > 10f) continue;
                        try
                        {
                            // Try to read the NPC's ConstNpcParameter for conversationDistance
                            string npcInfo = $"NAV ARRIVAL DIAG NPC: '{npc.name}' " +
                                $"type={npc.npcType} " +
                                $"pos=({npc.transform.position.x:F2},{npc.transform.position.y:F2},{npc.transform.position.z:F2}) " +
                                $"distToPlayer={npcDist:F2}";
                            try
                            {
                                float contactDist = npc.ContactDistance;
                                npcInfo += $" contactDist={contactDist:F2}";
                            }
                            catch { npcInfo += " contactDist=ERR"; }
                            DebugLogger.LogState(npcInfo);
                        }
                        catch (Exception npcEx)
                        {
                            DebugLogger.LogState(
                                $"NAV ARRIVAL DIAG NPC: '{npc.name}' distToPlayer={npcDist:F2} error={npcEx.Message}");
                        }
                    }
                }

                // Dump party member (FieldFollowCharacter) positions
                var followers = UnityEngine.Object.FindObjectsOfType<FieldFollowCharacter>();
                if (followers != null)
                {
                    foreach (var fc in followers)
                    {
                        if (fc == null) continue;
                        Vector3 fcPos = fc.transform.position;
                        float fcDist = Vector3.Distance(playerPos, fcPos);
                        DebugLogger.LogState(
                            $"NAV ARRIVAL DIAG PARTY: '{fc.name}' " +
                            $"pos=({fcPos.x:F2},{fcPos.y:F2},{fcPos.z:F2}) " +
                            $"distToPlayer={fcDist:F2} " +
                            $"distToTarget={Vector3.Distance(fcPos, _ctx.AutoWalkTarget):F2}");
                    }
                }

                // Log all colliders near the target (interaction might use trigger colliders)
                var colliders = UnityEngine.Physics.OverlapSphere(_ctx.AutoWalkTarget, 3f);
                if (colliders != null)
                {
                    foreach (var col in colliders)
                    {
                        if (col == null) continue;
                        DebugLogger.LogState(
                            $"NAV ARRIVAL DIAG COLLIDER: '{col.name}' " +
                            $"type={col.GetType().Name} isTrigger={col.isTrigger} " +
                            $"pos=({col.transform.position.x:F2},{col.transform.position.y:F2},{col.transform.position.z:F2}) " +
                            $"bounds=({col.bounds.size.x:F2},{col.bounds.size.y:F2},{col.bounds.size.z:F2})");
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV ARRIVAL DIAG error: {ex.Message}");
            }
        }

        #endregion

        /// <summary>
        /// Drops every walk or directions waiting for the end of a battle. Called when
        /// the battle was lost: a save loaded next must not start the old walk.
        /// </summary>
        public void DropPendingResumes(string reason)
        {
            if (!_ctx.Worldmap.WmResumeActive && !_ctx.Walker.FieldResumePending && !_ctx.Guide.GuideResumePending) return;
            DebugLogger.LogState($"NAV: pending resumes dropped ({reason}).");
            _ctx.Worldmap.ClearWorldmapResume();
            _ctx.Walker.ClearFieldResume();
            _ctx.Guide.ClearGuideResume();
        }
    }
}

using Il2CppGame;
using MelonLoader;
using System;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SO2RAccess
{
    /// <summary>
    /// Debug-only investigation hotkeys, separated from the production input
    /// dispatch in <see cref="Main.ProcessHotkeys"/>. All keys here are gated on
    /// <see cref="Main.DebugMode"/> by the caller and do nothing in normal play.
    ///
    /// F5  — scan L22/L23 obstacle collider parents within 50m (world map).
    /// F6  — toggle the collision STREAMING trace (world map): logs colliders
    ///       appearing/vanishing/toggling as the player moves, to find the
    ///       game's collision streaming controller (see
    ///       <see cref="WorldmapStreamingDiagnostics"/>).
    /// F7  — world map: ROUTE AUDITOR (plan + capsule-sweep every nav-list
    ///       route, log every physically impassable segment).
    /// F9  — generate + cache the world-map walkability grid.
    /// F10 — log player collider details + travel-mode wall masks (press
    ///       once on foot and once mounted to capture both bodies/masks).
    /// F11 — audits: wall probe on the world map; on field maps the recorded
    ///       routes, the floor grid, the wall probe and the NavMesh.
    /// Insert — bake + save the world map fishing stands
    ///       (<see cref="WorldmapFishingStandBaker"/>).
    /// </summary>
    internal sealed class DebugHotkeys
    {
        private readonly NavigationHandler _navigationHandler;

        public DebugHotkeys(NavigationHandler navigationHandler)
        {
            _navigationHandler = navigationHandler;
        }

        /// <summary>
        /// Handles the debug hotkeys for this frame. Returns true if a key was
        /// consumed. Caller gates this on DebugMode.
        /// </summary>
        public bool Process(Keyboard kb)
        {
            // Phase-A travel-mode investigation: mode-transition logging +
            // bunny ride trace (world map only; cheap, debug-gated by caller).
            WorldmapGridDiagnostics.Tick();

            // Collision streaming trace (only sweeps while F6-armed).
            WorldmapStreamingDiagnostics.Tick();

            // F6 — collision streaming trace toggle (debug only, world map)
            if (kb[ModKeys.Get(ModAction.DebugCollisionTrace)].wasPressedThisFrame)
            {
                try
                {
                    WorldmapStreamingDiagnostics.Toggle();
                }
                catch (Exception ex)
                {
                    MelonLogger.Msg($"F6 streaming trace error: {ex.Message}");
                }
                return true;
            }

            // F7 — world map: route auditor (plan + physics-validate every
            // nav-list route without walking).
            if (kb[ModKeys.Get(ModAction.DebugRouteAuditor)].wasPressedThisFrame)
            {
                try
                {
                    var fm = FieldManager.Instance;
                    if (fm != null && fm.IsWorldmap())
                        _navigationHandler.RunWorldmapRouteAudit();
                    else
                        ScreenReader.Say("Route audit only available on the world map.");
                }
                catch (Exception ex)
                {
                    MelonLogger.Msg($"F7 route audit error: {ex.Message}");
                }
                return true;
            }
            // F5 — scan L22/L23 obstacle parents near player (debug only, world map)
            if (kb[ModKeys.Get(ModAction.DebugObstacleScan)].wasPressedThisFrame)
            {
                try
                {
                    var player = Il2CppGame.FieldManager.Instance?.GetControlPlayer();
                    if (player != null)
                    {
                        Vector3 pos = player.transform.position;
                        MelonLogger.Msg($"[F5] Scanning L22+L23 colliders within 50m of ({pos.x:F1},{pos.y:F1},{pos.z:F1})...");

                        int layerMask = (1 << 22) | (1 << 23);
                        var cols = UnityEngine.Physics.OverlapSphere(pos, 50f, layerMask);
                        if (cols == null || cols.Length == 0)
                        {
                            MelonLogger.Msg("[F5] No L22/L23 colliders found within 50m.");
                        }
                        else
                        {
                            // Group by parent name
                            var groups = new System.Collections.Generic.Dictionary<string,
                                (int count, float minX, float maxX, float minZ, float maxZ, int layer)>();

                            foreach (var col in cols)
                            {
                                if (col == null || col.isTrigger) continue;
                                string parentName = "?";
                                var parentT = col.transform.parent;
                                if (parentT != null) parentName = parentT.gameObject.name;
                                int layer = col.gameObject.layer;
                                string key = $"{parentName}(L{layer})";

                                var b = col.bounds;
                                if (groups.ContainsKey(key))
                                {
                                    var g = groups[key];
                                    g.count++;
                                    if (b.min.x < g.minX) g.minX = b.min.x;
                                    if (b.max.x > g.maxX) g.maxX = b.max.x;
                                    if (b.min.z < g.minZ) g.minZ = b.min.z;
                                    if (b.max.z > g.maxZ) g.maxZ = b.max.z;
                                    groups[key] = g;
                                }
                                else
                                {
                                    groups[key] = (1, b.min.x, b.max.x, b.min.z, b.max.z, layer);
                                }
                            }

                            MelonLogger.Msg($"[F5] Found {cols.Length} colliders in {groups.Count} groups:");
                            foreach (var kv in groups)
                            {
                                var g = kv.Value;
                                float sizeX = g.maxX - g.minX;
                                float sizeZ = g.maxZ - g.minZ;
                                MelonLogger.Msg(
                                    $"[F5]   {kv.Key}: {g.count} colliders, " +
                                    $"X=[{g.minX:F1},{g.maxX:F1}] Z=[{g.minZ:F1},{g.maxZ:F1}] " +
                                    $"size={sizeX:F1}x{sizeZ:F1}m");
                            }
                        }

                        ScreenReader.Say("Obstacle scan complete. Check log.");
                    }
                }
                catch (System.Exception ex)
                {
                    MelonLogger.Msg($"[F5] Error: {ex.Message}");
                }
                return true;
            }
#if DEBUG
            // The two bakes replace shipped map data and freeze the game for minutes, so
            // player (Release) builds do not have them.
            // F9 — generate world map grid (debug only)
            if (kb[ModKeys.Get(ModAction.DebugGridBake)].wasPressedThisFrame)
            {
                try
                {
                    WorldmapGridGenerator.GenerateAndSave();
                    WorldmapPathfinder.ClearCache();
                }
                catch (Exception ex)
                {
                    MelonLoader.MelonLogger.Msg($"F9 grid generation error: {ex.Message}");
                }
                return true;
            }
            // Insert — bake the world map fishing stands (debug only)
            if (kb[ModKeys.Get(ModAction.DebugFishingBake)].wasPressedThisFrame)
            {
                try
                {
                    WorldmapFishingStandBaker.BakeAndSave();
                    // The nav list built before the bake has no fishing spots
                    // and the world map reuses it for up to a minute — drop it
                    // so the next open rebuilds with the new stands.
                    _navigationHandler.InvalidateNavList();
                    DebugLogger.LogState("NAV list dropped after the fishing stand bake.");
                }
                catch (Exception ex)
                {
                    MelonLoader.MelonLogger.Msg($"Insert fishing stand bake error: {ex.Message}");
                }
                return true;
            }
#endif
            // F10 — travel-mode masks + player collider diagnostics (debug only)
            if (kb[ModKeys.Get(ModAction.DebugTravelMask)].wasPressedThisFrame)
            {
                try
                {
                    WorldmapGridDiagnostics.LogTravelMasks();
                    WorldmapGridDiagnostics.LogPlayerCollider();
                    WorldmapGridDiagnostics.LogHeightTruthCensus();
                    WorldmapGridDiagnostics.LogGridTruthProbe();
                }
                catch (Exception ex)
                {
                    MelonLogger.Msg($"F10 collider diagnostics error: {ex.Message}");
                }
                return true;
            }
            // F11 — diagnostics (world map or field map NavMesh islands)
            if (kb[ModKeys.Get(ModAction.DebugPathDiagnostics)].wasPressedThisFrame)
            {
                try
                {
                    var fm = FieldManager.Instance;
                    if (fm != null)
                    {
                        var player = fm.GetControlPlayer();
                        if (player != null)
                        {
                            if (fm.IsWorldmap())
                            {
                                // Wall-probe gate for the world map wall tones
                                // (against this session's recorded trail).
                                _navigationHandler.RunWorldmapWallProbeAudit(
                                    player.transform.position);
                            }
                            else
                            {
                                // Recorded-traversal reachability report, then the
                                // floor-grid audit against those breadcrumbs.
                                _navigationHandler.LogTraversalDiagnostic(
                                    player.transform.position);
                                _navigationHandler.RunFloorGridAudit(
                                    player.transform.position);
                                // Wall-probe gate for the manual-nav wall sounds.
                                _navigationHandler.RunWallProbeAudit(
                                    player.transform.position);
                                // NavMesh vs. breadcrumbs: where auto-walk's first
                                // choice of route can be wrong about this map.
                                _navigationHandler.RunNavMeshAudit(
                                    player.transform.position);
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    MelonLogger.Msg($"F11 diagnostics error: {ex.Message}");
                }
                return true;
            }

            // Semicolon — dump every visible on-screen text with its object path.
            // Works anywhere, so a cutscene whose text the caption hooks never see
            // can still be located: press it while the text is on screen.
            if (kb[ModKeys.Get(ModAction.DebugTextDump)].wasPressedThisFrame)
            {
                try
                {
                    SubtitleHandler.DumpVisibleText();
                }
                catch (Exception ex)
                {
                    MelonLogger.Msg($"Text dump error: {ex.Message}");
                }
                return true;
            }
            return false;
        }
    }
}

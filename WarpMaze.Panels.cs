using Il2CppGame;
using System;
using System.Collections.Generic;
using UnityEngine;
using static SO2RAccess.FlatGeometry;
using static SO2RAccess.Compass;

namespace SO2RAccess
{
    public partial class NavigationHandler
    {
        #region Warp panels (FieldGimmick09) — Field of Wisdom probe

        // STEP 1 (2026-09-28): evidence only, nothing is spoken. The Field of
        // Wisdom labyrinth (MF_0036_02A) has 82 two-colour warp panels; each warp
        // flips which colour is active. Before panels are labelled with colour,
        // active state and landing direction, the log must prove:
        //   - which PanelColor value (Color_01 / Color_02) is red and which yellow
        //     (the panel renderer's material colour and name),
        //   - how Gimmick09PrevPanelColor relates to the active colour,
        //   - that Destination is where a warp really lands (teleport log below),
        //   - that FLAG_WISDOM_CRYSTAL0..5 are the six switches.

        // STEP 2 (same day, from the first probe log):
        //   - Color_01 = yellow (emission 1.06,0.67,0.00), Color_02 = red
        //     (emission 0.98,0.00,0.02). The "startup" type is fixed per colour
        //     (red = Auto, yellow = Invalid) and says nothing about activity.
        //   - Gimmick09PrevPanelColor read 1 (Color_01) on entry and the
        //     walkthroughs start with a red warp, so: the ACTIVE colour is the
        //     one that is NOT the previous colour. ⏳ Still to be confirmed by a
        //     logged teleport (NAV:WARP teleport lines).

        /// <summary>Longest distance the player can cover between two free frames without a teleport.</summary>
        private const float TeleportMinJump = 4f;

        /// <summary>A teleport that starts this close to a warp panel was made by that panel.</summary>
        private const float WarpPanelTouchRadius = 2.5f;

        /// <summary>
        /// The panel colour the next warp can use, or null when the game has not
        /// recorded a previous colour (then the state is not spoken at all
        /// rather than guessed).
        /// </summary>
        private static FieldGimmick09PanelColor? ActiveWarpColour()
        {
            try
            {
                var user = ParameterManager.Instance?.UserParameter;
                if (user == null) return null;
                int prev = user.GetVariableIntValue(VariableIntValueType.Gimmick09PrevPanelColor);
                if (prev == (int)FieldGimmick09PanelColor.Color_01) return FieldGimmick09PanelColor.Color_02;
                if (prev == (int)FieldGimmick09PanelColor.Color_02) return FieldGimmick09PanelColor.Color_01;
                return null;
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:WARP active colour read failed: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Field of Wisdom switches: Switch_0N sets FLAG_WISDOM_CRYSTAL(N-1)
        /// (proven 2026-09-28: pressing switches 3, 4 and 5 set CRYSTAL2, 3 and
        /// 4). A pressed switch lights up on screen, so "pressed" is fair to
        /// say. Returns <paramref name="label"/> unchanged anywhere else.
        /// </summary>
        internal static string WisdomSwitchNote(string codeName, string label)
        {
            try
            {
                if (codeName == null || !codeName.StartsWith("Switch_", StringComparison.OrdinalIgnoreCase)
                    || !int.TryParse(codeName.Substring(7), out int n) || n < 1 || n > 6)
                    return label;
                var fm = FieldManager.Instance;
                if (fm == null || !fm.currentFieldmapID.ToString().StartsWith("MF_0036")) return label;
                var user = ParameterManager.Instance?.UserParameter;
                if (user == null) return label;
                var flag = (ScenarioFlag)((int)ScenarioFlag.FLAG_WISDOM_CRYSTAL0 + n - 1);
                return user.GetScenarioFlag(flag) ? Loc.Get("nav_switch_pressed", label) : label;
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:WARP switch state read failed: {ex.Message}");
                return label;
            }
        }

        /// <summary>The spoken colour name ("Red" / "Yellow"), null for an unknown value.</summary>
        private static string WarpColourName(FieldGimmick09PanelColor colour)
        {
            switch (colour)
            {
                case FieldGimmick09PanelColor.Color_01: return Loc.Get("nav_warp_yellow");
                case FieldGimmick09PanelColor.Color_02: return Loc.Get("nav_warp_red");
                default: return null;
            }
        }

        /// <summary>
        /// The warp panels among the gimmick hits, keyed by position, so the list
        /// builder can find the game object behind a NavItem.
        /// </summary>
        internal static Dictionary<string, FieldGimmick09> WarpPanelsByPosition(List<NavigationListBuilder.GimmickHit> hits)
        {
            var panels = new Dictionary<string, FieldGimmick09>();
            foreach (var hit in hits)
            {
                if (hit.Kind != InteractableKind.WarpPanel) continue;
                var panel = hit.Obj.TryCast<FieldGimmick09>();
                if (panel != null) panels[NavigationListBuilder.PositionKey(hit.Pos)] = panel;
            }
            return panels;
        }

        /// <summary>
        /// "Red panel, active, leads North to island B" (without known islands:
        /// "Red warp panel 12, active, lands 8 meters North"): everything a
        /// sighted player sees on screen — the colour, whether it is lit, and the
        /// same-coloured panel it sends them to. The number only tells panels
        /// apart (stable per map). Falls back to the plain numbered label when
        /// the colour is unknown. <paramref name="inactive"/> reports a panel of
        /// the colour that is switched off.
        /// </summary>
        internal string WarpPanelLabel(FieldGimmick09 panel, int number,
            FieldGimmick09PanelColor? active, out bool inactive)
        {
            inactive = false;
            FieldGimmick09PanelColor colour;
            Vector3 pos, dest;
            try
            {
                colour = panel.PanelColor;
                pos    = panel.transform.position;
                dest   = panel.Destination;
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:WARP panel read failed: {ex.Message}");
                return Loc.Get("nav_warp_panel_n", number);
            }

            string colourName = WarpColourName(colour);
            if (colourName == null) return Loc.Get("nav_warp_panel_n", number);

            var parts = new List<string>
            {
                WarpIslands != null
                    ? Loc.Get("nav_warp_panel_colour", colourName)
                    : Loc.Get("nav_warp_panel_colour_n", colourName, number)
            };
            if (active.HasValue)
            {
                inactive = colour != active.Value;
                parts.Add(Loc.Get(inactive ? "nav_warp_inactive" : "nav_warp_active"));
            }
            parts.Add(WarpLandingText(pos, dest));
            return string.Join(", ", parts);
        }

        private Vector3 _teleportLastPos;
        private FieldmapID _teleportLastMap;
        private bool _teleportHasLast;

        /// <summary>
        /// Debug-log extras for one warp panel: its colour enum, where it sends
        /// the player (distance and compass from the panel), and the colour and
        /// name of its renderers' materials.
        /// </summary>
        internal static string DescribeWarpPanel(FieldGimmickBase gimmick)
        {
            if (!DebugLogger.Enabled) return "";
            var panel = gimmick.TryCast<FieldGimmick09>();
            if (panel == null) return "";
            Vector3 pos = panel.transform.position;
            Vector3 dest = panel.Destination;
            float dist = HorizontalDistance(pos, dest);
            return $" color={panel.PanelColor} dest=({dest.x:F1},{dest.y:F1},{dest.z:F1}) " +
                   $"lands={dist:F1}m {GetCompassDirection(pos, dest)} " +
                   $"isStartup={SafeBool(panel.IsStartup)} autoStartup={SafeBool(panel.IsAutoStartup)} " +
                   $"materials={DescribeMaterials(panel)}";
        }

        /// <summary>Calls a game bool method, "?" when it throws.</summary>
        private static string SafeBool(Func<bool> read)
        {
            try { return read().ToString(); }
            catch { return "?"; }
        }

        /// <summary>
        /// "[name rgb(…)]" for each renderer on the panel and its PanelObject —
        /// the evidence for naming the two panel colours red and yellow.
        /// </summary>
        private static string DescribeMaterials(FieldGimmick09 panel)
        {
            var parts = new List<string>();
            try
            {
                AddMaterials(panel.gameObject, parts);
                var marker = panel.PanelObject;
                if (marker != null) AddMaterials(marker.gameObject, parts);
            }
            catch (Exception ex)
            {
                parts.Add("read failed: " + ex.Message);
            }
            return parts.Count == 0 ? "none" : string.Join(" ", parts);
        }

        private static void AddMaterials(GameObject root, List<string> parts)
        {
            var renderers = root.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length && parts.Count < 6; i++)
            {
                var mat = renderers[i]?.sharedMaterial;
                if (mat == null) continue;
                string color = "";
                foreach (string prop in new[] { "_Color", "_BaseColor", "_TintColor", "_EmissionColor" })
                {
                    if (!mat.HasProperty(prop)) continue;
                    Color c = mat.GetColor(prop);
                    color += $" {prop}=({c.r:F2},{c.g:F2},{c.b:F2})";
                }
                parts.Add($"[{renderers[i].name}/{mat.name}{color}]");
            }
        }

        /// <summary>
        /// Once per list build on a map with warp panels: the saved "previous
        /// panel colour" and the six Field of Wisdom crystal (switch) flags.
        /// </summary>
        internal static void LogWarpPuzzleState()
        {
            if (!DebugLogger.Enabled) return;

            try
            {
                var user = ParameterManager.Instance?.UserParameter;
                if (user == null)
                {
                    DebugLogger.LogState("NAV:WARP UserParameter is null.");
                    return;
                }
                int prev = user.GetVariableIntValue(VariableIntValueType.Gimmick09PrevPanelColor);
                var flags = new List<string>();
                foreach (var flag in new[]
                {
                    ScenarioFlag.FLAG_WISDOM_CRYSTAL0, ScenarioFlag.FLAG_WISDOM_CRYSTAL1,
                    ScenarioFlag.FLAG_WISDOM_CRYSTAL2, ScenarioFlag.FLAG_WISDOM_CRYSTAL3,
                    ScenarioFlag.FLAG_WISDOM_CRYSTAL4, ScenarioFlag.FLAG_WISDOM_CRYSTAL5,
                })
                    flags.Add($"{flag}={user.GetScenarioFlag(flag)}");
                DebugLogger.LogGameValue("NAV:WARP",
                    $"Gimmick09PrevPanelColor={prev} " + string.Join(" ", flags));
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:WARP puzzle state read failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Called every frame the player is in control on a field map. A jump of
        /// more than <see cref="TeleportMinJump"/> between two such frames on the
        /// same map is a teleport (a warp panel, magic circle or event): logged
        /// with the nearest warp panel to where the player stood, its colour and
        /// destination, and the puzzle state afterwards.
        /// </summary>
        private void TrackTeleport(FieldManager fm, Vector3 pos)
        {
            FieldmapID map;
            try { map = fm.currentFieldmapID; }
            catch { return; }

            // New map: drop the old map's panel carvers before anything routes here.
            if (map != _warpStateMap)
            {
                RefreshWarpState(fm);
                // Entering a warp maze: say which island this is.
                string letter = IslandLetterAt(pos);
                if (letter != null) ScreenReader.SayQueued(Loc.Get("nav_island_here", letter));
            }

            if (_teleportHasLast && map == _teleportLastMap)
            {
                float jump = HorizontalDistance(_teleportLastPos, pos);
                if (jump > TeleportMinJump)
                    OnTeleport(fm, map, jump, _teleportLastPos, pos);
            }
            _teleportLastPos = pos;
            _teleportLastMap = map;
            _teleportHasLast = true;
        }

        /// <summary>
        /// A teleport happened. Always logged; when it started on a warp panel
        /// the walk or spoken directions stop (their route belongs to the old
        /// spot), the list is rebuilt (what is reachable changed) and the
        /// player hears "Warped. Island B. Yellow panels now active."
        /// </summary>
        private void OnTeleport(FieldManager fm, FieldmapID map, float jump, Vector3 from, Vector3 to)
        {
            var panel = NearestWarpPanel(fm, from, out float panelDist);
            string panelText = panel == null ? "none"
                : $"{panelDist:F1} m away at ({panel.transform.position.x:F1},{panel.transform.position.z:F1})" +
                  DescribeWarpPanel(panel);
            DebugLogger.LogState(
                $"NAV:WARP teleport {jump:F1} m on {map}: from=({from.x:F1},{from.z:F1}) " +
                $"to=({to.x:F1},{to.z:F1}) nearest panel: {panelText}");
            LogWarpPuzzleState();

            if (panel == null || panelDist > WarpPanelTouchRadius) return;

            if (_ctx.IsAutoWalking) StopAutoWalk();
            StopGuidance("warped");
            _ctx.ListForceRebuild = true;
            RefreshWarpState(fm);   // the other colour's panels are walls now

            ScreenReader.Say(WarpedMessage(to));
        }

        /// <summary>The warp panel nearest to <paramref name="pos"/>, null when the map has none.</summary>
        private static FieldGimmick09 NearestWarpPanel(FieldManager fm, Vector3 pos, out float distance)
        {
            distance = float.MaxValue;
            FieldGimmick09 best = null;
            try
            {
                var list = fm.FieldGimmickManager?.FieldGimmickList;
                if (list == null) return null;
                for (int i = 0; i < list.Count; i++)
                {
                    var panel = list[i]?.TryCast<FieldGimmick09>();
                    if (panel == null) continue;
                    float d = HorizontalDistance(panel.transform.position, pos);
                    if (d < distance) { distance = d; best = panel; }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:WARP nearest panel read failed: {ex.Message}");
            }
            return best;
        }

        #endregion
    }
}

using Il2CppGame;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace SO2RAccess
{
    /// <summary>
    /// The coloured warp panels of FieldGimmick09 (the Field of Wisdom maze,
    /// MF_0036_02A, has red and yellow ones). What the game stores:
    /// <list type="bullet">
    /// <item>each panel: <c>PanelColor</c> (enum <c>FieldGimmick09PanelColor</c>:
    /// Color_01 / Color_02, no colour names) and <c>Destination</c>;</item>
    /// <item>the player: the colour used last, in
    /// <c>UserParameter.GetVariableIntValue(VariableIntValueType.Gimmick09PrevPanelColor)</c>.</item>
    /// </list>
    /// The puzzle rule (rpgsite walkthrough, 2026-12-01): stepping on a panel of
    /// one colour warps you and switches the OTHER colour on; only one colour is
    /// live at a time. The game shows it on each panel too: a switched-on panel
    /// starts on contact (startup type Auto), a switched-off one reports Invalid
    /// — log 2026-12-01: last used Color_01, every Color_01 panel Invalid, every
    /// Color_02 panel Auto. The "inactive" mark reads that state directly.
    ///
    /// Colour names: the enum does not say which value is red, and both colours
    /// use identical materials (NAV:WARPMAT dump), so the tint is set at runtime.
    /// Color_02 = red, Color_01 = yellow: inferred from the rpgsite walkthrough
    /// and CONFIRMED on screen 2026-12-01 (screenshot at about (32, 67) in
    /// MF_0036_02A: "Red panel 29, inactive" (30, 66) shows as a dim red tile,
    /// "Yellow panel 31" (38, 66), switched on, as a bright glowing yellow tile).
    /// <see cref="RedColor"/> and <see cref="YellowColor"/> are the only place
    /// that names the colours.
    ///
    /// Fairness: colour and lit/unlit state are on screen for a sighted player.
    /// A panel carries no arrow or mark (same maze pattern as the floor, only
    /// tinted), but its partner, where it leads, is in plain sight: the same
    /// colour, 8 m straight across the gap. So in a warp maze each panel says
    /// where it leads ("leads East to island 5", <c>NavigationHandler.WarpLeadsLabel</c>),
    /// and red/yellow panels carry no number (user decision 2026-12-01).
    /// </summary>
    internal static class WarpPanels
    {
        /// <summary>The game value shown in red (confirmed on screen, see the class summary).</summary>
        private const FieldGimmick09PanelColor RedColor = FieldGimmick09PanelColor.Color_02;
        /// <summary>The game value shown in yellow (confirmed on screen, see the class summary).</summary>
        private const FieldGimmick09PanelColor YellowColor = FieldGimmick09PanelColor.Color_01;

        /// <summary>Materials already dumped this session (the dump is long; once each is enough).</summary>
        private static readonly HashSet<string> _dumpedMaterials = new HashSet<string>();

        /// <summary>
        /// True when the game has this panel switched off right now: it would
        /// not warp if stepped on (startup type Invalid; a live panel is Auto).
        /// </summary>
        public static bool IsSwitchedOff(FieldGimmickBase gimmick)
        {
            try { return gimmick.GetGimmickStartupType() == GimmickStartupType.Invalid; }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:WARP panel state read failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// The registry kind of a FieldGimmick09 object: red, yellow, or the plain
        /// WarpPanel when the colour cannot be read or is not one of the two.
        /// </summary>
        public static InteractableKind KindOf(FieldGimmickBase gimmick)
        {
            try
            {
                var panel = gimmick?.TryCast<FieldGimmick09>();
                return panel == null ? InteractableKind.WarpPanel : KindFor(panel.PanelColor);
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:WARP panel colour read failed: {ex.Message}");
                return InteractableKind.WarpPanel;
            }
        }

        /// <summary>
        /// Where stepping on the panel puts the player (<c>FieldGimmick09.Destination</c>;
        /// in the Field of Wisdom the partner panel's position). Null when the
        /// object is not a warp panel or the value cannot be read.
        /// </summary>
        public static Vector3? DestinationOf(FieldGimmickBase gimmick)
        {
            try
            {
                var panel = gimmick?.TryCast<FieldGimmick09>();
                return panel != null ? panel.Destination : (Vector3?)null;
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:WARP panel destination read failed: {ex.Message}");
                return null;
            }
        }

        /// <summary>True for the red and yellow panel kinds.</summary>
        public static bool IsColoured(InteractableKind kind) =>
            kind == InteractableKind.WarpPanelRed || kind == InteractableKind.WarpPanelYellow;

        /// <summary>
        /// The colour the player warped with last, as a panel kind; None when no
        /// panel has been used since the puzzle was reset, or the value cannot be read.
        /// </summary>
        public static InteractableKind LastUsedKind() => KindFor(ReadLastUsed(out _));

        /// <summary>
        /// The colour that is switched on now (the one NOT used last); None while
        /// unknown, i.e. before the first warp after a reset.
        /// </summary>
        public static InteractableKind ActiveKind()
        {
            switch (LastUsedKind())
            {
                case InteractableKind.WarpPanelRed:    return InteractableKind.WarpPanelYellow;
                case InteractableKind.WarpPanelYellow: return InteractableKind.WarpPanelRed;
                default:                               return InteractableKind.None;
            }
        }

        /// <summary>The spoken "Red panels active." / "Yellow panels active."; null for any other kind.</summary>
        public static string ActiveAnnouncement(InteractableKind kind)
        {
            switch (kind)
            {
                case InteractableKind.WarpPanelRed:    return Loc.Get("nav_warp_active_red");
                case InteractableKind.WarpPanelYellow: return Loc.Get("nav_warp_active_yellow");
                default:                               return null;
            }
        }

        /// <summary>
        /// The raw last-used value for the log ("Color_01 (1)"), plus whether it
        /// could be read at all.
        /// </summary>
        public static string DescribeLastUsed()
        {
            var value = ReadLastUsed(out bool ok);
            return ok ? $"{value} ({(int)value})" : "unreadable";
        }

        /// <summary>
        /// Debug-log extras for one panel: raw colour, destination, and the
        /// names (and _Color where the shader has one) of the panel's materials,
        /// evidence for the red/yellow mapping. Never spoken.
        /// </summary>
        public static string Describe(FieldGimmickBase gimmick)
        {
            // The caller builds its log line even with debug off; the renderer
            // scan below is not free, so skip it then.
            if (!Main.DebugMode) return "";
            var panel = gimmick?.TryCast<FieldGimmick09>();
            if (panel == null) return "";
            try
            {
                Vector3 d = panel.Destination;
                var marker = panel.PanelObject;
                string markerName = marker != null ? marker.name : "null";
                string materials = marker != null ? DescribeMaterials(marker.gameObject) : "-";
                return $" colour={panel.PanelColor} dest=({d.x:F1},{d.y:F1},{d.z:F1}) " +
                       $"panelObject='{markerName}' materials=[{materials}]";
            }
            catch (Exception ex)
            {
                return $" (panel details failed: {ex.Message})";
            }
        }

        private static InteractableKind KindFor(FieldGimmick09PanelColor color)
        {
            if (color == RedColor) return InteractableKind.WarpPanelRed;
            if (color == YellowColor) return InteractableKind.WarpPanelYellow;
            return InteractableKind.WarpPanel;
        }

        private static FieldGimmick09PanelColor ReadLastUsed(out bool ok)
        {
            ok = false;
            try
            {
                var user = ParameterManager.Instance?.UserParameter;
                if (user == null) return FieldGimmick09PanelColor.Invalid;
                int value = user.GetVariableIntValue(VariableIntValueType.Gimmick09PrevPanelColor);
                ok = true;
                return (FieldGimmick09PanelColor)value;
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:WARP last-used colour read failed: {ex.Message}");
                return FieldGimmick09PanelColor.Invalid;
            }
        }

        private static string DescribeMaterials(GameObject root)
        {
            var parts = new List<string>();
            var renderers = root.GetComponentsInChildren<Renderer>(true);
            if (renderers == null) return "";
            foreach (var renderer in renderers)
            {
                if (renderer == null) continue;
                var mats = renderer.sharedMaterials;
                if (mats == null) continue;
                foreach (var mat in mats)
                {
                    if (mat == null) continue;
                    string colour = mat.HasProperty("_Color") ? $" _Color={FormatColour(mat.GetColor("_Color"))}" : "";
                    parts.Add($"{renderer.name}:{mat.name}{colour}");
                    if (_dumpedMaterials.Add(mat.name)) DumpMaterial(mat);
                }
            }
            return string.Join("; ", parts);
        }

        private static string FormatColour(Color c) => $"({c.r:F2},{c.g:F2},{c.b:F2})";

        /// <summary>
        /// Debug only, once per material: the shader and every property with its
        /// value (colours, numbers, texture names). The panel colours are not in
        /// _Color (white on both, log 2026-12-01); this is where the red/yellow
        /// mapping gets its proof. Never spoken.
        /// </summary>
        private static void DumpMaterial(Material mat)
        {
            try
            {
                var shader = mat.shader;
                if (shader == null) return;
                var props = new List<string>();
                int count = shader.GetPropertyCount();
                for (int i = 0; i < count; i++)
                {
                    string name = shader.GetPropertyName(i);
                    switch (shader.GetPropertyType(i))
                    {
                        case UnityEngine.Rendering.ShaderPropertyType.Color:
                            props.Add($"{name}={FormatColour(mat.GetColor(name))}");
                            break;
                        case UnityEngine.Rendering.ShaderPropertyType.Texture:
                            var tex = mat.GetTexture(name);
                            props.Add($"{name}='{(tex != null ? tex.name : "-")}'");
                            break;
                        case UnityEngine.Rendering.ShaderPropertyType.Float:
                        case UnityEngine.Rendering.ShaderPropertyType.Range:
                            props.Add($"{name}={mat.GetFloat(name):F2}");
                            break;
                    }
                }
                DebugLogger.LogGameValue("NAV:WARPMAT",
                    $"'{mat.name}' shader='{shader.name}' {string.Join(" ", props)}");
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:WARPMAT dump failed for '{mat.name}': {ex.Message}");
            }
        }
    }
}

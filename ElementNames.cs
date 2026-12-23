using Il2CppGame;
using System;
using System.Collections.Generic;

namespace SO2RAccess
{
    /// <summary>
    /// Names the entries of the game's element panel (status, equipment and battle
    /// pause). The panel's data carries no element, only its place in the list.
    /// </summary>
    public static class ElementNames
    {
        /// <summary>
        /// Order of the six-entry panel: the ElementID order without LIGHTNING, STAR and
        /// NEGATIVE, which no skill in the game uses. Every log shows six entries.
        /// </summary>
        private static readonly string[] _panelKeys =
            { "element_earth", "element_water", "element_fire", "element_wind", "element_light", "element_dark" };

        /// <summary>
        /// The spoken element name of entry <paramref name="index"/> in a panel with
        /// <paramref name="count"/> entries; a plain number when the panel has another
        /// size than expected, because a wrong element is worse than none.
        /// </summary>
        public static string ForPanelEntry(int index, int count) =>
            count == _panelKeys.Length && index >= 0 && index < count
                ? Loc.Get(_panelKeys[index])
                : Loc.Get("element_n", index + 1);

        /// <summary>
        /// Debug log of a character's resistances by ElementID, to check the panel order
        /// against the game's own data.
        /// </summary>
        public static void LogResistances(string name, CharacterParameter charParam)
        {
            if (!DebugLogger.Enabled || charParam == null) return;
            try
            {
                var values = charParam.ElementResistances;
                if (values == null) return;
                var parts = new List<string>();
                for (int i = 0; i < values.Length; i++)
                    parts.Add($"{i}/{(ElementID)i}={values[i]}");
                DebugLogger.LogGameValue("Elements", $"{name}: {string.Join(", ", parts)}");
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"ElementNames.LogResistances: {ex.Message}");
            }
        }
    }
}

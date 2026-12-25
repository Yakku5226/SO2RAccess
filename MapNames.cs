using Il2CppGame;
using System;
using System.Collections.Generic;

namespace SO2RAccess
{
    /// <summary>
    /// The spoken name of a map, from the game's own data and in the game's language.
    /// </summary>
    internal static class MapNames
    {
        /// <summary>The game text language the names in <see cref="_mapNameCache"/> are in.</summary>
        private static int _mapNameLanguage = -1;

        /// <summary>
        /// Cache of resolved map names from the game's ConstFieldParameter data.
        /// Populated on first lookup per FieldmapID, persists for the session.
        /// </summary>
        private static readonly Dictionary<string, string> _mapNameCache =
            new Dictionary<string, string>();

        /// <summary>
        /// Resolves a FieldmapID to a human-readable destination name.
        /// Priority: manual overrides → game data (ConstFieldParameter + TextManager) → code suffix.
        /// Results are cached for the session.
        /// </summary>
        public static string ResolveMapName(FieldmapID destId)
        {
            string destCode = destId.ToString();

            // 1. The two world maps have spoken names of their own (the game's
            //    field name data does not cover them).
            if (destId == FieldmapID.EXPEL) return Loc.Get("wm_name_expel");
            if (destId == FieldmapID.NEDE) return Loc.Get("wm_name_nede");

            // 2. Check cache; it holds names in one language only
            int language = LanguageHandler.TryReadGameLanguage();
            if (language != _mapNameLanguage)
            {
                _mapNameCache.Clear();
                _mapNameLanguage = language;
            }
            if (_mapNameCache.TryGetValue(destCode, out string cached))
                return cached;

            // 3. Try game data: ConstFieldParameter.FieldmapNameID → TextManager
            string resolved = null;
            try
            {
                var paramMgr = ParameterManager.Instance;
                if (paramMgr != null)
                {
                    var fieldParam = paramMgr.GetFieldParameter(destId);
                    if (fieldParam != null)
                    {
                        string nameKey = fieldParam.FieldmapNameID;
                        DebugLogger.LogGameValue("NAV:MAP_KEY",
                            $"{destCode} → FieldmapNameID='{nameKey}'");

                        if (!string.IsNullOrEmpty(nameKey))
                        {
                            // Try resolving through the game's text system
                            var textMgr = TextManager.Instance;
                            if (textMgr != null)
                            {
                                string text = textMgr.GetMessage(
                                    nameKey, TextManager.MessageType.System);
                                if (!string.IsNullOrEmpty(text))
                                {
                                    resolved = text;
                                    DebugLogger.LogGameValue("NAV:MAP_NAME",
                                        $"{destCode} → '{resolved}' (via TextManager)");
                                }
                            }

                            // If TextManager didn't resolve, use the raw key
                            // (it might already be a readable name)
                            if (resolved == null)
                            {
                                resolved = nameKey;
                                DebugLogger.LogGameValue("NAV:MAP_NAME",
                                    $"{destCode} → '{resolved}' (raw key)");
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:MAP_NAME error for {destCode}: {ex.Message}");
            }

            // 4. Fallback: last underscore segment (e.g. "MF_0003_22A" → "22A")
            if (resolved == null)
            {
                int last = destCode.LastIndexOf('_');
                resolved = (last >= 0 && last < destCode.Length - 1)
                    ? destCode.Substring(last + 1)
                    : destCode;
                DebugLogger.LogGameValue("NAV:MAP_NAME",
                    $"{destCode} → '{resolved}' (fallback suffix)");
            }

            _mapNameCache[destCode] = resolved;
            return resolved;
        }
    }
}

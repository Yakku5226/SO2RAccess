using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using Il2CppGame;

namespace SO2RAccess
{
    /// <summary>
    /// Shared text-cleaning utilities for stripping rich-text markup from game strings.
    /// Used by any handler that needs to announce game text via the screen reader.
    /// </summary>
    public static class TextUtil
    {
        /// <summary>Extracts the name from sprite tags (e.g. "&lt;sprite name=R1&gt;" → "R1").</summary>
        private static readonly Regex _spriteNameExtractor = new Regex(
            @"<sprite\s+name\s*=\s*([^>]+?)>", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        /// <summary>The word the game shows in an empty text field, in each of its text languages.</summary>
        private static readonly HashSet<string> _nonePlaceholders =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "None", "なし", "Aucun", "Aucune", "Keine", "Keiner", "Nessuno", "Nessuna",
              "Ninguno", "Ninguna", "无", "無", "없음", "-", "---" };

        /// <summary>
        /// True when a game text field holds nothing worth speaking: it is empty or
        /// consists only of the game's word for "none".
        /// </summary>
        public static bool IsNone(string text) =>
            string.IsNullOrWhiteSpace(text) || _nonePlaceholders.Contains(text.Trim().TrimEnd('.'));

        /// <summary>
        /// Marks the end of a button name that touches the next word, so "L1" + "Combo
        /// Link" is read "L1 Combo Link". See <see cref="StripTags"/>.
        /// </summary>
        private const char SpriteEnd = '\u0001';
        private static readonly Regex _spriteJoinedToWord = new Regex(
            SpriteEnd + "((?:<[^>]+>)*)(?=[A-Za-z])", RegexOptions.Compiled);

        /// <summary>Strips any remaining rich text tags from game strings.</summary>
        private static readonly Regex _tagStripper = new Regex("<[^>]+>", RegexOptions.Compiled);
        /// <summary>Controller-type prefixes stripped from sprite names for readability.</summary>
        private static readonly string[] _spritePrefixes =
            { "PS5_", "PS4_", "Xbox_", "Switch_", "PC_", "Gamepad_" };

        /// <summary>
        /// Removes a controller-type prefix from a sprite name so the screen
        /// reader hears the plain button name (e.g. "PS4_Cross" → "Cross").
        /// </summary>
        public static string StripControllerPrefix(string spriteName)
        {
            if (string.IsNullOrEmpty(spriteName)) return spriteName;
            foreach (var prefix in _spritePrefixes)
            {
                if (spriteName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return spriteName.Substring(prefix.Length);
            }
            return spriteName;
        }

        /// <summary>
        /// Cleans rich text from a game string. Sprite tags become the plain button
        /// name ("&lt;sprite name=PS4_Cross&gt;" → "Cross"), then any remaining tags
        /// are stripped.
        /// </summary>
        public static string StripTags(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            text = _spriteNameExtractor.Replace(text, m => StripControllerPrefix(m.Groups[1].Value) + SpriteEnd);
            text = _spriteJoinedToWord.Replace(text, "$1 ").Replace(SpriteEnd.ToString(), "");
            text = _tagStripper.Replace(text, "");
            return text.Trim();
        }

        /// <summary>Visible text of a game text field without rich-text tags, "" when absent.</summary>
        public static string ReadText(GameText field)
        {
            if (field == null) return "";
            try { return StripTags(((Il2CppTMPro.TMP_Text)field).text ?? ""); }
            catch { return ""; } // the field was destroyed with its window
        }

        /// <summary>
        /// The game's System text for a message key with the button icon and any
        /// other tags removed ("&lt;sprite name=Cross&gt;Jump" → "Jump"); null when
        /// the key is empty or the text does not resolve (native-only keys).
        /// </summary>
        public static string ResolveSystemText(string messageID)
        {
            if (string.IsNullOrEmpty(messageID)) return null;
            try
            {
                string text = TextManager.Instance?.GetMessage(messageID, TextManager.MessageType.System);
                if (string.IsNullOrEmpty(text)) return null;
                text = _spriteTagRemover.Replace(text, "");
                text = StripTags(text);
                return text.Length == 0 ? null : text;
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"TextUtil: system text '{messageID}' failed: {ex.Message}");
                return null;
            }
        }

        /// <summary>Removes sprite tags outright (the button icon of a prompt), unlike <see cref="StripTags"/> which keeps their name.</summary>
        private static readonly Regex _spriteTagRemover = new Regex("<sprite[^>]*>", RegexOptions.Compiled);

        /// <summary>First letter large, the rest small: "CLAUDE" → "Claude", for names read out of ids.</summary>
        public static string Capitalize(string text) =>
            string.IsNullOrEmpty(text) ? text : char.ToUpperInvariant(text[0]) + text.Substring(1).ToLowerInvariant();

        /// <summary>A party member's name in the game's language, from the id when the game has none.</summary>
        public static string CharacterName(PlayerID playerID)
        {
            try
            {
                string name = ParameterManager.Instance?.UserParameter?.GetCharacterParameter(playerID)?.CharacterName;
                if (!string.IsNullOrEmpty(name)) return name;
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"TextUtil.CharacterName({playerID}): {ex.Message}");
            }
            return Capitalize(playerID.ToString());
        }

        /// <summary>
        /// Parses a charaNameID key into a readable enemy name.
        /// e.g. "CHARA_LIZARDAXE" → "Lizardaxe", "MON_VOPALBUNNY" → "Vopalbunny".
        /// Strips the "CHARA_" or "MON_" prefix and converts to title case.
        /// </summary>
        public static string ParseCharaNameID(string key)
        {
            if (string.IsNullOrEmpty(key)) return "";

            string name = key;
            if (name.StartsWith("CHARA_", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(6);
            else if (name.StartsWith("MON_", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(4);

            if (string.IsNullOrEmpty(name)) return key;

            return Capitalize(name);
        }

        /// <summary>
        /// Resolves a charaNameID key to a display name: tries
        /// TextManager.GetMessage for each given message type in order (defaults
        /// to System), falling back to <see cref="ParseCharaNameID"/> when the
        /// game text is unavailable (e.g. in battle, where some keys don't
        /// resolve natively). Returns "" for a null/empty key.
        /// </summary>
        public static string ResolveCharaNameKey(
            string nameKey, params TextManager.MessageType[] types)
        {
            if (string.IsNullOrEmpty(nameKey)) return "";
            if (types == null || types.Length == 0)
                types = new[] { TextManager.MessageType.System };
            try
            {
                var tm = TextManager.Instance;
                if (tm != null)
                {
                    foreach (var t in types)
                    {
                        string resolved = tm.GetMessage(nameKey, t);
                        if (!string.IsNullOrEmpty(resolved))
                            return StripTags(resolved);
                    }
                }
            }
            catch { /* IL2CPP/native unavailable — fall back to key parsing */ }
            return ParseCharaNameID(nameKey);
        }

        /// <summary>
        /// Resolves an item's display name from its numeric itemID via ParameterManager
        /// and TextManager. Returns null when the item parameter or its name key is
        /// missing. Falls back to parsing the raw key (e.g. "ITEM_BLUEBERRY" →
        /// "Blueberry") when TextManager can't resolve it (some keys only resolve in
        /// native code).
        /// </summary>
        public static string ResolveItemName(int itemID)
        {
            try
            {
                var param = ParameterManager.Instance?.GetItemParameter(itemID);
                if (param == null) return null;

                string nameID = param.itemNameID;
                if (string.IsNullOrEmpty(nameID)) return null;

                // The game's own item text lookup first (the battle item menu uses it and
                // gets real names); the text manager's item table second. Either can hand
                // back the key itself for a missing entry ("0769", log 2026-09-28 13:37),
                // which is not a name.
                string fromGame = SafeItemMessage(ParameterManager.Instance, nameID);
                if (IsRealName(fromGame, nameID)) return StripTags(fromGame);

                var tm = TextManager.Instance;
                if (tm != null)
                {
                    string resolved = tm.GetMessage(nameID, TextManager.MessageType.Item);
                    if (IsRealName(resolved, nameID)) return StripTags(resolved);
                }

                string fallback = nameID;
                if (fallback.StartsWith("ITEM_", StringComparison.OrdinalIgnoreCase))
                    fallback = fallback.Substring(5);

                // A numeric key ("0813", "ITEM_0024") is not readable text: report no name so
                // the caller uses its own fallback instead of speaking an id (log 2026-09-28).
                if (!IsRealName(fallback, null))
                {
                    DebugLogger.LogState($"TextUtil.ResolveItemName({itemID}): key '{nameID}' has no text.");
                    return null;
                }

                // Fallback: parse key (e.g. "ITEM_BLUEBERRY" → "Blueberry").
                return Capitalize(fallback.Replace('_', ' '));
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"TextUtil.ResolveItemName({itemID}) error: {ex.Message}");
                return null;
            }
        }

        private static string SafeItemMessage(ParameterManager pm, string nameID)
        {
            try { return pm?.GetItemMessage(nameID); }
            catch { return null; }
        }

        /// <summary>True when a looked-up text is a readable name, not empty, the key itself or a bare number.</summary>
        private static bool IsRealName(string text, string key)
        {
            if (string.IsNullOrWhiteSpace(text) || text == key) return false;
            foreach (char c in text) if (c < '0' || c > '9') return true;
            return false;
        }

        /// <summary>
        /// Resolves a factor's (talent / passive ability) display name from its
        /// <see cref="FactorID"/>. Factors are the game's internal representation of
        /// talents such as "Nimble Fingers"; reward popups carry them as a factorID
        /// with no plain name. Chain: GetFactorParameter(id).messageID →
        /// GetFactorMessage(messageID) → display name. Returns null when the id is
        /// INVALID or no message exists.
        /// </summary>
        public static string ResolveFactorName(FactorID factorID)
        {
            try
            {
                if (factorID == FactorID.INVALID) return null;

                var pm = ParameterManager.Instance;
                if (pm == null) return null;

                var fp = pm.GetFactorParameter(factorID);
                if (fp == null) return null;

                string messageID = fp.messageID;
                if (string.IsNullOrEmpty(messageID)) return null;

                string name = pm.GetFactorMessage(messageID);
                return string.IsNullOrEmpty(name) ? null : StripTags(name);
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"TextUtil.ResolveFactorName({factorID}) error: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Joins sentence fragments into one readout separated by ". ", collapsing a
        /// trailing period already on a fragment so the result never contains a double
        /// period (e.g. "A straight blade." + "None" → "A straight blade. None", not
        /// "A straight blade.. None"). Null/whitespace fragments are skipped. The
        /// returned string carries no trailing punctuation; callers append their own.
        /// </summary>
        public static string JoinSentences(IEnumerable<string> fragments)
        {
            if (fragments == null) return "";
            var cleaned = new List<string>();
            foreach (var fragment in fragments)
            {
                if (string.IsNullOrWhiteSpace(fragment)) continue;
                string p = fragment.Trim();
                if (p.EndsWith(".")) p = p.Substring(0, p.Length - 1).TrimEnd();
                if (p.Length > 0) cleaned.Add(p);
            }
            return string.Join(". ", cleaned);
        }

        /// <summary>Line breaks and runs of whitespace inside game text.</summary>
        private static readonly Regex _whitespaceRun = new Regex(@"\s+", RegexOptions.Compiled);
        /// <summary>Whitespace sitting between a word and its punctuation ("word ." → "word.").</summary>
        private static readonly Regex _spaceBeforePunctuation = new Regex(@"\s+([.,;:!?])", RegexOptions.Compiled);
        /// <summary>A period tacked onto a question/exclamation mark ("end?." → "end?").</summary>
        private static readonly Regex _periodAfterTerminal = new Regex(@"([!?])\s*\.(?!\.)", RegexOptions.Compiled);
        /// <summary>Exactly two periods (a sentence period plus a joiner's), never an ellipsis.</summary>
        private static readonly Regex _doublePeriod = new Regex(@"(?<!\.)\.\s*\.(?!\.)", RegexOptions.Compiled);

        /// <summary>
        /// Final clean-up applied to every screen-reader message. Game texts are wrapped
        /// for the screen (line breaks, trailing spaces before a line break) and many
        /// readouts join sentences that already end in punctuation, which makes the
        /// screen reader say "dot" instead of pausing. Collapses whitespace runs to one
        /// space, removes spaces before punctuation, and merges "?." / "!." / ".." into
        /// the single mark. Ellipses ("...") are left alone.
        /// </summary>
        public static string NormalizeSpeech(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            text = _whitespaceRun.Replace(text, " ");
            text = _spaceBeforePunctuation.Replace(text, "$1");
            text = _periodAfterTerminal.Replace(text, "$1");
            text = _doublePeriod.Replace(text, ".");
            return text.Trim();
        }

        /// <summary>
        /// Appends the standard ". N of M." list-position suffix to a screen-reader
        /// message. <paramref name="index"/> is 0-based, so index 2 of count 5
        /// produces ". 3 of 5.". Any trailing whitespace and a single sentence period
        /// already on the buffer are collapsed first, so a preceding segment that ends
        /// in "." doesn't produce a double period before the suffix.
        /// </summary>
        public static void AppendPosition(StringBuilder sb, int index, int count)
        {
            while (sb.Length > 0 && sb[sb.Length - 1] == ' ') sb.Length--;
            if (sb.Length > 0 && sb[sb.Length - 1] == '.') sb.Length--;
            sb.Append(". ").Append(Loc.Get("camp_item_position", index + 1, count));
        }
    }
}

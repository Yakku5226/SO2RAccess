using HarmonyLib;
using Il2CppGame;
using MelonLoader;
using System;
using System.Collections.Generic;
using System.Text;

namespace SO2RAccess
{
    // Battle skill screens: the spoken text of a skill (readouts, target, element, bonus names).
    public partial class CampMenuHandler
    {
        #region Announcement Builders

        /// <summary>
        /// Builds a detailed tactical readout for the root battle skill menu.
        /// Format: Name. MP: X. Type: Y. Target: Z. Element: A. Range: B. Effect. Description. Level: X of Y.
        /// Fields with empty/zero values are omitted.
        /// </summary>
        private static string BuildRootBattleSkillAnnouncement(
            UIBattleSkillInformationData data, string targetTypeStr)
        {
            var parts = new List<string>();

            string name = data.battleSkillName ?? "";
            if (!string.IsNullOrEmpty(name))
                parts.Add(name);

            // MP cost
            if (data.consumeMP > 0)
                parts.Add(Loc.Get("camp_root_battleskill_mp", data.consumeMP));

            // Damage type
            string typeStr = MapDamageSpeciallyType(data.damageSpeciallyType);
            if (!string.IsNullOrEmpty(typeStr))
                parts.Add(typeStr);

            // Target type (from ParameterManager lookup)
            if (!string.IsNullOrEmpty(targetTypeStr))
                parts.Add(targetTypeStr);

            // Elements
            var elements = data.elementIDList;
            if (elements != null && elements.Count > 0)
            {
                var names = new List<string>();
                for (int i = 0; i < elements.Count; i++)
                {
                    string eName = MapElementName(elements[i]);
                    if (!string.IsNullOrEmpty(eName))
                        names.Add(eName);
                }
                if (names.Count > 0)
                    parts.Add(Loc.Get("camp_root_battleskill_element", string.Join(", ", names)));
            }

            // Range
            string range = data.rangeDescription ?? "";
            if (!string.IsNullOrEmpty(range))
                parts.Add(Loc.Get("camp_root_battleskill_range", range));

            // Effect description
            string effect = (data.effectDescription ?? "").TrimEnd('.', ' ');
            if (!TextUtil.IsNone(effect))
                parts.Add(effect);

            // Description
            string desc = (data.battleSkillDescription ?? "").TrimEnd('.', ' ');
            if (!string.IsNullOrEmpty(desc))
                parts.Add(desc);

            // Level
            if (data.skillLevelMax > 0)
                parts.Add(Loc.Get("camp_root_battleskill_level", data.skillLevel, data.skillLevelMax));

            return parts.Count > 0 ? string.Join(". ", parts) + "." : "";
        }

        /// <summary>
        /// Builds an upgrade-focused readout for the Enhance battle/combat skill menu.
        /// Battle skills: Name. MP. Level. BP. Effect. Description. Upgrade: bonuses.
        /// Combat skills: Name. Level. BP. Description. Upgrade: effect.
        /// Level and upgrade info use list item data for combat skills (info panel is 0/0).
        /// At max level, upgrade section is omitted and level shows ", max".
        /// </summary>
        private static string BuildEnhanceBattleSkillAnnouncement(
            UIBattleSkillInformationData data, int pointCost, bool isMaxLevel,
            string balance, bool isCombatSkill,
            int listSkillLevel, int listSkillLevelMax)
        {
            var parts = new List<string>();

            string name = data.battleSkillName ?? "";
            if (!string.IsNullOrEmpty(name))
                parts.Add(name);

            // MP cost (right after name — zero for combat skills, so naturally skipped)
            if (data.consumeMP > 0)
                parts.Add(Loc.Get("camp_enhance_mp", data.consumeMP));

            // Level — use list item data when available (combat skills have 0/0 on info panel)
            int level = listSkillLevelMax > 0 ? listSkillLevel : data.skillLevel;
            int levelMax = listSkillLevelMax > 0 ? listSkillLevelMax : data.skillLevelMax;
            if (levelMax > 0)
            {
                if (isMaxLevel)
                    parts.Add(Loc.Get("camp_enhance_level_max", level, levelMax));
                else
                    parts.Add(Loc.Get("camp_enhance_level", level, levelMax));
            }

            // Point balance and cost (BP for both battle and combat skills)
            if (pointCost > 0 && !string.IsNullOrEmpty(balance))
            {
                parts.Add(Loc.Get("camp_enhance_bp", balance, pointCost));
            }

            string effect = (data.effectDescription ?? "").TrimEnd('.', ' ');
            string desc = (data.battleSkillDescription ?? "").TrimEnd('.', ' ');

            // Avoid reading identical text twice (e.g. Body Control: both are "Reduces daze time")
            bool effectSameAsDesc = !string.IsNullOrEmpty(effect) && !string.IsNullOrEmpty(desc)
                && string.Equals(effect, desc, StringComparison.OrdinalIgnoreCase);

            if (isCombatSkill)
            {
                // Combat skills: Description first, then effect as "Upgrade:" label
                if (!string.IsNullOrEmpty(desc))
                    parts.Add(desc);

                if (!isMaxLevel && !string.IsNullOrEmpty(effect) && !effectSameAsDesc)
                    parts.Add(Loc.Get("camp_enhance_next", effect));
            }
            else
            {
                // Battle skills: Effect, Description, then bonus list as "Upgrade:"
                if (!string.IsNullOrEmpty(effect))
                    parts.Add(effect);

                if (!string.IsNullOrEmpty(desc) && !effectSameAsDesc)
                    parts.Add(desc);

                if (!isMaxLevel)
                {
                    string bonusStr = BuildBonusList(data.bonusDataList);
                    if (!string.IsNullOrEmpty(bonusStr))
                        parts.Add(Loc.Get("camp_enhance_next", bonusStr));
                }
            }

            return parts.Count > 0 ? string.Join(". ", parts) + "." : "";
        }

        #endregion

        #region Helper Methods

        /// <summary>
        /// Target type of the skill the Special Arts/Spells screen shows, as localized
        /// text, or empty. Rows are looked up by name, because the information panel can
        /// fire before the cursor index moves.
        /// </summary>
        private static string ResolveSkillTargetType(string skillName)
        {
            if (_battleSkillSettingSelector == null || string.IsNullOrEmpty(skillName)) return "";
            try
            {
                BattleSkillID? skillId = null;
                if (_battleSkillSettingSelector.currentState == UICampBattleSkillSettingSelector.State.Equip)
                {
                    var rows = _battleSkillSettingSelector.equipListSelector
                        ?.TryCast<UIListSelectorBase>()?.currentDataList;
                    for (int i = 0; i < (rows?.Count ?? 0) && skillId == null; i++)
                    {
                        var row = rows[i]?.TryCast<UICampBattleSkillSettingEquipListItemData>();
                        if (row != null && row.battleSkillName == skillName) skillId = row.battleSkillID;
                    }
                }
                else
                {
                    skillId = FindPickerRow(skillName, out _, out _)?.battleSkillID;
                }

                var parameter = skillId.HasValue
                    ? ParameterManager.Instance?.GetBattleSkillParameter(skillId.Value) : null;
                if (parameter != null) return MapTargetType(parameter.targetType);
                DebugLogger.LogState($"CampBattleSkill: no target type for '{skillName}' (row found: {skillId.HasValue}).");
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"ResolveSkillTargetType failed: {ex.Message}");
            }
            return "";
        }

        /// <summary>The row of the skill picker with this name, its index and the row count, or null.</summary>
        private static UIBattleSkillListItemData FindPickerRow(string skillName, out int index, out int count)
        {
            var rows = _battleSkillSettingSelector?.battleSkillListSelector
                ?.TryCast<UIListSelectorBase>()?.currentDataList;
            count = rows?.Count ?? 0;
            for (index = 0; index < count; index++)
            {
                var row = rows[index]?.TryCast<UIBattleSkillListItemData>();
                if (row != null && row.battleSkillName == skillName) return row;
            }
            index = -1;
            return null;
        }

        /// <summary>
        /// Completes a readout while a skill is being chosen: the position in the list
        /// and, on entry, the button it is for. <paramref name="isEntry"/> is true until
        /// the entry readout has been spoken.
        /// </summary>
        private static string DescribePickerRow(string text, string skillName, out bool isEntry)
        {
            isEntry = false;
            try
            {
                if (_battleSkillSettingSelector == null || _battleSkillSettingSelector.currentState
                    != UICampBattleSkillSettingSelector.State.SelectBattleSkill) return text;

                if (FindPickerRow(skillName, out int index, out int count) != null)
                {
                    var sb = new StringBuilder(text);
                    TextUtil.AppendPosition(sb, index, count);
                    text = sb.ToString();
                }

                if (!_pickerEntryPending) return text;
                isEntry = true;

                // Commands such as "Set Spells" open the same list without a button.
                string button = StripTags(_battleSkillSettingSelector.equipListSelector
                    ?.GetCurrentData()?.categoryName ?? "");
                return string.IsNullOrEmpty(button) ? text
                    : $"{Loc.Get("camp_battleskill_setting_assigning", button)}. {text}";
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"DescribePickerRow failed: {ex.Message}");
                return text;
            }
        }

        /// <summary>
        /// Maps DamageSpeciallyType enum to a localized type string.
        /// </summary>
        private static string MapDamageSpeciallyType(DamageSpeciallyType type)
        {
            return type switch
            {
                DamageSpeciallyType.DAMAGE => Loc.Get("camp_root_battleskill_type_damage"),
                DamageSpeciallyType.DURABILITY => Loc.Get("camp_root_battleskill_type_durability"),
                DamageSpeciallyType.DAMAGE_DURABILITY => Loc.Get("camp_root_battleskill_type_damage_durability"),
                DamageSpeciallyType.SUPPORT => Loc.Get("camp_root_battleskill_type_support"),
                _ => ""
            };
        }

        /// <summary>
        /// Maps TargetType enum to a localized target string.
        /// </summary>
        private static string MapTargetType(TargetType type)
        {
            return type switch
            {
                TargetType.ENEMY => Loc.Get("camp_root_battleskill_target_enemy"),
                TargetType.ENEMY_ALL => Loc.Get("camp_root_battleskill_target_enemy_all"),
                TargetType.PLAYER => Loc.Get("camp_root_battleskill_target_player"),
                TargetType.PLAYER_ALL => Loc.Get("camp_root_battleskill_target_player_all"),
                TargetType.SELF => Loc.Get("camp_root_battleskill_target_self"),
                _ => ""
            };
        }

        /// <summary>
        /// Maps ElementID enum to a localized element name.
        /// Returns empty for INVALID, NOTHING, and MAX.
        /// </summary>
        private static string MapElementName(ElementID id)
        {
            return id switch
            {
                ElementID.EARTH => Loc.Get("element_earth"),
                ElementID.WATER => Loc.Get("element_water"),
                ElementID.FIRE => Loc.Get("element_fire"),
                ElementID.WIND => Loc.Get("element_wind"),
                ElementID.LIGHTNING => Loc.Get("element_lightning"),
                ElementID.STAR => Loc.Get("element_star"),
                ElementID.NEGATIVE => Loc.Get("element_negative"),
                ElementID.LIGHT => Loc.Get("element_light"),
                ElementID.DARK => Loc.Get("element_dark"),
                _ => ""
            };
        }

        /// <summary>
        /// Maps BattleSkillEnhanceBonusType to a localized bonus name.
        /// </summary>
        private static string MapBonusType(BattleSkillEnhanceBonusType type)
        {
            return type switch
            {
                BattleSkillEnhanceBonusType.DAMAGE_UP => Loc.Get("camp_enhance_bonus_damage_up"),
                BattleSkillEnhanceBonusType.HIT_UP => Loc.Get("camp_enhance_bonus_hit_up"),
                BattleSkillEnhanceBonusType.CRITICAL_UP => Loc.Get("camp_enhance_bonus_critical_up"),
                BattleSkillEnhanceBonusType.RANGE_EXPANSION => Loc.Get("camp_enhance_bonus_range_expansion"),
                BattleSkillEnhanceBonusType.HEAL_UP => Loc.Get("camp_enhance_bonus_heal_up"),
                BattleSkillEnhanceBonusType.GRANT_UP => Loc.Get("camp_enhance_bonus_grant_up"),
                BattleSkillEnhanceBonusType.ADD_ATTRACTING => Loc.Get("camp_enhance_bonus_add_attracting"),
                BattleSkillEnhanceBonusType.STOP_TIME_UP => Loc.Get("camp_enhance_bonus_stop_time_up"),
                BattleSkillEnhanceBonusType.CHANGE_EFFECT => Loc.Get("camp_enhance_bonus_change_effect"),
                BattleSkillEnhanceBonusType.ADD_PENETRATION => Loc.Get("camp_enhance_bonus_add_penetration"),
                BattleSkillEnhanceBonusType.IGNORE_DEFENCE => Loc.Get("camp_enhance_bonus_ignore_defence"),
                BattleSkillEnhanceBonusType.ADD_WEAKNESS_ATTACK => Loc.Get("camp_enhance_bonus_weakness_attack"),
                BattleSkillEnhanceBonusType.RECOVER_ABNORMAL => Loc.Get("camp_enhance_bonus_recover_abnormal"),
                _ => ""
            };
        }

        /// <summary>
        /// Builds a comma-separated list of upgrade bonuses from bonusDataList.
        /// Only includes bonuses where isUp is true (improvements at next level).
        /// Uses bonusName if available, otherwise maps bonusType to a Loc string.
        /// </summary>
        private static string BuildBonusList(
            Il2CppSystem.Collections.Generic.List<UIEnhanceBonusData> bonusDataList)
        {
            if (bonusDataList == null || bonusDataList.Count == 0)
                return "";

            var bonusNames = new List<string>();
            for (int i = 0; i < bonusDataList.Count; i++)
            {
                try
                {
                    var bonus = bonusDataList[i];
                    if (bonus == null || !bonus.isUp) continue;

                    string bName = bonus.bonusName ?? "";
                    if (string.IsNullOrEmpty(bName))
                        bName = MapBonusType(bonus.bonusType);

                    if (!string.IsNullOrEmpty(bName))
                        bonusNames.Add(bName);
                }
                catch (Exception ex)
                {
                    DebugLogger.LogState($"BuildBonusList entry {i} failed: {ex.Message}");
                }
            }

            return bonusNames.Count > 0 ? string.Join(", ", bonusNames) : "";
        }

        /// <summary>
        /// Appends text to a StringBuilder, ensuring it ends with exactly ". ".
        /// Prevents double punctuation when game data already ends with a period.
        /// </summary>
        private static void AppendSentence(StringBuilder sb, string text)
        {
            sb.Append(text.TrimEnd('.', ' ')).Append(". ");
        }

        /// <summary>
        /// Returns the point balance of the character whose tab is selected: BP
        /// (CharacterParameter.CombatSkillPoint) for UISelectBattleSkillSelector and
        /// UICampCombatSkillSelector, SP (CharacterParameter.SkillPoint) for
        /// UICampSkillSelector. Read from the game data, not from the selector's
        /// skillPointValue text: on screen open the info hook fires before the game
        /// has filled that text, so it still held the prefab placeholder "9999"
        /// (log 2026-09-26 09:57:45, Guardbreak "BP: 9999 / 95"). The on-screen text
        /// stays as the fallback when the character lookup fails. Empty string when
        /// nothing is readable.
        /// </summary>
        private static string ReadSkillPointBalance(object selector)
        {
            try
            {
                var tabBase = selector as UICharacterTabListSelectorBase;
                bool isSpecialty = selector is UICampSkillSelector;

                if (tabBase != null)
                {
                    var charaParam = ParameterManager.Instance?.UserParameter?
                        .GetCharacterParameter(tabBase.CurrentPlayerID);
                    if (charaParam != null)
                    {
                        int points = isSpecialty ? charaParam.SkillPoint : charaParam.CombatSkillPoint;
                        return points.ToString();
                    }
                    DebugLogger.LogState(
                        $"ReadSkillPointBalance: no CharacterParameter for {tabBase.CurrentPlayerID}, using on-screen text.");
                }

                GameText gt = null;
                if (selector is UISelectBattleSkillSelector bs)
                    gt = bs.skillPointValue;
                else if (selector is UICampCombatSkillSelector cs)
                    gt = cs.skillPointValue;
                else if (selector is UICampSkillSelector ss)
                    gt = ss.skillPointValue;

                if (gt == null) return "";
                string text = gt.text;
                return string.IsNullOrEmpty(text) ? "" : text.Trim();
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"ReadSkillPointBalance failed: {ex.Message}");
                return "";
            }
        }

        #endregion
    }
}

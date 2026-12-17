using Il2CppGame;
using MelonLoader;
using System;
using System.Text;

namespace SO2RAccess
{
    // Partial class fragment of CampMenuHandler: what is special about spellcasters (Rena,
    // Celine, Leon, Noel) on the root Special Arts/Spells screen.
    //
    // Their slot list differs from a fighter's: L1, R1 and Assault Action, then the two
    // commands "Set Spells" and "Use Spell". They have no combo link slots; the game keeps
    // two rows for them in the list, but hides them and the cursor skips them (log
    // 2026-12-17 10:57: row 3 of 7 was followed by row 6 of 7).
    public partial class CampMenuHandler
    {
        // "Set Spells": which spell the cursor was on and whether it was switched on, so a
        // toggle is spoken although neither the cursor nor the information panel moves.
        private static string _spellToggleName = null;
        private static bool _spellToggleOn = false;

        /// <summary>
        /// Position of a slot row among the rows the player can reach, and their number.
        /// </summary>
        private static void CountReachableSlots(int currentIndex, int rowCount,
            out int position, out int total)
        {
            position = 0;
            total = 0;
            bool isCaster = _battleSkillEquipListSel.CurrentState
                            == UICampBattleSkillEquipListSelector.State.SpellCaster;

            for (int i = 0; i < rowCount; i++)
            {
                var row = _battleSkillEquipListSel.GetEquipListData(i);
                if (i != currentIndex && isCaster && IsHiddenCasterRow(row)) continue;
                total++;
                if (i <= currentIndex) position = total;
            }
        }

        /// <summary>True for a combo link row or an empty filler row in a spellcaster's list.</summary>
        private static bool IsHiddenCasterRow(UICampBattleSkillSettingEquipListItemData row)
        {
            if (row == null) return true;
            return row.equipPosition switch
            {
                UICampBattleSkillEquipListSelector.EquipPosition.BattleSkillLinkCombo1 => true,
                UICampBattleSkillEquipListSelector.EquipPosition.BattleSkillLinkCombo2 => true,
                UICampBattleSkillEquipListSelector.EquipPosition.Invalid =>
                    string.IsNullOrEmpty(row.battleSkillName),
                _ => false
            };
        }

        /// <summary>Writes every row of the slot list to the debug log.</summary>
        private static void LogSlotRows(int rowCount)
        {
            if (!Main.DebugMode) return;

            var sb = new StringBuilder();
            for (int i = 0; i < rowCount; i++)
            {
                var row = _battleSkillEquipListSel.GetEquipListData(i);
                sb.Append($" [{i + 1}: {(row == null ? "null" : row.equipPosition + " '" + row.battleSkillName + "'")}]");
            }
            DebugLogger.LogState(
                $"CampBattleSkillSetting: list state={_battleSkillEquipListSel.CurrentState}, rows:{sb}");
        }

        /// <summary>
        /// "Use in battle: on/off." for a spell in the "Set Spells" list, or "" on every
        /// other list. Remembers the spoken state for <see cref="UpdateSpellUseToggle"/>.
        /// </summary>
        private static string DescribeSpellUse(string skillName)
        {
            try
            {
                var list = _battleSkillSettingSelector?.battleSkillListSelector;
                if (list == null || list.CurrentState != UICampBattleSkillListSelector.State.SpellSetting)
                    return "";

                // Looked up by name: the information panel can fire before the cursor index moves.
                var rows = list.TryCast<UIListSelectorBase>()?.currentDataList;
                int count = rows?.Count ?? 0;
                for (int i = 0; i < count; i++)
                {
                    var row = rows[i]?.TryCast<UIBattleSkillListItemData>();
                    if (row == null || row.battleSkillName != skillName) continue;
                    if (!row.isShowAutoUseIcon) return "";

                    _spellToggleName = row.battleSkillName;
                    _spellToggleOn = row.useInBattle;
                    return SpellUseText(row.useInBattle);
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"DescribeSpellUse failed: {ex.Message}");
            }
            return "";
        }

        /// <summary>
        /// Speaks the new state when the player switches the current spell on or off in
        /// "Set Spells". Called every frame while the spell list is open.
        /// </summary>
        private static void UpdateSpellUseToggle()
        {
            try
            {
                var list = _battleSkillSettingSelector.battleSkillListSelector;
                if (list == null || list.CurrentState != UICampBattleSkillListSelector.State.SpellSetting)
                    return;

                var row = list.GetCurrentData();
                // Another spell than last spoken: its own readout brings the state along.
                if (row == null || row.battleSkillName != _spellToggleName) return;
                if (row.useInBattle == _spellToggleOn) return;

                _spellToggleOn = row.useInBattle;
                DebugLogger.LogGameValue("CampSpellSetting.toggle",
                    $"'{row.battleSkillName}' useInBattle={row.useInBattle}");
                ScreenReader.Say($"{row.battleSkillName}. {SpellUseText(row.useInBattle)}");
            }
            catch (Exception ex)
            {
                MelonLogger.Warning($"CampMenuHandler.UpdateSpellUseToggle: {ex.Message}");
            }
        }

        private static string SpellUseText(bool isOn) =>
            Loc.Get("camp_spell_use_in_battle", Loc.Get(isOn ? "mod_menu_on" : "mod_menu_off"));
    }
}

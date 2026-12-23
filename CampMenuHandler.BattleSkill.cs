using HarmonyLib;
using Il2CppGame;
using MelonLoader;
using System;
using System.Collections.Generic;
using System.Text;

namespace SO2RAccess
{
    public partial class CampMenuHandler
    {
        // Battle skill LEVELING sub-screen (battleSkillSelector on UICampWindow)
        // UICampBattleSkillSelector wraps two inner selectors:
        //   - UISelectBattleSkillSelector (battleSkillSelector) for battle skills (BP)
        //   - UICampCombatSkillSelector (combatSkillSelector) for combat skills (BP)
        // State.SelectBattleSkill → battle skills, State.SelectCombatSkill → combat skills.
        // Both share UIBattleSkillInformationPresenter.Set hook for navigation announcements.
        //
        // Accessed via:
        //   Camp → BattleSkill (root menu) — tactical readout
        //   Camp → Enhance → BattleSkillPoint (battle skill leveling) — upgrade-focused
        //   Camp → Enhance → CombatPoint (combat skill leveling) — upgrade-focused
        private static UICampBattleSkillSelector _battleSkillOuterSelector = null;
        private static UISelectBattleSkillSelector _battleSkillInnerSelector = null;
        private static UIListSelectorBase _battleSkillListBase = null;
        private static UICampCombatSkillSelector _combatSkillInnerSelector = null;
        private static UIListSelectorBase _combatSkillListBase = null;
        private static bool _battleSkillWasActive = false;

        // Heading + inner selector caching is deferred to the hook, because
        // activeInHierarchy is always true for these selectors. The hook only
        // fires when the screen is truly showing skill data.
        private static bool _battleSkillHeadingPending = false;

        // Tracks which specific skill sub-item we're on (e.g. "CombatPoint" vs
        // "BattleSkillPoint" vs "BattleSkill") so we re-cache inner selectors
        // when switching between them within the same gate.
        private static string _lastBattleSkillMenuItem = "";

        // Combat skill toggle mode (ChangeOnOff) — tracks Square button sub-mode.
        // Only used in Enhance menu (CombatPoint), not in root BattleSkill.
        private static UICampCombatSkillSelector.State _combatSkillLastState =
            UICampCombatSkillSelector.State.Normal;
        private static int _combatSkillToggleLastIndex = -1;
        private static bool _combatSkillToggleLastIsUse = false;

        // Battle skill EQUIP SETTING sub-screen (battleSkillSettingSelector on UICampWindow)
        // Shows button slots (L2/R2 etc.) with their assigned skills, and a skill picker.
        // Only accessible from the root BattleSkill menu item.
        private static UICampBattleSkillSettingSelector _battleSkillSettingSelector = null;
        private static UICampBattleSkillEquipListSelector _battleSkillEquipListSel = null;
        private static UIListSelectorBase _battleSkillEquipListBase = null;
        // Choosing a skill for a button: which button is said once, on entry. The panel
        // fires twice there about 10 ms apart, first for the top row and then for the row
        // the cursor is on, so the entry readout waits a moment and the last one is spoken.
        private static bool _pickerEntryPending = false;
        private static string _pickerEntryText = null;
        private static float _pickerEntryTime = 0f;
        private const float PickerEntryDelay = 0.06f;
        private static int _battleSkillEquipLastIndex = -1;
        private static readonly SubScreenState _battleSkillSettingState = new SubScreenState();

        // TWO SCREENS, ONE CURSOR MOVE. On the root Special Arts/Spells screen the slot
        // list and the skill information panel both describe the row under the cursor.
        // UIBattleSkillInformationPresenter.Set fires ~14 ms before the slot poll (log
        // 26-9-2_20-17-0), so speaking in both places meant the rich readout was started
        // and then cut off by the shorter slot line — the user heard the full details
        // only on the entries where the slot index happened not to change.
        // Fix: on that screen the hook CACHES its text here and the slot poll speaks
        // both as one sentence. The timestamp guards against attaching a stale readout
        // to a slot the presenter did not fire for (an empty slot).
        private const float BattleSkillInfoFreshness = 0.25f;
        private static string _battleSkillRootInfo = null;
        private static float _battleSkillRootInfoTime = 0f;
        private static bool _slotRereadRequested = false;

        /// <summary>
        /// True while the root Special Arts/Spells screen is showing its slot list — the
        /// state in which the slot poll, not the information hook, does the speaking.
        /// </summary>
        private static bool IsRootSlotListShowing()
        {
            if (!IsRootBattleSkillMenu()) return false;
            if (_battleSkillSettingSelector == null) return false;

            try
            {
                return _battleSkillSettingSelector.gameObject.activeInHierarchy
                    && _battleSkillSettingSelector.currentState
                       == UICampBattleSkillSettingSelector.State.Equip;
            }
            catch
            {
                return false;
            }
        }

        #region Gate Functions

        /// <summary>
        /// Returns true when the root menu highlights "BattleSkill" (Camp root).
        /// Opens a tactical view of battle skills and the assignment screen.
        /// </summary>
        private static bool IsRootBattleSkillMenu()
        {
            return LastRootMenuItemName == "BattleSkill";
        }

        /// <summary>
        /// Returns true when the root menu highlights a battle/combat skill Enhance item.
        /// "BattleSkillPoint" = battle skill leveling (BP).
        /// "CombatPoint" = combat skill leveling (BP).
        /// </summary>
        private static bool IsEnhanceBattleSkillMenu()
        {
            return LastRootMenuItemName == "BattleSkillPoint"
                || LastRootMenuItemName == "CombatPoint";
        }

        #endregion

        #region Update Methods

        /// <summary>
        /// Tracks entry/exit of battle/combat skill leveling screens.
        /// These selectors have activeInHierarchy=true permanently, so detection
        /// relies on a "heading pending" flag set when the root menu item changes.
        /// Also polls the combat skill toggle mode (Enhance menu only).
        /// </summary>
        private void UpdateBattleSkillSelector()
        {
            if (_battleSkillOuterSelector == null) return;

            bool isSkillMenu = IsRootBattleSkillMenu() || IsEnhanceBattleSkillMenu();

            if (!isSkillMenu)
            {
                // Root menu moved away from skill items — deactivate.
                if (_battleSkillWasActive)
                {
                    _battleSkillWasActive = false;
                    _battleSkillHeadingPending = false;
                    _battleSkillListBase = null;
                    _battleSkillInnerSelector = null;
                    _combatSkillListBase = null;
                    _combatSkillInnerSelector = null;
                    _combatSkillLastState = UICampCombatSkillSelector.State.Normal;
                    _combatSkillToggleLastIndex = -1;
                    _combatSkillToggleLastIsUse = false;
                    _lastBattleSkillMenuItem = "";
                    _battleSkillCharTab.Reset();
                    DebugLogger.LogState("CampBattleSkill: deactivated (root menu moved away).");
                }
                return;
            }

            try
            {
                if (!_battleSkillWasActive)
                {
                    // Root menu just landed on a battle/combat skill item.
                    // Don't cache or announce yet — the hook will do that.
                    _battleSkillWasActive = true;
                    ForgetBattleSkillScreen();
                    DebugLogger.LogState($"CampBattleSkill: heading pending for '{LastRootMenuItemName}'.");
                }
                else if (LastRootMenuItemName != _lastBattleSkillMenuItem)
                {
                    // Switched between skill sub-items (e.g. CombatPoint → BattleSkillPoint).
                    // Must re-cache inner selectors since each sub-item uses a different one.
                    ForgetBattleSkillScreen();
                    DebugLogger.LogState($"CampBattleSkill: sub-item changed to '{LastRootMenuItemName}', re-caching.");
                }

                // Safety net for the character tabs (L1/R1). The switch is normally
                // caught inside BattleSkillInfoPresenter_Set_Postfix, which merges the
                // name into the skill row it is about to speak. This poll only fires
                // when that hook did not run, and then TickTabSwitchAnnouncers speaks
                // the name on its own rather than leaving the switch silent.
                PollBattleSkillCharacterTab();

                // Poll combat skill toggle mode (Square button) — Enhance menu only.
                if (IsEnhanceBattleSkillMenu() && _combatSkillInnerSelector != null)
                    UpdateCombatSkillToggleMode();
            }
            catch (Exception ex)
            {
                MelonLogger.Warning($"CampMenuHandler.UpdateBattleSkillSelector: {ex.Message}");
                _battleSkillOuterSelector = null;
                _battleSkillInnerSelector = null;
                _battleSkillListBase = null;
                _combatSkillInnerSelector = null;
                _combatSkillListBase = null;
                _battleSkillWasActive = false;
                _battleSkillHeadingPending = false;
                _combatSkillLastState = UICampCombatSkillSelector.State.Normal;
                _combatSkillToggleLastIndex = -1;
                _combatSkillToggleLastIsUse = false;
                _lastBattleSkillMenuItem = "";
                _battleSkillCharTab.Reset();
            }
        }

        /// <summary>
        /// The menu cursor came to a skill screen (or to another one): the heading is due
        /// and every selector has to be cached again.
        /// </summary>
        private void ForgetBattleSkillScreen()
        {
            _battleSkillHeadingPending = true;
            _battleSkillInnerSelector = null;
            _battleSkillListBase = null;
            _combatSkillInnerSelector = null;
            _combatSkillListBase = null;
            _combatSkillLastState = UICampCombatSkillSelector.State.Normal;
            _combatSkillToggleLastIndex = -1;
            _combatSkillToggleLastIsUse = false;
            _lastBattleSkillMenuItem = LastRootMenuItemName;
            _battleSkillCharTab.Reset();
        }

        /// <summary>
        /// The information panel's readout for the row the slot poll is about to speak,
        /// or "" when the hook did not fire for it (an empty slot has no skill to
        /// describe) or fired too long ago to belong to this row. Clears the cache, so
        /// one readout is never spoken twice.
        /// </summary>
        private static string TakeFreshBattleSkillInfo()
        {
            string info = _battleSkillRootInfo;
            _battleSkillRootInfo = null;

            if (string.IsNullOrEmpty(info)) return "";
            if (UnityEngine.Time.time - _battleSkillRootInfoTime > BattleSkillInfoFreshness)
            {
                DebugLogger.LogState("CampBattleSkillSetting: cached skill info too old, dropped.");
                return "";
            }

            return info;
        }

        /// <summary>
        /// Speaks a cached skill readout the slot poll never claimed. That happens when
        /// the information panel fires without the slot cursor moving — re-entering the
        /// screen on the row you left, for instance — and without this the readout would
        /// simply be dropped and the screen would open in silence.
        /// Called once per frame, after the slot poll has had its chance at the cache.
        /// </summary>
        private static void FlushPendingBattleSkillInfo()
        {
            if (_pickerEntryText != null
                && UnityEngine.Time.unscaledTime - _pickerEntryTime >= PickerEntryDelay)
            {
                string entry = _pickerEntryText;
                _pickerEntryText = null;
                _pickerEntryPending = false;
                if (IsRootBattleSkillMenu()) ScreenReader.Say(_battleSkillCharTab.Decorate(entry));
            }

            if (_battleSkillRootInfo == null) return;

            if (!IsRootBattleSkillMenu())
            {
                // Left the screen — the readout no longer describes anything on it.
                _battleSkillRootInfo = null;
                return;
            }

            if (UnityEngine.Time.time - _battleSkillRootInfoTime < BattleSkillInfoFreshness) return;

            // Back on the slot list from a skill or spell list: let the slot poll read the
            // whole row, because the panel alone may still show the last skill of that list.
            // Asked once only; if the poll does not answer, the readout is spoken below.
            if (!_slotRereadRequested && IsRootSlotListShowing())
            {
                _slotRereadRequested = true;
                _battleSkillRootInfoTime = UnityEngine.Time.time;
                _battleSkillEquipLastIndex = -1;
                return;
            }

            string info = _battleSkillRootInfo;
            _battleSkillRootInfo = null;
            _slotRereadRequested = false;
            DebugLogger.LogState("CampBattleSkill: slot poll did not claim the skill info — speaking it alone.");
            ScreenReader.Say(_battleSkillSettingCharTab.Decorate(info));
        }

        /// <summary>
        /// Feeds the character whose skills are currently listed to the shared tab
        /// announcer. Whichever inner selector is cached is the live one — only one of
        /// them is ever cached at a time (see CacheBattleSkillInnerSelectors) — and both
        /// derive from UICharacterTabListSelectorBase, so both carry currentPlayerID.
        /// Returns without doing anything before the first hook fire caches a selector.
        /// </summary>
        private static void PollBattleSkillCharacterTab()
        {
            PlayerID playerID;

            if (_combatSkillInnerSelector != null)
                playerID = _combatSkillInnerSelector.currentPlayerID;
            else if (_battleSkillInnerSelector != null)
                playerID = _battleSkillInnerSelector.currentPlayerID;
            else
                return;

            TrackCharacterTab(_battleSkillCharTab, playerID);
        }

        /// <summary>
        /// Polls the UICampBattleSkillSettingSelector (button assignment screen).
        /// Only active when the root menu highlights "BattleSkill" (not Enhance).
        /// </summary>
        private void UpdateBattleSkillSettingSelector()
        {
            if (_battleSkillSettingSelector == null) return;

            // Only poll when inside the BattleSkill sub-screen (root menu hidden).
            if (!IsRootBattleSkillMenu()) return;

            try
            {
                bool isActive = _battleSkillSettingSelector.gameObject.activeInHierarchy;

                bool shouldPoll = _battleSkillSettingState.CheckEntry(
                    isActive,
                    () =>
                    {
                        ScreenReader.SayHeading(Loc.Get("camp_battleskill_setting_screen"));
                        _battleSkillEquipLastIndex = -1;
                    },
                    "CampBattleSkillSetting",
                    onHidden: () =>
                    {
                        _battleSkillEquipListSel = null;
                        _battleSkillEquipListBase = null;
                        _battleSkillEquipLastIndex = -1;
                        _battleSkillSettingCharTab.Reset();
                        _battleSkillRootInfo = null;
                    });

                if (!shouldPoll)
                {
                    // On genuine first entry, cache sub-selectors.
                    if (_battleSkillSettingState.WasActive)
                    {
                        if (_battleSkillEquipListSel == null)
                        {
                            _battleSkillEquipListSel  = _battleSkillSettingSelector.equipListSelector;
                            _battleSkillEquipListBase  = _battleSkillEquipListSel?.TryCast<UIListSelectorBase>();
                        }
                    }
                    return;
                }

                // In Equip state: poll slot list. In SelectBattleSkill: hook handles it (DescribePickerRow).
                var state = _battleSkillSettingSelector.currentState;
                if (state == UICampBattleSkillSettingSelector.State.Equip)
                {
                    _pickerEntryPending = true;
                    _pickerEntryText = null;

                    // L1/R1 switch which party member's button assignments are shown.
                    // Force the slot to re-read — it now belongs to the new character.
                    if (TrackCharacterTab(_battleSkillSettingCharTab,
                                          _battleSkillSettingSelector.currentPlayerID))
                        _battleSkillEquipLastIndex = -1;

                    UpdateBattleSkillEquipSlotList();
                }
                else
                {
                    UpdateSpellUseToggle();
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Warning($"CampMenuHandler.UpdateBattleSkillSettingSelector: {ex.Message}");
                _battleSkillSettingSelector = null;
                _battleSkillEquipListSel = null;
                _battleSkillEquipListBase = null;
                _battleSkillEquipLastIndex = -1;
                _battleSkillSettingState.Reset();
            }
        }

        /// <summary>
        /// Polls the equip slot list (UICampBattleSkillEquipListSelector) for index changes
        /// and announces the highlighted button slot and the skill assigned to it.
        /// Called by UpdateBattleSkillSettingSelector only while in Equip state.
        /// </summary>
        private void UpdateBattleSkillEquipSlotList()
        {
            if (_battleSkillEquipListBase == null) return;

            try
            {
                int idx = _battleSkillEquipListBase.currentIndex;
                if (idx == _battleSkillEquipLastIndex) return;
                _battleSkillEquipLastIndex = idx;
                _slotRereadRequested = false;

                var list = _battleSkillEquipListBase.currentDataList;
                if (list == null) return;
                int total = list.Count;
                if (total == 0 || idx < 0 || idx >= total) return;

                // GetCurrentData() reads the currently focused slot (same index).
                var item = _battleSkillEquipListSel?.GetCurrentData();
                if (item == null) return;

                string button    = StripTags(item.categoryName    ?? "");
                string skillName = item.battleSkillName ?? "";

                // The information panel's rich readout for this same row, cached by the
                // hook moments ago. It already opens with the skill name, so when it is
                // present the slot line contributes only the button and the position.
                // On an empty slot and on a spellcaster's command rows the panel keeps the
                // previous row's skill, so a readout for another skill is dropped.
                string info = TakeFreshBattleSkillInfo();
                bool isOtherSkill = !string.IsNullOrEmpty(info)
                    && !info.StartsWith(skillName, StringComparison.Ordinal);
                if (isOtherSkill) info = "";

                // "Set Spells" and "Use Spell" are commands, not slots: they have no button.
                bool isCommand = string.IsNullOrEmpty(button);

                if (idx == 0) LogSlotRows(total);
                CountReachableSlots(idx, total, out int position, out int reachable);

                DebugLogger.LogGameValue("CampBattleSkillSetting.slot",
                    $"button='{button}' skill='{skillName}' row {idx + 1}/{total}, spoken {position}/{reachable}, " +
                    $"info={(isOtherSkill ? "other skill, dropped" : string.IsNullOrEmpty(info) ? "none" : "merged")}");

                string line;
                if (isCommand)
                    line = Loc.Get("camp_battleskill_setting_command", skillName, position, reachable);
                else if (string.IsNullOrEmpty(skillName))
                    line = Loc.Get("camp_battleskill_setting_slot_empty", button, position, reachable);
                else if (!string.IsNullOrEmpty(info))
                    line = Loc.Get("camp_battleskill_setting_slot_detail",
                                   button, position, reachable, info);
                else
                    line = Loc.Get("camp_battleskill_setting_slot", button, skillName, position, reachable);

                // Prefixes the character's name when this re-read follows an L1/R1 switch.
                ScreenReader.Say(_battleSkillSettingCharTab.Decorate(line));
            }
            catch (Exception ex)
            {
                MelonLogger.Warning($"CampMenuHandler.UpdateBattleSkillEquipSlotList: {ex.Message}");
            }
        }

        #endregion

        #region Hook

        /// <summary>
        /// Postfix for UIBattleSkillInformationPresenter.Set(UIBattleSkillInformationData).
        /// Routes to different announcement builders based on menu context:
        ///   Root (Camp → BattleSkill): detailed tactical readout via BuildRootBattleSkillAnnouncement.
        ///   Enhance (Camp → Enhance → BattleSkillPoint/CombatPoint): upgrade-focused via BuildEnhanceBattleSkillAnnouncement.
        ///   Assignment picker (root only): the same readout with the button and the position.
        /// </summary>
        private static void BattleSkillInfoPresenter_Set_Postfix(UIBattleSkillInformationData data)
        {
            if (data == null) return;

            bool isRoot = IsRootBattleSkillMenu();
            bool isEnhance = IsEnhanceBattleSkillMenu();
            if (!isRoot && !isEnhance) return;

            if (_battleSkillOuterSelector == null) return;

            try
            {
                // On first hook fire: cache inner selectors and announce heading.
                if (_battleSkillHeadingPending)
                {
                    _battleSkillHeadingPending = false;
                    CacheBattleSkillInnerSelectors();
                }

                // An L1/R1 character switch rebuilds the list and re-fires this
                // presenter for the new character's first skill. Detecting it here,
                // rather than in the frame poll, means the name is prefixed onto that
                // skill instead of arriving as a second utterance that cuts it off.
                PollBattleSkillCharacterTab();

                if (isRoot)
                {
                    // Root: detailed tactical readout.
                    string targetStr = ResolveSkillTargetType(data.battleSkillName);

                    DebugLogger.LogGameValue("CampBattleSkill.root",
                        $"name='{data.battleSkillName}' lv={data.skillLevel}/{data.skillLevelMax} " +
                        $"mp={data.consumeMP} dmgType={data.damageSpeciallyType} target='{targetStr}' " +
                        $"range='{data.rangeDescription}' effect='{data.effectDescription}' " +
                        $"desc='{data.battleSkillDescription}'");

                    string result = BuildRootBattleSkillAnnouncement(data, targetStr);

                    if (IsRootSlotListShowing())
                    {
                        // The slot poll runs a few milliseconds from now and speaks
                        // this together with the button name — see the field comment.
                        _battleSkillRootInfo = result;
                        _battleSkillRootInfoTime = UnityEngine.Time.time;
                    }
                    else if (!string.IsNullOrEmpty(result))
                    {
                        string use = DescribeSpellUse(data.battleSkillName);
                        if (use.Length > 0) result = $"{result} {use}";
                        result = DescribePickerRow(result, data.battleSkillName, out bool isEntry);
                        if (isEntry)
                        {
                            if (_pickerEntryText == null) _pickerEntryTime = UnityEngine.Time.unscaledTime;
                            _pickerEntryText = result;
                        }
                        else
                            ScreenReader.Say(_battleSkillCharTab.Decorate(result));
                    }
                }
                else
                {
                    // Enhance: upgrade-focused readout.
                    int pointCost = 0;
                    bool isMax = false;
                    string balance = "";
                    int listSkillLevel = 0;
                    int listSkillLevelMax = 0;

                    if (_combatSkillInnerSelector != null && _combatSkillListBase != null)
                    {
                        var items = _combatSkillInnerSelector.itemDataList;
                        int total = items?.Count ?? 0;
                        int idx   = _combatSkillListBase.currentIndex;
                        if (total > 0 && idx >= 0 && idx < total)
                        {
                            pointCost = items[idx].consumeBP;
                            isMax     = items[idx].isLevelMax;
                            listSkillLevel = items[idx].skillLevel;
                            // Look up max level from game parameter data
                            try
                            {
                                var csParam = ParameterManager.Instance?.GetCombatSkillParameter(
                                    items[idx].combatSkillID);
                                if (csParam?.levelupBp != null)
                                    listSkillLevelMax = csParam.levelupBp.Count;
                            }
                            catch (Exception ex)
                            {
                                DebugLogger.LogState(
                                    $"CombatSkill max level lookup failed: {ex.Message}");
                            }
                        }
                        balance = ReadSkillPointBalance(_combatSkillInnerSelector);
                    }
                    else if (_battleSkillInnerSelector != null && _battleSkillListBase != null)
                    {
                        var items = _battleSkillInnerSelector.itemDataList;
                        int total = items?.Count ?? 0;
                        int idx   = _battleSkillListBase.currentIndex;
                        if (total > 0 && idx >= 0 && idx < total)
                        {
                            pointCost = items[idx].consumeBP;
                            isMax     = items[idx].isLevelMax;
                        }
                        balance = ReadSkillPointBalance(_battleSkillInnerSelector);
                    }

                    bool isCombat = LastRootMenuItemName == "CombatPoint";

                    DebugLogger.LogGameValue("CampBattleSkill.enhance",
                        $"name='{data.battleSkillName}' lv={data.skillLevel}/{data.skillLevelMax} " +
                        $"listLv={listSkillLevel}/{listSkillLevelMax} " +
                        $"mp={data.consumeMP} cost={pointCost} isMax={isMax} balance='{balance}' " +
                        $"isCombat={isCombat} bonuses={data.bonusDataList?.Count ?? 0}");

                    string result = BuildEnhanceBattleSkillAnnouncement(
                        data, pointCost, isMax, balance, isCombat,
                        listSkillLevel, listSkillLevelMax);
                    if (!string.IsNullOrEmpty(result))
                        ScreenReader.Say(_battleSkillCharTab.Decorate(result));
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Warning($"CampMenuHandler.BattleSkillInfoPresenter_Set_Postfix: {ex.Message}");
            }
        }

        #endregion

        #region Cache and Toggle

        /// <summary>
        /// Caches the appropriate inner selector and announces the heading.
        /// Called from the hook on the first fire after root menu item changes.
        /// Uses LastRootMenuItemName to determine which inner selector to cache
        /// and which heading to announce (root vs enhance, battle vs combat).
        /// </summary>
        private static void CacheBattleSkillInnerSelectors()
        {
            if (LastRootMenuItemName == "CombatPoint")
            {
                _combatSkillInnerSelector = _battleSkillOuterSelector.combatSkillSelector;
                _combatSkillListBase = _combatSkillInnerSelector?.TryCast<UIListSelectorBase>();
                _battleSkillInnerSelector = null;
                _battleSkillListBase = null;
                _combatSkillLastState = _combatSkillInnerSelector?.currentState
                    ?? UICampCombatSkillSelector.State.Normal;
                _combatSkillToggleLastIndex = -1;

                ScreenReader.Say(Loc.Get("camp_enhance_combatskill_screen"));
                DebugLogger.LogState("CampCombatSkill: cached (combat skills via Enhance).");
            }
            else
            {
                _battleSkillInnerSelector = _battleSkillOuterSelector.battleSkillSelector;
                _battleSkillListBase = _battleSkillInnerSelector?.TryCast<UIListSelectorBase>();
                _combatSkillInnerSelector = null;
                _combatSkillListBase = null;

                string headingKey = IsRootBattleSkillMenu()
                    ? "camp_root_battleskill_screen"
                    : "camp_enhance_battleskill_screen";

                ScreenReader.Say(Loc.Get(headingKey));
                DebugLogger.LogState($"CampBattleSkill: cached (battle skills) for '{LastRootMenuItemName}'.");
            }
        }

        /// <summary>
        /// Polls the combat skill selector's state for toggle mode changes (Square button).
        /// In ChangeOnOff mode, tracks index changes and announces each skill's active/inactive
        /// status via isUse from UICampCombatSkillListItemData.
        /// Called from UpdateBattleSkillSelector when combat skill selector is active (Enhance only).
        /// </summary>
        private void UpdateCombatSkillToggleMode()
        {
            var state = _combatSkillInnerSelector.currentState;

            if (state != _combatSkillLastState)
            {
                _combatSkillLastState = state;

                if (state == UICampCombatSkillSelector.State.ChangeOnOff)
                {
                    ScreenReader.Say(Loc.Get("camp_combatskill_toggle"));
                    _combatSkillToggleLastIndex = -1; // force first item announcement
                    _combatSkillToggleLastIsUse = false;
                    DebugLogger.LogState("CampCombatSkill: entered toggle mode.");
                }
                else
                {
                    // Back to normal — re-announce heading.
                    ScreenReader.Say(Loc.Get("camp_enhance_combatskill_screen"));
                    _combatSkillToggleLastIndex = -1;
                    _combatSkillToggleLastIsUse = false;
                    DebugLogger.LogState("CampCombatSkill: exited toggle mode.");
                }
            }

            // In toggle mode, poll index and isUse — announce on either change.
            // Index changes when navigating; isUse changes when confirming a toggle.
            if (state == UICampCombatSkillSelector.State.ChangeOnOff && _combatSkillListBase != null)
            {
                int idx = _combatSkillListBase.currentIndex;
                var items = _combatSkillInnerSelector.itemDataList;
                int total = items?.Count ?? 0;
                bool isActive = false;

                if (total > 0 && idx >= 0 && idx < total)
                    isActive = items[idx].isUse;

                if (idx != _combatSkillToggleLastIndex || isActive != _combatSkillToggleLastIsUse)
                {
                    _combatSkillToggleLastIndex = idx;
                    _combatSkillToggleLastIsUse = isActive;

                    if (total > 0 && idx >= 0 && idx < total)
                    {
                        string skillName = items[idx].skillName ?? "";

                        string key = isActive ? "camp_combatskill_active" : "camp_combatskill_inactive";
                        ScreenReader.Say(Loc.Get(key, skillName, idx + 1, total));

                        DebugLogger.LogGameValue("CampCombatSkill.toggle",
                            $"name='{skillName}' isUse={isActive} ({idx + 1}/{total})");
                    }
                }
            }
        }

        #endregion
    }
}

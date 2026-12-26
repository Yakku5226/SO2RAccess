using Il2CppGame;
using MelonLoader;
using System;
using System.Collections.Generic;
using System.Text;

namespace SO2RAccess
{
    /// <summary>
    /// The item creation screens of the camp menu (specialties, super specialties, materials, results) and the
    /// skill learning tab next to them. Called by <see cref="CampMenuHandler"/>, which knows when the camp menu is open.
    /// </summary>
    internal static partial class ItemCreationMenu
    {
        // Item Creation sub-screen accessibility (Camp → Item Creation).
        //
        // Flow:
        //   Screen 1 — Skill Selection (UICampSelectSpecialSkillSelector : UIListSelectorBase)
        //     Tabs: ItemCreation / SpecialSkill / SuperSpecialSkill.
        //     Hook: UISpecialSkillInformationPresenter.Set(skillName, skillDescription, ...).
        //
        //   Screen 2 — Action List (UICampSpecialSkillActionSelectorBase : UIListSelectorBase)
        //     Generic for all skill types (Craft, Alchemy, Cooking, etc.).
        //     Hook: UIItemCreationInformationPresenter.Set(UIItemCreationInformationData).
        //     Data: UISpecialSkillConsumeListItemData — actionName, itemCount, canDecision.
        //
        //   Screen 3 — Material Selection (UICampSpecialSkillAddMaterialSelector)
        //     Two sub-states: SelectMaterial (slot list) and ItemList (inventory picker).
        //     Hook: AddMaterialSelector.Set (CallerCount 1) for entry detection.
        //     Data: InvestFactorItemData (slots), UIItemListItemData (inventory items).
        //     Factor rate from UIPercentagePresenter.targetPercentage.
        //
        //   Screen 4 — Result (UICampSpecialSkillResultSelector : UIListSelectorBase)
        //     Data: UICampSpecialSkillResultListItemData — itemName, result, isSuccess.
        //
        // All navigation is native-only (polling). Hooks capture info panel data.

        #region Item Creation Fields

        /// <summary>True when IC opened via field shortcut (D-pad Down), not camp root menu.</summary>
        internal static bool IsFieldShortcut;

        // --- Screen 1: Skill Selection ---
        internal static UICampSelectSpecialSkillSelector SkillSelector;
        internal static readonly SubScreenState SkillState = new SubScreenState();
        internal static int LastTab = -1;

        // --- Screen 2: Action List (generic for all skill types) ---
        /// <summary>All special skill selectors from UICampWindow, for activeInHierarchy scanning.</summary>
        private static readonly List<UICampSpecialSkillSelectorBase> _icAllSelectors = new List<UICampSpecialSkillSelectorBase>();
        private static UICampSpecialSkillSelectorBase _icActiveSelector;
        private static UIListSelectorBase _icActionListBase;
        private static readonly SubScreenState _icActionState = new SubScreenState();
        private static int _icLastCharTab = -1;

        // --- Screen 2a: Active special skill (set by creation hook to gate polling) ---
        // SpecialSkillID enum, NOT the on-screen category name: data.categoryName is
        // localized by the game, so comparing it against English literals silently
        // breaks every non-English language. Enum values are language-independent.
        private static SpecialSkillID _icActiveSkillId = SpecialSkillID.INVALID;

        // --- Screen 2a: Train switch selector (toggle ON/OFF per party member) ---
        private static UICampSpecialSkillSwitchSelector _icTrainSwitchSelector;
        internal static int TrainSwitchLastIndex = -1;
        /// <summary>Positions of all ON/OFF switches at the last look, to notice a change.</summary>
        private static string _icTrainSwitchStates = "";

        // --- Screen 2a: Scout action selector (Search/Escape/Nothing) ---
        private static UICampSpecialSkillScoutSelector _icScoutSelector;
        private static UIListSelectorBase _icScoutActionListBase;
        internal static int ScoutLastIndex = -1;

        // --- Screen 2a: item-list-first special skills (Replication, Remaking) ---
        // These skills' first screen is an inventory item list (itemListSelector), NOT
        // the generic action selector — so the generic focus tracker never sees them.
        // Polled by a shared dedicated method. Only one is ever on screen at a time.
        private static UICampSpecialSkillDuplicateSelector _icDuplicateSelector;
        private static UICampSpecialSkillRemakeSelector _icRemakeSelector;
        private static UIListSelectorBase _icDuplicateItemListBase;
        private static UIListSelectorBase _icRemakeItemListBase;
        private static int _icDuplicateItemLastIndex = -1;
        private static int _icRemakeItemLastIndex = -1;
        /// <summary>Last-seen visibility of the copy/remake count adjuster (for diagnostics).</summary>
        private static bool _icDupCountShownLast;

        /// <summary>IsICActive() value last frame — detects re-entry into Item Creation.</summary>
        private static bool _icPrevActive;

        // --- Screen 2b: Create mode (after selecting material) ---
        private static UICampSpecialSkillActionSelectorBase _icActionSelectorBase;
        private static UICampSpecialSkillActionPresenter _icActionPresenter;
        private static int _icLastCreateCount = -1;

        // --- Screen 3: Result ---
        internal static UICampSpecialSkillResultSelector ResultSelector;
        private static readonly SubScreenState _icResultState = new SubScreenState();
        /// <summary>Time.time after which the result index reset takes effect (animation delay).</summary>
        private static float _icResultReadyTime;
        /// <summary>The game's cursor still stands on a row of the previous result.</summary>
        private static bool _icResultCursorStale;

        // --- Hook data ---
        private static string _icPendingSkillName;
        private static bool _icCreationHookFired;

        // --- Screen 3b: Material Selection ---
        private static UICampSpecialSkillAddMaterialSelector _icAddMaterialSelector;
        private static bool _icMaterialSetHookFired;
        private static int _icMaterialLastState = -1;
        private static readonly SubScreenState _icMaterialSelectState = new SubScreenState();
        private static readonly SubScreenState _icMaterialItemListState = new SubScreenState();
        private static UIListSelectorBase _icMaterialSelectListBase;
        private static UIListSelectorBase _icMaterialItemListBase;

        // --- Action-screen focus tracking ---
        /// <summary>
        /// Per-selector last-seen action-list currentIndex, parallel to
        /// _icAllSelectors. -1 means the selector's list is not populated / unseen.
        /// Used to detect which skill the user is actually navigating, since every
        /// selector reports activeInHierarchy == true for the whole IC session.
        /// </summary>
        private static int[] _icSelLastIndex;

        /// <summary>Index (into _icAllSelectors) of the focused skill's selector, or -1.</summary>
        internal static int FocusedIdx = -1;

        /// <summary>
        /// Signature of the result content we last reacted to. Used to detect a freshly
        /// appeared result (e.g. an appraisal outcome) and trigger its announcement, since
        /// appraisal bypasses the create-count flow that normally schedules the result.
        /// Cleared when the user navigates the action list again (so a later result reads).
        /// </summary>
        private static string _icResultSeenSig;

        #endregion

        #region Item Creation Caching (called from Open postfix)

        /// <summary>
        /// Caches item creation selectors from the camp window.
        /// Called from CampWindow_Open_Postfix (static context).
        /// </summary>
        internal static void CacheItemCreationSelectors(UICampWindow window)
        {
            SkillSelector = window.selectSpecialSkillSelector;
            SkillState.Reset();
            LastTab = -1;

            ResultSelector = window.specialSkillResultSelector;
            _icResultState.Reset();
            // Seed with the result selector's CURRENT signature (not null) so stale
            // result data left over from a previous creation isn't mistaken for a fresh
            // result when the user merely highlights ItemCreation in the root menu.
            _icResultSeenSig = GetResultSignature();

            _icActionState.Reset();
            _icRowsPolledOnly = false;
            _icListWasOnTop = false;
            _icLastRowName = null;
            _icActiveSelector = null;
            _icActionListBase = null;
            _icLastCharTab = -1;
            _icActiveSkillId = SpecialSkillID.INVALID;
            _icTrainSwitchSelector = null;
            TrainSwitchLastIndex = -1;
            _icScoutSelector = window.scoutSelector;
            _icScoutActionListBase = null;
            ScoutLastIndex = -1;
            _icDuplicateSelector = window.duplicateSelector;
            _icRemakeSelector = window.remakeSelector;
            _icDuplicateItemListBase = null;
            _icRemakeItemListBase = null;
            _icDupCountShownLast = false;
            _icPrevActive = false;
            // Seed the picker indices from the (possibly stale-populated) item lists so a
            // leftover list isn't re-announced when Item Creation is highlighted.
            SeedItemPickersOnEntry();
            ResetCreateModeState();
            _icPendingSkillName = null;
            _icCreationHookFired = false;

            // Collect all special skill selectors for generic active scanning.
            _icAllSelectors.Clear();
            TryAddSelector(window.craftSelector);
            TryAddSelector(window.alchemySelector);
            TryAddSelector(window.cookingSelector);
            TryAddSelector(window.artSelector);
            TryAddSelector(window.machinerySelector);
            TryAddSelector(window.writingSelector);
            TryAddSelector(window.duplicateSelector);
            TryAddSelector(window.appraisalSelector);
            TryAddSelector(window.superAppraisalSelector);
            TryAddSelector(window.customizeSelector);
            TryAddSelector(window.mixingSelector);
            TryAddSelector(window.publishingSelector);
            TryAddSelector(window.masterShefSelector);
            TryAddSelector(window.musicSelector);
            TryAddSelector(window.openEyesSelector);
            TryAddSelector(window.cutInSelector);
            TryAddSelector(window.comeonBunnySelector);
            TryAddSelector(window.orchestraSelector);
            TryAddSelector(window.fishingSelector);
            TryAddSelector(window.blackSmithSelector);
            TryAddSelector(window.familiarSelector);
            TryAddSelector(window.pickPocketSelector);
            TryAddSelector(window.oracleSelector);
            TryAddSelector(window.scoutSelector);
            TryAddSelector(window.trainingSelector);
            TryAddSelector(window.survivalSelector);
            TryAddSelector(window.remakeSelector);
            TryAddSelector(window.reverseSideSelector);

            // Material selection selector.
            _icAddMaterialSelector = window.addMaterialSelector;
            _icMaterialSetHookFired = false;
            _icMaterialLastState = -1;
            _icMaterialSelectState.Reset();
            _icMaterialItemListState.Reset();
            _icMaterialSelectListBase = null;
            _icMaterialItemListBase = null;

            if (SkillSelector != null)
            {
                DebugLogger.LogState("CampIC: skill selector cached.");
                try
                {
                    if (SkillSelector.gameObject.activeInHierarchy)
                    {
                        // Seed skill index, tab, and character tab to prevent stale
                        // announcements when scrolling past IC in root menu.
                        var listBase = SkillSelector.TryCast<UIListSelectorBase>();
                        if (listBase != null)
                            SkillState.SeedOnOpen(listBase.currentIndex);
                        else
                            SkillState.SuppressNextHeading();
                        LastTab = (int)SkillSelector.currentTab;

                        // Seed character tab from the first active action selector.
                        foreach (var sel in _icAllSelectors)
                        {
                            try
                            {
                                if (sel?.gameObject?.activeInHierarchy == true)
                                {
                                    _icLastCharTab = sel.currentTabIndex;
                                    break;
                                }
                            }
                            catch { /* skip */ }
                        }

                        DebugLogger.LogState($"CampIC_Skill: stale on open, index/tab/charTab seeded.");
                    }
                }
                catch
                {
                    SkillState.SuppressNextHeading();
                }
            }
            else
            {
                MelonLogger.Warning("[CAMP] campWindow.selectSpecialSkillSelector is null.");
            }

            // Suppress stale action selectors and seed index — at least one is
            // always active. Seeding prevents stale data re-announcement when
            // scrolling past IC in root menu.
            foreach (var sel in _icAllSelectors)
            {
                try
                {
                    if (sel?.gameObject?.activeInHierarchy == true)
                    {
                        var actionSel = sel.actionSelector;
                        var actionBase = actionSel?.TryCast<UIListSelectorBase>();
                        if (actionBase != null)
                            _icActionState.SeedOnOpen(actionBase.currentIndex);
                        else
                            _icActionState.SuppressNextHeading();
                        DebugLogger.LogState("CampIC_Action: stale on open, index seeded.");
                        break;
                    }
                }
                catch { /* skip */ }
            }

            if (ResultSelector != null)
            {
                DebugLogger.LogState("CampIC: result selector cached.");
                // Seed index (not just suppress heading) so stale polling doesn't
                // re-announce old result data when scrolling past IC in root menu.
                try
                {
                    if (ResultSelector.gameObject.activeInHierarchy)
                    {
                        var listBase = ResultSelector.TryCast<UIListSelectorBase>();
                        if (listBase != null)
                            _icResultState.SeedOnOpen(listBase.currentIndex);
                        else
                            _icResultState.SuppressNextHeading();
                        DebugLogger.LogState("CampIC_Result: stale on open, index seeded.");
                    }
                }
                catch
                {
                    _icResultState.SuppressNextHeading();
                }
            }
            if (_icAddMaterialSelector != null)
                DebugLogger.LogState("CampIC: addMaterialSelector cached.");

            DebugLogger.LogState($"CampIC: {_icAllSelectors.Count} skill type selectors cached.");

            // Seed focus-tracking state. Record each selector's current action-list
            // index (rather than leaving it -1) so an already-populated list on open
            // is NOT mistaken for a fresh entry — otherwise scrolling past ItemCreation
            // in the root menu would announce a spurious item. Same intent as the
            // stale-open suppression above.
            SeedActionFocusTracking();

            // Super Specialty selector (separate overlay, not on UICampWindow).
            CacheSuperSpecialtySelector();
        }

        /// <summary>
        /// Allocates and seeds <see cref="_icSelLastIndex"/> from the current state of
        /// each selector's action list, and clears <see cref="FocusedIdx"/>.
        /// Called once per camp open after _icAllSelectors is built.
        /// </summary>
        private static void SeedActionFocusTracking()
        {
            FocusedIdx = -1;
            _icSelLastIndex = new int[_icAllSelectors.Count];
            for (int i = 0; i < _icAllSelectors.Count; i++)
            {
                int seeded = -1;
                try
                {
                    var sel = _icAllSelectors[i];
                    if (sel?.gameObject?.activeInHierarchy == true)
                    {
                        var listBase = sel.actionSelector?.TryCast<UIListSelectorBase>();
                        int count = listBase?.currentDataList?.Count ?? 0;
                        if (count > 0) seeded = listBase.currentIndex;
                    }
                }
                catch { /* leave -1 */ }
                _icSelLastIndex[i] = seeded;
            }
        }

        private static void TryAddSelector(Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase selector)
        {
            if (selector == null) return;
            var cast = selector.TryCast<UICampSpecialSkillSelectorBase>();
            if (cast != null) _icAllSelectors.Add(cast);
        }

        #endregion

        #region Item Creation Update

        /// <summary>
        /// Returns true if IC sub-screens should be active — either via camp root menu
        /// or via field shortcut (D-pad Down on field).
        /// </summary>
        private static bool IsICActive() =>
            CampMenuHandler.LastRootMenuItemName == "ItemCreation" || IsFieldShortcut;

        /// <summary>
        /// Polls item creation sub-screens. Called from Update() when IC is active
        /// (camp root menu on ItemCreation, or field shortcut).
        /// </summary>
        internal static void UpdateItemCreation()
        {
            bool active = IsICActive();

            // Re-entry seed: each time the root cursor lands on Item Creation (false->true),
            // re-seed the result signature and index so result data left over from an
            // earlier creation this session is treated as already-seen and NOT re-announced
            // when Item Creation is highlighted. A genuinely new creation changes the
            // signature afterward, so DetectNewResult still fires for real results.
            if (active && !_icPrevActive)
            {
                SeedResultStateOnEntry();
                SeedItemPickersOnEntry();
            }
            _icPrevActive = active;

            if (!active) return;

            try
            {
                UpdateICSkillSelection();
                UpdateICActionList();
                UpdateICMaterialSelection();
                UpdateICResult();
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"CampIC: Update error: {ex.Message}");
            }
        }

        #endregion

        #region Screen 1: Skill Selection

        private static void UpdateICSkillSelection()
        {
            if (SkillSelector == null) return;

            bool isActive;
            try { isActive = SkillSelector.gameObject.activeInHierarchy; }
            catch { return; }

            bool shouldPoll = SkillState.CheckEntry(
                isActive,
                () => ScreenReader.SayHeading(Loc.Get("ic_screen")),
                "CampIC_Skill",
                onHidden: () =>
                {
                    LastTab = -1;
                    _icPendingSkillName = null;
                    // If we were in field shortcut mode and the skill selector hid,
                    // the user backed out — clear shortcut flag so IC polling stops.
                    if (IsFieldShortcut)
                    {
                        IsFieldShortcut = false;
                        DebugLogger.LogState("CampIC: field shortcut IC cleared (skill selector hidden).");
                    }
                });

            if (!shouldPoll) return;

            // Leaving resets the tab while the selector stays active; that is no tab change.
            if (!CampMenuHandler.IsSelector(SkillSelector, CampMenuHandler.LastStackTopPointer)) return;

            AnnounceICTabChange();

            // The hook (SkillInfoPresenter_Set) handles cursor announcements for tabs 0/1.
            // Tab 2 (super specialty) uses a different info presenter whose Set is native-only,
            // so we poll and read its GameText fields directly.
            if (LastTab == 2)
                TryPollSuperSpecialtyTab();
            else
                TryPollSkillSelectionFallback();
        }

        /// <summary>
        /// Speaks the name of the skill selection tab when it changed. Called by the poll
        /// and by the row hook, which can run first: the tab name has to precede the row,
        /// or it cuts the row off.
        /// </summary>
        private static void AnnounceICTabChange()
        {
            if (SkillSelector == null) return;

            try
            {
                int tab = (int)SkillSelector.currentTab;
                if (tab != LastTab)
                {
                    LastTab = tab;
                    // Clear pending hook data so fallback polling isn't blocked on new tab.
                    _icPendingSkillName = null;
                    string tabName = tab switch
                    {
                        0 => Loc.Get("ic_tab_itemcreation"),
                        1 => Loc.Get("ic_tab_specialskill"),
                        2 => Loc.Get("ic_tab_superspecialskill"),
                        _ => $"Tab {tab}"
                    };
                    ScreenReader.SayHeading(tabName);
                    DebugLogger.LogState($"CampIC: tab changed to {tab} ({tabName})");
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"CampIC: tab poll error: {ex.Message}");
            }
        }

        /// <summary>
        /// Fallback polling for skill selection in case the hook doesn't fire.
        /// Reads currentIndex from the UIListSelectorBase.
        /// </summary>
        private static void TryPollSkillSelectionFallback()
        {
            // If the hook already provides announcements, skip polling.
            if (_icPendingSkillName != null) return;

            try
            {
                var listBase = SkillSelector.TryCast<UIListSelectorBase>();
                if (listBase == null) return;

                int idx = listBase.currentIndex;
                if (idx == SkillState.LastIndex) return;
                SkillState.LastIndex = idx;

                int count = listBase.currentDataList?.Count ?? 0;
                if (count <= 0) return;

                // Data items don't have a name field; we just announce position.
                ScreenReader.Say(Loc.Get("ic_skill_position", idx + 1, count));
                DebugLogger.LogState($"CampIC: skill fallback idx={idx}/{count}");
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"CampIC: skill fallback error: {ex.Message}");
            }
        }

        #endregion

        #region Hooks

        /// <summary>
        /// Postfix hook for UICampSpecialSkillAddMaterialSelector.Set.
        /// Fires when the material selection screen is initialized (CallerCount 1).
        /// Signals entry into the material selection flow.
        /// </summary>
        internal static void AddMaterialSelector_Set_IC_Postfix()
        {
            if (!IsICActive()) return;

            _icMaterialSetHookFired = true;
            _icMaterialLastState = -1;
            _icMaterialSelectState.Reset();
            _icMaterialItemListState.Reset();
            _icMaterialSelectListBase = null;
            _icMaterialItemListBase = null;

            DebugLogger.LogState("CampIC: AddMaterialSelector.Set hook fired — material screen entry.");
        }

        /// <summary>
        /// Postfix hook for UISpecialSkillInformationPresenter.Set.
        /// Fires when the skill info panel updates (skill selection screen).
        /// Harmony calls this by name — must match nameof() in ApplyPatches.
        /// </summary>
        internal static void SkillInfoPresenter_Set_IC_Postfix(
            string skillName, string skillDescription, int level)
        {
            if (string.IsNullOrEmpty(skillName)) return;
            if (!IsICActive()) return;

            AnnounceICTabChange();
            _icPendingSkillName = skillName;

            var sb = new StringBuilder();
            sb.Append(skillName);
            if (level >= 0)
                sb.Append(", ").Append(Loc.Get("ic_skill_level", level));
            if (!string.IsNullOrEmpty(skillDescription))
                sb.Append(". ").Append(skillDescription);

            // Position from polling.
            try
            {
                var listBase = SkillSelector?.TryCast<UIListSelectorBase>();
                if (listBase != null)
                {
                    int idx = listBase.currentIndex;
                    int count = listBase.currentDataList?.Count ?? 0;
                    if (count > 0)
                        TextUtil.AppendPosition(sb, idx, count);
                }
            }
            catch { /* ignore */ }

            ScreenReader.Say(sb.ToString());
            DebugLogger.LogState($"CampIC: skill hook: {skillName} lv{level}");
        }

        /// <summary>
        /// Remembers the panel's "Total owned N" line for the highlighted row. Writing
        /// and Publication show it for every book (probe 2026-09-19: label + count
        /// active, 0 for unowned books); the action list poll speaks it with the row.
        /// Keyed by the row name so a late poll never pairs it with another row.
        /// </summary>
        private static void CaptureOwnedCount(
            UIItemCreationInformationPresenter presenter, UIItemCreationInformationData data)
        {
            _icPanelOwnedName = null;
            _icPanelOwnedText = null;
            if (presenter == null || !data.isItem) return;

            try
            {
                var countText = presenter.itemCount;
                if (countText == null || !countText.gameObject.activeInHierarchy) return;
                string count = countText.text;
                if (string.IsNullOrEmpty(count)) return;

                var labelText = presenter.itemCountLabel;
                string label = labelText != null && labelText.gameObject.activeInHierarchy
                    ? labelText.text : null;

                _icPanelOwnedName = data.categoryName;
                _icPanelOwnedText = string.IsNullOrEmpty(label)
                    ? Loc.Get("ic_have_count", count)
                    : string.Join(" ", label, count);
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"CampIC: owned count read error: {ex.Message}");
            }
        }

        /// <summary>The panel's owned-count line when it belongs to <paramref name="rowName"/>, else null.</summary>
        private static string OwnedCountFor(string rowName)
        {
            return !string.IsNullOrEmpty(_icPanelOwnedText) && _icPanelOwnedName == rowName
                ? _icPanelOwnedText : null;
        }

        private static string _icPanelOwnedName;
        private static string _icPanelOwnedText;

        /// <summary>
        /// Postfix hook for UIItemCreationInformationPresenter.Set.
        /// Fires when the creation info panel updates (action screen).
        /// Harmony calls this by name — must match nameof() in ApplyPatches.
        /// </summary>
        internal static void CreationInfoPresenter_Set_IC_Postfix(
            UIItemCreationInformationPresenter __instance, UIItemCreationInformationData data)
        {
            if (data == null) return;
            if (!IsICActive()) return;

            // This hook fires while the game opens the skill screen, before the
            // per-frame poll has seen it. Sync the focus from the selector stack first
            // so the row requirement and position below come from THIS skill's action
            // list, not the previously visited skill's (stale "Needs X" 2026-09-26).
            int stackFocus = ResolveFocusFromStack();
            if (stackFocus >= 0 && stackFocus != FocusedIdx)
                SwitchActionFocus(stackFocus, "stack, hook");

            CaptureOwnedCount(__instance, data);

            // Skills with no creation items expose a category/action list instead
            // (Master Chef, Blacksmith, Music, Survival). The generic action poller reads
            // those rows (name + needs + position); Train and Scouting have dedicated
            // pollers gated on _icActiveSkillId. So just record the skill ID here and
            // let those handle navigation — don't announce or set hookFired.
            var creationListCheck = data.dataList;
            if (creationListCheck == null || creationListCheck.Count == 0)
            {
                // Identify the skill by its language-independent ID, read from the
                // skill selection selector (the cursor is on the skill whose screen
                // just opened). data.categoryName is localized — never compare it.
                _icActiveSkillId = ReadCurrentSpecialSkillId();
                _icRowsPolledOnly = true;
                DebugLogger.LogState($"CampIC: creation hook (no items): '{data.categoryName ?? "?"}', activeSkillId={_icActiveSkillId}");
                return;
            }

            _icCreationHookFired = true;
            _icRowsPolledOnly = false;
            _icActiveSkillId = SpecialSkillID.INVALID; // Regular creation skill, clear special category.

            var sb = new StringBuilder();

            // Category + level.
            string catName = data.categoryName;
            if (!string.IsNullOrEmpty(catName))
                sb.Append(catName);

            if (data.isLevel && data.level > 0)
            {
                if (sb.Length > 0) sb.Append(", ");
                sb.Append(Loc.Get("ic_skill_level", data.level));
            }

            // The row's material. When the row IS the material (Cooking's "Fruit",
            // Compounding's "Mandrake") its count follows the name directly; a separate
            // material ("Needs Iron") comes later, with its own count.
            string need = null;
            int materialCount = -1;
            try
            {
                var rows = _icActionListBase?.currentDataList;
                int row = _icActionListBase?.currentIndex ?? -1;
                if (rows != null && row >= 0 && row < rows.Count)
                {
                    var actionItem = rows[row]?.TryCast<UISpecialSkillConsumeListItemData>();
                    need = ReadConsumeRequirement(actionItem, out materialCount);
                    if (need == Loc.Get("ic_consumes", catName)) need = null;
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"CampIC: material read error: {ex.Message}");
            }
            if (need == null && materialCount >= 0)
            {
                if (sb.Length > 0) sb.Append(". ");
                sb.Append(Loc.Get("ic_have_count", materialCount));
            }

            // Possible creation results.
            try
            {
                var creationList = data.dataList;
                if (creationList != null && creationList.Count > 0)
                {
                    var first = creationList[0]?.TryCast<UISpecialSkillCreationListItemData>();
                    if (first != null)
                    {
                        string itemName = SanitizeItemName(first.itemName);
                        if (!string.IsNullOrEmpty(itemName))
                        {
                            if (sb.Length > 0) sb.Append(". ");
                            // The product's own count sits in the same phrase, so it is
                            // never mistaken for the material's.
                            int owned = first.haveCount;
                            sb.Append(owned > 0
                                ? Loc.Get("ic_creates_owned", itemName, owned)
                                : Loc.Get("ic_creates", itemName));
                        }

                        string rate = first.creationRate;
                        if (!string.IsNullOrEmpty(rate))
                            sb.Append(", ").Append(rate);

                        if (first.isGrayout)
                            sb.Append(". ").Append(Loc.Get("ic_unavailable"));
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"CampIC: creation hook dataList error: {ex.Message}");
            }

            // Factor info.
            string factorName = data.factorName;
            if (!string.IsNullOrEmpty(factorName))
            {
                if (sb.Length > 0) sb.Append(". ");
                sb.Append(Loc.Get("ic_factor", factorName));
            }

            // Item effect.
            string effectDesc = data.itemEffectDescription;
            if (!string.IsNullOrEmpty(effectDesc))
            {
                if (sb.Length > 0) sb.Append(". ");
                sb.Append(effectDesc);
            }

            // Consumable-material requirement (Machinist-style fixed recipes).
            if (!string.IsNullOrEmpty(need))
            {
                if (sb.Length > 0) sb.Append(". ");
                sb.Append(need);
                if (materialCount >= 0)
                    sb.Append(". ").Append(Loc.Get("ic_have_count", materialCount));
            }

            // Position from action list.
            try
            {
                if (_icActionListBase != null)
                {
                    int idx = _icActionListBase.currentIndex;
                    int count = _icActionListBase.currentDataList?.Count ?? 0;
                    if (count > 0)
                        TextUtil.AppendPosition(sb, idx, count);
                }
            }
            catch { /* ignore */ }

            if (sb.Length > 0)
            {
                TrackCharacterTab();
                ScreenReader.Say(CampMenuHandler.ItemCreationCharTab.Decorate(sb.ToString()));
                DebugLogger.LogState($"CampIC: creation hook: {catName ?? "?"}, creates={data.dataList?.Count ?? 0} items");
            }
        }

        #endregion

        #region Helpers

        /// <summary>
        /// Language-independent ID of the special skill the cursor is on in the
        /// skill selection screen. Used to gate the Train/Scout dedicated pollers —
        /// on-screen category names are localized and must never be compared.
        /// Returns INVALID (gates stay closed, generic poller takes over) when the
        /// selector is not readable.
        /// </summary>
        private static SpecialSkillID ReadCurrentSpecialSkillId()
        {
            try
            {
                var selectSkillSel = CampMenuHandler.CampWindow?.selectSpecialSkillSelector;
                if (selectSkillSel == null)
                {
                    DebugLogger.LogState("CampIC: ReadCurrentSpecialSkillId — selectSpecialSkillSelector is null.");
                    return SpecialSkillID.INVALID;
                }
                return selectSkillSel.GetCurrentSelectedSpecialSkillID();
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"CampIC: ReadCurrentSpecialSkillId failed: {ex.Message}");
                return SpecialSkillID.INVALID;
            }
        }

        /// <summary>
        /// Replaces punctuation-only item names (e.g. "????") with "Unknown"
        /// so screen readers don't skip them at low verbosity.
        /// </summary>
        private static string SanitizeItemName(string name)
        {
            if (string.IsNullOrEmpty(name)) return name;

            // Check if every character is '?' — the game uses this for undiscovered recipes.
            for (int i = 0; i < name.Length; i++)
            {
                if (name[i] != '?') return name;
            }
            return Loc.Get("ic_unknown_item");
        }

        /// <summary>
        /// Reads the consumable-material requirement from a fixed-recipe action item
        /// (Machinist's "Create Portable Item" etc.). Returns a localized "Needs X"
        /// string, or null when the action consumes no fixed item — free-material
        /// crafts (Cooking, Alchemy, ...) leave consumeItemID at 0, so they stay silent.
        /// </summary>
        private static string ReadConsumeRequirement(UISpecialSkillConsumeListItemData item)
            => ReadConsumeRequirement(item, out _);

        /// <summary>Same, and how many of the material the party holds (-1 when not known).</summary>
        private static string ReadConsumeRequirement(UISpecialSkillConsumeListItemData item, out int haveCount)
        {
            haveCount = -1;
            if (item == null) return null;
            try
            {
                int consumeID = item.consumeItemID;
                if (consumeID <= 0) return null;

                int qty = item.consumeValue;
                string matName = ResolveConsumeItemName(consumeID, qty, out haveCount);
                if (string.IsNullOrEmpty(matName)) return null;

                return qty > 1
                    ? Loc.Get("ic_consumes_qty", matName, qty)
                    : Loc.Get("ic_consumes", matName);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Resolves a consumable's display name. GetItemParameter + TextManager returns
        /// a numeric placeholder for these recipe consumables (same limitation as fish
        /// names — the name key only resolves in native code), so we first ask the
        /// game's own CreateConsumeItemData, which builds the exact data shown on screen.
        /// Falls back to the parameter-based resolver if that is unavailable.
        /// </summary>
        private static string ResolveConsumeItemName(int consumeItemID, int consumeValue, out int haveCount)
        {
            haveCount = -1;
            try
            {
                var selBase = _icActionSelectorBase;
                if (selBase == null && _icActiveSelector != null)
                    selBase = _icActiveSelector.actionSelector?.TryCast<UICampSpecialSkillActionSelectorBase>();

                if (selBase != null)
                {
                    var data = selBase.CreateConsumeItemData(consumeItemID, consumeValue);
                    string raw = data?.itemName;
                    if (data != null) haveCount = data.haveCount;
                    DebugLogger.LogState($"CampIC: consume resolve id={consumeItemID} -> '{raw}' (have={data?.haveCount})");
                    string n = SanitizeItemName(raw);
                    if (!string.IsNullOrEmpty(n) && !IsNumericName(n))
                        return n;
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"CampIC: consume resolve id={consumeItemID} error: {ex.Message}");
            }

            string fallback = ResolveItemName(consumeItemID);
            return (string.IsNullOrEmpty(fallback) || IsNumericName(fallback)) ? null : fallback;
        }

        /// <summary>
        /// True when a resolved "name" is actually just a numeric placeholder key
        /// (e.g. "0456"), so callers can suppress it rather than read digits aloud.
        /// </summary>
        private static bool IsNumericName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            foreach (char c in name)
                if (!char.IsDigit(c)) return false;
            return true;
        }

        /// <summary>
        /// Reads the consumable requirement straight from the on-screen consume display
        /// (UICampSpecialSkillActionPresenter.consumeItemPresenter), which the game fills
        /// with the ACTUAL required items. This is authoritative where the list item's
        /// consumeItemID is unreliable — e.g. Writing, whose consumeItemID points back at
        /// the book being written rather than the Fountain Pen that is actually consumed.
        /// Returns a localized "Needs A, B" string, or null when nothing is displayed.
        /// Only safe to call from the per-frame poll (the display is current by then);
        /// the creation-info Harmony postfix may run before the display is refreshed,
        /// which is why that path keeps using consumeItemID instead.
        /// </summary>
        private static string ReadConsumeRequirementFromDisplay()
        {
            try
            {
                var rows = _icActionPresenter?.consumeItemPresenter?.consumeItemPresenterList;
                if (rows == null || rows.Count == 0) return null;

                var names = new List<string>();
                for (int i = 0; i < rows.Count; i++)
                {
                    var row = rows[i];
                    if (row == null) continue;
                    try { if (row.gameObject?.activeInHierarchy != true) continue; }
                    catch { continue; }

                    string n = TextUtil.StripTags(row.itemNamePresenter?.itemName?.text);
                    if (string.IsNullOrWhiteSpace(n)) continue;
                    names.Add(n.Trim());
                }

                if (names.Count == 0) return null;
                return Loc.Get("ic_consumes", string.Join(", ", names));
            }
            catch
            {
                return null;
            }
        }

        #endregion

    }
}

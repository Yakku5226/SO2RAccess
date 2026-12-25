using Il2CppGame;
using MelonLoader;
using System;

namespace SO2RAccess
{
    // Partial class fragment of CampMenuHandler: which camp screen is in front.
    //
    // Every camp selector stays activeInHierarchy for the whole visit, and the root menu
    // row a screen belongs to is known as soon as it is highlighted. Neither says that the
    // player really entered a screen or came back from one. The window's selector stack
    // does: the selector on top is the one receiving input.
    public partial class CampMenuHandler
    {
        /// <summary>Pointer of the selector on top of the camp window's stack last frame.</summary>
        internal static IntPtr LastStackTopPointer = IntPtr.Zero;

        /// <summary>
        /// True while the root menu selector is picking party members. Party Formation is
        /// not a screen of its own on the stack: the menu stays on top and only changes
        /// its state (log 2026-12-22 21:26:31).
        /// </summary>
        private static bool _partyPickerOpen = false;

        /// <summary>
        /// Polls the camp window's selector stack and reports every change of the
        /// selector on top. Native camp navigation fires no hook for this.
        /// </summary>
        private void PollSelectorStack()
        {
            if (!IsCampOpen || CampWindow == null) return;

            try
            {
                var stack = CampWindow.selectorStack;
                if (stack == null || stack.Count == 0)
                {
                    LastStackTopPointer = IntPtr.Zero;
                    return;
                }

                var top = stack.Peek();
                IntPtr pointer = top != null ? top.Pointer : IntPtr.Zero;
                if (pointer != LastStackTopPointer)
                {
                    IntPtr previous = LastStackTopPointer;
                    LastStackTopPointer = pointer;
                    DebugLogger.LogState($"CampMenu: selector stack top is now {(top != null ? top.GetIl2CppType().Name : "null")}.");

                    OnStackTopChanged(previous, pointer);
                }

                PollPartyPicker(IsSelector(_menuSelector, pointer));
            }
            catch (Exception ex)
            {
                MelonLogger.Warning($"CampMenuHandler.PollSelectorStack: {ex.Message}");
            }
        }

        /// <summary>
        /// Reads the camp menu row again after a window that lies outside the selector
        /// stack has closed. Does nothing while the camp menu is not open.
        /// </summary>
        internal static void RereadMenuRow()
        {
            if (IsCampOpen) _lastIndex = -1;
        }

        /// <summary>
        /// Watches the root menu's state for Party Formation opening and closing.
        /// </summary>
        /// <param name="menuInFront">The root menu selector is on top of the stack.</param>
        private static void PollPartyPicker(bool menuInFront)
        {
            bool open = menuInFront
                && _menuSelector.currentState == UICampMenuSelector.State.SelectCharacter;
            if (open == _partyPickerOpen) return;
            _partyPickerOpen = open;
            DebugLogger.LogState($"CampMenu: party picker {(open ? "opened" : "closed")}.");

            if (open)
            {
                // Coming back from Assault Formation (L2) also brings the menu to the top,
                // which asks for its row; the party screen speaks instead.
                _lastIndex = _menuSelector.currentIndex;
                OnFormationScreenShown("PartyFormation", "menu state");
            }
            else if (menuInFront)
            {
                // Backed out to the menu: read its row again.
                _formationScreenInFront = false;
                _lastIndex = -1;
            }
        }

        /// <summary>
        /// Announces the screen that came to the front: the menu row after backing out,
        /// or heading and first row of a polled sub-screen after entering it. Screens
        /// spoken by hooks (skills, special arts, formation, tactics, item creation)
        /// announce themselves and are left alone.
        /// </summary>
        private static void OnStackTopChanged(IntPtr previous, IntPtr current)
        {
            // Status is hook-driven and only speaks when the character changes, so it has
            // to forget the last one to be heard when it is opened again.
            if (IsSelector(_statusSelector, previous)) ResetStatusScreen();

            if (IsSelector(_menuSelector, current))
            {
                _formationScreenInFront = false;
                // The first change after opening is the menu itself, already announced.
                if (previous == IntPtr.Zero) return;
                ItemCreationMenu.IsFieldShortcut = false;
                _lastIndex = -1;
                return;
            }

            // The same item created twice in a row changes nothing in the list, so the
            // screen coming to the front is what counts.
            if (IsSelector(ItemCreationMenu.ResultSelector, current))
            {
                ItemCreationMenu.ScheduleResult("screen shown");
                return;
            }

            // A specialty opened from the skill list: its first row is read even when the
            // cursor stands where it was left.
            if (IsSelector(ItemCreationMenu.SkillSelector, previous))
            {
                ItemCreationMenu.TrainSwitchLastIndex = -1;
                ItemCreationMenu.ScoutLastIndex = -1;
            }

            if (IsSelector(ItemCreationMenu.SkillSelector, current))
            {
                // No creation screen is in front any more. Forgetting the last one makes
                // opening the same skill again read its first row.
                ItemCreationMenu.FocusedIdx = -1;
                // Back from a super specialty: that tab is polled by index, which has not
                // changed. The other tabs are read by their hook.
                if (ItemCreationMenu.LastTab == 2 && !IsSelector(_menuSelector, previous))
                    ItemCreationMenu.SkillState.LastIndex = -1;
                return;
            }

            if (IsSelector(_assistSelector, current))
            {
                OnFormationScreenShown("AssistFormation", "stack");
                return;
            }
            if (IsSelector(_selectCharSelector, current))
            {
                OnFormationScreenShown("PartyFormation", "stack");
                return;
            }

            // Only an entry from the menu: coming back from a deeper screen (item target,
            // for example) is not a new visit.
            if (IsSelector(_menuSelector, previous)) PolledScreenState(current)?.Reopen();
        }

        /// <summary>The entry state of the polled sub-screen owning this selector, or null.</summary>
        private static SubScreenState PolledScreenState(IntPtr selector)
        {
            if (IsSelector(_itemSelector, selector)) return _itemState;
            if (IsSelector(_equipSelector, selector)) return _equipState;
            if (IsSelector(_tutorialSelector, selector)) return _tutorialState;
            if (IsSelector(_enemyPBSelector, selector)) return _enemyPBState;
            if (IsSelector(_itemPBSelector, selector)) return _itemPBState;
            if (IsSelector(_fishPBSelector, selector)) return _fishPBState;
            if (IsSelector(_locationPBSelector, selector)) return _locationPBState;
            if (IsSelector(_playerDataSelector, selector)) return _playerDataState;
            return null;
        }

        internal static bool IsSelector(UISelectorBase selector, IntPtr pointer) =>
            selector != null && pointer != IntPtr.Zero && selector.Pointer == pointer;
    }
}

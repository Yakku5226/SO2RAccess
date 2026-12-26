using Il2CppGame;
using System;
using UnityEngine;

namespace SO2RAccess
{
    /// <summary>
    /// Reads the dish list the God of Food opens (Maze of Tribulations, lowest
    /// floor: "show me the best meal you have ever cooked").
    ///
    /// The list lives on <c>UIConversationWindow.godOfFoodSelector</c> and borrows
    /// its rows from the battle item menu (<c>UIBattleItemListItemPresenter</c>).
    /// The universal list net leaves those rows to <see cref="BattleMenuHandler"/>,
    /// which never sees this screen, so it was silent (log 2026-12-25 12:18).
    /// Cursor movement is native and fires no hooks: the index is polled.
    /// </summary>
    public class GodOfFoodHandler
    {
        /// <summary>Longest wait for the list to fill before the heading is spoken without a row (s).</summary>
        private const float OpeningWaitSeconds = 1f;

        /// <summary>Frames between a cursor move and the read, so the description belongs to the new row.</summary>
        private const int RowReadDelayFrames = 2;

        private UIConversationWindow _window;
        private float _nextFindTime;
        private bool _isOpen;
        private bool _headingPending;
        private float _openingDeadline;
        private int _lastIndex = -1;
        private int _lastCount = -1;
        private int _readCountdown = -1;

        /// <summary>Forgets the window of the old scene.</summary>
        public void OnSceneChanged()
        {
            _window = null;
            _nextFindTime = 0f;
            _isOpen = false;
        }

        /// <summary>Called every frame from Main.UpdateHandlers().</summary>
        public void Update()
        {
            if (!UiFinder.TryFindWindow(ref _window, ref _nextFindTime, "GodOfFood")) return;
            try
            {
                var selector = _window.godOfFoodSelector;
                bool open = selector != null && _window.IsOpened && selector.IsShowing;
                if (open != _isOpen)
                {
                    _isOpen = open;
                    DebugLogger.LogState($"GodOfFood: {(open ? "opened" : "closed")}.");
                    if (!open) return;
                    _headingPending = true;
                    _openingDeadline = Time.unscaledTime + OpeningWaitSeconds;
                    _lastIndex = -1;
                    _lastCount = -1;
                    _readCountdown = -1;
                }
                if (open) Poll(selector);
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"GodOfFood: read failed: {ex.Message}");
                OnSceneChanged();
            }
        }

        /// <summary>Notices cursor and list changes and reads the row a moment later.</summary>
        private void Poll(UIEventGodOfFoodSelectItemSelector selector)
        {
            int count = selector.DataCount;
            if (_headingPending && count <= 0)
            {
                if (Time.unscaledTime < _openingDeadline) return;
                _headingPending = false;
                _lastCount = count;
                _lastIndex = selector.currentIndex;
                ScreenReader.Say(string.Join(" ", Loc.Get("food_heading"), Loc.Get("food_none")), interrupt: false);
                DebugLogger.LogState("GodOfFood: the list is empty.");
                return;
            }

            int index = selector.currentIndex;
            if (index != _lastIndex || count != _lastCount)
            {
                _lastIndex = index;
                _lastCount = count;
                _readCountdown = RowReadDelayFrames;
            }
            if (_readCountdown < 0 || _readCountdown-- > 0) return;

            string row = RowText(selector, index, count);
            if (row == null) return;
            // Queued on opening: the God of Food's own line comes just before the list.
            if (_headingPending) ScreenReader.Say(string.Join(" ", Loc.Get("food_heading"), row), interrupt: false);
            else ScreenReader.Say(row);
            _headingPending = false;
        }

        /// <summary>"Name xN. Description. i of n." for one row; null (logged) without data.</summary>
        private static string RowText(UIEventGodOfFoodSelectItemSelector selector, int index, int count)
        {
            var list = selector.currentDataList;
            var item = list != null && index >= 0 && index < list.Count
                ? list[index]?.TryCast<UIBattleItemListItemData>() : null;
            if (item == null)
            {
                DebugLogger.LogState($"GodOfFood: no data for row {index} of {count}.");
                return null;
            }

            var info = selector.informationPresenter;
            string name = TextUtil.ResolveItemName(item.itemID);
            if (string.IsNullOrEmpty(name)) name = TextUtil.ReadText(info?.label);
            if (string.IsNullOrEmpty(name)) name = Loc.Get("ic_unknown_item");
            string description = (TextUtil.ReadText(info?.information) ?? "").TrimEnd('.');
            int owned = ItemManager.Instance?.GetItemCount(item.itemID) ?? 0;

            DebugLogger.LogState($"GodOfFood: row {index + 1}/{count} item {item.itemID} '{name}' x{owned}.");
            return string.IsNullOrEmpty(description)
                ? Loc.Get("battle_menu_items_basic", name, owned, index + 1, count)
                : Loc.Get("battle_menu_items_detail", name, owned, description, index + 1, count);
        }
    }
}

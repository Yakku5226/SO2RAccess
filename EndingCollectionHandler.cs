using HarmonyLib;
using Il2CppGame;
using MelonLoader;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace SO2RAccess
{
    /// <summary>
    /// Ending Collection screen (camp menu → Database, and the title menu): a grid of all
    /// endings, showing the pair of characters and a picture for those already seen.
    ///
    /// UIEndingCollectionWindow is a window of its own, outside the camp selector stack.
    /// Its selector is a UISelectItemSelectorBase, so there is no currentIndex: the cursor
    /// is <c>currentSelectPresenter</c>, and the row data is <c>itemDataList</c>.
    ///
    /// The game keeps the window object after closing it. To stay silent on old data the
    /// screen is only read between "opened" and "close requested".
    /// </summary>
    public class EndingCollectionHandler
    {
        /// <summary>
        /// Seconds the cursor must rest before its ending is read. The on-screen name is
        /// filled in after the cursor has moved, and a held direction would otherwise
        /// start and cut off every ending on the way.
        /// </summary>
        private const float SettleSeconds = 0.1f;

        /// <summary>
        /// Seconds after the open call from which an active selector counts as open even
        /// if the window never reports it (UIMissionWindow is a known case).
        /// </summary>
        private const float OpenFallbackSeconds = 1.5f;

        private static UIEndingCollectionWindow _window;
        private static float _requestedAt;

        /// <summary>The open call was seen and the matching close was not.</summary>
        private static bool _requested;

        private bool _patchesApplied;
        private bool _inFront;
        /// <summary>The window reported itself open, so "not open" can be trusted as closed.</summary>
        private bool _reportedOpen;
        private int _index = -1;
        private int _spokenIndex = -1;
        private float _movedAt;

        /// <summary>Applies the hook that hands over the window.</summary>
        public void ApplyPatches(HarmonyLib.Harmony harmony)
        {
            if (_patchesApplied) return;
            _patchesApplied = true;

            try
            {
                harmony.Patch(
                    AccessTools.Method(typeof(GameUIManager), nameof(GameUIManager.OpenEndingCollectionWindow)),
                    postfix: new HarmonyMethod(typeof(EndingCollectionHandler), nameof(OpenWindow_Postfix)));
            }
            catch (Exception ex)
            {
                MelonLogger.Error($"EndingCollectionHandler.ApplyPatches: {ex.Message}");
            }
        }

        /// <summary>Drops the window: it does not survive a scene change.</summary>
        public void OnSceneChanged()
        {
            _window = null;
            _requested = false;
            _inFront = false;
        }

        private static void OpenWindow_Postfix(UIEndingCollectionWindow __result)
        {
            if (__result == null) return;
            _window = __result;
            _requested = true;
            _requestedAt = Time.unscaledTime;
            DebugLogger.LogState("EndingCollection: window requested.");
        }

        /// <summary>Polls the screen: heading once on opening, then every ending the cursor rests on.</summary>
        public void Update()
        {
            if (!_requested || _window == null) return;

            try
            {
                var selector = _window.collectionSelector;
                if (!_inFront)
                {
                    if (!IsReady(selector)) return;
                    _inFront = true;
                    _reportedOpen = false;
                    _index = -1;
                    _spokenIndex = -1;
                    ScreenReader.SayHeading(BuildHeading(selector));
                    DebugLogger.LogState($"EndingCollection: opened, {selector.itemDataList.Count} endings.");
                }
                else if (IsClosing(selector))
                {
                    Close();
                    return;
                }

                _reportedOpen |= _window.IsOpened;
                PollCursor(selector);
            }
            catch (Exception ex)
            {
                MelonLogger.Warning($"EndingCollectionHandler.Update: {ex.Message}");
                Close();
            }
        }

        /// <summary>The window is open and its endings are filled in.</summary>
        private static bool IsReady(UIEndingCollectionSelector selector)
        {
            if (selector == null || (selector.itemDataList?.Count ?? 0) == 0) return false;
            if (_window.IsOpened) return true;
            return Time.unscaledTime - _requestedAt > OpenFallbackSeconds
                && selector.gameObject.activeInHierarchy;
        }

        private bool IsClosing(UIEndingCollectionSelector selector) =>
            _window.IsRequestClose || selector == null || !selector.gameObject.activeInHierarchy
            || (_reportedOpen && !_window.IsOpened);

        private void Close()
        {
            _requested = false;
            _inFront = false;
            DebugLogger.LogState("EndingCollection: closed.");
            // The title menu speaks its row by itself; the camp menu has to be asked.
            CampMenuHandler.RereadMenuRow();
        }

        private void PollCursor(UIEndingCollectionSelector selector)
        {
            int index = CursorIndex(selector);
            if (index < 0) return;

            if (index != _index)
            {
                _index = index;
                _movedAt = Time.unscaledTime;
                return;
            }
            if (index == _spokenIndex || Time.unscaledTime - _movedAt < SettleSeconds) return;

            _spokenIndex = index;
            ScreenReader.Say(BuildRow(selector, index));
        }

        /// <summary>Index of the selected ending, or -1 while there is none.</summary>
        private static int CursorIndex(UIEndingCollectionSelector selector)
        {
            if (selector.currentSelectPresenter == null) return -1;
            int index = selector.GetCurrentIndex();
            return index >= 0 && index < selector.itemDataList.Count ? index : -1;
        }

        /// <summary>"Ending Collection." and the counter in the corner of the screen.</summary>
        private static string BuildHeading(UIEndingCollectionSelector selector)
        {
            string heading = Loc.Get("ending_collection_screen");

            var counter = selector.endingCount;
            string seen = TextUtil.StripTags(counter?.endingCount?.text);
            string total = TextUtil.StripTags(counter?.maxCount?.text)?.TrimStart('/', ' ');
            if (string.IsNullOrEmpty(seen) || string.IsNullOrEmpty(total))
            {
                DebugLogger.LogState("EndingCollection: counter not readable, heading without it.");
                return heading;
            }
            return heading + " " + Loc.Get("ending_collection_count", seen, total);
        }

        /// <summary>
        /// The ending under the cursor. An ending not seen yet is read only as far as the
        /// screen shows it; the names in its data stay in the debug log.
        /// </summary>
        private static string BuildRow(UIEndingCollectionSelector selector, int index)
        {
            var data = selector.itemDataList[index]?.TryCast<UIEndingCollectionSelectItemData>();
            string shown = TextUtil.StripTags(selector.endingName?.text);
            bool seen = data != null && data.isCleared;

            DebugLogger.LogGameValue("EndingCollection.item",
                $"index={index} cleared={seen} shown='{shown}' dataName='{data?.name}' " +
                $"first={data?.first} second={data?.second}");

            var parts = new List<string>();
            if (!string.IsNullOrEmpty(shown)) parts.Add(shown);
            if (seen)
                parts.AddRange(PicturedCharacters(data, shown));
            else
                parts.Add(Loc.Get("ending_collection_not_seen"));
            parts.Add(Loc.Get("ending_collection_position", index + 1, selector.itemDataList.Count));
            return TextUtil.JoinSentences(parts);
        }

        /// <summary>Characters pictured for a seen ending whom its title does not name.</summary>
        private static IEnumerable<string> PicturedCharacters(
            UIEndingCollectionSelectItemData data, string title)
        {
            foreach (var id in new[] { data.first, data.second })
            {
                if (id <= PlayerID.INVALID || id >= PlayerID.MAX) continue;
                string name = ParameterManager.Instance?.GetCharacterFirstName(id);
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (title != null && title.Contains(name, StringComparison.OrdinalIgnoreCase)) continue;
                yield return name;
            }
        }
    }
}

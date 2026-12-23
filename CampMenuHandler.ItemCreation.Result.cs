using Il2CppGame;
using MelonLoader;
using System;
using System.Collections.Generic;
using System.Text;

namespace SO2RAccess
{
    // Partial class fragment of CampMenuHandler (Item Creation): result-screen polling, new-result detection, result diagnostics.
    public partial class CampMenuHandler
    {
        #region Screen 3: Result

        private void UpdateICResult()
        {
            if (_icResultSelector == null) return;

            // The screen coming to the front schedules the announcement
            // (OnStackTopChanged); changed content is the second signal.
            DetectNewResult();

            bool isActive;
            try { isActive = _icResultSelector.gameObject.activeInHierarchy; }
            catch { return; }

            // Temporary diagnostic (review 2026-09-19, B3): the game's own cursor.
            try
            {
                var probeList = _icResultSelector.TryCast<UIListSelectorBase>();
                if (probeList != null)
                    ReviewProbes.TrackResultCursor(probeList.currentIndex,
                        probeList.currentDataList?.Count ?? 0, isActive);
            }
            catch { /* diagnostic only */ }

            bool shouldPoll = _icResultState.CheckEntry(
                isActive,
                () => ScreenReader.SayHeading(Loc.Get("ic_result_heading")),
                "CampIC_Result");

            if (!shouldPoll) return;

            // A new result waits a moment for its list; until then the cursor still
            // stands where the previous result left it.
            bool announceNew = _icResultReadyTime > 0f;
            if (announceNew && UnityEngine.Time.time < _icResultReadyTime) return;
            _icResultReadyTime = 0f;

            try
            {
                var listBase = _icResultSelector.TryCast<UIListSelectorBase>();
                if (listBase == null) return;

                int idx = listBase.currentIndex;
                if (announceNew)
                {
                    // The game puts the cursor on the first row only 4 to 5 seconds
                    // later, so that row is read now and not again at the reset.
                    _icResultState.LastIndex = idx;
                    _icResultCursorStale = idx != 0;
                    idx = 0;
                }
                else
                {
                    if (idx == _icResultState.LastIndex) return;
                    _icResultState.LastIndex = idx;
                    bool isReset = _icResultCursorStale && idx == 0;
                    _icResultCursorStale = false;
                    if (isReset) return;
                }

                var list = listBase.currentDataList;
                int count = list?.Count ?? 0;
                if (count <= 0 || idx < 0 || idx >= count) return;

                var item = list[idx]?.TryCast<UICampSpecialSkillResultListItemData>();
                if (item == null) return;

                string name = item.itemName ?? Loc.Get("ic_unknown_item");
                string resultText = item.result ?? "";
                string status = item.isSuccess
                    ? Loc.Get("ic_result_success")
                    : Loc.Get("ic_result_failure");

                var sb = new StringBuilder();
                sb.Append(name).Append(". ").Append(status);
                // Skip resultText when it just repeats the success/failure status
                // (appraisal stores "Success"/"Failure" in both fields).
                if (!string.IsNullOrEmpty(resultText) &&
                    !string.Equals(resultText.Trim(), status.Trim(), StringComparison.OrdinalIgnoreCase))
                    sb.Append(". ").Append(resultText);
                TextUtil.AppendPosition(sb, idx, count);

                ScreenReader.Say(sb.ToString());
                DebugLogger.LogState($"CampIC: result [{idx}] {name} - {status}");
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"CampIC: result error: {ex.Message}");
            }
        }

        /// <summary>
        /// Detects a changed result list by the signature of its first item and
        /// schedules the announcement. The same item created twice in a row has the
        /// same signature; that case is covered by <see cref="OnStackTopChanged"/>.
        /// </summary>
        private void DetectNewResult()
        {
            string sig = GetResultSignature();

            if (sig == _icResultSeenSig) return;
            _icResultSeenSig = sig;

            if (!string.IsNullOrEmpty(sig)) ScheduleResult($"content {sig}");
        }

        /// <summary>
        /// Lets the first row of a new result be read after a short delay, which gives
        /// the result list time to fill.
        /// </summary>
        private static void ScheduleResult(string reason)
        {
            _icResultReadyTime = UnityEngine.Time.time + 0.5f;
            DebugLogger.LogState($"CampIC: new result ({reason}), announce scheduled.");
        }

        /// <summary>
        /// Re-seeds the result sub-screen state when the user re-enters Item Creation
        /// (root cursor lands on it). Mirrors the camp-open seed: marks the current
        /// result signature as already-seen and pre-seeds the cursor index with the
        /// heading suppressed, so leftover result data from an earlier creation this
        /// session is not re-announced. A later, genuinely new creation changes the
        /// signature, so DetectNewResult still fires for real results.
        /// </summary>
        private static void SeedResultStateOnEntry()
        {
            _icResultSeenSig = GetResultSignature();
            _icResultReadyTime = 0f;
            _icResultCursorStale = false;
            try
            {
                var listBase = _icResultSelector?.TryCast<UIListSelectorBase>();
                if (listBase != null)
                    _icResultState.SeedOnOpen(listBase.currentIndex);
                else
                    _icResultState.SuppressNextHeading();
            }
            catch
            {
                _icResultState.SuppressNextHeading();
            }
            DebugLogger.LogState("CampIC_Result: re-seeded on IC re-entry.");
        }

        /// <summary>
        /// Computes the content signature ("count:name:success") of the result list's
        /// first item, or "" when the list is empty/unavailable. Used both to seed the
        /// seen-signature on camp open — so stale result data left in the selector from
        /// a previous creation isn't mistaken for a fresh result when the user merely
        /// highlights ItemCreation in the root menu — and to detect genuinely new results.
        /// </summary>
        private static string GetResultSignature()
        {
            try
            {
                var listBase = _icResultSelector?.TryCast<UIListSelectorBase>();
                var list = listBase?.currentDataList;
                if (list != null && list.Count > 0)
                {
                    var it = list[0]?.TryCast<UICampSpecialSkillResultListItemData>();
                    if (it != null)
                        return $"{list.Count}:{it.itemName}:{it.isSuccess}";
                }
            }
            catch { /* fall through to empty */ }
            return "";
        }

        #endregion
    }
}

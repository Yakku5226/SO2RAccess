using System;
using UnityEngine;

namespace SO2RAccess
{
    /// <summary>
    /// Finds the game's windows and field overlays for the polling handlers.
    ///
    /// Closed windows are inactive objects, so the search includes inactive ones:
    /// the window is found once and cached, and the handler asks it whether it is
    /// open. Searching for active objects only (until 2026-12-23) never found a
    /// closed window and repeated a search of the whole scene every second for as
    /// long as the player walked around.
    ///
    /// Each handler searches at most once per <see cref="RetrySeconds"/>, and only
    /// one search runs per frame, so a scene change does not put them all in one.
    /// </summary>
    internal static class UiFinder
    {
        private const float RetrySeconds = 1f;

        private static int _lastSearchFrame = -1;

        /// <summary>
        /// True when <paramref name="cache"/> holds the window, open or closed;
        /// searches for it (throttled) when it does not.
        /// </summary>
        /// <param name="cache">The caller's reference, filled when found.</param>
        /// <param name="nextFindTime">The caller's throttle; set to 0 to search again soon.</param>
        /// <param name="owner">Name of the calling handler, for the debug log.</param>
        public static bool TryFindWindow<T>(ref T cache, ref float nextFindTime, string owner)
            where T : Component
        {
            if (cache != null) return true;
            if (Time.unscaledTime < nextFindTime) return false;
            if (_lastSearchFrame == Time.frameCount) return false; // another search ran: next frame
            _lastSearchFrame = Time.frameCount;
            nextFindTime = Time.unscaledTime + RetrySeconds;

            try
            {
                var timer = System.Diagnostics.Stopwatch.StartNew();
                cache = Search<T>();
                if (cache != null)
                    DebugLogger.LogState(
                        $"{owner}: cached {typeof(T).Name}, search took {timer.Elapsed.TotalMilliseconds:F1} ms.");
            }
            catch (Exception ex)
            {
                cache = null;
                DebugLogger.LogState($"{owner}: search for {typeof(T).Name} failed: {ex.Message}");
            }
            return cache != null;
        }

        /// <summary>
        /// Returns true when <paramref name="cache"/> refers to an overlay that is
        /// really showing. Field overlays keep activeInHierarchy == true even when
        /// hidden, so the caller supplies <paramref name="isActive"/> (typically
        /// activeInHierarchy AND a populated data list). An overlay that is not
        /// showing stays cached; when the predicate throws, the cache is cleared.
        /// </summary>
        public static bool TryGetActiveOverlay<T>(
            ref T cache, ref float nextFindTime, Func<T, bool> isActive)
            where T : Component
        {
            if (!TryFindWindow(ref cache, ref nextFindTime, "Overlay")) return false;
            try { return isActive(cache); }
            catch { cache = null; return false; }
        }

        /// <summary>
        /// The active object of this type, else the only inactive one. With several
        /// inactive ones nothing says which is meant, so the answer is null until
        /// one becomes active.
        /// </summary>
        private static T Search<T>() where T : Component
        {
            var found = UnityEngine.Object.FindObjectsOfType<T>(true);
            if (found == null || found.Length == 0) return null;
            for (int i = 0; i < found.Length; i++)
                if (found[i] != null && found[i].gameObject.activeInHierarchy) return found[i];
            return found.Length == 1 ? found[0] : null;
        }
    }
}

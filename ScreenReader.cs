using System;
using System.Runtime.InteropServices;
using MelonLoader;
using UnityEngine;

namespace SO2RAccess
{
    /// <summary>
    /// Wrapper for the Tolk screen reader library.
    /// Announces text via NVDA, JAWS, or other screen readers.
    ///
    /// Requires Tolk.dll and nvdaControllerClient64.dll in the game folder.
    /// </summary>
    public static class ScreenReader
    {
        #region Native Imports

        [DllImport("Tolk.dll")]
        private static extern void Tolk_Load();

        [DllImport("Tolk.dll")]
        private static extern void Tolk_Unload();

        [DllImport("Tolk.dll")]
        private static extern bool Tolk_IsLoaded();

        [DllImport("Tolk.dll")]
        private static extern bool Tolk_HasSpeech();

        [DllImport("Tolk.dll", CharSet = CharSet.Unicode)]
        private static extern bool Tolk_Output(string text, bool interrupt);

        [DllImport("Tolk.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr Tolk_DetectScreenReader();

        #endregion

        #region Fields

        private static bool _available = false;
        private static bool _initialized = false;

        /// <summary>Tolk itself loaded; a screen reader started later can still be found.</summary>
        private static bool _tolkLoaded = false;

        /// <summary>Unscaled time from which the next search for a screen reader is allowed.</summary>
        private static float _nextDetectTime = 0f;

        /// <summary>Pause between two searches while none is running (seconds).</summary>
        private const float DetectRetrySeconds = 3f;

        /// <summary>
        /// True while an unattended developer run is going on: messages are still logged,
        /// but nothing is sent to the screen reader.
        /// </summary>
        public static bool Muted { get; set; }

        /// <summary>The most recently spoken message text.</summary>
        private static string _lastMessage = null;

        /// <summary>Time.time when the last message was spoken.</summary>
        private static float _lastMessageTime = -1f;

        /// <summary>
        /// Time.time until which a high-priority announcement is protected from being
        /// interrupted. While active, routine (normal-priority) announcements and
        /// subsequent high-priority announcements queue behind it instead of cutting
        /// it off — so reward/unlock popups aren't choked by the skill readout that
        /// fires a few frames later. See <see cref="Priority"/>.
        /// </summary>
        private static float _protectUntil = -1f;

        /// <summary>Seconds a high-priority announcement is protected from interruption.</summary>
        private const float ProtectWindowSeconds = 1.5f;

        /// <summary>
        /// Unscaled time until which the message after a heading queues behind it.
        /// One-shot: the first message uses it up. See <see cref="SayHeading"/>.
        /// </summary>
        private static float _headingUntil = -1f;

        /// <summary>How long a heading waits for the row that belongs to it (seconds).</summary>
        private const float HeadingWindowSeconds = 0.5f;

        #endregion

        #region Priority

        /// <summary>
        /// Announcement priority. <see cref="Normal"/> is routine output (menu cursor,
        /// skill readouts). <see cref="High"/> is for reward/unlock popups that must not
        /// be choked by routine output that races them by a few frames.
        /// </summary>
        public enum Priority
        {
            Normal,
            High
        }

        #endregion

        #region Public Methods

        /// <summary>
        /// Initializes Tolk. Call once at mod startup.
        /// </summary>
        public static void Initialize()
        {
            if (_initialized) return;

            try
            {
                Tolk_Load();
                _tolkLoaded = Tolk_IsLoaded();
                if (!DetectScreenReader())
                {
                    MelonLogger.Warning("No screen reader detected or Tolk not available.");
                }
            }
            catch (DllNotFoundException)
            {
                MelonLogger.Error("Tolk.dll not found. Place Tolk.dll in the game folder.");
                _available = false;
            }
            catch (Exception ex)
            {
                MelonLogger.Error($"Failed to initialize Tolk: {ex.Message}");
                _available = false;
            }

            _initialized = true;
        }

        /// <summary>
        /// Looks for a running screen reader and remembers the result in
        /// <see cref="_available"/>. May throw when Tolk is missing or damaged.
        /// </summary>
        private static bool DetectScreenReader()
        {
            if (!_tolkLoaded) return _available = false;
            IntPtr srNamePtr = Tolk_DetectScreenReader();
            _available = Tolk_HasSpeech();
            if (_available)
                MelonLogger.Msg("Screen reader detected: " + (srNamePtr != IntPtr.Zero
                    ? Marshal.PtrToStringUni(srNamePtr) : "Unknown"));
            return _available;
        }

        /// <summary>
        /// The game may have been started before the screen reader, so a message that
        /// cannot be spoken looks for one again, at most every few seconds.
        /// </summary>
        private static void RetryDetection()
        {
            if (!_tolkLoaded || Time.unscaledTime < _nextDetectTime) return;
            _nextDetectTime = Time.unscaledTime + DetectRetrySeconds;
            try
            {
                DetectScreenReader();
            }
            catch (Exception ex)
            {
                _tolkLoaded = false;
                MelonLogger.Error($"Screen reader detection failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Announces text via the screen reader.
        /// When debug mode is on, also logs via DebugLogger.
        /// </summary>
        /// <param name="text">Text to speak.</param>
        /// <param name="interrupt">If true, stops current speech before speaking.</param>
        public static void Say(string text, bool interrupt = true,
            Priority priority = Priority.Normal)
        {
            text = TextUtil.NormalizeSpeech(text);
            if (string.IsNullOrEmpty(text)) return;

            DebugLogger.LogScreenReader(text);

            // The row that follows a heading must not cut it off. Unscaled time, because
            // the battle menus stop the game clock.
            if (Time.unscaledTime < _headingUntil) interrupt = false;
            _headingUntil = -1f;

            float now = UnityEngine.Time.time;
            bool protectedActive = now < _protectUntil;

            if (priority == Priority.High)
            {
                // Don't cut off an already-protected high-priority message; queue
                // behind it so a sequence of rewards/unlocks all play. Extend the
                // protection window to cover this one too.
                if (protectedActive) interrupt = false;
                _protectUntil = now + ProtectWindowSeconds;
            }
            else if (protectedActive && interrupt)
            {
                // A high-priority message is still playing — queue this routine
                // output after it instead of choking it.
                interrupt = false;
            }

            _lastMessage = text;
            _lastMessageTime = now;

            if (Muted) return;
            if (!_available) RetryDetection();
            if (!_available) return;

            try
            {
                Tolk_Output(text, interrupt);
            }
            catch (Exception ex)
            {
                MelonLogger.Warning($"ScreenReader.Say failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Queued announcement — waits for current speech to finish.
        /// Use for additional info after a main announcement.
        /// </summary>
        /// <param name="text">Text to speak after current speech finishes.</param>
        public static void SayQueued(string text)
        {
            Say(text, false);
        }

        /// <summary>
        /// Speaks a screen heading or tab name whose first row follows at once (same
        /// frame or a few frames later). The next message queues behind it instead of
        /// cutting it off; the one after that interrupts as usual, so quick cursor
        /// moves stay responsive. Headings can be chained (screen, tab, row).
        /// </summary>
        /// <param name="text">Heading to speak.</param>
        public static void SayHeading(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            Say(text);
            _headingUntil = Time.unscaledTime + HeadingWindowSeconds;
        }

        /// <summary>
        /// Returns the last spoken message if it was said within the given time window,
        /// or null if no recent message exists. Used to detect interrupted speech
        /// so the caller can replay it after a higher-priority announcement.
        /// </summary>
        /// <param name="withinSeconds">Maximum age in seconds for the message to be considered recent.</param>
        public static string GetRecentMessage(float withinSeconds)
        {
            if (_lastMessage == null) return null;
            if (Time.time - _lastMessageTime > withinSeconds) return null;
            return _lastMessage;
        }

        /// <summary>
        /// Shuts down Tolk. Call when the game closes.
        /// </summary>
        public static void Shutdown()
        {
            if (!_initialized) return;

            try
            {
                Tolk_Unload();
            }
            catch { }

            _initialized = false;
            _tolkLoaded = false;
            _available = false;
        }

        /// <summary>
        /// Returns true if a screen reader is available.
        /// </summary>
        public static bool IsAvailable => _available;

        #endregion
    }
}

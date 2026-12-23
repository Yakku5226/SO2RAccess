using MelonLoader;

namespace SO2RAccess
{
    /// <summary>
    /// Centralized debug logging with categories.
    /// All output is suppressed unless Main.DebugMode is true (toggle with F12).
    ///
    /// Categories:
    ///   [SR]      What the screen reader announces
    ///   [INPUT]   Key presses and input events
    ///   [STATE]   Screen and menu state changes
    ///   [HANDLER] Handler decisions and actions
    ///   [GAME]    Values read from the game
    /// </summary>
    public static class DebugLogger
    {
        /// <summary>
        /// While true, nothing is written. Set around routine background work
        /// that would otherwise write hundreds of lines per run: each console
        /// line costs about 2 ms of main-thread time, so a 300-line nav list
        /// refresh froze the game (and its sound) for 0.6 s every 10 s
        /// (Field of Wisdom, 2026-09-28). Use <see cref="Mute"/>.
        /// </summary>
        public static bool Muted { get; private set; }

        /// <summary>
        /// True when a message would really be written. Check it before collecting
        /// log-only data: the arguments of a log call are evaluated either way.
        /// </summary>
        public static bool Enabled => Main.DebugMode && !Muted;

        /// <summary>
        /// Mutes the log until the returned scope is disposed:
        /// <c>using (DebugLogger.Mute(condition)) { ... }</c>. Nested scopes restore
        /// the previous state.
        /// </summary>
        public static MuteScope Mute(bool mute = true)
        {
            var scope = new MuteScope(Muted);
            if (mute) Muted = true;
            return scope;
        }

        /// <summary>Restores the previous mute state on dispose.</summary>
        public readonly struct MuteScope : System.IDisposable
        {
            private readonly bool _previous;
            internal MuteScope(bool previous) { _previous = previous; }
            /// <summary>Restores the mute state the scope was created over.</summary>
            public void Dispose() => Muted = _previous;
        }

        /// <summary>
        /// Logs a categorized debug message. Only active when Main.DebugMode is true.
        /// </summary>
        public static void Log(LogCategory category, string message)
        {
            if (!Main.DebugMode || Muted) return;
            MelonLogger.Msg($"{GetPrefix(category)} {message}");
        }

        /// <summary>
        /// Logs a categorized debug message with a source label.
        /// </summary>
        public static void Log(LogCategory category, string source, string message)
        {
            if (!Main.DebugMode || Muted) return;
            MelonLogger.Msg($"{GetPrefix(category)} [{source}] {message}");
        }

        /// <summary>
        /// Logs screen reader output. Called automatically by ScreenReader.Say().
        /// </summary>
        public static void LogScreenReader(string text)
        {
            Log(LogCategory.ScreenReader, text);
        }

        /// <summary>
        /// Logs a key press event.
        /// </summary>
        public static void LogInput(string keyName, string action = null)
        {
            string msg = action != null ? $"{keyName} -> {action}" : keyName;
            Log(LogCategory.Input, msg);
        }

        /// <summary>
        /// Logs a state change such as a screen opening or mode switch.
        /// </summary>
        public static void LogState(string description)
        {
            Log(LogCategory.State, description);
        }

        /// <summary>
        /// Logs a game value that was read, useful for verifying data extraction.
        /// </summary>
        public static void LogGameValue(string name, object value)
        {
            Log(LogCategory.Game, $"{name} = {value}");
        }

        private static string GetPrefix(LogCategory category)
        {
            return category switch
            {
                LogCategory.ScreenReader => "[SR]",
                LogCategory.Input       => "[INPUT]",
                LogCategory.State       => "[STATE]",
                LogCategory.Handler     => "[HANDLER]",
                LogCategory.Game        => "[GAME]",
                _                       => "[DEBUG]"
            };
        }
    }

    /// <summary>
    /// Categories for debug logging.
    /// </summary>
    public enum LogCategory
    {
        /// <summary>What the screen reader announces.</summary>
        ScreenReader,

        /// <summary>Key presses and input events.</summary>
        Input,

        /// <summary>Screen and menu state changes.</summary>
        State,

        /// <summary>Handler decisions and processing.</summary>
        Handler,

        /// <summary>Values read from the game.</summary>
        Game
    }
}

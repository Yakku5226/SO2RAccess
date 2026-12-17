using Il2CppCommon;
using MelonLoader;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace SO2RAccess
{
    /// <summary>
    /// Speaks written descriptions of the picture while a pre-rendered movie plays.
    ///
    /// Each movie file (StreamingAssets\Movie\Movie_01.usm and so on) has numbered
    /// string keys in the language table, "movie_01_line_01" upwards without gaps, each
    /// holding the movie time and the text: "1:02.5 The gate opens." The time is part of
    /// the string so a translation may shift a line to suit its own length. Movies
    /// without keys stay silent.
    ///
    /// The movie's own clock is polled (<c>MovieManager.GetTime()</c>, microseconds,
    /// checked against the frame number on 2026-12-17), so a paused or stuttering movie
    /// keeps its descriptions in step. PlayMovie is deliberately not hooked: its ref
    /// struct parameter crashes the game when patched.
    /// </summary>
    public class MovieDescriptionHandler
    {
        private const double MicrosecondsPerSecond = 1000000.0;

        /// <summary>
        /// A line further behind the clock than this is dropped, not spoken late
        /// (descriptions switched on halfway through a movie).
        /// </summary>
        private const double MaxLateSeconds = 3.0;

        /// <summary>A clock that jumps back this far means the movie was restarted.</summary>
        private const double RestartSeconds = 1.0;

        private struct DescriptionLine
        {
            public double Time;
            public string Text;
        }

        /// <summary>
        /// True while a movie plays whose descriptions are being spoken. The subtitle
        /// reader then leaves the staff credits out; the descriptions cover them.
        /// </summary>
        public static bool IsDescribing { get; private set; }

        private readonly List<DescriptionLine> _lines = new List<DescriptionLine>();
        private bool _wasPlaying = false;
        private int _nextLine = 0;
        private double _lastClock = 0;

        /// <summary>Follows the playing movie. Called every frame from Main.</summary>
        public void Update()
        {
            var movies = MovieManager.Instance;
            if (movies == null || !movies.IsPlaying)
            {
                _wasPlaying = false;
                IsDescribing = false;
                return;
            }

            double clock = movies.GetTime() / MicrosecondsPerSecond;
            if (!_wasPlaying || clock < _lastClock - RestartSeconds)
            {
                _wasPlaying = true;
                string name = movies.movieParameter?.name;
                LoadLines(name);
                // Always logged, once per movie: shows which story event plays which file.
                MelonLogger.Msg($"Movie playing: name='{name}' path='{movies.playingMovieController?.moviePath}', {_lines.Count} description lines.");
            }
            _lastClock = clock;
            IsDescribing = ModSettings.MovieDescriptionsEnabled && _lines.Count > 0;

            while (_nextLine < _lines.Count && _lines[_nextLine].Time <= clock)
                SpeakLine(_lines[_nextLine++], clock);
        }

        private static void SpeakLine(DescriptionLine line, double clock)
        {
            if (!ModSettings.MovieDescriptionsEnabled) return;

            double late = clock - line.Time;
            if (late > MaxLateSeconds)
            {
                DebugLogger.LogState($"Movie description dropped, {late:F1} s late: {line.Text}");
                return;
            }
            // Queued: a subtitle that is being read is never cut off by a description.
            ScreenReader.SayQueued(line.Text);
        }

        private void LoadLines(string movieName)
        {
            _lines.Clear();
            _nextLine = 0;

            string movie = Path.GetFileNameWithoutExtension(movieName ?? "").ToLowerInvariant();
            if (movie.Length == 0)
            {
                DebugLogger.LogState("Movie descriptions: the playing movie has no name.");
                return;
            }

            for (int number = 1; ; number++)
            {
                string key = $"{movie}_line_{number:D2}";
                string value = Loc.Get(key);
                if (value == key) break; // Loc returns the key itself when no text exists.

                if (TryParse(value, out var line) || TryParse(Loc.GetEnglish(key), out line))
                    _lines.Add(line);
                else
                    DebugLogger.LogState($"Movie descriptions: '{key}' has no readable time: {value}");
            }
            _lines.Sort((a, b) => a.Time.CompareTo(b.Time));
        }

        /// <summary>Splits "M:SS.t text" into its movie time and its text.</summary>
        private static bool TryParse(string value, out DescriptionLine line)
        {
            line = default;
            if (string.IsNullOrWhiteSpace(value)) return false;

            string[] parts = value.Split(' ', 2);
            string[] time = parts[0].Split(':');
            if (parts.Length != 2 || time.Length != 2) return false;
            if (!int.TryParse(time[0], NumberStyles.None, CultureInfo.InvariantCulture, out int minutes)) return false;
            if (!double.TryParse(time[1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double seconds)) return false;

            line.Time = minutes * 60 + seconds;
            line.Text = parts[1].Trim();
            return line.Text.Length > 0;
        }
    }
}

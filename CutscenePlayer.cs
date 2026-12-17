#if DEBUG
using Il2CppCommon;
using Il2CppGame;
using MelonLoader;
using UnityEngine;

namespace SO2RAccess
{
    /// <summary>
    /// TEMPORARY developer tool, Debug builds only: plays any of the twelve pre-rendered
    /// movies from the title screen with its voices, music and subtitles, so descriptions
    /// and bug reports can be checked without playing the story up to them. The list lives
    /// in the mod menu (ModMenuHandler.Cutscenes.cs). Limited to the title screen because
    /// the field and its enemies would keep running behind the movie.
    /// </summary>
    public static class CutscenePlayer
    {
        /// <summary>One movie: its file number, length, story event and dialogue.</summary>
        public readonly struct Cutscene
        {
            /// <summary>Number in the file name, 1 to 12.</summary>
            public readonly int Number;
            /// <summary>Length in seconds.</summary>
            public readonly int Seconds;
            /// <summary>Story event that supplies the subtitles; null for movies without a timeline.</summary>
            public readonly string EventName;
            /// <summary>True when characters speak in it.</summary>
            public readonly bool HasDialogue;

            /// <summary>Describes one movie.</summary>
            public Cutscene(int number, int seconds, string eventName, bool hasDialogue)
            {
                Number = number;
                Seconds = seconds;
                EventName = eventName;
                HasDialogue = hasDialogue;
            }
        }

        private const string FirstEvent = "ev_0100000_c";
        private const string CalnusEvent = "ev_4900500";

        /// <summary>
        /// All movies. Events found 2026-12-17 by searching every event's subtitle file for
        /// the movie's lines; movies without dialogue only need some event that exists.
        /// </summary>
        public static readonly Cutscene[] All =
        {
            new Cutscene(1, 142, FirstEvent, false),
            new Cutscene(2, 114, FirstEvent, true),
            new Cutscene(3, 64, FirstEvent, false),
            new Cutscene(4, 59, FirstEvent, false),
            new Cutscene(5, 37, FirstEvent, false),
            new Cutscene(6, 33, FirstEvent, false),
            new Cutscene(7, 67, CalnusEvent, true),
            new Cutscene(8, 69, CalnusEvent, true),
            new Cutscene(9, 36, CalnusEvent, true),
            new Cutscene(10, 102, "ev_6004000", true),
            new Cutscene(11, 376, null, false),
            new Cutscene(12, 97, null, false)
        };

        private const float StartTimeoutSeconds = 15f;

        private static string _pausedMusic;
        private static float _startDeadline;

        /// <summary>True from the start request until the movie has ended.</summary>
        public static bool IsBusy { get; private set; }

        /// <summary>True when the last movie never got going.</summary>
        public static bool FailedToStart { get; private set; }

        private static bool _wasPlaying;

        /// <summary>The title scene when it is the current one, else null.</summary>
        public static TitleScene CurrentTitleScene =>
            GameSceneManager.Instance?.CurrentScene?.TryCast<TitleScene>();

        /// <summary>Starts a movie; false when the game refused.</summary>
        public static bool Start(Cutscene cutscene)
        {
            if (IsBusy) return false;
            MelonLogger.Msg($"[CutscenePlayer] movie {cutscene.Number} requested, event '{cutscene.EventName}'");
            PauseTitleMusic();
            if (!MovieStarter.Play($"Movie_{cutscene.Number:D2}", cutscene.EventName, 1f))
            {
                ResumeTitleMusic();
                return false;
            }
            IsBusy = true;
            FailedToStart = false;
            _wasPlaying = false;
            _startDeadline = Time.unscaledTime + StartTimeoutSeconds;
            return true;
        }

        /// <summary>Ends the running movie early.</summary>
        public static void Stop()
        {
            if (!IsBusy) return;
            MelonLogger.Msg("[CutscenePlayer] stopped by the player");
            MovieStarter.Stop();
        }

        /// <summary>Follows the running movie. Call every frame while <see cref="IsBusy"/>.</summary>
        public static void Tick()
        {
            if (!IsBusy) return;
            HoldTitleIdleTimer();

            if (MovieStarter.IsPlaying())
            {
                _wasPlaying = true;
                return;
            }
            if (!_wasPlaying && Time.unscaledTime < _startDeadline) return;

            FailedToStart = !_wasPlaying;
            if (FailedToStart) MovieStarter.Stop();
            IsBusy = false;
            ResumeTitleMusic();
            MelonLogger.Msg($"[CutscenePlayer] {(FailedToStart ? "never started" : "finished")}");
        }

        /// <summary>
        /// After about four minutes without input the title screen plays the opening again,
        /// which stops a running movie and jams the player (seen 2026-12-17).
        /// </summary>
        public static void HoldTitleIdleTimer()
        {
            var title = CurrentTitleScene;
            if (title != null) title.noOperationTimer = 0f;
        }

        private static void PauseTitleMusic()
        {
            var sound = SoundManager.Instance;
            _pausedMusic = sound?.CurrentBgmName;
            if (!string.IsNullOrEmpty(_pausedMusic)) sound.PauseBgm(_pausedMusic, true);
        }

        private static void ResumeTitleMusic()
        {
            if (!string.IsNullOrEmpty(_pausedMusic)) SoundManager.Instance?.PauseBgm(_pausedMusic, false);
            _pausedMusic = null;
        }
    }
}
#endif

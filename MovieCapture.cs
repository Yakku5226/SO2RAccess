#if DEBUG
using Il2CppCommon;
using Il2CppGame;
using MelonLoader;
using MelonLoader.Utils;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace SO2RAccess
{
    /// <summary>
    /// Developer tool, compiled into Debug builds only: lets the game play its
    /// pre-rendered movies and saves small pictures of them, named after the movie's
    /// own frame number, so audio descriptions can be written against the movie clock.
    ///
    /// Armed only by a request file, <c>UserData\SO2RAccess\movie_capture.txt</c>, with
    /// one movie name per line (for example "Movie_01"). The file is deleted when read,
    /// so it works for one game start. Once the title screen is up every requested movie
    /// is played in turn, with the game's volume at zero, and the game then closes.
    /// Output: <c>UserData\SO2RAccess\movie_capture\&lt;movie&gt;\</c>, pictures plus
    /// <c>index.csv</c> with every clock that was readable at each picture.
    /// </summary>
    public static partial class MovieCapture
    {
        private const string RequestFileName = "movie_capture.txt";
        private const string OutputFolderName = "movie_capture";
        private const float SecondsBetweenPictures = 0.25f;
        private const int PictureWidth = 960;
        private const int PictureHeight = 540;
        private const int JpgQuality = 85;

        /// <summary>Settling time on the title screen before the first movie starts.</summary>
        private const float TitleSettleSeconds = 3f;

        /// <summary>How long a started movie may take to show its first frame.</summary>
        private const float StartTimeoutSeconds = 20f;

        private static readonly Queue<string> _requests = new Queue<string>();
        private static bool _requestChecked = false;
        private static bool _started = false;

        /// <summary>
        /// True from the first frame of an armed run until the game closes. Player input
        /// and speech are off then, so the PC can be used for other things meanwhile.
        /// </summary>
        public static bool IsUnattended { get; private set; }

        private static string DataFolder =>
            Path.Combine(MelonEnvironment.UserDataDirectory, "SO2RAccess");

        /// <summary>
        /// Runs from the very first frame, before any game class may be touched: reads the
        /// request file once, then keeps input and focus away from the game while armed.
        /// </summary>
        public static void EarlyUpdate()
        {
            if (!_requestChecked)
            {
                _requestChecked = true;
                ReadRequests();
                IsUnattended = _requests.Count > 0;
                ScreenReader.Muted = IsUnattended;
            }
            if (!IsUnattended) return;

            Application.runInBackground = true;
            DisableInputDevices();
            GiveFocusBack();
        }

        /// <summary>Starts the armed run once the game is up, and keeps its sound off.</summary>
        public static void Update()
        {
            if (!IsUnattended) return;
            if (!_started)
            {
                _started = true;
                MelonCoroutines.Start(RunAll());
            }
            // Re-applied every frame: the game sets its volume again while loading.
            Mute();
            HoldTitleIdleTimer();
        }

        /// <summary>
        /// After about four minutes without input the title screen plays the opening again,
        /// which stops a running movie and jams the player (seen 2026-12-17).
        /// </summary>
        private static void HoldTitleIdleTimer()
        {
            var title = GameSceneManager.Instance?.CurrentScene?.TryCast<TitleScene>();
            if (title != null) title.noOperationTimer = 0f;
        }

        private static void ReadRequests()
        {
            string path = Path.Combine(DataFolder, RequestFileName);
            if (!File.Exists(path)) return;

            foreach (string line in File.ReadAllLines(path))
            {
                string name = line.Trim();
                if (name.Length > 0) _requests.Enqueue(name);
            }
            File.Delete(path);
            Log($"armed for {_requests.Count} movie(s): {string.Join(", ", _requests)}");
        }

        private static void Mute()
        {
            var sound = SoundManager.Instance;
            if (sound != null && sound.MasterVolume > 0f) sound.MasterVolume = 0f;
        }

        private static IEnumerator RunAll()
        {
            Main.DebugMode = true; // So the log also shows what the mod spoke, and when.

            // The game may play a movie by itself before the title screen; record it too.
            float titleSince = -1f;
            while (titleSince < 0f || Time.unscaledTime - titleSince < TitleSettleSeconds)
            {
                if (IsPlaying())
                {
                    Log($"the game started '{PlayingName()}' by itself");
                    if (_requests.Contains(PlayingName())) yield return Record(PlayingName());
                    else yield return SkipPlaying();
                    titleSince = -1f;
                }
                if (!IsTitleUp()) titleSince = -1f;
                else if (titleSince < 0f) titleSince = Time.unscaledTime;
                yield return null;
            }

            LogTimelines();

            while (_requests.Count > 0)
            {
                // "Movie_02", or "Movie_02 ev_name" to play it with voices and subtitles.
                string[] request = _requests.Dequeue().Split(' ');
                string name = request[0];
                if (name == EventProbeRequest) { yield return LogEvents(request); continue; }
                if (name == PortraitRequest) { yield return ExportPortraits(request); continue; }
                if (!MovieStarter.Play(name, request.Length > 1 ? request[1] : null, 0f)) continue;

                float deadline = Time.unscaledTime + StartTimeoutSeconds;
                string lastState = null;
                while (!IsPlaying() && Time.unscaledTime < deadline)
                {
                    string state = DescribeState();
                    if (state != lastState) Log($"waiting for '{name}': {state}");
                    lastState = state;
                    yield return null;
                }

                if (IsPlaying()) yield return Record(name);
                else Log($"'{name}' never started playing within {StartTimeoutSeconds} s");
            }

            Log("run finished, closing the game");
            Application.Quit();
        }

        private static IEnumerator SkipPlaying()
        {
            MovieStarter.Stop();
            float deadline = Time.unscaledTime + StartTimeoutSeconds;
            while (IsPlaying() && Time.unscaledTime < deadline) yield return null;
            Log(IsPlaying() ? "could not skip it" : "skipped, it was not requested");
        }

        private static bool IsTitleUp()
        {
            return UnityEngine.Object.FindObjectOfType<UITitlePressAnyButtonSelector>() != null
                || UnityEngine.Object.FindObjectOfType<UITitleMenuSelector>() != null;
        }

        private static bool IsPlaying() => MovieStarter.IsPlaying();

        private static string DescribeState()
        {
            var movies = MovieManager.Instance;
            var gameMovies = GameMovieManager.Instance;
            return $"MovieManager={movies?.playState} file='{movies?.movieParameter?.name}' " +
                   $"GameMovieManager={gameMovies?.State} file='{gameMovies?.movieParameter?.name}'";
        }

        private static string PlayingName()
        {
            string name = MovieManager.Instance?.movieParameter?.name;
            return string.IsNullOrEmpty(name) ? "unnamed" : Path.GetFileNameWithoutExtension(name);
        }

        private static IEnumerator Record(string name)
        {
            string folder = Path.Combine(DataFolder, OutputFolderName, name);
            Directory.CreateDirectory(folder);
            var index = new List<string> { "frame,frameTime,frameUnit,managerTime,duration,unscaled,skipped" };
            var target = new RenderTexture(PictureWidth, PictureHeight, 0);
            var small = new Texture2D(PictureWidth, PictureHeight, TextureFormat.RGB24, false);
            var endOfFrame = new WaitForEndOfFrame();

            Log($"recording '{name}', screen {Screen.width}x{Screen.height}");
            float nextPicture = 0f;
            int lastFrame = -1;
            while (IsPlaying())
            {
                yield return endOfFrame;
                if (Time.unscaledTime < nextPicture || !IsPlaying()) continue;

                var movies = MovieManager.Instance;
                var info = movies.playingMovieController?.player?._frameInfo;
                if (info == null || info.frameNo == lastFrame) continue;

                nextPicture = Time.unscaledTime + SecondsBetweenPictures;
                lastFrame = info.frameNo;
                index.Add(string.Format(CultureInfo.InvariantCulture, "{0},{1},{2},{3},{4},{5:F3},{6}",
                    info.frameNo, info.time, info.tunit, movies.GetTime(),
                    movies.GetPlayingMovieDuration(), Time.unscaledTime, info.cntSkippedFrames));
                SavePicture(Path.Combine(folder, $"{info.frameNo:D6}.jpg"),
                    movies.playingMovieController.material, target, small);
            }

            File.WriteAllLines(Path.Combine(folder, "index.csv"), index);
            UnityEngine.Object.Destroy(target);
            UnityEngine.Object.Destroy(small);
            Log($"'{name}' done: {index.Count - 1} pictures, last frame {lastFrame}");
        }

        /// <summary>
        /// Draws the movie player's own material into a small picture. The screen itself
        /// is no use: the title screen is drawn on top of a movie started from here.
        /// </summary>
        private static void SavePicture(string path, Material movie, RenderTexture target, Texture2D small)
        {
            var previous = RenderTexture.active;
            Graphics.Blit(null, target, movie);
            RenderTexture.active = target;
            small.ReadPixels(new Rect(0, 0, PictureWidth, PictureHeight), 0, 0);
            small.Apply();
            RenderTexture.active = previous;
            File.WriteAllBytes(path, ImageConversion.EncodeToJPG(small, JpgQuality));
        }

        private static void Log(string message)
        {
            MelonLogger.Msg($"[MovieCapture] {message}");
        }
    }
}
#endif

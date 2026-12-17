#if DEBUG
using Il2CppCommon;
using Il2CppGame;
using Il2CppInterop.Runtime;
using MelonLoader;
using System;

namespace SO2RAccess
{
    /// <summary>
    /// Developer builds only: starts one of the game's pre-rendered movies on demand,
    /// shared by the cutscene player (mod menu) and the picture capture.
    ///
    /// The calls go through the IL2CPP runtime directly. The generated wrappers hand a
    /// "ref struct" parameter over as the boxed object instead of the struct inside it,
    /// so the game would read the wrong memory.
    /// </summary>
    public static class MovieStarter
    {
        /// <summary>
        /// Starts a movie and returns whether the game accepted the call. The movie needs
        /// a moment before <see cref="IsPlaying"/> turns true.
        /// </summary>
        /// <param name="name">File name without folder or extension, e.g. "Movie_02".</param>
        /// <param name="eventName">
        /// Story event the movie belongs to, which supplies voices, music and subtitles;
        /// null plays the bare picture.
        /// </param>
        /// <param name="volume">Volume of the movie file's own sound, 0 to 1.</param>
        public static unsafe bool Play(string name, string eventName, float volume)
        {
            var movies = GameMovieManager.Instance;
            if (movies == null) return Fail(name, "no GameMovieManager");

            string methodName = eventName == null ? "PlayMovie" : "PlayMovieWithTimeline";
            IntPtr method = IL2CPP.il2cpp_class_get_method_from_name(
                Il2CppClassPointerStore<GameMovieManager>.NativeClassPtr, methodName, eventName == null ? 1 : 2);
            if (method == IntPtr.Zero) return Fail(name, $"{methodName} not found");

            // The player wants the path below StreamingAssets; a bare name never gets ready.
            var parameter = new MovieParameter($"Movie/{name}.usm", false);
            parameter.volume = volume;
            IntPtr* args = stackalloc IntPtr[2];
            args[0] = IL2CPP.il2cpp_object_unbox(parameter.Pointer);
            args[1] = eventName == null ? IntPtr.Zero : IL2CPP.ManagedStringToIl2Cpp(eventName);
            IntPtr exception = IntPtr.Zero;
            IL2CPP.il2cpp_runtime_invoke(method, movies.Pointer, (void**)args, ref exception);
            GC.KeepAlive(parameter);

            if (exception != IntPtr.Zero) return Fail(name, $"{methodName} threw inside the game");
            MelonLogger.Msg($"[MovieStarter] {methodName}('{name}', event='{eventName}') called");
            return true;
        }

        /// <summary>True while a movie picture is running.</summary>
        public static bool IsPlaying()
        {
            var movies = MovieManager.Instance;
            return movies != null && movies.IsPlaying;
        }

        /// <summary>Stops the running movie the way the game's own skip does.</summary>
        public static void Stop()
        {
            GameMovieManager.Instance?.Stop();
        }

        private static bool Fail(string name, string reason)
        {
            MelonLogger.Warning($"[MovieStarter] cannot play '{name}': {reason}");
            return false;
        }
    }
}
#endif

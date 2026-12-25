#if DEBUG
using Il2CppCommon;
using Il2CppGame;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using System;

namespace SO2RAccess
{
    /// <summary>
    /// The log of every movie's subtitle timetable.
    /// </summary>
    public static partial class MovieCapture
    {
        /// <summary>
        /// Logs which subtitle and voice clips each movie timeline holds, with their times,
        /// so descriptions can be fitted between the spoken lines.
        /// </summary>
        private static void LogTimelines()
        {
            try
            {
                var list = GameMovieManager.Instance?.timelineReference?.referenceInfoList;
                if (list == null) { Log("no movie timelines found"); return; }
                for (int i = 0; i < list.Count; i++)
                {
                    var info = list[i];
                    var timeline = info?.asset;
                    Log($"TIMELINE '{info?.name}' duration={timeline?.duration:F3}");
                    if (timeline == null) continue;
                    var tracks = timeline.flattenedTracks;
                    for (int t = 0; t < tracks.Length; t++) LogTrack(tracks[t]);
                }
            }
            catch (Exception ex)
            {
                Log($"reading the timelines failed: {ex}");
            }
        }

        private const string EventProbeRequest = "?events";

        /// <summary>First subtitle of each movie with dialogue that still lacks its event.</summary>
        private static readonly string[] _wantedMessages = { "sc00231_026_01", "sc00231_044_01", "sc00231_061", "sc00282_056" };

        /// <summary>
        /// Loads the subtitle file of every story event and logs the ones that hold the
        /// movies' lines, to find which event each movie belongs to. Event names after
        /// the request word replace the full list.
        /// </summary>
        private static System.Collections.IEnumerator LogEvents(string[] request)
        {
            var resources = ResourceManager.Instance;
            var names = new System.Collections.Generic.SortedSet<string>();
            for (int i = 1; i < request.Length; i++) names.Add(request[i]);
            var list = ParameterManager.Instance.eventResourcesParameter.param;
            for (int i = 0; request.Length == 1 && i < list.Count; i++)
                if (list[i].EventName.StartsWith("ev_")) names.Add(list[i].EventName);

            int loaded = 0;
            foreach (string name in names)
            {
                string path = ResourcePath.GetScenarioMessagePath(name, "en");
                resources.LoadResourceRequest(path, ResourceManager.LoadCategory.Event);
                float deadline = UnityEngine.Time.unscaledTime + 3f;
                while (!resources.IsResourceLoaded(path) && UnityEngine.Time.unscaledTime < deadline) yield return null;
                if (!resources.IsResourceLoaded(path)) { Log($"EVENT '{name}': '{path}' did not load"); continue; }

                loaded++;
                Action<ScriptableScenarioMessage> read = asset => LogWantedMessages(name, asset);
                resources.GetResource<ScriptableScenarioMessage>(path, read);
            }
            Log($"EVENTS searched: {loaded} of {names.Count}");
        }

        private static void LogWantedMessages(string eventName, ScriptableScenarioMessage asset)
        {
            var messages = asset?.param;
            if (messages == null) { Log($"EVENT '{eventName}': empty"); return; }
            if (messages.Count > 0) Log($"EVENT '{eventName}': {messages.Count} messages from {messages[0].MessageID}");
            for (int i = 0; i < messages.Count; i++)
            {
                string id = messages[i].MessageID;
                if (Array.IndexOf(_wantedMessages, id) >= 0) Log($"FOUND '{id}' in '{eventName}'");
            }
        }

        private static void LogTrack(UnityEngine.Timeline.TrackAsset track)
        {
            Il2CppReferenceArray<UnityEngine.Timeline.TimelineClip> clips = track.clips;
            Log($"  TRACK '{track.name}' clips={clips.Length}");
            for (int c = 0; c < clips.Length; c++)
            {
                var clip = clips[c];
                var caption = clip.asset?.TryCast<MovieCaptionClip>();
                Log($"    CLIP {clip.start:F3} - {clip.end:F3} '{clip.displayName}' caption='{caption?.behaviourSetting?.messageID}'");
            }
        }
    }
}
#endif

#if DEBUG
using Il2CppGame;
using MelonLoader;
using MelonLoader.Utils;
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SO2RAccess
{
    /// <summary>
    /// Developer builds only: plays a fixed tour through the game without a player, so the
    /// log (what the mod spoke) can be compared before and after a code change.
    ///
    /// Armed by a request file, <c>UserData\SO2RAccess\test_robot.txt</c>, which is deleted
    /// when read and holds one step per line; see <see cref="RunStep"/> for the steps and
    /// tests\tours for the tours. Started by tools\robot\Run-Robot.ps1, never by hand:
    /// the script locks the save files and watches for crashes. Every log line of the robot
    /// starts with [ROBOT]; the last one is "RESULT passed" or "RESULT failed ...".
    /// </summary>
    public static partial class TestRobot
    {
        private const string RequestFileName = "test_robot.txt";

        private static readonly List<string> _script = new List<string>();
        private static bool _requestChecked;
        private static bool _started;
        private static NavigationHandler _navigation;

        private const float BeatSeconds = 5f;
        private static float _nextBeat;

        /// <summary>Set by a step that cannot go on; ends the run.</summary>
        private static string _failure;

        private static string _lastSpoken = "";
        private static float _lastSpokenTime;
        private static readonly List<string> _spokenInStep = new List<string>();

        /// <summary>Runs from the very first frame: reads the request file once.</summary>
        public static void EarlyUpdate()
        {
            if (_requestChecked) return;
            _requestChecked = true;

            string path = Path.Combine(MelonEnvironment.UserDataDirectory, "SO2RAccess", RequestFileName);
            if (!File.Exists(path)) return;
            foreach (string raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                if (line.Length > 0 && !line.StartsWith("#")) _script.Add(line);
            }
            File.Delete(path);
            if (_script.Count == 0) return;

            Main.DebugMode = true; // the debug log is the test result
            UnattendedMode.Begin();
            Log($"armed with {_script.Count} steps");
        }

        /// <summary>Starts the armed tour once the game is up. Call every frame.</summary>
        public static void Update(NavigationHandler navigation, HarmonyLib.Harmony harmony)
        {
            if (_script.Count == 0) return;
            if (Time.unscaledTime >= _nextBeat)
            {
                // The runner script takes a log that stops growing for a frozen game.
                _nextBeat = Time.unscaledTime + BeatSeconds;
                Log("beat");
            }
            if (_started) return;
            _started = true;
            _navigation = navigation;
            if (!BlockSaving(harmony))
            {
                Log("RESULT failed: saving is not blocked");
                Application.Quit();
                return;
            }
            MelonCoroutines.Start(RunAll());
        }

        /// <summary>Told by <see cref="ScreenReader"/> about every message.</summary>
        public static void NoteSpoken(string text)
        {
            if (!_started) return;
            _lastSpoken = text;
            _lastSpokenTime = Time.unscaledTime;
            _spokenInStep.Add(text);
        }

        private static IEnumerator RunAll()
        {
            for (int i = 0; i < _script.Count && _failure == null; i++)
            {
                Log($"STEP {i + 1}: {_script[i]}");
                _spokenInStep.Clear();
                IEnumerator step = RunStep(_script[i]);
                while (true)
                {
                    object current;
                    try
                    {
                        if (!step.MoveNext()) break;
                        current = step.Current;
                    }
                    catch (Exception ex)
                    {
                        _failure = $"exception: {ex}";
                        break;
                    }
                    // Nested step parts run to their end before this step goes on.
                    if (current is IEnumerator part) yield return RunPart(part);
                    else yield return current;
                    if (_failure != null) break;
                }
                if (_failure != null) Log($"RESULT failed at step {i + 1} ({_script[i]}): {_failure}");
            }

            UnattendedMode.Press(GameInputManager.InputAction.Invalid);
            if (_failure == null) Log("RESULT passed");
            yield return new WaitForSecondsRealtime(0.5f);
            Application.Quit();
        }

        private static IEnumerator RunPart(IEnumerator part)
        {
            while (_failure == null)
            {
                object current;
                try
                {
                    if (!part.MoveNext()) yield break;
                    current = part.Current;
                }
                catch (Exception ex)
                {
                    _failure = $"exception: {ex}";
                    yield break;
                }
                if (current is IEnumerator inner) yield return RunPart(inner);
                else yield return current;
            }
        }

        private static void Log(string message) => MelonLogger.Msg($"[ROBOT] {message}");
    }
}
#endif

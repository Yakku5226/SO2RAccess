#if DEBUG
using Il2CppCommon;
using Il2CppGame;
using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SO2RAccess
{
    /// <summary>
    /// Developer builds only: lets the game run while nobody plays, for
    /// <see cref="MovieCapture"/> and <see cref="TestRobot"/>. Real input devices are off
    /// inside this game, the keyboard focus goes back to the user's window, the game is
    /// silent and the mod writes no player data. The only input left is what
    /// <see cref="Press"/> pretends.
    /// </summary>
    public static class UnattendedMode
    {
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr window);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr window, uint command);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll")]
        private static extern int GetWindowTextLength(IntPtr window);

        private const uint NextWindowBelow = 2; // GW_HWNDNEXT

        private static IntPtr _userWindow = IntPtr.Zero;
        private static int _focusReturns = 0;

        /// <summary>True from the first frame of an unattended run until the game closes.</summary>
        public static bool IsActive { get; private set; }

        /// <summary>The game button held down in this frame, or Invalid.</summary>
        public static GameInputManager.InputAction Pressed { get; private set; }

        /// <summary>Starts unattended mode for the rest of this game session.</summary>
        public static void Begin()
        {
            IsActive = true;
            ScreenReader.Muted = true;
        }

        /// <summary>Pretends a game button; Invalid releases it.</summary>
        public static void Press(GameInputManager.InputAction action) => Pressed = action;

        /// <summary>Safe from the very first frame: touches no game class. Call every frame.</summary>
        public static void EarlyUpdate()
        {
            if (!IsActive) return;
            Application.runInBackground = true;
            DisableInputDevices();
            GiveFocusBack();
        }

        /// <summary>Call every frame once the game is up.</summary>
        public static void Update()
        {
            if (!IsActive) return;
            // Re-applied every frame: the game sets its volume again while loading.
            var sound = SoundManager.Instance;
            if (sound != null && sound.MasterVolume > 0f) sound.MasterVolume = 0f;
            HoldTitleIdleTimer();
        }

        /// <summary>True while the title screen shows its first prompt or its menu.</summary>
        public static bool IsTitleUp()
        {
            return UnityEngine.Object.FindObjectOfType<UITitlePressAnyButtonSelector>() != null
                || UnityEngine.Object.FindObjectOfType<UITitleMenuSelector>() != null;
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

        /// <summary>
        /// Switches off every input device inside this game only. Repeated each frame, so a
        /// controller that is connected or wakes up later is switched off as well.
        /// </summary>
        private static void DisableInputDevices()
        {
            var devices = InputSystem.devices;
            for (int i = 0; i < devices.Count; i++)
            {
                var device = devices[i];
                if (device == null || !device.enabled) continue;
                InputSystem.s_Manager.EnableOrDisableDevice(device, false, UnityEngine.InputSystem.InputManager.DeviceDisableScope.Everywhere);
                Log($"input device off: {device.name}, enabled now: {device.enabled}");
            }
        }

        /// <summary>
        /// Remembers the window the user works in and returns the focus to it whenever the
        /// game window gets it. Windows allows this because the game owns the focus then.
        /// </summary>
        private static void GiveFocusBack()
        {
            IntPtr front = GetForegroundWindow();
            if (front == IntPtr.Zero) return;
            if (!IsOwnWindow(front))
            {
                _userWindow = front;
                return;
            }

            IntPtr target = _userWindow != IntPtr.Zero ? _userWindow : FindWindowBelow(front);
            if (target == IntPtr.Zero) return;
            bool done = SetForegroundWindow(target);
            if (_focusReturns++ < 5) Log($"focus given back: {done}");
        }

        private static bool IsOwnWindow(IntPtr window)
        {
            GetWindowThreadProcessId(window, out uint processId);
            return processId == (uint)Environment.ProcessId;
        }

        /// <summary>The next real window behind the game: the one used before the start.</summary>
        private static IntPtr FindWindowBelow(IntPtr window)
        {
            while ((window = GetWindow(window, NextWindowBelow)) != IntPtr.Zero)
            {
                if (IsWindowVisible(window) && GetWindowTextLength(window) > 0 && !IsOwnWindow(window))
                    return window;
            }
            return IntPtr.Zero;
        }

        private static void Log(string message) => MelonLoader.MelonLogger.Msg($"[Unattended] {message}");
    }
}
#endif

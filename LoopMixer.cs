using System;
using System.Collections.Generic;
using MelonLoader;

namespace SO2RAccess
{
    /// <summary>
    /// Plays any number of looping cues at once with live per-voice volume, stereo
    /// pan and muffle: the four wall tones, the object beacons, the enemy-proximity
    /// loop and the menu previews all share it.
    ///
    /// Cues come from <see cref="SoundBank"/>; each active <see cref="MixerVoice"/> is
    /// summed in float and clipped to 16-bit stereo in 25 ms blocks. A
    /// <see cref="WaveOutDevice"/> fetches the blocks on its own thread. It opens when
    /// the first voice starts and closes after <see cref="IdleCloseSeconds"/> with
    /// nothing playing.
    ///
    /// Rule: the game thread never calls Windows sound functions and never waits for a
    /// thread that does. <see cref="_lock"/> therefore only guards the voice list and
    /// the mixing, which is pure arithmetic. A device that is lost (unplugged headset)
    /// is replaced by <see cref="Update"/>, and the voices carry on.
    /// </summary>
    public static class LoopMixer
    {
        #region Tuning

        private const int BufferMs = 25;
        private const int FramesPerBuffer = SoundBank.SampleRate * BufferMs / 1000;

        /// <summary>Seconds with no active voice before the device is closed.</summary>
        private const float IdleCloseSeconds = 10f;

        /// <summary>
        /// Milliseconds before a lost device is replaced. Doubles with every failure in
        /// a row up to <see cref="MaxRetryMs"/>, because a blocked thread cannot be ended.
        /// </summary>
        private const long FirstRetryMs = 1000;
        private const long MaxRetryMs = 30000;

        #endregion

        #region Fields

        private static readonly object _lock = new object();
        private static readonly List<MixerVoice> _voices = new List<MixerVoice>();
        private static readonly float[] _mixL = new float[FramesPerBuffer];
        private static readonly float[] _mixR = new float[FramesPerBuffer];
        private static readonly Random _random = new Random();

        /// <summary>Number of the device that may take sound; written by the game thread.</summary>
        private static volatile int _deviceNumber;

        // Game thread only.
        private static WaveOutDevice _device;
        private static bool _openLogged;
        private static float _idleSeconds;
        private static float _silentSeconds;
        private static long _nextOpenMs;
        private static long _retryMs = FirstRetryMs;

        #endregion

        #region Public API

        /// <summary>True when the cue's WAV is available to play.</summary>
        public static bool IsCueAvailable(string cue) => SoundBank.IsAvailable(cue);

        /// <summary>
        /// Starts a looping voice and returns its handle, or null when the cue is
        /// missing. Keep calling <see cref="MixerVoice.Set"/> on the handle to steer it;
        /// call <see cref="MixerVoice.Stop"/> to fade it out. Without a working sound
        /// device the voice runs silently and is heard once there is one.
        /// </summary>
        /// <param name="cue">Cue file name, e.g. "Wall_front.wav".</param>
        /// <param name="gain">Initial volume 0..1.</param>
        /// <param name="pan">Initial pan -1..+1.</param>
        /// <param name="phase01">
        /// Where in the loop to start, 0..1. Negative = random, so several beacons of
        /// the same cue do not hit in unison.
        /// </param>
        /// <param name="autoStopSeconds">Greater than zero = preview: stops by itself after this long.</param>
        public static MixerVoice Play(string cue, float gain, float pan, float phase01 = -1f,
            float autoStopSeconds = 0f)
        {
            short[] samples = SoundBank.Get(cue);
            if (samples == null || samples.Length == 0) return null;

            float phase = phase01 < 0f ? (float)_random.NextDouble() : Math.Clamp(phase01, 0f, 0.999f);
            int startPos = (int)(phase * samples.Length);
            var voice = new MixerVoice(cue, samples, startPos, gain, pan, autoStopSeconds);

            int active;
            lock (_lock)
            {
                _voices.Add(voice);
                active = _voices.Count;
            }
            _idleSeconds = 0f;
            OpenDeviceIfDue();

            DebugLogger.LogState($"LoopMixer: voice started ({cue}), {active} active.");
            return voice;
        }

        /// <summary>
        /// Per-frame housekeeping on the game thread: opens, replaces and closes the
        /// device. Cheap when idle.
        /// </summary>
        public static void Update(float deltaTime)
        {
            int count;
            lock (_lock) { count = _voices.Count; }

            if (_device != null) CheckDevice();

            if (count == 0)
            {
                _idleSeconds += deltaTime;
                if (_device != null && _idleSeconds >= IdleCloseSeconds)
                {
                    ReleaseDevice();
                    DebugLogger.LogState("LoopMixer: device closed.");
                }
                return;
            }

            _idleSeconds = 0f;
            if (_device == null) OpenDeviceIfDue();
            if (_device == null || !_device.IsPlaying) RunSilently(deltaTime);
        }

        /// <summary>Stops every voice immediately (no fade) and closes the device.</summary>
        public static void StopAll()
        {
            lock (_lock)
            {
                foreach (var v in _voices) v.Stop();
                _voices.Clear();
            }
            ReleaseDevice();
        }

        /// <summary>Releases the device and cached cues. Call at mod shutdown.</summary>
        public static void Shutdown()
        {
            StopAll();
            SoundBank.Clear();
            MelonLogger.Msg("LoopMixer: shutdown.");
        }

        #endregion

        #region Device

        private static void OpenDeviceIfDue()
        {
            if (_device != null || Environment.TickCount64 < _nextOpenMs) return;

            int number = ++_deviceNumber;
            _device = new WaveOutDevice(SoundBank.SampleRate, FramesPerBuffer, block => FillBlock(number, block));
            _openLogged = false;
            _silentSeconds = 0f;
        }

        /// <summary>Notes a device that works and gives up one that failed or hangs.</summary>
        private static void CheckDevice()
        {
            if (_device.HasFailed || _device.IsStuck)
            {
                string reason = _device.Failure ?? "Windows does not answer";
                MelonLogger.Warning($"LoopMixer: sound device lost ({reason}), next attempt in {_retryMs} ms.");
                ReleaseDevice();
                _nextOpenMs = Environment.TickCount64 + _retryMs;
                _retryMs = Math.Min(_retryMs * 2, MaxRetryMs);
            }
            else if (_device.IsPlaying && !_openLogged)
            {
                _openLogged = true;
                _retryMs = FirstRetryMs;
                DebugLogger.LogState("LoopMixer: device opened.");
            }
        }

        /// <summary>Lets go of the device; its own thread closes it, however long that takes.</summary>
        private static void ReleaseDevice()
        {
            _device?.Stop();
            _device = null;
            _deviceNumber++; // whatever its thread still asks for is silence
            _idleSeconds = 0f;
        }

        #endregion

        #region Mixing

        /// <summary>
        /// Writes the next block for device <paramref name="number"/>, on that device's
        /// thread. A device that has been replaced gets silence, so two threads never
        /// advance the same voices.
        /// </summary>
        private static void FillBlock(int number, short[] block)
        {
            if (number != _deviceNumber)
            {
                Array.Clear(block, 0, block.Length);
                return;
            }
            lock (_lock)
            {
                MixVoices();
                for (int i = 0; i < FramesPerBuffer; i++)
                {
                    block[i * 2] = ToPcm16(_mixL[i]);
                    block[i * 2 + 1] = ToPcm16(_mixR[i]);
                }
            }
        }

        /// <summary>Sums every active voice and drops finished ones. Caller holds _lock.</summary>
        private static void MixVoices()
        {
            Array.Clear(_mixL, 0, FramesPerBuffer);
            Array.Clear(_mixR, 0, FramesPerBuffer);

            for (int v = _voices.Count - 1; v >= 0; v--)
            {
                if (!_voices[v].Mix(_mixL, _mixR, FramesPerBuffer))
                    _voices.RemoveAt(v);
            }
        }

        /// <summary>
        /// Moves the voices on without a device, so stopped and timed ones still end
        /// instead of piling up until sound returns.
        /// </summary>
        private static void RunSilently(float deltaTime)
        {
            _silentSeconds = Math.Min(_silentSeconds + deltaTime, 0.25f);
            lock (_lock)
            {
                for (; _silentSeconds >= BufferMs / 1000f; _silentSeconds -= BufferMs / 1000f)
                    MixVoices();
            }
        }

        private static short ToPcm16(float sample)
        {
            if (sample >= 1f) return short.MaxValue;
            if (sample <= -1f) return short.MinValue;
            return (short)(sample * 32767f);
        }

        #endregion
    }
}

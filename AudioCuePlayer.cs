using System;
using System.Runtime.InteropServices;
using MelonLoader;

namespace SO2RAccess
{
    /// <summary>
    /// Plays short audio cues for time-critical gameplay feedback.
    /// Uses Windows native audio (winmm.dll) to bypass Unity IL2CPP GC issues.
    /// Cue audio comes from <see cref="EmbeddedSounds"/>: WAVs compiled into this DLL,
    /// or the user's own copies of the same names in UserData\SO2RAccess\Sounds.
    /// </summary>
    public static partial class AudioCuePlayer
    {
        // Takes a pointer: the cue sits in unmanaged memory, which the GC cannot move
        // during async playback.
        [DllImport("winmm.dll", SetLastError = true, EntryPoint = "PlaySound")]
        private static extern bool PlaySoundPtr(IntPtr pszSound, IntPtr hmod, uint fdwSound);

        private const uint SND_MEMORY = 0x0004;
        private const uint SND_ASYNC = 0x0001;
        private const uint SND_NODEFAULT = 0x0002;

        private static bool _initialized;

        /// <summary>
        /// Marks the player as initialized. Call once at mod startup.
        /// </summary>
        public static void Initialize()
        {
            if (_initialized) return;
            _initialized = true;
            MelonLogger.Msg("AudioCuePlayer: initialized.");
        }

        /// <summary>Ends the cue thread. The audio data goes with the process.</summary>
        public static void Shutdown()
        {
            CueThread.Stop();
            _initialized = false;
        }

        #region Dodge

        private static readonly MemoryCue _dodgeCue = new MemoryCue("dodge");

        /// <summary>Loads the dodge cue.</summary>
        public static void LoadDodgeSound(string fileName) => _dodgeCue.Load(fileName);

        /// <summary>Whether the dodge cue loaded successfully.</summary>
        public static bool IsDodgeSoundLoaded => _dodgeCue.IsLoaded;

        /// <summary>Dodge warning: incoming attack, press X to dodge. Plays at the volume from the mod settings.</summary>
        public static void PlayDodgeWarningCue() => _dodgeCue.Play(ModSettings.DodgeSoundVolume);

        #endregion

        #region Jump

        private static readonly MemoryCue _jumpCue = new MemoryCue("jump");

        /// <summary>Loads the jump cue.</summary>
        public static void LoadJumpSound(string fileName) => _jumpCue.Load(fileName);

        /// <summary>Whether the jump cue loaded successfully.</summary>
        public static bool IsJumpSoundLoaded => _jumpCue.IsLoaded;

        /// <summary>Jump prompt: "press X to jump down" appeared at a one-way ledge. Plays at the volume from the mod settings.</summary>
        public static void PlayJumpCue() => _jumpCue.Play(ModSettings.JumpPromptSoundVolume);

        #endregion

        #region FishPrompt

        private static readonly MemoryCue _fishPromptCue = new MemoryCue("fishing-prompt");

        /// <summary>Loads the fishing-prompt cue.</summary>
        public static void LoadFishPromptSound(string fileName) => _fishPromptCue.Load(fileName);

        /// <summary>Whether the fishing-prompt cue loaded successfully.</summary>
        public static bool IsFishPromptSoundLoaded => _fishPromptCue.IsLoaded;

        /// <summary>Fishing prompt: the "you can fish" bubble appeared. Plays at the volume from the mod settings.</summary>
        public static void PlayFishPromptCue() => _fishPromptCue.Play(ModSettings.FishPromptSoundVolume);

        #endregion

        #region Save

        private static readonly MemoryCue _saveCue = new MemoryCue("save");

        /// <summary>Loads the save cue.</summary>
        public static void LoadSaveSound(string fileName) => _saveCue.Load(fileName);

        /// <summary>Whether the save cue loaded successfully.</summary>
        public static bool IsSaveSoundLoaded => _saveCue.IsLoaded;

        /// <summary>The game saved. Plays at the volume from the mod settings.</summary>
        public static void PlaySaveCue() => _saveCue.Play(ModSettings.SaveSoundVolume);

        #endregion

        #region PrivateAction

        private static readonly MemoryCue _privateActionCue = new MemoryCue("private action");

        /// <summary>Loads the private action cue.</summary>
        public static void LoadPrivateActionSound(string fileName) => _privateActionCue.Load(fileName);

        /// <summary>Whether the private action cue loaded successfully.</summary>
        public static bool IsPrivateActionSoundLoaded => _privateActionCue.IsLoaded;

        /// <summary>Private action available. Plays at the volume from the mod settings.</summary>
        public static void PlayPrivateActionCue() => _privateActionCue.Play(ModSettings.PrivateActionSoundVolume);

        #endregion

        #region GaugeFill

        private static readonly MemoryCue _gaugeFillCue = new MemoryCue("gauge fill");

        /// <summary>Loads the gauge fill cue.</summary>
        public static void LoadGaugeFillSound(string fileName) => _gaugeFillCue.Load(fileName);

        /// <summary>Whether the gauge fill cue loaded successfully.</summary>
        public static bool IsGaugeFillSoundLoaded => _gaugeFillCue.IsLoaded;

        /// <summary>Bonus gauge filling up. Plays at the volume from the mod settings.</summary>
        public static void PlayGaugeFillCue() => _gaugeFillCue.Play(ModSettings.BonusGaugeSoundVolume);

        #endregion

        #region WAV Helpers

        /// <summary>
        /// Fetches a cue's bytes — the user's replacement if there is one, otherwise the
        /// copy compiled into the DLL — and validates them as PCM WAV.
        /// The single place every Load*Sound method gets its audio from.
        /// </summary>
        private static bool TryLoadCue(string fileName, out byte[] fileBytes,
            out int dataOffset, out int dataLength, out short bitsPerSample)
        {
            fileBytes = null;
            dataOffset = -1;
            dataLength = 0;
            bitsPerSample = 0;

            byte[] raw = EmbeddedSounds.Get(fileName);
            if (raw == null) return false; // EmbeddedSounds has already said why

            return TryParseWav(raw, fileName, out fileBytes,
                out dataOffset, out dataLength, out bitsPerSample);
        }

        /// <summary>
        /// Validates PCM WAV bytes, returning them along with the location and size of
        /// the PCM data region. <paramref name="name"/> only names the cue in warnings.
        /// </summary>
        private static bool TryParseWav(byte[] raw, string name, out byte[] fileBytes,
            out int dataOffset, out int dataLength, out short bitsPerSample)
        {
            fileBytes = null;
            dataOffset = -1;
            dataLength = 0;
            bitsPerSample = 0;

            if (raw == null || raw.Length < 44 ||
                raw[0] != 'R' || raw[1] != 'I' ||
                raw[2] != 'F' || raw[3] != 'F' ||
                raw[8] != 'W' || raw[9] != 'A' ||
                raw[10] != 'V' || raw[11] != 'E')
            {
                MelonLogger.Warning($"AudioCuePlayer: {name} is not a valid WAV file.");
                return false;
            }

            int pos = 12;
            while (pos >= 12 && pos < raw.Length - 8)
            {
                string chunkId = System.Text.Encoding.ASCII.GetString(raw, pos, 4);
                int chunkSize = BitConverter.ToInt32(raw, pos + 4);
                if (chunkSize < 0) break; // damaged file

                if (chunkId == "fmt ")
                {
                    short format = BitConverter.ToInt16(raw, pos + 8);
                    if (format != 1)
                    {
                        MelonLogger.Warning($"AudioCuePlayer: {name} must be PCM format.");
                        return false;
                    }
                    bitsPerSample = BitConverter.ToInt16(raw, pos + 22);
                }
                else if (chunkId == "data")
                {
                    dataOffset = pos + 8;
                    dataLength = Math.Min(chunkSize, raw.Length - dataOffset);
                }

                pos += 8 + chunkSize;
                if (chunkSize % 2 != 0) pos++;
            }

            if (dataOffset < 0 || bitsPerSample == 0)
            {
                MelonLogger.Warning($"AudioCuePlayer: could not parse {name} WAV data.");
                return false;
            }

            fileBytes = raw;
            return true;
        }

        /// <summary>
        /// Scales PCM samples in-place within the given byte array.
        /// Supports 8, 16, 24 and 32-bit integer PCM. Any other depth plays unscaled.
        /// </summary>
        private static void ScalePcmSamples(byte[] wav, int dataOffset,
            int dataLength, short bitsPerSample, float volume)
        {
            int end = dataOffset + dataLength;

            if (bitsPerSample == 16)
            {
                for (int i = dataOffset; i + 1 < end; i += 2)
                {
                    short sample = BitConverter.ToInt16(wav, i);
                    int scaled = Math.Clamp((int)(sample * volume), short.MinValue, short.MaxValue);
                    wav[i] = (byte)(scaled & 0xFF);
                    wav[i + 1] = (byte)((scaled >> 8) & 0xFF);
                }
            }
            else if (bitsPerSample == 24)
            {
                for (int i = dataOffset; i + 2 < end; i += 3)
                {
                    // The top byte carries the sign.
                    int sample = wav[i] | (wav[i + 1] << 8) | ((sbyte)wav[i + 2] << 16);
                    int scaled = Math.Clamp((int)(sample * volume), -0x800000, 0x7FFFFF);
                    wav[i] = (byte)scaled;
                    wav[i + 1] = (byte)(scaled >> 8);
                    wav[i + 2] = (byte)(scaled >> 16);
                }
            }
            else if (bitsPerSample == 32)
            {
                for (int i = dataOffset; i + 3 < end; i += 4)
                {
                    double scaled = Math.Clamp(BitConverter.ToInt32(wav, i) * (double)volume, int.MinValue, int.MaxValue);
                    BitConverter.TryWriteBytes(new Span<byte>(wav, i, 4), (int)scaled);
                }
            }
            else if (bitsPerSample == 8)
            {
                for (int i = dataOffset; i < end; i++)
                {
                    int sample = wav[i] - 128;
                    int scaled = Math.Clamp((int)(sample * volume) + 128, 0, 255);
                    wav[i] = (byte)scaled;
                }
            }
        }

        #endregion
    }
}

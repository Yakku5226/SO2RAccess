using MelonLoader;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace SO2RAccess
{
    /// <summary>The holder every one-shot cue of the player runs on.</summary>
    public static partial class AudioCuePlayer
    {
        /// <summary>
        /// One WAV cue held in memory: parsed once, re-scaled into unmanaged memory only
        /// when the requested volume changes, played through winmm PlaySound on the
        /// <see cref="CueThread"/>.
        /// </summary>
        private sealed class MemoryCue
        {
            private static readonly List<MemoryCue> _all = new List<MemoryCue>();

            private readonly string _label;
            private byte[] _rawWav;
            private int _dataOffset;
            private int _dataLength;
            private short _bitsPerSample;
            private IntPtr _ptr = IntPtr.Zero;
            private float _cachedVolume = -1f;

            /// <param name="label">Name used in log lines only.</param>
            public MemoryCue(string label)
            {
                _label = label;
                _all.Add(this);
            }

            /// <summary>
            /// Forgets every unmanaged copy without freeing it: a cue thread that hangs in
            /// Windows may still be using them. Costs the size of the cues, once per hang.
            /// </summary>
            public static void AbandonCopies()
            {
                foreach (var cue in _all)
                {
                    cue._ptr = IntPtr.Zero;
                    cue._cachedVolume = -1f;
                }
            }

            /// <summary>
            /// Windows reads the unmanaged copy while it plays, so playback is stopped
            /// before that memory is freed. Cue thread only.
            /// </summary>
            private void ReleasePlaybackCopy()
            {
                IntPtr old = _ptr;
                if (old == IntPtr.Zero) return;
                _ptr = IntPtr.Zero;
                _cachedVolume = -1f;
                PlaySoundPtr(IntPtr.Zero, IntPtr.Zero, 0);
                Marshal.FreeHGlobal(old);
            }

            /// <summary>True once a valid WAV has been loaded.</summary>
            public bool IsLoaded => _rawWav != null;

            /// <summary>Loads the user's copy from the Sounds folder, else the bundled one.</summary>
            public void Load(string fileName)
            {
                try
                {
                    if (!TryLoadCue(fileName, out byte[] fileBytes, out int dataOffset,
                            out int dataLength, out short bitsPerSample))
                        return;

                    _rawWav = fileBytes;
                    _dataOffset = dataOffset;
                    _dataLength = dataLength;
                    _bitsPerSample = bitsPerSample;
                    _cachedVolume = -1f;
                    MelonLogger.Msg($"AudioCuePlayer: {_label} sound loaded ({fileBytes.Length} bytes, {bitsPerSample}-bit).");
                }
                catch (Exception ex)
                {
                    MelonLogger.Error($"AudioCuePlayer: loading the {_label} sound failed: {ex.Message}");
                }
            }

            /// <summary>Plays the cue at <paramref name="volume"/> (0..1); silent below 0.001.</summary>
            public void Play(float volume)
            {
                if (_rawWav == null || volume < 0.001f) return;
                CueThread.Request(this, volume);
            }

            /// <summary>
            /// The playing itself, on the cue thread. <paramref name="isCurrent"/> turns
            /// false when that thread was replaced while Windows held it up.
            /// </summary>
            public void PlayNow(float volume, Func<bool> isCurrent)
            {
                try
                {
                    if (Math.Abs(volume - _cachedVolume) > 0.001f)
                    {
                        byte[] adjusted = (byte[])_rawWav.Clone();
                        ScalePcmSamples(adjusted, _dataOffset, _dataLength, _bitsPerSample, volume);

                        ReleasePlaybackCopy();
                        if (!isCurrent()) return;
                        _ptr = Marshal.AllocHGlobal(adjusted.Length);
                        Marshal.Copy(adjusted, 0, _ptr, adjusted.Length);
                        _cachedVolume = volume;
                    }

                    PlaySoundPtr(_ptr, IntPtr.Zero, SND_MEMORY | SND_ASYNC | SND_NODEFAULT);
                }
                catch (Exception ex)
                {
                    DebugLogger.LogState($"AudioCuePlayer: playing the {_label} sound failed: {ex.Message}");
                }
            }
        }
    }
}

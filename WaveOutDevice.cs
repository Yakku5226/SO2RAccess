using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace SO2RAccess
{
    /// <summary>
    /// One opened Windows sound device, fed from its own background thread. Every
    /// winmm call is made on that thread and nowhere else.
    ///
    /// Why: when a headset is unplugged, any winmm call can block for good. The mixer
    /// used to refill from the winmm callback while holding a lock the game thread also
    /// needed, so the whole game froze (2026-12-23). Now a dead device can only block
    /// this thread; <see cref="LoopMixer"/> sees that <see cref="IsStuck"/> or
    /// <see cref="HasFailed"/> is true, abandons the object and makes a new one.
    /// </summary>
    internal sealed class WaveOutDevice
    {
        #region P/Invoke

        [DllImport("winmm.dll")]
        private static extern uint waveOutOpen(out IntPtr phwo, uint uDeviceID,
            ref WaveFormatEx pwfx, IntPtr dwCallback, IntPtr dwInstance, uint fdwOpen);

        [DllImport("winmm.dll")]
        private static extern uint waveOutClose(IntPtr hwo);

        [DllImport("winmm.dll")]
        private static extern uint waveOutWrite(IntPtr hwo, IntPtr pwh, uint cbwh);

        [DllImport("winmm.dll")]
        private static extern uint waveOutReset(IntPtr hwo);

        [DllImport("winmm.dll")]
        private static extern uint waveOutPrepareHeader(IntPtr hwo, IntPtr pwh, uint cbwh);

        [DllImport("winmm.dll")]
        private static extern uint waveOutUnprepareHeader(IntPtr hwo, IntPtr pwh, uint cbwh);

        private const uint WAVE_MAPPER = 0xFFFFFFFF;
        private const uint CALLBACK_NULL = 0;
        private const uint MMSYSERR_NOERROR = 0;
        private const int WHDR_DONE = 0x00000001;

        [StructLayout(LayoutKind.Sequential)]
        private struct WaveFormatEx
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        // WAVEHDR layout on x64: lpData(0,8) dwBufferLength(8,4) dwBytesRecorded(12,4)
        // dwUser(16,8) dwFlags(24,4) dwLoops(28,4) lpNext(32,8) reserved(40,8) = 48 bytes.
        private const int WAVEHDR_SIZE = 48;
        private const int WAVEHDR_LPDATA = 0;
        private const int WAVEHDR_BUFFERLENGTH = 8;
        private const int WAVEHDR_FLAGS = 24;

        #endregion

        #region Tuning

        private const int BufferCount = 4;

        /// <summary>Pause between looks at the buffers; well under the length of one buffer (25 ms).</summary>
        private const int PollMs = 5;

        /// <summary>Milliseconds without a finished buffer after which the device counts as lost.</summary>
        private const long StallMs = 1500;

        /// <summary>
        /// Milliseconds without a sign of life from the thread after which it counts as
        /// blocked inside winmm. Generous: opening a wireless headset can take seconds.
        /// </summary>
        private const long StuckMs = 5000;

        #endregion

        #region State

        private readonly Action<short[]> _fill;
        private readonly short[] _block;
        private readonly int _sampleRate;
        private readonly IntPtr[] _data = new IntPtr[BufferCount];
        private readonly IntPtr[] _headers = new IntPtr[BufferCount];
        private IntPtr _handle;

        private volatile bool _stop;
        private volatile bool _finished;
        private volatile bool _playing;
        private volatile string _failure;
        private long _aliveMs;

        #endregion

        /// <summary>True once the device has really played its first block.</summary>
        public bool IsPlaying => _playing;

        /// <summary>Why the device ended by itself, null while it works.</summary>
        public string Failure => _failure;

        /// <summary>True when the device could not be opened or stopped taking sound.</summary>
        public bool HasFailed => _failure != null;

        /// <summary>True when the thread is blocked inside a Windows call.</summary>
        public bool IsStuck => !_finished
            && Environment.TickCount64 - Interlocked.Read(ref _aliveMs) > StuckMs;

        /// <summary>Opens the default device on a new background thread and starts playing.</summary>
        /// <param name="sampleRate">Frames per second, 16-bit stereo.</param>
        /// <param name="framesPerBuffer">Length of one block.</param>
        /// <param name="fill">Writes the next interleaved stereo block; called on the device's thread.</param>
        public WaveOutDevice(int sampleRate, int framesPerBuffer, Action<short[]> fill)
        {
            _sampleRate = sampleRate;
            _fill = fill;
            _block = new short[framesPerBuffer * 2];
            _aliveMs = Environment.TickCount64;
            new Thread(Run)
            {
                IsBackground = true, // never keeps the game's process alive
                Name = "SO2RAccess sound",
                Priority = ThreadPriority.AboveNormal
            }.Start();
        }

        /// <summary>Asks the thread to close the device. Returns at once and never waits for Windows.</summary>
        public void Stop() => _stop = true;

        #region Device thread

        private void Run()
        {
            bool open = false;
            try
            {
                open = Open();
                if (open) Feed();
            }
            catch (Exception ex)
            {
                _failure = ex.Message;
            }
            finally
            {
                _playing = false;
                try { if (open) Close(); }
                catch { /* the device is gone; its buffers are given up */ }
                _finished = true;
            }
        }

        private bool Open()
        {
            var format = new WaveFormatEx
            {
                wFormatTag = 1,
                nChannels = 2,
                nSamplesPerSec = (uint)_sampleRate,
                wBitsPerSample = 16,
                nBlockAlign = 4,
                nAvgBytesPerSec = (uint)_sampleRate * 4,
                cbSize = 0
            };
            uint result = waveOutOpen(out _handle, WAVE_MAPPER, ref format, IntPtr.Zero, IntPtr.Zero, CALLBACK_NULL);
            if (result == MMSYSERR_NOERROR) return true;
            _failure = $"waveOutOpen error {result}";
            return false;
        }

        private void Feed()
        {
            int bytes = _block.Length * 2;
            for (int i = 0; i < BufferCount; i++)
            {
                _data[i] = Marshal.AllocHGlobal(bytes);
                _headers[i] = Marshal.AllocHGlobal(WAVEHDR_SIZE);
                Marshal.Copy(new byte[WAVEHDR_SIZE], 0, _headers[i], WAVEHDR_SIZE);
                if (!Submit(i)) return;
            }

            long lastDone = Environment.TickCount64;
            while (!_stop)
            {
                long now = Environment.TickCount64;
                Interlocked.Exchange(ref _aliveMs, now);
                for (int i = 0; i < BufferCount; i++)
                {
                    if ((Marshal.ReadInt32(_headers[i], WAVEHDR_FLAGS) & WHDR_DONE) == 0) continue;
                    lastDone = now;
                    _playing = true;
                    waveOutUnprepareHeader(_handle, _headers[i], WAVEHDR_SIZE);
                    if (!Submit(i)) return;
                }
                if (now - lastDone > StallMs)
                {
                    _failure = "no buffer finished";
                    return;
                }
                Thread.Sleep(PollMs);
            }
        }

        private bool Submit(int i)
        {
            _fill(_block);
            Marshal.Copy(_block, 0, _data[i], _block.Length);
            Marshal.WriteIntPtr(_headers[i], WAVEHDR_LPDATA, _data[i]);
            Marshal.WriteInt32(_headers[i], WAVEHDR_BUFFERLENGTH, _block.Length * 2);
            Marshal.WriteInt32(_headers[i], WAVEHDR_FLAGS, 0);

            uint result = waveOutPrepareHeader(_handle, _headers[i], WAVEHDR_SIZE);
            if (result == MMSYSERR_NOERROR)
                result = waveOutWrite(_handle, _headers[i], WAVEHDR_SIZE);
            if (result == MMSYSERR_NOERROR) return true;
            _failure = $"waveOutWrite error {result}";
            return false;
        }

        private void Close()
        {
            waveOutReset(_handle);
            for (int i = 0; i < BufferCount; i++)
                if (_headers[i] != IntPtr.Zero)
                    waveOutUnprepareHeader(_handle, _headers[i], WAVEHDR_SIZE);

            // Only a device that closed cleanly has let go of the memory. Otherwise the
            // few kilobytes are given up, because the driver may still read them.
            if (waveOutClose(_handle) != MMSYSERR_NOERROR) return;
            for (int i = 0; i < BufferCount; i++)
            {
                if (_data[i] != IntPtr.Zero) Marshal.FreeHGlobal(_data[i]);
                if (_headers[i] != IntPtr.Zero) Marshal.FreeHGlobal(_headers[i]);
            }
        }

        #endregion
    }
}

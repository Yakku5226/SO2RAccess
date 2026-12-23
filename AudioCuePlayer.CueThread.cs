using MelonLoader;
using System;
using System.Threading;

namespace SO2RAccess
{
    /// <summary>The thread all one-shot cues are played on.</summary>
    public static partial class AudioCuePlayer
    {
        /// <summary>
        /// Makes every PlaySound call, so that a sound device that hangs (an unplugged
        /// headset) can never hold up the game; see <see cref="WaveOutDevice"/> for the
        /// freeze that taught this. Only the newest request counts, because PlaySound
        /// plays one cue at a time anyway.
        /// </summary>
        private static class CueThread
        {
            /// <summary>Milliseconds one call may take before its thread is given up.</summary>
            private const long StuckMs = 5000;

            private static readonly object _lock = new object();
            private static MemoryCue _cue;      // the waiting request, under _lock
            private static float _volume;
            private static long _busySinceMs;   // 0 = idle, under _lock
            private static int _number;         // the thread in charge, under _lock
            private static bool _running;       // under _lock

            /// <summary>Asks for a cue. Returns at once.</summary>
            public static void Request(MemoryCue cue, float volume)
            {
                lock (_lock)
                {
                    if (_running && _busySinceMs != 0
                        && Environment.TickCount64 - _busySinceMs > StuckMs)
                    {
                        MelonLogger.Warning("AudioCuePlayer: Windows does not answer, starting a new sound thread.");
                        MemoryCue.AbandonCopies();
                        _running = false;
                    }

                    _cue = cue;
                    _volume = volume;
                    if (!_running)
                    {
                        _running = true;
                        _busySinceMs = 0;
                        int number = ++_number;
                        new Thread(() => Run(number)) { IsBackground = true, Name = "SO2RAccess cues" }.Start();
                    }
                    Monitor.PulseAll(_lock);
                }
            }

            /// <summary>Ends the thread without waiting for it.</summary>
            public static void Stop()
            {
                lock (_lock)
                {
                    _number++;
                    _running = false;
                    _cue = null;
                    Monitor.PulseAll(_lock);
                }
            }

            private static bool IsCurrent(int number)
            {
                lock (_lock) { return number == _number; }
            }

            private static void Run(int number)
            {
                while (true)
                {
                    MemoryCue cue;
                    float volume;
                    lock (_lock)
                    {
                        if (number != _number) return;
                        _busySinceMs = 0;
                        while (_cue == null)
                        {
                            Monitor.Wait(_lock);
                            if (number != _number) return;
                        }
                        cue = _cue;
                        volume = _volume;
                        _cue = null;
                        _busySinceMs = Environment.TickCount64;
                    }
                    cue.PlayNow(volume, () => IsCurrent(number)); // outside the lock: may block
                }
            }
        }
    }
}

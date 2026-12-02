"""Generates the two warp panel beacon loops (NavWarpRed.wav, NavWarpYellow.wav).

Run with any Python 3 (standard library only):

    python -I tools/GenerateWarpPanelCues.py <output folder>

then gzip each WAV into soundcues/ under the same name plus ".gz".

Design: the two colours must be told apart at a glance by ear, so they differ
in pitch register AND rhythm, and each loosely matches its colour:
- Red:    a warm, low, buzzy double pulse ("dum-dum") around D4.
- Yellow: a bright, high two-note bell chirp rising E6 -> A6 ("ti-ding").
Both are 1.2 s loops (the beacon player plays them end to end), mono 16-bit
44.1 kHz like the other beacons, with loudness close to NavNpc.wav.
"""
import math
import os
import struct
import sys
import wave

RATE = 44100
LOOP_SECONDS = 1.2
# Peak per cue (fraction of full scale), chosen so the loudness while sounding
# (RMS over the non-silent part) is ~7000, like NavNpc.wav (6937). The buzzy
# red pulse carries more energy per peak than the decaying bell, hence lower.
RED_PEAK = 0.46
YELLOW_PEAK = 0.80


def envelope(t, attack, length, release):
    """Linear attack, flat body, linear release; zero outside [0, length]."""
    if t < 0 or t > length:
        return 0.0
    if t < attack:
        return t / attack
    if t > length - release:
        return max(0.0, (length - t) / release)
    return 1.0


def red_sample(t):
    """Two 0.17 s pulses of a sawtooth-like D4 (five harmonics, 1/n)."""
    freq = 293.66
    value = 0.0
    for start in (0.0, 0.26):
        local = t - start
        env = envelope(local, 0.015, 0.17, 0.07)
        if env == 0.0:
            continue
        tone = sum(math.sin(2 * math.pi * freq * n * local) / n for n in range(1, 6))
        value += env * tone
    return value


def yellow_sample(t):
    """E6 then A6, each a struck bell partial pair with an exponential decay."""
    value = 0.0
    for start, freq in ((0.0, 1318.51), (0.13, 1760.0)):
        local = t - start
        if local < 0 or local > 0.45:
            continue
        attack = min(1.0, local / 0.004)
        decay = math.exp(-local * 11.0)
        tone = math.sin(2 * math.pi * freq * local) + 0.35 * math.sin(2 * math.pi * freq * 2.76 * local)
        value += attack * decay * tone
    return value


def render(sample_fn, path, peak_fraction):
    frames = int(RATE * LOOP_SECONDS)
    raw = [sample_fn(i / RATE) for i in range(frames)]
    peak = max(abs(v) for v in raw) or 1.0
    scale = peak_fraction * 32767 / peak
    data = struct.pack("<%dh" % frames, *(int(round(v * scale)) for v in raw))
    with wave.open(path, "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(RATE)
        w.writeframes(data)
    print("wrote", path)


def main():
    out = sys.argv[1] if len(sys.argv) > 1 else "."
    os.makedirs(out, exist_ok=True)
    render(red_sample, os.path.join(out, "NavWarpRed.wav"), RED_PEAK)
    render(yellow_sample, os.path.join(out, "NavWarpYellow.wav"), YELLOW_PEAK)


if __name__ == "__main__":
    main()

#!/usr/bin/env python3
"""
LAST TITAN - procedural BGM synthesizer.

Renders 5 original background-music tracks entirely from code (no samples,
no third-party audio). Output: 16-bit PCM stereo WAV @ 44.1 kHz.

    python3 make_bgm.py <out_dir>

Deterministic: every track uses fixed random seeds, so re-running produces
bit-identical files.

Tracks
  BGM_Prologue.wav  ~18 s  one-shot   D minor, free tempo
  BGM_Battle.wav     32 s  loop       D minor, 120 BPM (16 bars)
  BGM_Enraged.wav    24 s  loop       D minor/Phrygian, 140 BPM (14 bars)
  BGM_Victory.wav    20 s  one-shot   D major, 80 BPM
  BGM_Defeat.wav     20 s  one-shot   D minor, slow

Loops are rendered "wrapped": the score is rendered for loop length + tail,
the (linear) mix incl. reverb is computed, then the tail is folded back onto
the start. All mastering stages that have memory (compressor / limiter
envelopes) use circular ("wrap") processing, so the last sample flows into
the first exactly as in an endless repeat.
"""
import os
import sys
import wave
from functools import lru_cache

import numpy as np
from scipy import ndimage, signal

SR = 44100
TWO_PI = 2.0 * np.pi

# --------------------------------------------------------------------------
# Pitch helpers
# --------------------------------------------------------------------------
NOTE = {'C': 0, 'C#': 1, 'Db': 1, 'D': 2, 'D#': 3, 'Eb': 3, 'E': 4, 'F': 5,
        'F#': 6, 'Gb': 6, 'G': 7, 'G#': 8, 'Ab': 8, 'A': 9, 'A#': 10,
        'Bb': 10, 'B': 11}
CHORD = {'m': [0, 3, 7], 'M': [0, 4, 7], 'sus4': [0, 5, 7]}


def mtof(m):
    return 440.0 * 2.0 ** ((m - 69) / 12.0)


def nm(name):
    """'D5' -> MIDI 74."""
    i = 2 if len(name) > 1 and name[1] in '#b' else 1
    return NOTE[name[:i]] + 12 * (int(name[i:]) + 1)


def place(pc, lo):
    """Lowest MIDI note >= lo with pitch class pc."""
    return lo + ((pc - lo) % 12)


def chord_notes(root, q, lo):
    r = place(NOTE[root], lo)
    return [r + i for i in CHORD[q]]


# --------------------------------------------------------------------------
# DSP primitives
# --------------------------------------------------------------------------
@lru_cache(maxsize=None)
def _sos(kind, f1, f2, order):
    nyq = SR / 2.0
    if kind == 'low':
        return signal.butter(order, min(f1, nyq * 0.95), 'low', fs=SR, output='sos')
    if kind == 'high':
        return signal.butter(order, f1, 'high', fs=SR, output='sos')
    return signal.butter(order, [f1, min(f2, nyq * 0.95)], 'band', fs=SR, output='sos')


def lp(x, fc, order=2):
    return signal.sosfilt(_sos('low', float(round(fc, 1)), 0.0, order), x, axis=-1)


def hp(x, fc, order=2):
    return signal.sosfilt(_sos('high', float(round(fc, 1)), 0.0, order), x, axis=-1)


def bp(x, f1, f2, order=2):
    return signal.sosfilt(_sos('band', float(round(f1, 1)), float(round(f2, 1)), order), x, axis=-1)


def _phase(f, n, phase0=0.0):
    f = np.broadcast_to(np.asarray(f, dtype=float), (n,))
    dt = f / SR
    ph = (phase0 + np.concatenate(([0.0], np.cumsum(dt[:-1])))) % 1.0
    return ph, dt


def _blep(ph, dt):
    y = np.zeros_like(ph)
    m = ph < dt
    x = ph[m] / dt[m]
    y[m] = 2 * x - x * x - 1
    m = ph > 1 - dt
    x = (ph[m] - 1) / dt[m]
    y[m] = x * x + 2 * x + 1
    return y


def saw(f, n, phase0=0.0):
    """Band-limited (polyBLEP) sawtooth."""
    ph, dt = _phase(f, n, phase0)
    return 2 * ph - 1 - _blep(ph, dt)


def pulse(f, n, phase0=0.0, pw=0.5):
    ph, dt = _phase(f, n, phase0)
    ph2 = (ph + pw) % 1.0
    return 0.5 * ((2 * ph - 1 - _blep(ph, dt)) - (2 * ph2 - 1 - _blep(ph2, dt)))


def sine(f, n, phase0=0.0):
    ph, _ = _phase(f, n, phase0)
    return np.sin(TWO_PI * ph)


def adsr(dur, a, d, s, r, curve=1.0):
    """Gate length `dur` (s) + release `r`. curve>1 = slow-starting swell."""
    ng = max(1, int(round(dur * SR)))
    nr = max(1, int(round(r * SR)))
    t = np.arange(ng) / SR
    a = max(a, 1e-4)
    d = max(d, 1e-4)
    att = np.clip(t / a, 0, 1) ** curve
    dec = s + (1 - s) * np.exp(-(t - a) / d * 4.0)
    env = np.where(t < a, att, dec)
    x = np.arange(nr) / nr
    rel = env[-1] * (1 - x) ** 2
    return np.concatenate([env, rel])


def _tvec(n):
    return np.arange(n) / SR


# --------------------------------------------------------------------------
# Tonal instruments
# --------------------------------------------------------------------------
def ensemble(freq, dur, rng, voices=3, cents=8, attack=0.1, decay=0.3,
             sustain=0.85, release=0.5, cutoff=2500, vib_depth=0.004,
             vib_rate=5.0, curve=1.0, spread=0.7):
    """String section / synth pad: detuned saws, stereo-spread, low-passed."""
    env = adsr(dur, attack, decay, sustain, release, curve)
    n = len(env)
    t = _tvec(n)
    out = np.zeros((2, n))
    for v in range(voices):
        pos = (v - (voices - 1) / 2) / max(1.0, (voices - 1) / 2) if voices > 1 else 0.0
        det = 2 ** (pos * cents / 1200.0)
        vib = 1 + vib_depth * np.sin(TWO_PI * (vib_rate + rng.uniform(-0.4, 0.4)) * t
                                     + rng.uniform(0, TWO_PI)) * np.clip(t / 0.4, 0, 1)
        s = saw(freq * det * vib, n, rng.random())
        th = (pos * spread + 1) * np.pi / 4
        out[0] += s * np.cos(th)
        out[1] += s * np.sin(th)
    return lp(out, cutoff, 2) * env / np.sqrt(voices) * np.sqrt(2)


def brass(freq, dur, rng, attack=0.05, release=0.25, bright=1.0, sustain=0.75):
    """Brass-like: twin saws, pitch scoop, envelope-driven brightness."""
    env = adsr(dur, attack, 0.35, sustain, release)
    n = len(env)
    t = _tvec(n)
    scoop = 1 - 0.018 * np.exp(-t / 0.03)
    vib = 1 + 0.0035 * np.sin(TWO_PI * 5.4 * t + rng.uniform(0, TWO_PI)) * np.clip((t - 0.35) / 0.4, 0, 1)
    f = freq * scoop * vib
    s = 0.5 * (saw(f * 1.0025, n, rng.random()) + saw(f * 0.9975, n, rng.random()))
    dark = lp(s, 300 + freq * 1.2, 2)
    br = lp(s, min(9000.0, (1800 + freq * 3.0) * bright), 2)
    fenv = np.clip(env, 0, 1) ** 1.3
    return (dark * (1 - fenv) + br * fenv) * env


def bass(freq, dur, rng, drive=0.0, cutoff=1200):
    env = adsr(dur, 0.004, 0.12, 0.75, 0.05)
    n = len(env)
    t = _tvec(n)
    s = 0.7 * saw(freq, n, rng.random()) + 0.6 * sine(freq, n)
    fe = np.exp(-t / 0.09)
    y = lp(s, 220, 2) * (1 - fe) + lp(s, cutoff, 2) * fe
    if drive > 0:
        y = np.tanh(drive * y) / np.tanh(drive)
        y = lp(y, 2600, 2) + 0.35 * sine(freq, n)
    return y * env


def pluck(freq, dur, rng, cutoff=3000):
    env = adsr(dur, 0.002, 0.18, 0.25, 0.15)
    n = len(env)
    t = _tvec(n)
    s = 0.6 * pulse(freq, n, rng.random(), 0.3) + 0.4 * saw(freq * 1.003, n, rng.random())
    fe = np.exp(-t / 0.06)
    return (lp(s, 600) * (1 - fe) + lp(s, cutoff) * fe) * env


# --------------------------------------------------------------------------
# Percussion & FX
# --------------------------------------------------------------------------
def kick(rng):
    n = int(0.6 * SR)
    t = _tvec(n)
    f = 42 + 120 * np.exp(-t / 0.03)
    body = sine(f, n) * np.exp(-t / 0.28)
    click = hp(rng.standard_normal(n), 1500) * np.exp(-t / 0.003) * 0.4
    return np.tanh(1.6 * (body + click)) * np.clip(t / 0.0005, 0, 1)


def snare(rng):
    n = int(0.45 * SR)
    t = _tvec(n)
    nz = rng.standard_normal(n)
    tone = (sine(190 * (1 + 0.15 * np.exp(-t / 0.01)), n) * np.exp(-t / 0.07) * 0.8
            + sine(320, n) * np.exp(-t / 0.04) * 0.3)
    body = bp(nz, 1500, 9000) * np.exp(-t / 0.12)
    crack = hp(nz, 3000) * np.exp(-t / 0.01) * 0.5
    return 0.8 * (tone + 1.1 * body + crack) * np.clip(t / 0.0005, 0, 1)


def taiko(rng, pitch=75, decay=0.5):
    n = int((decay * 4 + 0.05) * SR)
    t = _tvec(n)
    f = pitch * (1 + 0.5 * np.exp(-t / 0.015))
    body = sine(f, n) * np.exp(-t / decay)
    over = 0.35 * sine(f * 1.58, n) * np.exp(-t / (decay * 0.4))
    nz = rng.standard_normal(n)
    skin = bp(nz, 150, 1200) * np.exp(-t / 0.04) * 0.8
    slap = hp(nz, 2500) * np.exp(-t / 0.006) * 0.3
    return np.tanh(1.3 * (body + over + skin + slap)) * np.clip(t / 0.0005, 0, 1)


def tom(rng, pitch=120):
    return taiko(rng, pitch, 0.22)


def timpani(freq, rng, decay=1.2):
    n = int(decay * 2.5 * SR)
    t = _tvec(n)
    f = freq * (1 + 0.04 * np.exp(-t / 0.05))
    y = np.zeros(n)
    for ratio, amp, dm in [(1.0, 1.0, 1.0), (1.5, 0.5, 0.7), (1.98, 0.35, 0.5), (2.44, 0.2, 0.35)]:
        y += amp * sine(f * ratio, n, rng.random()) * np.exp(-t / (decay * dm))
    y += lp(rng.standard_normal(n), 800) * np.exp(-t / 0.03) * 0.6
    return np.tanh(1.2 * y) * np.clip(t / 0.002, 0, 1)


def hat(rng, decay=0.03):
    n = int((decay * 6 + 0.01) * SR)
    t = _tvec(n)
    return hp(rng.standard_normal(n), 7000, 4) * np.exp(-t / decay) * np.clip(t / 0.0005, 0, 1)


def crash(rng, decay=1.6):
    n = int(decay * 3 * SR)
    t = _tvec(n)
    out = np.zeros((2, n))
    for c in range(2):
        nz = rng.standard_normal(n)
        s = hp(nz, 3000, 2) + 0.4 * bp(nz, 5000, 9000)
        out[c] = s * np.exp(-t / decay) + hp(nz, 1000) * np.exp(-t / 0.05) * 0.5
    return out * np.clip(t / 0.002, 0, 1) * 0.5


def swell(dur, rng):
    """Reverse-cymbal style rise, ends abruptly at `dur`."""
    n = int(dur * SR)
    t = _tvec(n)
    x = t / dur
    out = np.zeros((2, n))
    for c in range(2):
        out[c] = hp(rng.standard_normal(n), 2500, 2) * x ** 3
    out[:, -int(0.01 * SR):] *= np.linspace(1, 0, int(0.01 * SR))
    return out * 0.5


def riser(dur, rng):
    n = int(dur * SR)
    x = _tvec(n) / dur
    out = np.zeros((2, n))
    for c in range(2):
        nz = rng.standard_normal(n)
        out[c] = (bp(nz, 200, 1200) * (1 - x) + bp(nz, 1500, 8000) * x) * x ** 2
    return out


def impact(rng):
    n = int(3.5 * SR)
    t = _tvec(n)
    sub = sine(25 + 70 * np.exp(-t / 0.25), n) * np.exp(-t / 1.2)
    nz = rng.standard_normal(n)
    boom = lp(nz, 180, 4) * np.exp(-t / 0.6) * 1.5
    crack = bp(nz, 300, 4000) * np.exp(-t / 0.05) * 0.6
    return np.tanh(1.5 * (sub + boom + crack)) * np.clip(t / 0.0005, 0, 1)


def bell(freq, rng, decay=6.0):
    n = int(decay * 1.5 * SR)
    t = _tvec(n)
    y = np.zeros(n)
    for ratio, amp, dm in [(0.5, 0.6, 1.0), (1.0, 1.0, 0.8), (1.19, 0.5, 0.5), (1.56, 0.4, 0.4),
                           (2.0, 0.45, 0.35), (2.51, 0.3, 0.25), (2.66, 0.25, 0.22),
                           (3.01, 0.2, 0.18), (4.1, 0.12, 0.12)]:
        f = freq * ratio
        if f > SR * 0.45:
            continue
        beat = 1 + 0.15 * np.sin(TWO_PI * rng.uniform(0.3, 1.2) * t)
        y += amp * np.sin(TWO_PI * f * t + rng.uniform(0, TWO_PI)) * np.exp(-t / (decay * dm)) * beat
    y += lp(rng.standard_normal(n), 2000) * np.exp(-t / 0.01) * 0.2
    return y * np.clip(t / 0.003, 0, 1) * 0.4


def gong(freq, rng, decay=7.0):
    n = int(decay * 1.4 * SR)
    t = _tvec(n)
    y = np.zeros(n)
    for ratio, amp, dm in [(1.0, 1.0, 1.0), (1.47, 0.6, 0.8), (2.09, 0.5, 0.6), (2.56, 0.4, 0.5),
                           (3.18, 0.35, 0.4), (3.9, 0.25, 0.3), (4.7, 0.2, 0.25), (5.6, 0.15, 0.2)]:
        bloom = 1 - np.exp(-t / (0.05 + 0.08 * ratio))
        y += amp * np.sin(TWO_PI * freq * ratio * t + rng.uniform(0, TWO_PI)) * bloom * np.exp(-t / (decay * dm))
    y += lp(rng.standard_normal(n), 1500) * np.exp(-t / 1.0) * 0.15
    return y * 0.35


# --------------------------------------------------------------------------
# Mixing, reverb, mastering
# --------------------------------------------------------------------------
def make_ir(rt60, seed, length=None, predelay=0.02, damp=5500):
    rng = np.random.default_rng(seed)
    length = length or min(3.5, rt60 * 1.2)
    n = int(length * SR)
    t = _tvec(n)
    env = 10 ** (-3 * t / rt60)
    ir = np.zeros((2, n))
    for c in range(2):
        nz = rng.standard_normal(n)
        # darker as it decays: blend bright and dark noise
        bright = lp(nz, damp, 2)
        dark = lp(nz, damp * 0.35, 2)
        mixw = np.clip(t / (rt60 * 0.5), 0, 1)
        ir[c] = (bright * (1 - mixw) + dark * mixw) * env * np.clip(t / 0.005, 0, 1)
        ir[c] /= np.sqrt(np.sum(ir[c] ** 2))
    pad = np.zeros((2, int(predelay * SR)))
    return np.concatenate([pad, ir], axis=1)


def reverb(x, ir):
    y = np.zeros_like(x)
    for c in range(2):
        y[c] = signal.fftconvolve(x[c], ir[c])[:x.shape[1]]
    # slight cross-feed for a more enveloping tail
    return 0.85 * y + 0.15 * y[::-1]


class Track:
    def __init__(self, length, seed, tail=4.5, rt60=2.2):
        self.L = length
        self.N = int(round((length + tail) * SR))
        self.dry = np.zeros((2, self.N))
        self.send = np.zeros((2, self.N))
        self.rng = np.random.default_rng(seed)
        self.ir = make_ir(rt60, seed + 7919)

    def add(self, sig, t, gain=1.0, pan=0.0, verb=0.2):
        if sig.ndim == 1:
            th = (pan + 1) * np.pi / 4
            st = np.vstack([sig * np.cos(th), sig * np.sin(th)]) * np.sqrt(2)
        else:
            st = sig * np.array([[min(1.0, 1 - pan)], [min(1.0, 1 + pan)]])
        i = int(round(t * SR))
        if i < 0:
            st = st[:, -i:]
            i = 0
        n = min(st.shape[1], self.N - i)
        if n <= 0:
            return
        self.dry[:, i:i + n] += gain * st[:, :n]
        self.send[:, i:i + n] += gain * verb * st[:, :n]

    def render(self, loop):
        x = self.dry + reverb(self.send, self.ir)
        x = hp(x, 24, 2)                       # remove DC / subsonic rumble
        ls = int(round(self.L * SR))
        out = x[:, :ls].copy()
        if loop:                               # fold tail(s) onto the start
            k = 1
            while k * ls < x.shape[1]:
                seg = x[:, k * ls:(k + 1) * ls]
                out[:, :seg.shape[1]] += seg
                k += 1
        return out


def compress(x, mode, thr_db=-18.0, ratio=2.0, win=0.06):
    p = np.mean(x ** 2, axis=0)
    env = np.sqrt(ndimage.uniform_filter1d(p, int(win * SR), mode=mode) + 1e-12)
    over = np.maximum(env / 10 ** (thr_db / 20), 1.0)
    gain = over ** (1.0 / ratio - 1.0)
    gain = ndimage.uniform_filter1d(gain, int(0.03 * SR), mode=mode)
    return x * gain


def limiter(x, ceil, mode, win=0.03):
    a = np.max(np.abs(x), axis=0)
    need = np.minimum(1.0, ceil / np.maximum(a, 1e-9))
    w = int(win * SR)
    g = ndimage.minimum_filter1d(need, size=2 * w + 1, mode=mode)
    g = ndimage.uniform_filter1d(g, size=w, mode=mode)
    return np.clip(x * g, -ceil, ceil)


def rms_db(x):
    return 20 * np.log10(np.sqrt(np.mean(x ** 2)) + 1e-12)


def master(x, loop, target_rms_db, ceiling_db=-1.0, fade_out=0.0):
    mode = 'wrap' if loop else 'nearest'
    ceil = 10 ** (ceiling_db / 20)
    if not loop:
        n = x.shape[1]
        fi = int(0.005 * SR)
        x[:, :fi] *= np.linspace(0, 1, fi)
        if fade_out > 0:
            fo = int(fade_out * SR)
            x[:, -fo:] *= (0.5 * (1 + np.cos(np.linspace(0, np.pi, fo)))) ** 1.5
    x = x / (np.max(np.abs(x)) + 1e-12)
    x = compress(x, mode)
    x = x / (np.max(np.abs(x)) + 1e-12)
    g = 1.0
    for _ in range(8):
        y = limiter(x * g, ceil, mode)
        g *= 10 ** ((target_rms_db - rms_db(y)) / 20)
        g = min(g, 2.0)                       # never smash more than ~7 dB
    y = limiter(x * g, ceil, mode)
    # Bring the peak up to -1 dBFS, unless that would push a quiet (low-crest)
    # track above its loudness target - those stay a little under the ceiling.
    y *= min(ceil / (np.max(np.abs(y)) + 1e-12), 10 ** ((target_rms_db - rms_db(y)) / 20) * 1.0001)
    return y


def write_wav(path, x):
    d = np.clip(np.round(x.T * 32767), -32768, 32767).astype('<i2')
    with wave.open(path, 'wb') as w:
        w.setnchannels(2)
        w.setsampwidth(2)
        w.setframerate(SR)
        w.writeframes(d.tobytes())


# --------------------------------------------------------------------------
# Compositions (all original)
# --------------------------------------------------------------------------
def track_prologue():
    L = 18.0
    T = Track(L, seed=1001, tail=1.0, rt60=3.0)
    r = T.rng

    # 0-4.6 s: low drone (D minor open voicing)
    for m, g in [(38, 0.16), (45, 0.12), (50, 0.08), (53, 0.035)]:
        T.add(ensemble(mtof(m), 4.5, r, voices=5, cents=14, attack=2.0, decay=1.0, sustain=1.0,
                       release=0.5, cutoff=600, vib_depth=0.001), 0.0, gain=g, verb=0.5)
    # slow sub pulse (heartbeat)
    hb_times = [0.3, 1.8, 3.3, 6.2, 7.4, 8.5, 9.5, 10.4, 11.2, 11.9, 12.4]
    for i, tt in enumerate(hb_times):
        g = 0.55 if tt < 4.6 else 0.45 + 0.35 * (tt - 6.2) / 6.2
        T.add(lp(taiko(r, 48, 0.6), 300, 2), tt, gain=g, verb=0.25)

    # 2.4-4.6 s: dissonant cluster swell, cut by the impact
    for m in [50, 51, 56, 57, 62, 63]:
        T.add(ensemble(mtof(m), 2.2, r, voices=3, cents=12, attack=2.1, curve=2.0, sustain=1.0,
                       release=0.08, cutoff=1800, vib_depth=0.006, vib_rate=6.5), 2.4, gain=0.07, verb=0.4)
    T.add(swell(2.2, r), 2.4, gain=0.35, verb=0.4)
    T.add(riser(2.2, r), 2.4, gain=0.12, verb=0.3)

    # 4.6 s: a titan falls
    ti = 4.6
    T.add(impact(r), ti, gain=1.0, verb=0.45)
    T.add(crash(r, 2.2), ti, gain=0.5, verb=0.5)
    T.add(taiko(r, 55, 0.9), ti, gain=0.8, verb=0.5)
    for m in [38, 45, 51]:
        T.add(brass(mtof(m), 1.2, r, attack=0.02, release=1.2, bright=0.8), ti, gain=0.22, verb=0.5)

    # 4.8-12.8 s: tension; harmony drifts D -> Bb/D -> Eb/D -> A
    pads = [(4.8, 2.9, [38, 46, 50, 53], 700), (7.6, 2.8, [38, 51, 55, 58], 900),
            (10.3, 2.6, [33, 45, 52, 57, 61], 1300)]
    for t0, d, notes, cut in pads:
        for m in notes:
            T.add(ensemble(mtof(m), d, r, voices=4, cents=12, attack=1.0, sustain=0.9,
                           release=1.0, cutoff=cut), t0, gain=0.09, verb=0.5)
    # low string tremolo ostinato with chromatically rising pedal
    tt = 5.5
    k = 0
    while tt < 12.75:
        ped = 50 if tt < 7.6 else 51 if tt < 10.3 else 52 if tt < 11.6 else 53
        m = ped if k % 2 == 0 else ped - 12
        g = 0.05 + 0.13 * (tt - 5.5) / 7.3
        T.add(ensemble(mtof(m), 0.2, r, voices=3, cents=8, attack=0.01, decay=0.1, sustain=0.6,
                       release=0.1, cutoff=1400 + 1200 * (tt - 5.5) / 7.3), tt, gain=g, verb=0.3,
              pan=0.2 if k % 2 else -0.2)
        tt += 0.25
        k += 1
    T.add(riser(2.0, r), 10.8, gain=0.25, verb=0.3)
    T.add(swell(1.5, r), 11.3, gain=0.35, verb=0.3)

    # 12.8 s: the last titan appears - heroic D major brass swell
    th = 12.8
    T.add(taiko(r, 65, 0.7), th, gain=0.8, verb=0.4)
    T.add(timpani(mtof(38), r, 1.4), th, gain=0.6, verb=0.4)
    T.add(kick(r), th, gain=0.6, verb=0.1)
    T.add(crash(r, 2.0), th, gain=0.4, verb=0.4)
    for t0, m, d in [(12.85, 57, 0.33), (13.2, 62, 0.33), (13.55, 69, 2.0)]:
        T.add(brass(mtof(m), d, r, attack=0.04, release=0.6, bright=1.2), t0, gain=0.32, verb=0.4, pan=0.1)
        T.add(brass(mtof(m - 12), d, r, attack=0.04, release=0.6), t0, gain=0.18, verb=0.4, pan=-0.1)
    for m in [62, 66]:
        T.add(brass(mtof(m), 2.0, r, attack=0.3, release=0.8), 13.55, gain=0.16, verb=0.45)
    for m in [38, 45]:
        T.add(brass(mtof(m), 2.0, r, attack=0.2, release=0.8, bright=0.7), 13.55, gain=0.16, verb=0.4)
    for m in [50, 57, 62, 66, 74]:
        T.add(ensemble(mtof(m), 3.0, r, voices=4, cents=9, attack=0.8, sustain=0.9, release=1.8,
                       cutoff=2200), 12.8, gain=0.07, verb=0.5)
    # small timpani roll into a final soft hit
    tt = 14.0
    while tt < 15.45:
        v = 0.15 + 0.4 * (tt - 14.0) / 1.45
        T.add(timpani(mtof(38), r, 0.5), tt, gain=v * 0.35, verb=0.4)
        tt += 0.06
    T.add(timpani(mtof(38), r, 1.6), 15.5, gain=0.45, verb=0.5)
    # settle on an open fifth
    for m, g in [(38, 0.13), (45, 0.1), (50, 0.06)]:
        T.add(ensemble(mtof(m), 1.8, r, voices=5, cents=12, attack=0.6, sustain=1.0, release=1.2,
                       cutoff=650), 15.5, gain=g, verb=0.6)
    return T.render(loop=False)


def track_battle():
    bpm = 120.0
    B = 60.0 / bpm
    bar = 4 * B
    nb = 16
    L = nb * bar
    T = Track(L, seed=1201, tail=4.5, rt60=2.0)
    r = T.rng
    prog = [('D', 'm'), ('Bb', 'M'), ('F', 'M'), ('C', 'M'),
            ('D', 'm'), ('Bb', 'M'), ('G', 'm'), ('A', 'M')] * 2

    for b, (root, q) in enumerate(prog):
        t0 = b * bar
        third = CHORD[q][1]
        pc = NOTE[root]
        # driving bass ostinato (8ths)
        rb = place(pc, 33)
        pat = [0, 0, 12, 0, 0, 0, 12, 7]
        acc = [1, .55, .8, .55, .9, .55, .8, .65]
        for k in range(8):
            T.add(bass(mtof(rb + pat[k]), B * 0.42, r, cutoff=900 + 600 * acc[k]),
                  t0 + k * B / 2, gain=0.5 * acc[k], verb=0.04)
        # string ostinato (8ths, spiccato)
        rs = place(pc, 50)
        pat = [0, 7, 12, 7, 12 + third, 12, 7, 12]
        for k in range(8):
            T.add(ensemble(mtof(rs + pat[k]), B * 0.42, r, voices=3, cents=9, attack=0.012,
                           decay=0.12, sustain=0.6, release=0.12, cutoff=2800, vib_depth=0.002),
                  t0 + k * B / 2, gain=0.2 if k % 2 == 0 else 0.15, pan=-0.3 if k % 2 else 0.3, verb=0.25)
        # soft sustained pad
        for m in chord_notes(root, q, 55):
            T.add(ensemble(mtof(m), bar * 0.98, r, voices=4, cents=10, attack=0.35, decay=0.5,
                           sustain=0.8, release=0.6, cutoff=1500), t0, gain=0.06, verb=0.5)
        # low brass chord swells in A section
        if b < 8 and b % 2 == 0:
            for m in [place(pc, 43), place(pc, 43) + 7]:
                T.add(brass(mtof(m), 1.3, r, attack=0.15, release=0.5, bright=0.7), t0,
                      gain=0.13, verb=0.35)
        # electronic arpeggio (16ths) from bar 5 on
        if b >= 4:
            ra = place(pc, 62)
            apat = [0, 7, 12, 12 + third, 19, 12 + third, 12, 7] * 2
            for k in range(16):
                T.add(pluck(mtof(ra + apat[k]), B * 0.2, r, cutoff=2400 + (900 if k % 4 == 0 else 0)),
                      t0 + k * B / 4, gain=0.075 if b >= 8 else 0.055,
                      pan=0.55 if k % 2 else -0.55, verb=0.3)

    # brass melody, bars 9-16 (+ resolution note that wraps to bar 1)
    mel = [
        (8, 0, 'A4', 1), (8, 1, 'D5', 1.5), (8, 2.5, 'E5', .5), (8, 3, 'F5', 1),
        (9, 0, 'F5', 1), (9, 1, 'E5', .5), (9, 1.5, 'D5', .5), (9, 2, 'D5', 2),
        (10, 0, 'C5', 1), (10, 1, 'F5', 1.5), (10, 2.5, 'G5', .5), (10, 3, 'A5', 1),
        (11, 0, 'G5', 3), (11, 3, 'E5', 1),
        (12, 0, 'A5', 1.5), (12, 1.5, 'G5', .5), (12, 2, 'F5', 1), (12, 3, 'E5', 1),
        (13, 0, 'F5', 1.5), (13, 1.5, 'E5', .5), (13, 2, 'D5', 2),
        (14, 0, 'G5', 1), (14, 1, 'Bb5', 1), (14, 2, 'A5', 1), (14, 3, 'G5', 1),
        (15, 0, 'E5', 2), (15, 2, 'C#5', 1), (15, 3, 'E5', 1),
        (16, 0, 'D5', 2),
    ]
    for b, bt, name, d in mel:
        t0 = b * bar + bt * B
        dur = d * B * 0.92
        T.add(brass(mtof(nm(name)), dur, r, attack=0.04, release=0.3, bright=1.1), t0,
              gain=0.27, pan=0.08, verb=0.35)
        T.add(brass(mtof(nm(name) - 12), dur, r, attack=0.04, release=0.3), t0,
              gain=0.15, pan=-0.12, verb=0.35)

    # drums
    for b in range(nb):
        t0 = b * bar
        fill = (b % 8 == 7)
        for bt in [0, 1.5, 2.5]:
            if fill and bt >= 2:
                continue
            T.add(kick(r), t0 + bt * B, gain=0.85, verb=0.04)
        for bt in [1, 3]:
            if fill and bt == 3:
                continue
            T.add(snare(r), t0 + bt * B, gain=0.5, pan=0.05, verb=0.18)
        T.add(taiko(r, 72, 0.5), t0, gain=0.6, verb=0.3)
        T.add(taiko(r, 80, 0.4), t0 + 2 * B, gain=0.4, pan=-0.2, verb=0.3)
        if not fill:
            T.add(taiko(r, 96, 0.3), t0 + 3.5 * B, gain=0.28, pan=0.25, verb=0.3)
        for k in range(8):
            T.add(hat(r, 0.03), t0 + k * B / 2, gain=0.09 if k % 2 else 0.05, pan=0.3, verb=0.08)
        if fill:
            pitches = [190, 170, 150, 135, 120, 108, 96, 86]
            for k, p in enumerate(pitches):
                T.add(tom(r, p), t0 + 2 * B + k * B / 4, gain=0.35 + 0.05 * k,
                      pan=0.4 - 0.1 * k, verb=0.3)
        if b % 8 == 0:
            T.add(crash(r, 1.6), t0, gain=0.25, verb=0.3)
    return T.render(loop=True)


def track_enraged():
    bpm = 140.0
    B = 60.0 / bpm
    bar = 4 * B
    nb = 14
    L = nb * bar
    T = Track(L, seed=1301, tail=4.5, rt60=1.8)
    r = T.rng
    prog = [('D', 'm'), ('Eb', 'M'), ('D', 'm'), ('Eb', 'M'), ('Bb', 'M'), ('C', 'M'), ('A', 'M'),
            ('A', 'M'), ('D', 'm'), ('Eb', 'M'), ('D', 'm'), ('Eb', 'M'), ('Bb', 'M'), ('A', 'M')]

    for b, (root, q) in enumerate(prog):
        t0 = b * bar
        pc = NOTE[root]
        third = CHORD[q][1]
        half_pos = (b % 7) / 6.0               # tension rises through each half
        # distorted 16th bass
        rb = place(pc, 33)
        pat = [0, 0, 12, 0, 0, 0, 12, 0, 0, 0, 12, 0, 0, 12, 0, 12]
        for k in range(16):
            acc = 1.0 if k % 4 == 0 else 0.7
            T.add(bass(mtof(rb + pat[k]), B * 0.22, r, drive=3.0, cutoff=1400), t0 + k * B / 4,
                  gain=0.36 * acc, verb=0.03)
        # 16th string ostinato, filter opening over each half
        rs = place(pc, 50)
        spat = [0, 7, 12, 7, 12 + third, 12, 7, 12] * 2
        for k in range(16):
            T.add(ensemble(mtof(rs + spat[k]), B * 0.2, r, voices=3, cents=9, attack=0.006,
                           decay=0.08, sustain=0.5, release=0.08, cutoff=1500 + 2500 * half_pos,
                           vib_depth=0.0), t0 + k * B / 4, gain=0.15 if k % 4 == 0 else 0.11,
                  pan=-0.35 if k % 2 else 0.35, verb=0.22)
        # sustained high strings + pad
        for m in chord_notes(root, q, 57):
            T.add(ensemble(mtof(m), bar * 0.98, r, voices=4, cents=12, attack=0.2, sustain=0.85,
                           release=0.4, cutoff=1800 + 1500 * half_pos, vib_depth=0.006, vib_rate=6.0),
                  t0, gain=0.05 + 0.03 * half_pos, verb=0.45)
        # brass stabs on off-beats in bars without melody
        if b in (0, 1, 8, 9):
            for bt in [0, 1.5, 3]:
                for m in [place(pc, 45), place(pc, 45) + third, place(pc, 45) + 7]:
                    T.add(brass(mtof(m), B * 0.45, r, attack=0.02, release=0.15, bright=1.0),
                          t0 + bt * B, gain=0.1, verb=0.3)

    mel = [
        (2, 0, 'D5', .5), (2, .5, 'D5', .5), (2, 1, 'F5', .5), (2, 1.5, 'E5', .5), (2, 2, 'D5', 1), (2, 3, 'A4', 1),
        (3, 0, 'Bb4', .5), (3, .5, 'Eb5', .5), (3, 1, 'G5', 1), (3, 2, 'F5', .5), (3, 2.5, 'Eb5', .5), (3, 3, 'D5', 1),
        (4, 0, 'F5', 1), (4, 1, 'D5', .5), (4, 1.5, 'F5', .5), (4, 2, 'Bb5', 2),
        (5, 0, 'G5', 1), (5, 1, 'E5', .5), (5, 1.5, 'G5', .5), (5, 2, 'C6', 2),
        (6, 0, 'A5', 2), (6, 2, 'E5', 1), (6, 3, 'G5', 1),
        (7, 0, 'A5', 4),
        (10, 0, 'D5', .5), (10, .5, 'D5', .5), (10, 1, 'F5', .5), (10, 1.5, 'E5', .5), (10, 2, 'D5', 1), (10, 3, 'A4', 1),
        (11, 0, 'Bb4', .5), (11, .5, 'Eb5', .5), (11, 1, 'G5', 1), (11, 2, 'F5', .5), (11, 2.5, 'Eb5', .5), (11, 3, 'D5', 1),
        (12, 0, 'F5', 1), (12, 1, 'D5', .5), (12, 1.5, 'F5', .5), (12, 2, 'Bb5', 2),
        (13, 0, 'A5', 2), (13, 2, 'E5', 1), (13, 3, 'C#5', 1),
        (14, 0, 'D5', 1),
    ]
    for b, bt, name, d in mel:
        t0 = b * bar + bt * B
        dur = d * B * 0.9
        T.add(brass(mtof(nm(name)), dur, r, attack=0.03, release=0.2, bright=1.25), t0,
              gain=0.25, pan=0.08, verb=0.3)
        T.add(brass(mtof(nm(name) - 12), dur, r, attack=0.03, release=0.2), t0,
              gain=0.15, pan=-0.12, verb=0.3)

    for b in range(nb):
        t0 = b * bar
        for bt in [0, 1, 1.75, 2, 3, 3.5]:
            T.add(kick(r), t0 + bt * B, gain=0.75 if bt in (0, 2) else 0.6, verb=0.04)
        for bt in [1, 3]:
            T.add(snare(r), t0 + bt * B, gain=0.5, pan=0.05, verb=0.18)
        T.add(snare(r), t0 + 3.75 * B, gain=0.18, pan=0.05, verb=0.1)
        T.add(taiko(r, 70, 0.5), t0, gain=0.6, verb=0.3)
        T.add(taiko(r, 78, 0.4), t0 + 2 * B, gain=0.45, verb=0.3)
        # double-time toms (16ths) with accents
        for k in range(16):
            p = 150 if k % 2 == 0 else 118
            acc = [1, .35, .55, .35][k % 4]
            if b % 7 == 6 and k >= 8:             # fill: descending, louder
                p = 200 - 12 * (k - 8)
                acc = 0.7 + 0.04 * (k - 8)
            T.add(tom(r, p), t0 + k * B / 4, gain=0.3 * acc, pan=0.35 if k % 2 else -0.35, verb=0.25)
        for k in range(16):
            T.add(hat(r, 0.025), t0 + k * B / 4, gain=0.07 if k % 2 else 0.04, pan=0.3, verb=0.06)
        if b % 2 == 0:
            T.add(crash(r, 1.4), t0, gain=0.22, verb=0.3)
    # cymbal swells into bar 9 and into the loop restart
    T.add(swell(2 * bar, r), 6 * bar, gain=0.4, verb=0.3)
    T.add(swell(2 * bar, r), 12 * bar, gain=0.45, verb=0.3)
    T.add(riser(2 * bar, r), 12 * bar, gain=0.12, verb=0.3)
    return T.render(loop=True)


def track_victory():
    L = 20.0
    B = 0.75
    bar = 4 * B
    T = Track(L, seed=1401, tail=1.0, rt60=2.6)
    r = T.rng

    # 0-2 s: timpani roll + swell into the first chord
    tt = 0.0
    while tt < 1.97:
        v = 0.15 + 0.85 * (tt / 2.0) ** 2
        T.add(timpani(mtof(38), r, 0.6), tt, gain=0.32 * v, verb=0.4)
        tt += 0.055
    T.add(swell(2.0, r), 0.0, gain=0.25, verb=0.4)
    for m in [50, 57, 62, 66]:
        T.add(ensemble(mtof(m), 2.0, r, voices=4, cents=9, attack=1.8, curve=2.0, sustain=1.0,
                       release=0.3, cutoff=2000), 0.0, gain=0.06, verb=0.45)

    prog = [('D', 'M'), ('G', 'M'), ('E', 'm'), ('A', 'M')]
    for i, (root, q) in enumerate(prog):
        t0 = 2.0 + i * bar
        pc = NOTE[root]
        T.add(timpani(mtof(place(pc, 36)), r, 1.4), t0, gain=0.55, verb=0.4)
        if i == 0:
            T.add(crash(r, 2.0), t0, gain=0.35, verb=0.45)
            T.add(taiko(r, 66, 0.7), t0, gain=0.6, verb=0.4)
            T.add(kick(r), t0, gain=0.5, verb=0.1)
        for m in chord_notes(root, q, 50) + [place(pc, 38)]:
            T.add(ensemble(mtof(m), bar, r, voices=4, cents=9, attack=0.25, sustain=0.9,
                           release=0.6, cutoff=2600), t0, gain=0.08, verb=0.45)
        for m in chord_notes(root, q, 55):
            T.add(brass(mtof(m), bar * 0.95, r, attack=0.12, release=0.5, bright=0.9), t0,
                  gain=0.075, verb=0.4)
        for h in range(2):
            T.add(ensemble(mtof(place(pc, 33)), bar / 2 * 0.95, r, voices=3, cents=6, attack=0.05,
                           sustain=0.8, release=0.3, cutoff=900), t0 + h * bar / 2, gain=0.14, verb=0.3)
        ch = chord_notes(root, q, 62)
        ch = ch + [ch[0] + 12]
        apat = [0, 1, 2, 3, 2, 1, 2, 3]
        for k in range(8):
            T.add(pluck(mtof(ch[apat[k]]), B * 0.45, r, cutoff=2600), t0 + k * B / 2,
                  gain=0.06, pan=-0.4 if k % 2 else 0.4, verb=0.45)
    # timpani roll on A into the final chord
    tt = 2.0 + 3 * bar + 2 * B
    while tt < 13.97:
        v = 0.25 + 0.75 * (tt - 12.5) / 1.5
        T.add(timpani(mtof(33), r, 0.5), tt, gain=0.3 * v, verb=0.4)
        tt += 0.05

    mel = [
        (0, 0, 'A4', 1), (0, 1, 'D5', 1), (0, 2, 'F#5', 1.5), (0, 3.5, 'E5', .5),
        (1, 0, 'D5', 1), (1, 1, 'B4', 1), (1, 2, 'D5', 1.5), (1, 3.5, 'E5', .5),
        (2, 0, 'G5', 1.5), (2, 1.5, 'F#5', .5), (2, 2, 'E5', 1), (2, 3, 'B4', 1),
        (3, 0, 'C#5', 1), (3, 1, 'E5', 1), (3, 2, 'A5', 2),
        (4, 0, 'F#5', 7),
    ]
    for b, bt, name, d in mel:
        t0 = 2.0 + b * bar + bt * B
        dur = d * B * 0.95
        T.add(brass(mtof(nm(name)), dur, r, attack=0.05, release=0.5 if d < 4 else 1.5, bright=1.1),
              t0, gain=0.24, pan=0.08, verb=0.4)
        T.add(brass(mtof(nm(name) - 12), dur, r, attack=0.05, release=0.5 if d < 4 else 1.5), t0,
              gain=0.12, pan=-0.1, verb=0.4)

    # 14 s: final D major chord, sustained, fading
    tf = 14.0
    T.add(timpani(mtof(38), r, 1.8), tf, gain=0.6, verb=0.45)
    T.add(crash(r, 2.5), tf, gain=0.35, verb=0.5)
    T.add(taiko(r, 62, 0.8), tf, gain=0.5, verb=0.4)
    for m in [38, 50, 57, 62, 66, 69, 74]:
        T.add(ensemble(mtof(m), 5.0, r, voices=4, cents=9, attack=0.3, sustain=0.9, release=1.5,
                       cutoff=2600), tf, gain=0.075, verb=0.5)
    for m in [50, 57, 62]:
        T.add(brass(mtof(m), 4.5, r, attack=0.15, release=1.5, bright=0.9), tf, gain=0.09, verb=0.45)
    return T.render(loop=False)


def track_defeat():
    L = 20.0
    T = Track(L, seed=1501, tail=1.0, rt60=3.4)
    r = T.rng
    chords = [(0.0, 4.0, 'D', 'm'), (4.0, 4.0, 'Bb', 'M'), (8.0, 4.0, 'G', 'm'),
              (12.0, 2.0, 'A', 'sus4'), (14.0, 2.0, 'A', 'M'), (16.0, 4.0, 'D', 'm')]
    for t0, d, root, q in chords:
        pc = NOTE[root]
        for m in chord_notes(root, q, 45):
            T.add(ensemble(mtof(m), d, r, voices=4, cents=11, attack=1.2, sustain=0.9, release=1.5,
                           cutoff=1100, vib_depth=0.003), t0, gain=0.09, verb=0.5)
        T.add(ensemble(mtof(place(pc, 31)), d, r, voices=3, cents=8, attack=0.8, sustain=0.9,
                       release=1.5, cutoff=600), t0, gain=0.14, verb=0.35)
    mel = [(0.5, 'A3', 2.5), (3.0, 'G3', 1.0), (4.0, 'F3', 2.5), (6.5, 'D3', 1.5),
           (8.0, 'Bb3', 2.5), (10.5, 'A3', 1.5), (12.0, 'G3', 2.0), (14.0, 'E3', 2.0),
           (16.0, 'D3', 3.0)]
    for t0, name, d in mel:
        T.add(ensemble(mtof(nm(name)), d * 0.95, r, voices=2, cents=5, attack=0.35, sustain=0.85,
                       release=0.9, cutoff=1700, vib_depth=0.005, vib_rate=5.0, spread=0.3),
              t0, gain=0.17, pan=0.1, verb=0.45)
    # distant bells / gongs
    T.add(lp(gong(55.0, r, 7.0), 2500), 0.0, gain=0.4, verb=0.7)
    T.add(lp(bell(mtof(50), r, 6.0), 3000), 8.0, gain=0.25, pan=-0.2, verb=0.75)
    T.add(lp(gong(55.0, r, 7.0), 2500), 16.0, gain=0.32, verb=0.7)
    for tt, g in [(0.0, 0.3), (8.0, 0.2), (16.0, 0.25)]:
        T.add(timpani(mtof(38), r, 1.6), tt, gain=g, verb=0.5)
    return T.render(loop=False)


TRACKS = [
    # name, renderer, loop, target RMS dBFS, fade-out seconds
    ('BGM_Prologue', track_prologue, False, -18.0, 2.0),
    ('BGM_Battle', track_battle, True, -13.5, 0.0),
    ('BGM_Enraged', track_enraged, True, -13.0, 0.0),
    ('BGM_Victory', track_victory, False, -15.5, 3.0),
    ('BGM_Defeat', track_defeat, False, -16.0, 4.0),
]


def main():
    if len(sys.argv) < 2:
        print('usage: python3 make_bgm.py <out_dir>')
        sys.exit(1)
    out_dir = sys.argv[1]
    os.makedirs(out_dir, exist_ok=True)
    for name, fn, loop, target, fade in TRACKS:
        x = fn()
        y = master(x, loop, target, fade_out=fade)
        path = os.path.join(out_dir, name + '.wav')
        write_wav(path, y)
        print('%-14s %6.2f s  peak %6.2f dBFS  rms %6.2f dBFS  %s' % (
            name, y.shape[1] / SR, 20 * np.log10(np.max(np.abs(y))), rms_db(y),
            'loop' if loop else 'one-shot'))


if __name__ == '__main__':
    main()

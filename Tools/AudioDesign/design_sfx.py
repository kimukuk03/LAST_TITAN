"""
LAST TITAN Revision18 - sound design from CC0 recordings (no oscillator synthesis).
Every output is edited from downloaded recordings / sample packs: trimmed, layered, pitched (tape-style resample:
lower = bigger), filtered, faded, given a short algorithmic room tail (convolution with decaying noise), normalised.
Writes 44.1 kHz mono 16-bit WAVs + sources.json (which source files each output uses) for AUDIO_CREDITS.md.
Usage: design_sfx.py <source root> <output dir>
"""
import sys, os, json, glob
import numpy as np
import miniaudio
from scipy.signal import butter, sosfiltfilt, fftconvolve
from scipy.io import wavfile

sys.stdout.reconfigure(encoding="utf-8")
SR = 44100
SRC, OUT = sys.argv[1], sys.argv[2]
os.makedirs(OUT, exist_ok=True)
rng = np.random.default_rng(1818)
manifest = {}
_cache = {}

def P(rel):
    hits = glob.glob(os.path.join(SRC, rel), recursive=True)
    if not hits: raise FileNotFoundError(rel)
    return hits[0]

def load(rel):
    p = P(rel)
    if p not in _cache:
        d = miniaudio.decode_file(p, output_format=miniaudio.SampleFormat.FLOAT32, nchannels=1, sample_rate=SR)
        _cache[p] = np.frombuffer(d.samples, dtype=np.float32).astype(np.float64)
    return _cache[p].copy(), os.path.relpath(p, SRC).replace("\\", "/")

def pitch(x, r):
    """tape-style resample: r < 1 lowers pitch and lengthens (bigger body)."""
    if abs(r - 1) < 1e-4: return x
    n = int(len(x) / r)
    return np.interp(np.arange(n) * r, np.arange(len(x)), x)

def filt(x, kind, fc, order=4):
    sos = butter(order, fc, btype=kind, fs=SR, output="sos")
    return sosfiltfilt(sos, x)

def fade(x, fin=0.002, fout=0.05):
    x = x.copy()
    a, b = int(fin * SR), int(fout * SR)
    if a > 0: x[:a] *= np.linspace(0, 1, a)
    if b > 0 and b < len(x): x[-b:] *= np.linspace(1, 0, b) ** 2
    return x

def cut(x, t0, dur, fin=0.002, fout=0.05):
    a = max(0, int(t0 * SR)); b = min(len(x), a + int(dur * SR))
    return fade(x[a:b], fin, min(fout, (b - a) / SR * 0.9))

def env_onsets(x, min_gap=0.05, rel=0.25):
    e = np.convolve(np.abs(x), np.ones(88) / 88, "same")
    thr = e.max() * rel
    ons, last = [], -1e9
    for i in range(1, len(e)):
        if e[i] > thr and e[i - 1] <= thr and (i - last) > min_gap * SR:
            ons.append(i); last = i
    return ons

def shots(rel, n, length=0.25, rel_thr=0.25):
    x, src = load(rel)
    ons = env_onsets(x, 0.05, rel_thr)
    peaks = sorted(((np.abs(x[o:o + 400]).max(), o) for o in ons), reverse=True)[:n]
    return [fade(x[max(0, o - 90): o - 90 + int(length * SR)], 0.001, length * 0.7) for _, o in sorted(peaks, key=lambda t: t[1])], src

def reverb(x, t60=1.2, mix=0.25, pre=0.02, lp=4000):
    n = int(t60 * SR)
    ir = rng.standard_normal(n) * np.exp(-6.91 * np.arange(n) / n)
    ir = filt(ir, "low", lp, 2)
    ir /= np.sqrt(np.sum(ir ** 2)) + 1e-9
    wet = fftconvolve(np.concatenate([np.zeros(int(pre * SR)), x]), ir)[: len(x) + n]
    dry = np.concatenate([x, np.zeros(len(wet) - len(x))])
    return dry * (1 - mix) + wet * mix * 0.6

def mix(parts):
    """parts: (signal, offset_s, gain_db)"""
    end = max(int(o * SR) + len(s) for s, o, _ in parts)
    y = np.zeros(end)
    for s, o, g in parts:
        a = int(o * SR); y[a:a + len(s)] += s * 10 ** (g / 20)
    return y

def norm(x, peak_db=-1.0):
    return x / (np.max(np.abs(x)) + 1e-9) * 10 ** (peak_db / 20)

def trim_tail(x, floor_db=-60):
    e = np.abs(x); thr = e.max() * 10 ** (floor_db / 20)
    idx = np.where(e > thr)[0]
    return x[: idx[-1] + 1] if len(idx) else x

def write(name, x, sources, peak_db=-1.0, loop=False):
    x = norm(x if loop else fade(trim_tail(x), 0.0005, 0.03), peak_db)
    wavfile.write(os.path.join(OUT, name + ".wav"), SR, (np.clip(x, -1, 1) * 32767).astype(np.int16))
    manifest[name] = sorted(set(sources))
    print(f"{name:28s} {len(x)/SR:5.2f}s  <- {', '.join(sorted(set(sources)))[:150]}")

# ============================================================ robot weapons
ak, s_ak = [], set()
for f in ("firearm/**/AK-47/C_29P.wav", "firearm/**/AK-47/C_31P.wav", "firearm/**/AK-47/C_36P.wav", "firearm/**/AK-47/C_27P.wav"):
    s, src = shots(f, 4, 0.30); ak += s; s_ak.add(src)
pp, s_pp = [], set()
for f in ("firearm/**/PPSh/P_16P.wav", "firearm/**/PPSh/P_22P.wav", "firearm/**/PPSh/P_34P.wav"):
    s, src = shots(f, 4, 0.20); pp += s; s_pp.add(src)
sg, s_sg = [], set()
for f in ("firearm/**/Mossberg/N_26P.wav", "firearm/**/Nova/O_17P.wav", "firearm/**/Nova/O_21P.wav", "firearm/**/Mossberg/N_30P.wav"):
    s, src = shots(f, 2, 0.9); sg += s; s_sg.add(src)

# minigun: 24 rounds/s as ONE seamless 1 s loop (recorded rifle / SMG reports, each shortened to a hard crack,
# a little lower for the big six-barrel gun, plus a low shotgun body under every round)
def crack(s, pitch_r, dur=0.07):
    s = pitch(s, pitch_r)[: int(dur * SR)]
    env = np.exp(-np.maximum(0, np.arange(len(s)) - 0.006 * SR) / (0.016 * SR))
    return s * env

body_src = [filt(pitch(b, 0.8), "low", 220)[: int(0.09 * SR)] for b in sg[:3]]
loop = np.zeros(SR)
step = SR / 24.0
for k in range(24):
    src_shot = (pp + ak)[k % len(pp + ak)]
    c = crack(src_shot, rng.uniform(0.86, 0.96)) * 10 ** (rng.uniform(-1.5, 0.5) / 20)
    b = body_src[k % len(body_src)] * np.exp(-np.arange(len(body_src[k % len(body_src)])) / (0.025 * SR)) * 0.55
    for sig in (c, b):
        a = int(k * step)
        idx = (a + np.arange(len(sig))) % SR          # circular: the loop seam is seamless
        np.add.at(loop, idx, sig)
loop = filt(loop, "high", 45, 2)
write("SFX_Minigun_Loop", loop, list(s_ak | s_pp | s_sg), -3.0, loop=True)

# spin-up: rounds accelerate 140 -> 42 ms with a mechanical clunk; spin-down: rounds slow, then a metal rattle
clunk, s_clunk = load("metal_wood100/**/metal_close_01.ogg")
rattle, s_rat = load("metal_wood100/**/metal_spring_02.ogg")
clank, s_clank = load("breaking75/**/bfh1_metal_hit_05.ogg")
def burst(intervals, gains, pool):
    parts, t = [], 0.0
    for i, (dt, g) in enumerate(zip(intervals, gains)):
        parts.append((crack(pool[i % len(pool)], rng.uniform(0.86, 0.95), 0.08), t, g)); t += dt
    return parts, t
iv = np.geomspace(0.14, 0.042, 9); gs = np.linspace(-8, 0, 9)
parts, t = burst(iv, gs, pp + ak)
write("SFX_Minigun_Start", mix([(filt(pitch(clunk, 0.7), "low", 3000), 0.0, -4)] + parts), [s_clunk] + list(s_pp | s_ak))
iv = np.geomspace(0.045, 0.16, 6); gs = np.linspace(0, -9, 6)
parts, t = burst(iv, gs, pp + ak)
write("SFX_Minigun_Stop", mix(parts + [(pitch(rattle, 0.55), t, -10), (pitch(clank, 0.6), t + 0.02, -8)]), [s_rat, s_clank] + list(s_pp | s_ak))

for i, s in enumerate(ak[:3]):
    write(f"SFX_Shot_{i+1}", reverb(pitch(s, 0.92), 0.6, 0.15), list(s_ak))

# rounds hitting a wall: rock / concrete hit + a few chips falling
hits = ["breaking75/**/bfh1_rock_hit_01.ogg", "breaking75/**/bfh1_hit_01.ogg", "breaking75/**/bfh1_hit_03.ogg", "breaking75/**/bfh1_hit_05.ogg"]
chips = ["breaking75/**/bfh1_rock_falling_04.ogg", "breaking75/**/bfh1_rock_falling_07.ogg", "breaking75/**/bfh1_rock_falling_08.ogg"]
for i, h in enumerate(hits):
    a, sa = load(h); b, sb = load(chips[i % len(chips)])
    y = mix([(pitch(a, rng.uniform(0.78, 0.9)), 0, 0), (pitch(b, 0.9), 0.03, -10)])
    write(f"SFX_BulletHit_{i+1}", filt(y, "high", 160)[: int(0.45 * SR)], [sa, sb])

# ============================================================ 20 cm cannon
lfe, s_lfe = load("combat150/**/low_frequency_explosion_001*.wav")
lfe2, s_lfe2 = load("combat150/**/low_frequency_explosion_000*.wav")
crunch = [load(f"combat150/**/explosion_crunch_00{k}*.wav") for k in (0, 1, 3)]
for i in range(4):
    core = pitch(sg[i % len(sg)], rng.uniform(0.5, 0.58))           # recorded shotgun blast, an octave down
    cr, scr = crunch[i % 3]
    y = mix([(core, 0, 0), (lfe if i % 2 == 0 else lfe2[: int(1.2 * SR)], 0.005, -2), (pitch(cr, 0.8), 0.01, -5)])
    write(f"SFX_Cannon_Boom_{i+1}", reverb(y, 1.3, 0.28, 0.02, 3000), list(s_sg) + [s_lfe, s_lfe2, scr])
for i in range(2):
    y = filt(pitch(sg[i], 0.45), "low", 600)
    tail = reverb(np.concatenate([np.zeros(int(0.12 * SR)), y]), 2.6, 0.92, 0.05, 1500)
    write(f"SFX_Cannon_Tail_{i+1}", tail, list(s_sg))
cas = ["breaking75/**/bfh1_metal_falling_01.ogg", "breaking75/**/bfh1_metal_falling_03.ogg", "metal_wood100/**/metal_falling_02.ogg"]
for i, c in enumerate(cas):
    a, sa = load(c)
    write(f"SFX_Casing_{i+1}", pitch(a, rng.uniform(0.72, 0.82))[: int(0.9 * SR)], [sa])

# ============================================================ heavy hits / Q / punches / parry / steps
heavy = sorted(glob.glob(os.path.join(SRC, "combat150/**/impact_punch_heavy_*.wav"), recursive=True))
mhit, s_mh = load("breaking75/**/bfh1_metal_hit_05.ogg")
slam, s_slam = load("metal_wood100/**/metal_slam_01.ogg")
for i in range(4):
    a, sa = load(os.path.relpath(heavy[i], SRC))
    y = mix([(pitch(a, 0.7), 0, 0), (pitch(mhit if i % 2 == 0 else slam, 0.65), 0.004, -7), (lfe[: int(0.5 * SR)], 0.0, -9)])
    write(f"SFX_Heavy_{i+1}", reverb(y, 0.8, 0.18), [sa, s_mh, s_slam, s_lfe])
med = sorted(glob.glob(os.path.join(SRC, "combat150/**/impact_punch_medium_*.wav"), recursive=True))
mh3, s_mh3 = load("metal_wood100/**/metal_hit_03.ogg")
for i in range(3):
    a, sa = load(os.path.relpath(med[i], SRC))
    write(f"SFX_Punch_{i+1}", mix([(pitch(a, 0.8), 0, 0), (pitch(mh3, 0.75), 0.003, -10)]), [sa, s_mh3])
for i, c in enumerate(("breaking75/**/bfh1_metal_hit_02.ogg", "breaking75/**/bfh1_metal_hit_04.ogg")):
    a, sa = load(c); r, sr_ = load("metal_wood100/**/metal_sheet_03.ogg")
    write(f"SFX_Parry_{i+1}", reverb(mix([(pitch(a, 0.85), 0, 0), (pitch(r, 0.8), 0.01, -6)]), 1.0, 0.3), [sa, sr_])
stomp, s_st = load("creature80_2/**/stomp_01.ogg")
for i in range(3):
    y = mix([(pitch(stomp, rng.uniform(0.7, 0.8)), 0, 0), (pitch(slam, rng.uniform(0.55, 0.62)), 0.006, -8)])
    write(f"SFX_Step_{i+1}", filt(y, "low", 2500), [s_st, s_slam])

# ============================================================ destruction
rb = [load(f"breaking75/**/bfh1_rock_breaking_0{k}.ogg") for k in (1, 2, 3)]
rf = [load(f"breaking75/**/bfh1_rock_falling_0{k}.ogg") for k in range(1, 10)]
wb = [load(f"metal_wood100/**/wood_breaking_0{k}.ogg") for k in (1, 2)]
hit2, s_h2 = load("breaking75/**/bfh1_hit_02.ogg")
for i in range(4):   # a building section giving way: crack + many falling chunks + low rumble
    parts = [(pitch(rb[i % 3][0], 0.62), 0, 0), (pitch(wb[i % 2][0], 0.5), 0.05, -8), (pitch(lfe2, 0.9), 0.0, -3)]
    srcs = [rb[i % 3][1], wb[i % 2][1], s_lfe2]
    for k in range(7):
        x, s = rf[rng.integers(0, 9)]
        parts.append((pitch(x, rng.uniform(0.6, 0.78)), rng.uniform(0.15, 1.6), rng.uniform(-9, -3))); srcs.append(s)
    write(f"SFX_Crash_{i+1}", reverb(mix(parts), 1.2, 0.22, 0.02, 3500), srcs)
for i in range(4):   # chunks tumbling
    parts, srcs = [], []
    for k in range(5):
        x, s = rf[rng.integers(0, 9)]
        parts.append((pitch(x, rng.uniform(0.75, 0.9)), rng.uniform(0, 0.8), rng.uniform(-6, 0))); srcs.append(s)
    parts.append((pitch(hit2, 0.7), 0.0, -6)); srcs.append(s_h2)
    write(f"SFX_Crumble_{i+1}", reverb(mix(parts), 0.8, 0.15), srcs)
for i in range(4):   # one small piece landing (many at once stay quiet: priority 0 + rubble attenuation)
    x, s = rf[(i * 2 + 3) % 9]
    write(f"SFX_RubbleSmall_{i+1}", filt(pitch(x, rng.uniform(0.88, 1.0)), "high", 180), [s])
for i in range(4):   # ground impact: kaiju foot / slam / landing
    x, s = rf[i + 1]
    y = mix([(pitch(stomp, rng.uniform(0.55, 0.65)), 0, 0), (lfe[: int(0.7 * SR)], 0.0, -4), (pitch(hit2, 0.6), 0.0, -6), (pitch(x, 0.7), 0.03, -10)])
    write(f"SFX_Thump_{i+1}", reverb(y, 0.9, 0.18, 0.01, 2500), [s_st, s_lfe, s_h2, s])

# ============================================================ kaiju (biological - never mechanical)
growl = [load(f"monsters_or_beasts/**/Beast Growl {k}.wav") for k in (2, 3, 4, 5)]
roars = [load(f"creature80*/**/roar_0{k}.ogg") for k in (2, 4, 5, 6)]
demon, s_dm = load("monsters_or_beasts/**/Demon Growl.wav")
for i in range(4):
    g, sg_ = growl[i]; r, sr_ = roars[i]
    base = pitch(g, rng.uniform(0.66, 0.74))
    top = pitch(r, rng.uniform(0.52, 0.6))
    y = mix([(base, 0, 0), (top, 0.08, -3), (pitch(demon, 0.78)[: int(2.5 * SR)], 0.15, -9)])
    y = y + filt(y, "low", 220) * 0.6          # chest weight
    write(f"SFX_Roar_{i+1}", reverb(y, 1.6, 0.25, 0.03, 3000), [sg_, sr_, s_dm])
grunts = [load(f"creature80/**/grunt_0{k}.ogg") for k in (1, 2, 3)]
hurts = [load(f"creature80/**/hurt_0{k}.ogg") for k in (3, 4, 5)]
for i in range(3):
    g, s1 = grunts[i]; h, s2 = hurts[i]
    y = mix([(pitch(g, 0.55), 0, 0), (pitch(h, 0.5), 0.03, -6)])
    write(f"SFX_KaijuHurt_{i+1}", reverb(y + filt(y, "low", 200) * 0.5, 1.0, 0.2), [s1, s2])
sw = {k: load(f"swishes/**/swish-{k}.wav") for k in (1, 3, 7, 8)}
for i, (a, b) in enumerate(((3, 8), (7, 1), (1, 3))):
    (x1, s1), (x2, s2) = sw[a], sw[b]
    y = mix([(pitch(x1, 0.42), 0, 0), (pitch(x2, 0.5), 0.02, -4)])
    write(f"SFX_Swing_{i+1}", filt(y, "high", 50), [s1, s2])

# ============================================================ boosters / missiles / beam
eng, s_eng = load("rocket_engine.wav")
bst, s_bst = load("boost_ez.mp3")
pop, s_pop = load("explosion2_ez.ogg")
for i, r in enumerate((0.72, 0.62)):
    y = mix([(pitch(bst, r), 0, 0), (cut(eng, 1.25, 0.9, 0.05, 0.4), 0.02, -3), (filt(pop, "low", 900), 0.0, -9)])
    write(f"SFX_Thruster_{i+1}", y, [s_bst, s_eng, s_pop])
seg = eng[int(1.8 * SR): int(4.6 * SR)]
xf = int(0.35 * SR)                                   # equal-power crossfade of the ends -> seamless loop
w = np.sin(np.linspace(0, np.pi / 2, xf)) ** 2
lp_ = seg[: len(seg) - xf].copy(); lp_[:xf] = seg[:xf] * w + seg[-xf:] * (1 - w)
write("SFX_Boost_Loop", lp_, [s_eng], -2.0, loop=True)
tailseg = eng[int(3.0 * SR): int(4.4 * SR)]
ratio = np.linspace(1.0, 0.55, len(tailseg))          # thrust dying: pitch slides down, then silence
pos = np.cumsum(ratio); pos = pos[pos < len(tailseg) - 1]
stop = np.interp(pos, np.arange(len(tailseg)), tailseg) * np.linspace(1, 0, len(pos)) ** 1.5
write("SFX_Boost_Stop", stop, [s_eng])
for i, r in enumerate((0.95, 1.08)):
    y = mix([(pitch(bst, r), 0, 0), (cut(eng, 1.3, 0.35, 0.01, 0.25), 0.0, -8)])
    write(f"SFX_Missile_{i+1}", y, [s_bst, s_eng])
beam, s_beam = load("combat150/**/Laser Beam 4_s09.wav")
seg = beam[int(3.0 * SR): int(9.0 * SR)]
lp_ = seg[: len(seg) - xf].copy(); lp_[:xf] = seg[:xf] * w + seg[-xf:] * (1 - w)
write("SFX_Beam_Loop", lp_, [s_beam], -2.0, loop=True)

with open(os.path.join(OUT, "sources.json"), "w", encoding="utf-8") as f:
    json.dump(manifest, f, indent=1, ensure_ascii=False)
print("done", len(manifest), "files")

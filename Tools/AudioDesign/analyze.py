"""Objective features of audio files (no listening possible): duration, loudness, tempo, brightness, low end,
distortion-like flatness, dynamic arc. Usage: analyze.py <dir>"""
import sys, os, glob
import numpy as np
import miniaudio
sys.stdout.reconfigure(encoding="utf-8")

def load(path):
    d = miniaudio.decode_file(path, output_format=miniaudio.SampleFormat.FLOAT32, nchannels=1, sample_rate=22050)
    return np.frombuffer(d.samples, dtype=np.float32).copy(), 22050

def tempo(x, sr):
    hop = 512
    frames = len(x) // hop
    env = np.array([np.sum(np.abs(np.diff(np.abs(np.fft.rfft(x[i*hop:i*hop+1024] * np.hanning(1024)))))) if i*hop+1024 <= len(x) else 0 for i in range(0, frames)])
    # spectral flux onset envelope
    S = np.abs(np.array([np.fft.rfft(x[i*hop:i*hop+1024] * np.hanning(1024)) for i in range(frames - 2)]))
    flux = np.maximum(0, np.diff(S, axis=0)).sum(1)
    flux -= flux.mean()
    ac = np.correlate(flux, flux, 'full')[len(flux)-1:]
    fps = sr / hop
    lo, hi = int(fps * 60 / 220), int(fps * 60 / 60)
    lag = lo + np.argmax(ac[lo:hi])
    return 60 * fps / lag

for f in sorted(glob.glob(os.path.join(sys.argv[1], "*"))):
    try:
        x, sr = load(f)
    except Exception as e:
        print(os.path.basename(f), "DECODE ERR", e); continue
    dur = len(x) / sr
    rms = np.sqrt(np.mean(x**2)) + 1e-9
    peak = np.max(np.abs(x)) + 1e-9
    spec = np.abs(np.fft.rfft(x[: sr * 60] if len(x) > sr * 60 else x))
    fr = np.fft.rfftfreq(min(len(x), sr * 60), 1 / sr)
    cent = np.sum(fr * spec) / np.sum(spec)
    low = np.sum(spec[fr < 150] ** 2) / np.sum(spec ** 2)
    band = spec[(fr > 1000) & (fr < 4000)] + 1e-9
    flat = np.exp(np.mean(np.log(band))) / np.mean(band)  # higher = noisier / more distorted texture
    seg = np.array_split(x, 10)
    arc = [20 * np.log10(np.sqrt(np.mean(s**2)) + 1e-9) for s in seg]
    bpm = tempo(x[: sr * 45], sr)
    print(f"{os.path.basename(f):26s} {dur:6.1f}s  rms {20*np.log10(rms):6.1f} dB  crest {20*np.log10(peak/rms):4.1f}  "
          f"bpm~{bpm:5.0f}  cent {cent:5.0f}Hz  low {low*100:4.1f}%  flat {flat:.3f}  arc {' '.join(f'{a:.0f}' for a in arc)}")

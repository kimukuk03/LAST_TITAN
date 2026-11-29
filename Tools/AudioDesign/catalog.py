"""Measured character of short SFX files: duration, loudness, brightness (spectral centroid), low-end share,
attack time (to peak) and decay (time to -30 dB). Usage: catalog.py <glob>..."""
import sys, glob, os
import numpy as np
import miniaudio
sys.stdout.reconfigure(encoding="utf-8")

def load(path, sr=44100):
    d = miniaudio.decode_file(path, output_format=miniaudio.SampleFormat.FLOAT32, nchannels=1, sample_rate=sr)
    return np.frombuffer(d.samples, dtype=np.float32).copy()

for pat in sys.argv[1:]:
    for f in sorted(glob.glob(pat)):
        if os.path.basename(f).startswith("._"): continue
        try: x = load(f)
        except Exception as e: print(f"{os.path.basename(f):48s} ERR {e}"); continue
        sr = 44100
        if len(x) < 64: continue
        a = np.abs(x); pk = a.max() + 1e-9
        env = np.convolve(a, np.ones(441) / 441, 'same')
        ipk = int(np.argmax(env))
        below = np.where(env[ipk:] < env[ipk] * 0.0316)[0]
        dec = (below[0] / sr) if len(below) else (len(x) - ipk) / sr
        spec = np.abs(np.fft.rfft(x)); fr = np.fft.rfftfreq(len(x), 1 / sr)
        cent = (fr * spec).sum() / (spec.sum() + 1e-9)
        low = (spec[fr < 200] ** 2).sum() / ((spec ** 2).sum() + 1e-9)
        rms = 20 * np.log10(np.sqrt(np.mean(x ** 2)) + 1e-9)
        print(f"{os.path.basename(f)[:48]:48s} {len(x)/sr:5.2f}s pk{20*np.log10(pk):5.1f} rms{rms:6.1f} cent{cent:6.0f} low{low*100:5.1f}% atk{ipk/sr*1000:5.0f}ms dec{dec:5.2f}s")

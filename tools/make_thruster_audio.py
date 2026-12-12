"""Writes the placeholder thruster loops in assets/audio/.

python3 tools/make_thruster_audio.py

Each sound is noise shaped in the frequency domain with random phases, so the
inverse FFT is exactly periodic: the file loops with no click. Replace the
files with real recordings any time; Ship.cs only needs two seamless loops.
"""
import os
import wave
import numpy as np

RATE = 22050
SECONDS = 4.0
OUT = os.path.join(os.path.dirname(__file__), "..", "assets", "audio")


def shaped_noise(gain_of_freq, seed):
    n = int(RATE * SECONDS)
    freqs = np.fft.rfftfreq(n, 1 / RATE)
    rng = np.random.default_rng(seed)
    spectrum = gain_of_freq(freqs) * np.exp(2j * np.pi * rng.random(len(freqs)))
    spectrum[0] = 0
    x = np.fft.irfft(spectrum, n)
    return x / np.max(np.abs(x))


def write(name, x, peak):
    x = (x * peak * 32767).astype(np.int16)
    with wave.open(os.path.join(OUT, name), "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(RATE)
        w.writeframes(x.tobytes())


def rumble_gain(f):
    # Deep engine roar: brown-ish noise below ~180 Hz, with a soft hum at 48 Hz and its harmonics.
    g = 1 / np.maximum(f, 20) * np.exp(-((f / 180) ** 2))
    for h, a in ((48, 6.0), (96, 3.0), (144, 1.5)):
        g += a * np.exp(-(((f - h) / 2.5) ** 2)) / 48
    return g


def hiss_gain(f):
    # Exhaust hiss for boost: a band around 1.5-5 kHz.
    return np.exp(-(((f - 3000) / 1800) ** 2))


if __name__ == "__main__":
    os.makedirs(OUT, exist_ok=True)
    write("thruster_rumble.wav", shaped_noise(rumble_gain, 1), 0.9)
    write("thruster_hiss.wav", shaped_noise(hiss_gain, 2), 0.6)
    print("wrote", sorted(os.listdir(OUT)))

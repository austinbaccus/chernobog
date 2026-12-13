"""Writes the placeholder reactor and weapon sounds in assets/audio/.

python3 tools/make_effect_audio.py

reactor_hum.wav is a seamless 4 s loop (every tone fits the loop a whole
number of times); explosion.wav, torpedo_launch.wav and door_hiss.wav play once. Replace
them with real recordings any time.
"""
import os
import wave
import numpy as np

RATE = 22050
OUT = os.path.join(os.path.dirname(__file__), "..", "assets", "audio")


def write(name, x, peak):
    x = x / np.max(np.abs(x))
    x = (x * peak * 32767).astype(np.int16)
    with wave.open(os.path.join(OUT, name), "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(RATE)
        w.writeframes(x.tobytes())


def lowpassed_noise(n, cutoff, seed):
    freqs = np.fft.rfftfreq(n, 1 / RATE)
    rng = np.random.default_rng(seed)
    spectrum = np.exp(-((freqs / cutoff) ** 2)) * np.exp(2j * np.pi * rng.random(len(freqs)))
    spectrum[0] = 0
    return np.fft.irfft(spectrum, n)


def reactor_hum():
    # A mains-like hum: 55 Hz and harmonics, with a second tone half a hertz
    # away so it throbs once every two seconds.
    t = np.arange(int(RATE * 4.0)) / RATE
    x = np.zeros_like(t)
    for f, a in ((55, 1.0), (55.5, 0.8), (110, 0.5), (165, 0.25), (220, 0.12), (330, 0.05)):
        x += a * np.sin(2 * np.pi * f * t)
    return x + 0.08 * lowpassed_noise(len(t), 600, 3) / 0.02


def explosion():
    n = int(RATE * 1.8)
    t = np.arange(n) / RATE
    boom = lowpassed_noise(n, 220, 4)
    crack = lowpassed_noise(n, 2500, 5)
    return boom / np.max(np.abs(boom)) * np.exp(-t * 2.5) + 0.5 * crack / np.max(np.abs(crack)) * np.exp(-t * 14)


def torpedo_launch():
    n = int(RATE * 0.7)
    t = np.arange(n) / RATE
    hiss = lowpassed_noise(n, 3000, 6)
    thump = np.sin(2 * np.pi * 70 * t) * np.exp(-t * 18)
    return hiss / np.max(np.abs(hiss)) * np.minimum(t * 30, 1) * np.exp(-t * 5) + 0.8 * thump


def door_hiss():
    # A short breath of air: band of noise around 2-6 kHz, quick in, slower out.
    n = int(RATE * 0.45)
    t = np.arange(n) / RATE
    freqs = np.fft.rfftfreq(n, 1 / RATE)
    rng = np.random.default_rng(7)
    spectrum = np.exp(-(((freqs - 4000) / 2200) ** 2)) * np.exp(2j * np.pi * rng.random(len(freqs)))
    spectrum[0] = 0
    return np.fft.irfft(spectrum, n) * np.minimum(t * 60, 1) * np.exp(-t * 9)


if __name__ == "__main__":
    os.makedirs(OUT, exist_ok=True)
    write("reactor_hum.wav", reactor_hum(), 0.8)
    write("explosion.wav", explosion(), 0.95)
    write("torpedo_launch.wav", torpedo_launch(), 0.8)
    write("door_hiss.wav", door_hiss(), 0.6)
    print("wrote", sorted(os.listdir(OUT)))

"""Makes Kairos's own sound effects: python tools/make-sounds.py [folder]

Twenty short sounds for the editor's Sound tab, written as 48 kHz 16-bit one-channel WAV files into
src/Kairos/Assets/Sounds (or the folder given). Python's standard library only, nothing downloaded, and the same bytes
every run (every random number comes from a fixed seed): KairosSoundsTests runs this and compares.
"""
import math
import os
import random
import struct
import sys
import wave

RATE = 48000
PEAK = 0.89  # about 1 dB under full scale
EDGE = 0.002  # seconds of fade at both ends: no sound starts or stops with a click
TAU = 2 * math.pi


def count(seconds):
    return int(RATE * seconds)


def noise(n, rng):
    return [rng.random() * 2 - 1 for _ in range(n)]


def sweep(n, f0, f1, curve=1.0):
    """A sine gliding from f0 to f1 Hz over n samples (by ratio, so it sounds even), its phase unbroken."""
    out, phase = [], 0.0
    for i in range(n):
        phase += TAU * f0 * (f1 / f0) ** ((i / n) ** curve) / RATE
        out.append(math.sin(phase))
    return out


def lowpass(x, hz):
    """One pole; hz is a number, or a function of the place in the sound (0..1)."""
    y, out, n = 0.0, [], len(x)
    for i, v in enumerate(x):
        y += (1 - math.exp(-TAU * (hz(i / n) if callable(hz) else hz) / RATE)) * (v - y)
        out.append(y)
    return out


def highpass(x, hz):
    return [v - low for v, low in zip(x, lowpass(x, hz))]


def decay(x, tau, attack=0.001):
    return [v * min(1.0, i / (attack * RATE)) * math.exp(-i / (tau * RATE)) for i, v in enumerate(x)]


def shaped(x, level):
    """x at the level a function of the place in the sound (0..1) gives."""
    return [v * level(i / len(x)) for i, v in enumerate(x)]


def gained(x, gain):
    return [v * gain for v in x]


def squashed(x, drive):
    return [math.tanh(v * drive) for v in x]


def mixed(seconds, *parts):
    """The parts (start in seconds, samples) added up in a sound this long."""
    out = [0.0] * count(seconds)
    for start, part in parts:
        at = count(start)
        for i, v in enumerate(part[:len(out) - at]):
            out[at + i] += v
    return out


def bell(p):
    return math.sin(math.pi * p) ** 2


def air(rng, seconds, low, high, level=bell):
    """Wind going by: noise in a band that opens and closes with its level."""
    band = lambda p: low + (high - low) * level(p)
    return shaped(highpass(lowpass(lowpass(noise(count(seconds), rng), band), band), lambda p: band(p) / 4), level)


def note(hz, seconds, tau, overtones=(1.0,)):
    n = count(seconds)
    return decay([sum(a * math.sin(TAU * hz * (k + 1) * i / RATE) for k, a in enumerate(overtones)) for i in range(n)], tau, 0.003)


def buzz(hz, seconds):
    n = count(seconds)
    return shaped(lowpass(squashed(sweep(n, hz, hz), 1.5), 1800), lambda p: min(1.0, p * n / 240, (1 - p) * n / 240))


def whoosh(rng):
    return air(rng, 0.7, 400, 6000)


def whoosh_low(rng):
    return air(rng, 0.9, 80, 900)


def pop(rng):
    return decay(sweep(count(0.12), 700, 180), 0.025)


def click(rng):
    n = count(0.03)
    return mixed(0.03, (0, decay(highpass(noise(n, rng), 1500), 0.003, 0.0002)), (0, gained(decay(sweep(n, 2400, 2400), 0.004, 0.0002), 0.6)))


def ding(rng):
    return note(1318.5, 1.6, 0.4, (1.0, 0.35, 0.15, 0.06))


def hit(rng):
    n = count(0.4)
    return squashed(mixed(0.4, (0, decay(sweep(n, 180, 55), 0.08)), (0, gained(decay(lowpass(noise(n, rng), 2500), 0.02), 0.7))), 1.5)


def boom(rng):
    n = count(2.0)
    return squashed(mixed(2.0, (0, decay(sweep(n, 90, 30, 0.5), 0.5)), (0, gained(decay(lowpass(noise(n, rng), 300), 0.35), 1.5))), 2)


def riser(rng):
    n = count(2.5)
    hiss = highpass(lowpass(noise(n, rng), lambda p: 500 + 7500 * p * p), 400)
    return shaped(mixed(2.5, (0, gained(sweep(n, 200, 2400), 0.5)), (0, hiss)), lambda p: p * p)


def drop(rng):
    n = count(1.2)
    return shaped(sweep(n, 1200, 40, 0.6), lambda p: min(1.0, p * 50) * (1 - p) ** 0.7)


def scratch(rng):
    n = count(0.45)
    hand = lambda p: abs(math.sin(TAU * 1.75 * p))  # the record pushed and pulled: fast in the middle of each move
    tone, phase = [], 0.0
    for i in range(n):
        phase += TAU * (250 + 2600 * hand(i / n)) / RATE
        tone.append(math.sin(phase))
    grit = lowpass(noise(n, rng), lambda p: 300 + 5000 * hand(p))
    return shaped(mixed(0.45, (0, gained(tone, 0.4)), (0, grit)), lambda p: math.sqrt(hand(p)))


def camera(rng):
    whirr = [v * (0.5 + 0.5 * math.copysign(1, math.sin(TAU * 180 * i / RATE))) for i, v in enumerate(lowpass(noise(count(0.06), rng), 1200))]
    return mixed(0.22,
        (0, decay(highpass(noise(count(0.04), rng), 2000), 0.004, 0.0002)),
        (0.015, gained(whirr, 0.5)),
        (0.08, gained(decay(lowpass(noise(count(0.12), rng), 5000), 0.012, 0.0002), 0.8)))


def swipe(rng):
    return air(rng, 0.28, 800, 7000, lambda p: bell(p ** 0.6))


def tick(rng):
    n = count(0.05)
    return mixed(0.05, (0, decay(sweep(n, 3200, 3000), 0.006, 0.0002)), (0, gained(decay(noise(n, rng), 0.002, 0.0002), 0.2)))


def error(rng):
    return mixed(0.5, (0, buzz(196, 0.16)), (0.21, buzz(147, 0.26)))


def success(rng):
    notes = [(0.09 * i, note(hz, 0.63, 0.25 if i == 3 else 0.12, (1.0, 0.3))) for i, hz in enumerate((523.25, 659.25, 783.99, 1046.5))]
    return mixed(0.9, *notes)


def laser(rng):
    n = count(0.4)
    tone, phase = [], 0.0
    for i in range(n):
        p = i / n
        phase += TAU * 3200 * (250 / 3200) ** (p ** 0.5) * (1 + 0.04 * math.sin(TAU * 55 * i / RATE)) / RATE
        tone.append(math.sin(phase))
    return decay(squashed(tone, 2), 0.12)


def coin(rng):
    chime = (1.0, 0.0, 1 / 3, 0.0, 1 / 5)  # the odd overtones: an old game's square wave
    return mixed(0.7, (0, note(987.77, 0.075, 1.0, chime)), (0.075, note(1318.5, 0.62, 0.18, chime)))


def glitch(rng):
    parts, at = [], 0.0
    while at < 0.46:
        seconds = min(rng.uniform(0.01, 0.05), 0.5 - at)
        n, kind, gain = count(seconds), rng.randrange(3), rng.uniform(0.4, 1.0)
        if kind == 0:  # a square tone
            hz = rng.choice((110, 220, 440, 880, 1760, 2640))
            parts.append((at, [gain * math.copysign(1, math.sin(TAU * hz * i / RATE)) for i in range(n)]))
        elif kind == 1:  # noise held for a few samples at a time: a broken signal
            hold, held, part = rng.randrange(4, 40), 0.0, []
            for i in range(n):
                if i % hold == 0:
                    held = rng.random() * 2 - 1
                part.append(gain * held)
            parts.append((at, part))
        at += seconds  # kind 2: a gap
    return lowpass(mixed(0.5, *parts), 9000)


def rewind(rng):
    n = count(1.3)
    tape, wobble = sweep(n, 500, 3200, 1.5), 0.0
    out = []
    for i, v in enumerate(tape):
        p = i / n
        wobble += TAU * (18 + 27 * p) / RATE
        out.append(v * (0.6 + 0.4 * math.sin(wobble)))
    chatter = gained(highpass(noise(n, rng), 3000), 0.15)
    return shaped(mixed(1.3, (0, out), (0, chatter)), lambda p: min(1.0, p * 20, (1 - p) * 12))


def heartbeat(rng):
    lub = decay(sweep(count(0.2), 110, 55), 0.05, 0.004)
    dub = gained(decay(sweep(count(0.2), 125, 62), 0.04, 0.004), 0.75)
    return squashed(lowpass(mixed(1.5, (0, lub), (0.26, dub), (0.85, lub), (1.11, dub)), 400), 2)


SOUNDS = [whoosh, whoosh_low, pop, click, ding, hit, boom, riser, drop, scratch,
          camera, swipe, tick, error, success, laser, coin, glitch, rewind, heartbeat]


def finish(x):
    """The sound as 16-bit samples: its loudest at PEAK, eased in and out over EDGE."""
    n, fade = len(x), count(EDGE)
    x = [v * min(1.0, i / fade, (n - 1 - i) / fade) for i, v in enumerate(x)]
    peak = max(abs(v) for v in x)
    return struct.pack('<%dh' % n, *(int(round(v / peak * PEAK * 32767)) for v in x))


def main(folder):
    os.makedirs(folder, exist_ok=True)
    assert len(SOUNDS) == 20
    for index, make in enumerate(SOUNDS):
        samples = make(random.Random(1000 + index))
        assert 0 < len(samples) < RATE * 3, make.__name__
        with wave.open(os.path.join(folder, make.__name__.replace('_', '-') + '.wav'), 'wb') as out:
            out.setnchannels(1)
            out.setsampwidth(2)
            out.setframerate(RATE)
            out.writeframes(finish(samples))


if __name__ == '__main__':
    main(sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'src', 'Kairos', 'Assets', 'Sounds'))

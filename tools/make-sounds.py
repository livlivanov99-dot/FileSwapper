"""Ten original timbres. Standard library only; no sampled audio."""
import math
import random
import struct
import wave
from pathlib import Path

RATE = 48000
TAU = 2 * math.pi
SOUNDS = {"drop": .42, "glass": .75, "spark": .46, "orbit": .66,
          "glint": .34, "crystal": .78, "wave": .68, "silk": .82,
          "pulse": .40, "aurora": .84}

def note(t, start, freq, decay, attack=.006, harmonics=(1, .04)):
    age = t - start
    if age < 0:
        return 0
    env = math.sin(min(1, age / attack) * math.pi / 2) ** 2 * math.exp(-age / decay)
    return env * sum(gain * math.sin(TAU * freq * (i + 1) * age)
                     for i, gain in enumerate(harmonics))

def synth(name, duration):
    rng = random.Random(2811 + list(SOUNDS).index(name))
    frames, noise_low, noise_slow = [], 0, 0
    for i in range(int(duration * RATE)):
        t = i / RATE
        noise = rng.uniform(-1, 1)
        noise_low += .19 * (noise - noise_low)
        noise_slow += .025 * (noise - noise_slow)
        air = noise_low - noise_slow
        if name == "drop":
            # Liquid downward pitch bend with a tiny splash.
            phase = TAU * (680*t + 1550*.019*(1-math.exp(-t/.019)))
            v = math.sin(phase) * math.exp(-t/.067) + .13*air*math.exp(-t/.019)
        elif name == "glass":
            # Single struck glass with inharmonic resonances.
            v = sum(a*math.sin(TAU*f*t)*math.exp(-t/d) for f,a,d in
                    [(1250, 1, .16), (2783, .24, .09), (4221, .07, .045)])
        elif name == "spark":
            # Rounded digital three-step confirmation.
            v = sum(note(t, start, f, .037, .004, (1,.12,.025)) * a
                    for start,f,a in [(0,784,1),(.082,1046.5,.85),(.164,1568,.6)])
        elif name == "orbit":
            # Warm FM mallet and a second higher note.
            v = 0
            for start,f,a in [(0,440,1),(.115,659.25,.68)]:
                age=t-start
                if age>=0:
                    v += a*math.sin(TAU*f*age+1.8*math.exp(-age/.038)*math.sin(TAU*f*2*age))*math.exp(-age/.105)
        elif name == "glint":
            # Dry wooden click, unlike the tonal chimes.
            v = .72*math.sin(TAU*420*t)*math.exp(-t/.025)
            v += .28*math.sin(TAU*1190*t)*math.exp(-t/.012)+.26*air*math.exp(-t/.007)
            v += .22*note(t,.055,690,.025,.003,(1,.03))
        elif name == "crystal":
            # Two bright music-box plucks.
            v = note(t,0,1046.5,.12,.003,(1,.025,.19,.015))
            v += .65*note(t,.105,1568,.15,.003,(1,.02,.12))
        elif name == "wave":
            # Airy sweep with filtered noise and an integrated chirp.
            env=math.sin(math.pi*min(1,t/.56))**2 if t<.56 else 0
            v = env*(.85*air+.20*math.sin(TAU*(420*t+360*t*t)))
            v += .16*note(t,.34,1174.66,.06,.025,(1,))
        elif name == "silk":
            # Soft breathy chord with a slow attack.
            env=(1-math.exp(-t/.045))*math.exp(-t/.16)
            v = env*(.58*math.sin(TAU*349.23*t)+.32*math.sin(TAU*523.25*t)+.11*air)
        elif name == "pulse":
            # Compact double pulse with a low rounded body.
            v = note(t,0,392,.037,.003,(1,.22,.03))
            v += .8*note(t,.105,523.25,.048,.003,(1,.14,.02))
        else:
            # Spacious shimmer, soft major chord and a late high overtone.
            v = sum(note(t, start, f, .19, .032, (1,.015))*a for start,f,a in
                    [(0,523.25,.65),(.038,659.25,.48),(.076,783.99,.38),(.16,1568,.13)])
            v *= 1+.045*math.sin(TAU*6*t)
        # Raised-cosine boundaries prevent clicks.
        attack=math.sin(min(1,t/.004)*math.pi/2)**2
        release=math.sin(max(0,min(1,(duration-.006-t)/.025))*math.pi/2)**2
        frames.append(v*attack*release)
    peak=max(abs(v) for v in frames)
    rms=math.sqrt(sum(v*v for v in frames)/len(frames))
    gain=min(.28/peak,.075/rms)
    return [round(v*gain*32767) for v in frames]

if __name__ == "__main__":
    folder=Path(__file__).resolve().parent.parent/"src/FileSwapper/Assets/Sounds"
    folder.mkdir(parents=True,exist_ok=True)
    for name,duration in SOUNDS.items():
        frames=synth(name,duration)
        with wave.open(str(folder/(name+".wav")),"wb") as out:
            out.setparams((1,2,RATE,0,"NONE","not compressed"))
            out.writeframes(struct.pack("<%dh"%len(frames),*frames))

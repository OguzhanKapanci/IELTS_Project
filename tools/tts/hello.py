"""
Kokoro kurulum testi.
Kısa bir İngiliz aksanlı diyalog üretir: tools/tts/out/hello.wav

Çalıştırma (proje klasöründeyken):
    tools\\tts\\.venv\\Scripts\\python tools\\tts\\hello.py
"""
from pathlib import Path

import numpy as np
import soundfile as sf
from kokoro_onnx import Kokoro

HERE = Path(__file__).parent
MODEL = HERE / "models" / "kokoro-v1.0.fp16.onnx"
VOICES = HERE / "models" / "voices-v1.0.bin"
OUT = HERE / "out"
OUT.mkdir(exist_ok=True)

# (konuşmacının sesi, replik)
lines = [
    ("bf_emma", "Good morning, Riverside Sports Centre. How can I help you?"),
    ("bm_george", "Hi, yes. I'd like to ask about joining the swimming club, please."),
    ("bf_emma", "Of course. Can I take your name first?"),
    ("bm_george", "It's Daniel Harper. That's H, A, R, P, E, R."),
]

print("Model yükleniyor...")
kokoro = Kokoro(str(MODEL), str(VOICES))

parts = []
sample_rate = 24000
for voice, text in lines:
    print(f"  {voice}: {text}")
    samples, sample_rate = kokoro.create(text, voice=voice, speed=1.0, lang="en-gb")
    parts.append(samples)
    parts.append(np.zeros(int(sample_rate * 0.45), dtype=samples.dtype))  # replikler arası kısa sessizlik

sf.write(OUT / "hello.wav", np.concatenate(parts), sample_rate)
print(f"Hazır: {OUT / 'hello.wav'}")

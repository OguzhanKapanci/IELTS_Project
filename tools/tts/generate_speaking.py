"""
Speaking görevlisinin cümlelerini önceden seslendirir (Kokoro).

Cümle listesi çalışan uygulamadan (yalnızca Development) alınır: GET /Speaking/ClipTexts
Böylece sorular, konu girişleri ve kalıp cümleler sitedeki senaryoyla birebir aynı olur.
Her cümle ayrı bir dosyadır: wwwroot/audio/speaking/{ses}/{metnin özeti}.mp3
Var olan dosyalar atlanır; bir soruyu değiştirirsen sadece o cümle yeniden üretilir.
Dosyası olmayan cümleyi sınavda canlı model okur (sınav bozulmaz, sadece o cümle ücretli olur).

Çalıştırma (proje klasöründeyken, uygulama açıkken):
    tools\\tts\\.venv\\Scripts\\python tools\\tts\\generate_speaking.py
    tools\\tts\\.venv\\Scripts\\python tools\\tts\\generate_speaking.py http://localhost:5299
    tools\\tts\\.venv\\Scripts\\python tools\\tts\\generate_speaking.py --clean   (artık kullanılmayan dosyaları da siler)
"""
import json
import sys
import time
import urllib.request
from pathlib import Path

import numpy as np
import soundfile as sf

ROOT = Path(__file__).resolve().parents[2]
HERE = Path(__file__).resolve().parent
MODEL = HERE / "models" / "kokoro-v1.0.fp16.onnx"
VOICES = HERE / "models" / "voices-v1.0.bin"
OUT = ROOT / "wwwroot" / "audio" / "speaking"

SAMPLE_RATE = 24000
LANG = "en-gb"
SPEED = 0.85        # görevli sakin ve anlaşılır konuşur (Kokoro 1.0 hızında dakikada ~200 kelime okur, sınav için fazla hızlı)
TAIL = 0.15         # cümle sonunda kısa sessizlik

_kokoro = None


def kokoro():
    global _kokoro
    if _kokoro is None:
        from kokoro_onnx import Kokoro
        print("Model yükleniyor...")
        _kokoro = Kokoro(str(MODEL), str(VOICES))
    return _kokoro


def main() -> None:
    args = [a for a in sys.argv[1:] if not a.startswith("--")]
    clean = "--clean" in sys.argv
    base = (args[0] if args else "http://localhost:5299").rstrip("/")

    with urllib.request.urlopen(base + "/Speaking/ClipTexts") as r:
        clips = json.loads(r.read().decode("utf-8"))

    todo = [c for c in clips if not (ROOT / "wwwroot" / c["path"]).exists()]
    print(f"{len(clips)} cümle, {len(todo)} tanesi üretilecek")

    started = time.time()
    for i, c in enumerate(todo, 1):
        samples, sr = kokoro().create(c["text"], voice=c["voice"], speed=SPEED, lang=c.get("lang", LANG))
        if sr != SAMPLE_RATE:
            raise RuntimeError(f"Beklenmeyen örnekleme hızı: {sr}")
        audio = np.concatenate([samples.astype(np.float32), np.zeros(int(SAMPLE_RATE * TAIL), dtype=np.float32)])
        out = ROOT / "wwwroot" / c["path"]
        out.parent.mkdir(parents=True, exist_ok=True)
        sf.write(out, audio, SAMPLE_RATE, format="MP3")
        if i % 25 == 0 or i == len(todo):
            print(f"  {i}/{len(todo)} · {int(time.time() - started)} sn")

    if clean:
        keep = {(ROOT / "wwwroot" / c["path"]).resolve() for c in clips}
        removed = [f for f in OUT.rglob("*.mp3") if f.resolve() not in keep]
        for f in removed:
            f.unlink()
        print(f"{len(removed)} kullanılmayan dosya silindi")

    size = sum(f.stat().st_size for f in OUT.rglob("*.mp3")) / 1_000_000
    print(f"Toplam: {size:.1f} MB")


if __name__ == "__main__":
    main()

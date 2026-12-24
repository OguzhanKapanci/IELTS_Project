"""
Listening script'lerinden (SeedData/Listening/*.json) ses dosyası üretir.

Her JSON bir Part'tır. "script" listesindeki öğeler sırayla işlenir:
    { "narrator": "..." }               -> anlatıcı sesi okur
    { "s": "rec", "text": "...", ... }  -> "speakers" içindeki konuşmacı okur
    { "pause": 30 }                     -> 30 saniye sessizlik (soruları okuma süresi)

Dosyada "speed" varsa konuşma o hızda üretilir (yoksa 1.0). Test 6'dan itibaren 1.1:
gerçek sınavdaki konuşma hızına (dakikada ~170 kelime) daha yakın.

Çıktı: wwwroot + passage.audioPath  (örn. wwwroot/audio/listening/test01/part1.mp3)

Her replik ses + metin + hıza göre önbelleğe alınır (tools/tts/out/cache).
Bir repliği değiştirirsen sadece o replik yeniden üretilir.

Çalıştırma (proje klasöründeyken):
    tools\\tts\\.venv\\Scripts\\python tools\\tts\\generate_listening.py
    tools\\tts\\.venv\\Scripts\\python tools\\tts\\generate_listening.py SeedData\\Listening\\test01_part1.json
"""
import hashlib
import json
import math
import re
import sys
from pathlib import Path

import numpy as np
import soundfile as sf

ROOT = Path(__file__).resolve().parents[2]          # proje klasörü
HERE = Path(__file__).resolve().parent
MODEL = HERE / "models" / "kokoro-v1.0.fp16.onnx"
VOICES = HERE / "models" / "voices-v1.0.bin"
CACHE = HERE / "out" / "cache"

SAMPLE_RATE = 24000
GAP_SAME_SPEAKER = 0.6   # aynı kişi yeni paragrafa geçerken
GAP_TURN = 0.45          # konuşmacı değişirken
DEFAULT_SPEED = 1.0

# Bazı sesler uzun paragrafı aceleyle okuyor. Bu hızı (karakter/saniye) geçen replik
# cümle sınırlarından bölünüp parça parça okunur; hâlâ hızlıysa parça yavaşlatılır.
MAX_RATE = 21.0
TARGET_RATE = 19.0
MIN_CHECK_LENGTH = 120   # daha kısa repliklerde ölçüm yanıltıcı
PIECE_LENGTH = 250
GAP_PIECE = 0.35

_kokoro = None


def kokoro():
    """Modeli sadece gerçekten ses üretmek gerektiğinde yükle (önbellek doluysa hiç yüklenmez)."""
    global _kokoro
    if _kokoro is None:
        from kokoro_onnx import Kokoro
        print("  Model yükleniyor...")
        _kokoro = Kokoro(str(MODEL), str(VOICES))
    return _kokoro


def cache_key(text: str, voice: str, lang: str, speed: float) -> str:
    return hashlib.sha1(f"{voice}|{lang}|{speed}|{text}".encode("utf-8")).hexdigest()


def speak(text: str, voice: str, lang: str, speed: float) -> np.ndarray:
    key = cache_key(text, voice, lang, speed)
    path = CACHE / f"{key}.npy"
    if path.exists():
        return np.load(path)

    samples, sr = kokoro().create(text, voice=voice, speed=speed, lang=lang)
    if sr != SAMPLE_RATE:
        raise RuntimeError(f"Beklenmeyen örnekleme hızı: {sr}")
    samples = samples.astype(np.float32)
    CACHE.mkdir(parents=True, exist_ok=True)
    np.save(path, samples)
    return samples


def rate(text: str, samples: np.ndarray) -> float:
    return len(text) / (len(samples) / SAMPLE_RATE)


def split_text(text: str) -> list[str]:
    """Metni cümle sınırlarından, birbirine yakın uzunlukta parçalara böler."""
    count = math.ceil(len(text) / PIECE_LENGTH)
    target = len(text) / count
    pieces = [""]
    for sentence in re.split(r"(?<=[.?!])\s+(?=[A-Z])", text):
        if pieces[-1] and len(pieces) < count and len(pieces[-1]) + len(sentence) / 2 > target:
            pieces.append("")
        pieces[-1] = (pieces[-1] + " " + sentence).strip()
    return pieces


def speak_steady(text: str, voice: str, lang: str, speed: float,
                 max_rate: float = MAX_RATE, target_rate: float = TARGET_RATE) -> np.ndarray:
    """Repliği okur; çok hızlı çıktıysa bölerek ve gerekirse yavaşlatarak yeniden okur."""
    samples = speak(text, voice, lang, speed)
    if len(text) <= MIN_CHECK_LENGTH or rate(text, samples) <= max_rate:
        return samples

    parts = []
    for piece in split_text(text):
        part = speak(piece, voice, lang, speed)
        if rate(piece, part) > target_rate + 1:
            part = speak(piece, voice, lang, round(speed * target_rate / rate(piece, part), 2))
        if parts:
            parts.append(silence(GAP_PIECE))
        parts.append(part)
    return np.concatenate(parts)


def silence(seconds: float) -> np.ndarray:
    return np.zeros(int(SAMPLE_RATE * seconds), dtype=np.float32)


def check_question_tags(data: dict, file: Path) -> None:
    """Her sorunun cevabı script'te bir yerde işaretlenmiş mi? (q: [..]) Unutulan soru varsa uyar."""
    numbers = {q["number"] for g in data["questionGroups"] for q in g["questions"]}
    tagged = {n for item in data["script"] for n in item.get("q", [])}
    missing = sorted(numbers - tagged)
    extra = sorted(tagged - numbers)
    if missing:
        print(f"  UYARI {file.name}: script'te işaretlenmemiş sorular: {missing}")
    if extra:
        print(f"  UYARI {file.name}: soru listesinde olmayan işaretler: {extra}")


def build(file: Path) -> float:
    data = json.loads(file.read_text(encoding="utf-8"))
    speakers = data["speakers"]
    speed = float(data.get("speed", DEFAULT_SPEED))
    out_path = ROOT / "wwwroot" / data["passage"]["audioPath"].lstrip("/")

    print(f"\n{file.name} -> {out_path.relative_to(ROOT)}")
    check_question_tags(data, file)

    parts = []
    prev_speaker = None
    generated = cached = 0

    for item in data["script"]:
        if "pause" in item:
            parts.append(silence(float(item["pause"])))
            prev_speaker = None
            continue

        if "narrator" in item:
            speaker_id, text = "narrator", item["narrator"]
        else:
            speaker_id, text = item["s"], item["text"]

        spk = speakers[speaker_id]
        if prev_speaker is not None:
            parts.append(silence(GAP_SAME_SPEAKER if prev_speaker == speaker_id else GAP_TURN))

        key_exists = (CACHE / (cache_key(text, spk["voice"], spk["lang"], speed) + ".npy")).exists()
        parts.append(speak_steady(text, spk["voice"], spk["lang"], speed))
        cached += key_exists
        generated += not key_exists
        prev_speaker = speaker_id

    audio = np.concatenate(parts)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    sf.write(out_path, audio, SAMPLE_RATE, format="MP3")

    seconds = len(audio) / SAMPLE_RATE
    size_mb = out_path.stat().st_size / 1_000_000
    print(f"  {generated} replik üretildi, {cached} önbellekten · süre {int(seconds // 60)}:{int(seconds % 60):02d} · {size_mb:.1f} MB")
    return seconds


def main() -> None:
    files = [Path(a) for a in sys.argv[1:]] or sorted((ROOT / "SeedData" / "Listening").glob("*.json"))
    if not files:
        print("Script bulunamadı.")
        return

    total = sum(build(f if f.is_absolute() else ROOT / f) for f in files)
    print(f"\nToplam süre: {int(total // 60)}:{int(total % 60):02d}")


if __name__ == "__main__":
    main()

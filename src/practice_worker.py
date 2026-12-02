"""Offline English practice worker. A UTF-8 JSON header precedes each 16 kHz PCM frame."""
import copy
import functools
import json
import os
from collections import ChainMap
from pathlib import Path
import re
import sys


def offline(event, args):
    if event in {"socket.connect", "socket.getaddrinfo", "socket.sendto"}:
        raise OSError("Practice runs offline")


sys.addaudithook(offline)
os.environ["PRONUNCIADA_CACHE"] = str(Path(__file__).resolve().parent / "cache")
os.environ["OMP_NUM_THREADS"] = "2"
import numpy as np
from pronunciada.core import phones_for, score_phones, target_from_reference
from pronunciada.text import get_g2p

PRACTICE_THRESHOLD = 0.8


def ipa_key(ipa):
    for old, new in (("ɜ˞", "ər"), ("ə˞", "ər"), ("ɝ", "ər"), ("ɚ", "ər"),
                     ("ɹ", "r"), ("ɡ", "g"), ("l̴", "l"), ("ɫ", "l"), ("ɑː", "ɑ")):
        ipa = ipa.replace(old, new)
    return re.sub(r"[/ːˑ.ˌ\s͡]", "", ipa)


def distance(left, right):
    row = list(range(len(right) + 1))
    for i, a in enumerate(left, 1):
        prev, row = row, [i]
        for j, b in enumerate(right, 1):
            row.append(min(prev[j] + 1, row[-1] + 1, prev[j - 1] + (a != b)))
    return row[-1]


def target_for(text, chosen, readings=None):
    word = text.lower().strip().strip(".,!?;:\"“”‘’()[]").replace("’", "'")
    single = re.fullmatch(r"[a-z]+(?:['-][a-z]+)*", word)
    if readings and not (single and chosen):
        # Start with the translation's IPA. Sparse annotations may describe other words or only
        # part of the sentence; apply only those that match the number of occurrences here.
        target = target_for(text, chosen)
        hints = {}
        for spelling, ipa in re.findall(r"([A-Za-z'-]+)\s*=\s*/([^/\s,]{1,80})/", readings[:4096]):
            hints.setdefault(spelling.lower(), []).append(ipa)
        for spelling, variants in hints.items():
            matches = [w for w in target["words"] if w["text"].lower() == spelling]
            if len(matches) != len(variants):
                continue
            for w, ipa in zip(matches, variants):
                try:
                    resolved = target_for(spelling, ipa)["words"][0]
                except ValueError as exc:
                    if str(exc) == "reading":
                        continue
                    raise
                w.update(syllables=resolved["syllables"], alternatives=resolved["alternatives"])
        return target

    # Some short translations already carry a word-spaced phrase IPA. Use it without a second request.
    if chosen and " " in chosen.strip("/ "):
        target = phones_for(text, "en")
        parts = chosen.strip("/ ").split()
        if len(parts) == len(target["words"]):
            front = get_g2p("en")
            for w, ipa in zip(target["words"], parts):
                if len(front.lookup(w["text"].lower()) or []) > 1:
                    try:
                        resolved = target_for(w["text"], ipa)["words"][0]
                    except ValueError as exc:
                        if str(exc) == "reading":
                            continue
                        raise
                    w.update(syllables=resolved["syllables"], alternatives=resolved["alternatives"])
        return target
    # Phrases retain the front-end's connected-speech rules and dictionary variants.
    if not chosen or "," in chosen or not single:
        return phones_for(text, "en")
    front = get_g2p("en")
    variants = front.lookup(word) or []
    if len(variants) < 2:
        return phones_for(text, "en")
    wanted = ipa_key(chosen)
    matches = []
    for phones in variants:
        local = copy.copy(front)
        local.lex = ChainMap({word: " ".join(phones)}, front.lex)
        local._cache = functools.lru_cache(maxsize=8)(local._pron_uncached)
        target = target_from_reference(local(text))
        syllables = target["words"][0]["syllables"]
        spoken = "".join(("ˈ" if s["stress"] == 1 and "ˈ" in wanted else "") +
                         "".join(p["ipa"] for p in s["phones"]) for s in syllables)
        matches.append((distance(wanted, ipa_key(spoken)), target))
    matches.sort(key=lambda item: item[0])
    if matches[0][0] > max(1, len(wanted) // 3) or (
            matches[0][0] == matches[1][0] and matches[0][1] != matches[1][1]):
        raise ValueError("reading")
    return matches[0][1]


def word_feedback(word, target_word):
    # A dictionary alternative can win alignment. Use the phones actually scored,
    # and add stress only from a syllabification with exactly those same phones.
    phones = [{"ipa": p.ipa, "level": 2 if word.omitted or p.prob < 0.5 else int(p.prob < PRACTICE_THRESHOLD)}
              for p in word.phones]
    symbols = [p.ipa for p in word.phones]
    for syllables in [target_word["syllables"], *target_word.get("alternatives", [])]:
        if [p["ipa"] for s in syllables for p in s["phones"]] != symbols:
            continue
        if len(syllables) > 1:
            index = 0
            for syllable in syllables:
                stress = syllable.get("stress")
                if syllable["phones"] and stress in (1, 2):
                    phones[index]["stress"] = "ˈ" if stress == 1 else "ˌ"
                index += len(syllable["phones"])
        break
    return phones


def evaluate(request, pcm):
    samples = np.frombuffer(pcm, "<i2").astype(np.float32) / 32768
    if not 1600 <= len(samples) <= 16000 * 45:
        return {"error": "short"}
    target = target_for(request["text"], request.get("ipa"), request.get("readings"))
    result = score_phones(samples, 16000, target, "en", threads=2, precision="q4", cache_size=1)
    issues = (result.audio or {}).get("issues", [])
    # The upstream minimum speech duration is sentence-oriented. A clean short word can be shorter.
    if "clipped" in issues:
        return {"error": "clipped"}
    if "too_quiet" in issues or (
            "mostly_silence" in issues and (result.audio.get("speech_s") or 0) < 0.07):
        return {"error": "audio"}
    if not any(w.phones and not w.omitted for w in result.words):
        return {"error": "no_match"}
    score = result.words[0].prob if len(result.words) == 1 else result.scores.get("accuracy", result.prob)
    notes = []
    text = request["text"]
    compact = request.get("compact", False)
    for word, ref in zip(result.words, target["words"]):
        if not compact and not word.omitted and not any(p.prob < PRACTICE_THRESHOLD for p in word.phones):
            continue
        start, end = ref["char_span"]
        if not 0 <= start < end <= len(text):
            continue
        # .NET string positions count UTF-16 code units, including surrogate pairs.
        note = {"start": len(text[:start].encode("utf-16-le")) // 2, "text": text[start:end]}
        if word.omitted:
            note["omitted"] = True
        if compact or not word.omitted:
            note["phones"] = word_feedback(word, ref)
        notes.append(note)
    return {"score": round(100 * max(0, min(1, score))), "single": len(result.words) == 1, "notes": notes}


def serve(stream):
    while header := stream.readline(65536):
        if not header.endswith(b"\n"):
            return
        request = json.loads(header)
        size = request["pcm_bytes"]
        if not isinstance(size, int) or not 0 < size <= 16000 * 2 * 45 or size % 2:
            return
        pcm = stream.read(size)
        if len(pcm) != size:
            return
        try:
            reply = evaluate(request, pcm)
        except ValueError as exc:
            reply = {"error": "reading" if str(exc) == "reading" else "failed"}
        except Exception:
            reply = {"error": "failed"}
        print(json.dumps(reply, ensure_ascii=True), flush=True)


if __name__ == "__main__":
    serve(sys.stdin.buffer)

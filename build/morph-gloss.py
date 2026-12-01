"""Rebuild the small offline learner glossary from a pinned ECDICT checkout."""
import csv
import hashlib
import re
import sys
import zipfile
from pathlib import Path


def build(checkout):
    source = checkout / "ecdict.csv"
    if hashlib.sha256(source.read_bytes()).hexdigest() != "d1ecbdf9ee2b920afb6f430ca6b6bb9f559588cf0dff86e04bd255f9390843cc":
        raise ValueError("Expected ECDICT revision 39cfb9672c0906b63569e0453c2e6abfb9ab182a")
    src = Path(__file__).resolve().parents[1] / "src"
    required = set()
    for line in (src / "morphology.tsv").read_text(encoding="utf-8").splitlines():
        if line and not line.startswith("#"):
            required.update(re.findall("[a-z]+", line.split("https:")[0]))
    entries = {}
    with source.open(encoding="utf-8", newline="") as f:
        for row in csv.DictReader(f):
            word = row["word"]
            if not re.fullmatch("[a-z]+(?:-[a-z]+)*", word):
                continue
            rank = min((int(row[k]) for k in ("bnc", "frq") if row[k].isdigit() and int(row[k]) > 0), default=999999)
            if rank > 16000 and word not in required:
                continue
            for sense in row["translation"].split(r"\n"):
                gloss = re.sub(r"^(?:[A-Za-z./& ]+\.\s*)+", "", sense).strip()
                gloss = re.split("[,，;；（(]", gloss)[0].strip()
                if 1 <= len(gloss) <= 16 and re.search("[\u4e00-\u9fff]", gloss) and not gloss.startswith("["):
                    entries[word] = (rank, gloss)
                    break
    # Selected learner senses (also for forms the frequency corpus rarely distinguishes).
    for line in (src / "morph-gloss-overrides.tsv").read_text(encoding="utf-8").splitlines():
        if line and not line.startswith("#"):
            word, gloss = line.split("\t")
            entries[word] = (entries.get(word, (999999,))[0], gloss)
    text = "".join(f"{w}\t{r}\t{g}\n" for w, (r, g) in sorted(entries.items()))
    with zipfile.ZipFile(src / "morph-gloss.zip", "w") as archive:
        for name, contents in [("words.tsv", text.encode()), ("ECDICT-LICENSE.txt", (checkout / "LICENSE").read_bytes())]:
            info = zipfile.ZipInfo(name)
            archive.writestr(info, contents, compress_type=zipfile.ZIP_DEFLATED, compresslevel=9)
    print(len(entries), "short glosses")


if __name__ == "__main__":
    build(Path(sys.argv[1]))

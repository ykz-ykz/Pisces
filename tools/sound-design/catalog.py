"""Build a self-contained audition page from the rendered PCM24 masters."""
import base64
import csv
import io
import json
from pathlib import Path
import sys
import wave
import numpy as np

groups = [
    "boot nav1 nav2 nav3 tab1 tab2 tab3 open close",
    "tap1 tap2 tap3 on off save pin unpin copy paste clear",
    "swap send result reject",
    "start reveal1 reveal2 reveal3 turn1 turn2 turn3 back hint right wrong finish",
]


def make_entry(folder, name, group, meta):
    file = (folder / 'Masters' / (name + '.wav')).read_bytes()
    with wave.open(io.BytesIO(file), 'rb') as f:
        assert (f.getnchannels(), f.getframerate(), f.getsampwidth()) == (2, 48000, 3)
        assert f.getnframes() == int(meta[1]) * 48
        pcm = np.frombuffer(f.readframes(f.getnframes()), np.uint8).reshape(-1, 3).astype(np.int32)
    signed = (pcm[:, 2].astype(np.int8).astype(np.int32) << 16) + (pcm[:, 1] << 8) + pcm[:, 0]
    level = np.abs(signed).reshape(-1, 2).max(axis=1)

    def peaks(count):
        vals = np.maximum.reduceat(level, np.arange(count) * len(level) // count)
        return np.maximum(1, np.rint((vals / level.max()) ** .57 * 66)).astype(int).tolist()

    title, _, note = meta[0].partition(' · ')
    return dict(id=name, group=group, title=title, note=note, ms=int(meta[1]),
                take=name[-1] if name[-1].isdigit() else '', preview=peaks(320),
                small=peaks(48), audio=base64.b64encode(file).decode('ascii'))


def main(folder):
    with (folder / 'index.csv').open(encoding='utf-8-sig') as f:
        rows = {r[0]: r[1:] for r in list(csv.reader(f))[1:]}
    bank = [make_entry(folder, key, i, rows.pop(key))
            for i, group in enumerate(groups, 1) for key in group.split()]
    assert not rows
    html = Path(__file__).with_name('board.html').read_text(encoding='utf-8-sig')
    assert html.count('__CONTENT__') == 1
    data = json.dumps(bank, separators=(',', ':')).replace('<', r'\u003c')
    (folder / 'Pisces-Soundboard.html').write_text(html.replace('__CONTENT__', data), encoding='utf-8')
    print(len(bank), 'stereo masters embedded')


if __name__ == '__main__':
    main(Path(sys.argv[1]) if len(sys.argv) > 1 else Path('.'))

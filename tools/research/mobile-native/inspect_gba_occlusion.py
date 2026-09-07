#!/usr/bin/env python3
"""Check occlusion record termination/stride against all four later GBA cartridges."""
import argparse
import collections
import hashlib
import json
from pathlib import Path
import struct

from inspect_zodiac_lvc import decode_gba_lz

BASE = 0x08000000
TABLES = {b"AT6E": (0xBDAA4, 8), b"BTOE": (0xCE318, 10),
          b"B2TE": (0xE2F24, 7), b"BH9E": (0xFD194, 12)}


def render_hash(objects, runs, grids, metas, elements, width, height):
    from PIL import Image
    tiles = []
    for at in range(0, len(elements), 32):
        rows = struct.unpack_from("<16H", elements, at)
        pixels = bytes(255 if value & (1 << x) else 0 for value in rows for x in range(16))
        tiles.append(Image.frombytes("L", (16, 16), pixels))
    output = Image.new("RGBA", (width, height), (10, 10, 26, 255))
    grid_words = struct.unpack("<" + "H" * (len(grids) // 2), grids)
    meta_words = struct.unpack("<" + "H" * (len(metas) // 2), metas)
    for cell, first, end in runs:
        ox, oy = cell % (width // 64) * 64, cell // (width // 64) * 64
        for index in range(first, end):
            rec = objects[index * 12:index * 12 + 12]
            for y in range((rec[3] - rec[1]) // 32):
                for x in range((rec[2] - rec[0]) // 32):
                    meta = grid_words[struct.unpack_from("<H", rec, 8)[0] // 2 + y * rec[4] + x]
                    for quadrant in range(4):
                        element = meta_words[meta * 4 + quadrant]
                        if element == 0:
                            continue
                        px, py = ox + rec[0] + x * 32 + quadrant % 2 * 16, oy + rec[1] + y * 32 + quadrant // 2 * 16
                        output.paste((230, 230, 235, 255), (px, py, px + 16, py + 16), tiles[element])
    return hashlib.sha256(output.tobytes()).hexdigest()


def inspect(path, render=False):
    data = path.read_bytes()
    code = data[0xAC:0xB0]
    if code not in TABLES:
        return None
    table, count = TABLES[code]
    def pointer(at):
        return struct.unpack_from("<I", data, at)[0] - BASE
    def decoded(at):
        return decode_gba_lz(data[pointer(at):])[0]
    # Recover the parent pointer delta from compressed maps independently.
    votes = collections.Counter()
    sites = []
    for level in range(count):
        record = table + level * 28
        value = struct.pack("<I", BASE + record)
        site = data.find(value)
        while site >= 0 and site % 4:
            site = data.find(value, site + 1)
        assert site >= 0, (code, hex(record))
        sites.append(site)
        if not data[record + 24]:
            continue
        cells = len(decoded(record)) // 2
        for delta in range(0, 97, 2):
            w, h = struct.unpack_from("<2H", data, site - delta)
            if 8 <= w <= 4000 and 8 <= h <= 4000 and ((w * 8 + 32) // 64) * ((h * 8 + 32) // 64) == cells:
                votes[delta] += 1
    delta = votes.most_common(1)[0][0]
    results = []
    for level in range(count):
        record = table + level * 28
        w, h = struct.unpack_from("<2H", data, sites[level] - delta)
        cells = ((w * 8 + 32) // 64) * ((h * 8 + 32) // 64)
        mp = decoded(record) if data[record + 24] else data[pointer(record):pointer(record) + cells * 2]
        entries = [(cell, value) for cell, (value,) in enumerate(struct.iter_unpack("<h", mp)) if value >= 0]
        starts = [value for _, value in entries]
        ptr = pointer(record + 4)
        end = min([len(data)] + [pointer(record + field) for field in (0, 8, 12, 16, 20) if pointer(record + field) > ptr])
        objects = decoded(record + 4) if data[record + 25] else data[ptr:end]
        ends = []
        for start in starts:
            index = start
            while True:
                assert index < 65536 and (index + 1) * 12 <= len(objects), (code, level, start, index)
                terminal = objects[index * 12 + 5]
                index += 1
                if terminal:
                    ends.append(index)
                    break
        object_count = max(ends, default=0)
        strides = collections.Counter()
        for index in range(object_count):
            rec = objects[index * 12:index * 12 + 12]
            strides[(rec[2] - rec[0]) // 32 == rec[4]] += 1
        results.append(dict(level=level, map_cells=cells, object_offset=ptr,
                            compressed=bool(data[record + 25]), old_object_count=max(starts, default=-1) + 1,
                            object_count=object_count, terminal_partition=ends[:-1] == starts[1:],
                            matching_strides=strides[True], differing_strides=strides[False],
                            raw_bound=end))
        if render:
            runs = [(cell, start, finish) for (cell, start), finish in zip(entries, ends)]
            grid_length = max((struct.unpack_from("<H", objects, index * 12 + 8)[0] // 2 +
                               ((objects[index * 12 + 3] - objects[index * 12 + 1]) // 32 - 1) * objects[index * 12 + 4] +
                               (objects[index * 12 + 2] - objects[index * 12]) // 32)
                              for index in range(object_count)) * 2
            grids = decoded(record + 8) if code != b"BH9E" or data[record + 27] else data[pointer(record + 8):pointer(record + 8) + grid_length]
            meta_length = (max(value for value, in struct.iter_unpack("<H", grids)) + 1) * 8
            metas = decoded(record + 12) if data[record + 26] else data[pointer(record + 12):pointer(record + 12) + meta_length]
            elements = decoded(record + 16)
            results[-1]["rgba_sha256"] = render_hash(objects, runs, grids, metas, elements,
                                                    (w * 8 + 32) // 64 * 64, (h * 8 + 32) // 64 * 64)
    return dict(file=path.name, game_code=code.decode(), table=table, pointer_delta=delta, levels=results)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--builds", type=Path, default=Path(__file__).resolve().parents[3] / "Sample/Builds")
    parser.add_argument("--json", type=Path)
    parser.add_argument("--render-hashes", action="store_true")
    args = parser.parse_args()
    result = [row for path in sorted(args.builds.glob("*GBA*/*.gba")) if (row := inspect(path, args.render_hashes))]
    text = json.dumps(result, indent=2)
    if args.json:
        args.json.write_text(text + "\n", encoding="utf-8")
    else:
        print(text)


if __name__ == "__main__":
    main()

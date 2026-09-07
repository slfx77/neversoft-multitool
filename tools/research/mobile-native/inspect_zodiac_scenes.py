"""Read Zodiac scene LVC tile pools and map planes without running the game."""
import argparse
import hashlib
import json
import pathlib
import struct
import sys

sys.dont_write_bytecode = True
import inspect_zodiac_lvc as lvc


def read_plane(data):
    width, height = struct.unpack_from("<HH", data)
    rows = struct.unpack_from("<" + "I" * height, data, 4)
    base = 4 + height * 4
    pixels = []
    furthest = base
    for row in rows:
        position = base + row * 2
        values = []
        while len(values) < width:
            op = struct.unpack_from("<H", data, position)[0]
            position += 2
            kind, count = op >> 14, op & 0x3fff
            if kind < 2:
                values.append(op)
            elif kind == 2:
                value = struct.unpack_from("<H", data, position)[0]
                position += 2
                values.extend([value] * count)
            else:
                values.extend(struct.unpack_from("<" + "H" * count, data, position))
                position += count * 2
            assert len(values) <= width
        pixels.extend(values)
        furthest = max(furthest, position)
    assert (furthest + 3) & ~3 == len(data)
    return width, height, pixels


def read_scene(data):
    header = struct.unpack_from("<11I", data)
    offsets = header[:7]
    n4, total = header[9:]
    candidates = []
    for size in (8, 16):
        per4 = size * size // 2
        ids = 44 + n4 * per4 + (total - n4) * per4 * 2
        remaps = (ids + n4 * 2 + 3) & ~3
        if remaps > offsets[1]:
            continue
        palette_ids = struct.unpack_from("<" + "H" * n4, data, ids)
        if remaps + (max(palette_ids) + 1) * 16 == offsets[1]:
            candidates.append((size, ids, remaps, palette_ids))
    assert len(candidates) == 1
    size, ids, remaps, palette_ids = candidates[0]
    meta_count = (offsets[2] - offsets[1]) // 16
    metas = struct.unpack_from("<" + "I" * meta_count * 4, data, offsets[1])
    assert all((value & 0x3fffffff) < total for value in metas)
    planes = []
    starts = sorted(value for value in offsets if value) + [len(data)]
    for offset in offsets[2:6]:
        if not offset:
            continue
        end = starts[starts.index(offset) + 1]
        plane = read_plane(data[offset:end])
        assert plane[:2] == ((header[7] + 1) // 2, (header[8] + 1) // 2)
        assert max(plane[2]) < meta_count
        planes.append(plane)
    return header, size, remaps, palette_ids, metas, planes


def render(data, fields, nibble_order="word"):
    from PIL import Image
    header, size, remaps, ids, metas, planes = fields
    n4, total = header[9:]
    palette = struct.unpack_from("<256H", data, header[6])
    colours = []
    for value in palette:
        colours.extend((((value >> shift) & 31) << 3 | ((value >> shift) & 31) >> 2 for shift in (0, 5, 10)))
    tiles = []
    for tile in range(total):
        pixels = bytearray()
        for y in range(size):
            for x in range(size):
                if tile < n4:
                    at = 44 + tile * size * size // 2 + y * size // 2
                    byte_x = (x // 8) * 4 + (3 - (x % 8) // 2) if nibble_order == "word" else size // 2 - 1 - x // 2
                    packed = data[at + byte_x]
                    local = packed >> 4 if x % 2 == 0 else packed & 15
                    value = data[remaps + ids[tile] * 16 + local]
                else:
                    at = 44 + n4 * size * size // 2 + (tile - n4) * size * size
                    value = data[at + y * size + x]
                pixels.append(value)
        image = Image.frombytes("P", (size, size), bytes(pixels))
        image.putpalette(colours)
        image.info["transparency"] = 0
        tiles.append(image.convert("RGBA"))
    width, height = header[7] * size, header[8] * size
    output = Image.new("RGBA", (width, height))
    for pw, ph, cells in planes:
        for y in range(ph):
            for x in range(pw):
                index = cells[y * pw + x]
                if not index:
                    continue
                for quad in range(4):
                    ref = metas[index * 4 + quad]
                    if not ref & 0x3fffffff:
                        continue
                    tile = tiles[ref & 0x3fffffff]
                    if ref & 0x40000000:
                        tile = tile.transpose(Image.Transpose.FLIP_LEFT_RIGHT)
                    if ref & 0x80000000:
                        tile = tile.transpose(Image.Transpose.FLIP_TOP_BOTTOM)
                    output.paste(tile, (x * size * 2 + quad % 2 * size, y * size * 2 + quad // 2 * size), tile)
    return output


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--input", type=pathlib.Path, default=pathlib.Path("output/zodiac-lvc-smoke"))
    parser.add_argument("--render", type=pathlib.Path)
    parser.add_argument("--name", default="")
    parser.add_argument("--nibble-order", choices=("word", "row"), default="word")
    args = parser.parse_args()
    result = []
    for path in args.input.glob("*.bin"):
        if path.stem in ("textures", "modldata", "sndefx", "peddata") or args.name and path.stem != args.name:
            continue
        data = path.read_bytes()
        parsed = read_scene(data)
        header, size, remaps, ids, metas, planes = parsed
        record = {"name": path.stem, "tile_size": size, "size": [header[7] * size, header[8] * size],
                  "tiles": header[10], "four_bpp_tiles": header[9], "palette_remaps": max(ids) + 1,
                  "metatiles": len(metas) // 4, "planes": len(planes),
                  "plane_sha256": [hashlib.sha256(struct.pack("<" + "H" * len(p[2]), *p[2])).hexdigest() for p in planes]}
        if args.render:
            args.render.mkdir(parents=True, exist_ok=True)
            image = render(data, parsed, args.nibble_order)
            record["rgba_sha256"] = hashlib.sha256(image.tobytes()).hexdigest()
            image.save(args.render / (path.stem + ".png"))
            image.thumbnail((1024, 1024))
            image.save(args.render / (path.stem + "-preview.png"))
        result.append(record)
    print(json.dumps(result, indent=2))


if __name__ == "__main__":
    main()

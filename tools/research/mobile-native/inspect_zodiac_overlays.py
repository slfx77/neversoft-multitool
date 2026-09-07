"""Inspect Zodiac 0x50 overlay streams without executing the game.

Optional --render DIRECTORY writes candidate 128x128 BGR555 previews using Pillow.
The GBA shape comparison is independent of colour conversion and runtime code.
"""
import argparse
import collections
import hashlib
import json
import pathlib
import struct
import sys

sys.dont_write_bytecode = True
import inspect_zodiac_lvc as lvc


def decode_halfword_rle(source):
    if len(source) < 4 or source[0] != 0x50:
        raise ValueError("Not a type-0x50 stream")
    size = int.from_bytes(source[1:4], "little")
    if not 0 < size <= 0xffffff or size % 2:
        raise ValueError("Invalid halfword output size")
    output = bytearray()
    position = 4
    while len(output) < size:
        if position >= len(source):
            raise ValueError("Truncated opcode")
        opcode = source[position]
        position += 1
        count = opcode & 127
        amount = count * 2 if opcode & 128 else (count + 1) * 2
        needed = 2 if opcode & 128 else amount
        if position + needed > len(source) or len(output) + amount > size:
            raise ValueError("Truncated operand or output overrun")
        output.extend(source[position:position + needed] * count if opcode & 128
                      else source[position:position + needed])
        position += needed
    if (position + 3) & ~3 != len(source):
        raise ValueError("Unexpected stream tail")
    return bytes(output), position


def gba_page_masks(rom):
    masks = {}
    position = 0
    while True:
        position = rom.find(b"\x30\x00\x10\x00", position)
        if position < 0:
            return masks
        start = position
        position += 1
        cursor = start + 4
        output = bytearray()
        try:
            while len(output) < 4096:
                opcode = rom[cursor]
                cursor += 1
                if opcode & 128:
                    output.extend(bytes([rom[cursor]]) * ((opcode & 127) + 3))
                    cursor += 1
                else:
                    count = opcode + 1
                    output.extend(rom[cursor:cursor + count])
                    cursor += count
            if len(output) == 4096:
                masks[start] = bytes(bool(value) for value in output)
        except IndexError:
            pass


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--catalog", type=pathlib.Path,
                        default=pathlib.Path(__file__).resolve().parents[3] / "Sample/Builds/mobile-catalog.json")
    parser.add_argument("--render", type=pathlib.Path)
    args = parser.parse_args()
    bank = next(lvc.decode_lvc(data)[0] for name, _, data in lvc.lvc_members(lvc.zodiac_contents(args.catalog))
                if name == "textures.lvc")
    count = (struct.unpack_from("<I", bank, 52)[0] - 4) // 52
    records = [(bank[at:at + 48].split(b"\0")[0].decode("ascii"), struct.unpack_from("<I", bank, at + 48)[0])
               for at in range(4, 4 + count * 52, 52)]
    gba = next(args.catalog.parent.glob("*Pro Skater 4*GBA*/*.gba"), None)
    masks = gba_page_masks(gba.read_bytes()) if gba else {}
    digest = hashlib.sha256()
    result = []
    previews = []
    for index in range(0, count - 1, 2):
        name = records[index][0].removesuffix("_pal_start")
        offset, end = records[index + 1][1], records[index + 2][1]
        source = bank[offset:end]
        if source[0] != 0x50:
            continue
        decoded, used = decode_halfword_rle(source)
        digest.update(decoded)
        words = struct.unpack("<" + "H" * (len(decoded) // 2), decoded)
        assert len(words) == 128 * 128
        doubled = all(words[y * 128 + x] == words[y * 128 + x + 1]
                      == words[(y + 1) * 128 + x] == words[(y + 1) * 128 + x + 1]
                      for y in range(0, 128, 2) for x in range(0, 128, 2))
        mask = bytes(words[y * 128 + x] != 0x7c1f for y in range(0, 128, 2) for x in range(0, 128, 2))
        result.append({"name": name, "offset": offset, "encoded_bytes": used,
                       "alignment_hex": source[used:].hex(), "decoded_bytes": len(decoded),
                       "sha256": hashlib.sha256(decoded).hexdigest(), "exact_2x2_replication": doubled,
                       "matching_gba_64x64_masks": [f"0x{at:X}" for at, other in masks.items() if mask == other],
                       "unique_halfwords": len(set(words)), "common_halfwords": collections.Counter(words).most_common(5)})
        if args.render:
            from PIL import Image
            rgba = bytearray()
            for word in words:
                rgb = [(word >> shift) & 31 for shift in (0, 5, 10)]
                rgba.extend([(value << 3) | (value >> 2) for value in rgb])
                rgba.append(0 if word == 0x7c1f else 255)
            args.render.mkdir(parents=True, exist_ok=True)
            picture = Image.frombytes("RGBA", (128, 128), bytes(rgba))
            picture.save(args.render / (name + ".png"))
            previews.append((name, picture))
    if args.render:
        from PIL import Image, ImageDraw
        montage = Image.new("RGB", (5 * 230, ((len(previews) + 4) // 5) * 168), (235, 235, 235))
        draw = ImageDraw.Draw(montage)
        for i, (name, picture) in enumerate(previews):
            x, y = (i % 5) * 230, (i // 5) * 168
            montage.paste(picture, (x + 48, y), picture)
            draw.text((x + 3, y + 132), name, fill=(0, 0, 0))
        montage.save(args.render / "candidate-128-bgr555.png")
    print(json.dumps({"aggregate_sha256": digest.hexdigest(), "entries": result}, indent=2))


if __name__ == "__main__":
    main()

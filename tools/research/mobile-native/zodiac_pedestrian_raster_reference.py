#!/usr/bin/env python3
"""Static Zodiac pedestrian tiles, native palette and component drawing reference.

This models the literal unscaled indexed sprite path with an explicit origin of
zero. It does not execute the PRC or infer gameplay animation/placement state.
Tile submission equations are checked independently against whole-component
image assembly. Source bounds retain transparent tile margins and authored XY.
"""
import argparse
import hashlib
import json
from pathlib import Path
import struct

import capstone
from PIL import Image, ImageDraw, ImageOps
from inspect_zodiac_lvc import zodiac_contents, lvc_members, decode_lvc
from inspect_zodiac_native import arm_resource, ARM_SHA
from inspect_zodiac_pedestrian_bank import BANK_SHA


def sha(raw):
    return hashlib.sha256(raw).hexdigest()


def native_rgb(raw):
    # 7CC10: RGB555 becomes RGB565 with the low green bit zero. Expand the
    # resulting framebuffer channels by bit replication for the PNG preview.
    red, green, blue = raw & 31, raw >> 5 & 31, raw >> 10 & 31
    rgb565 = red << 11 | green << 6 | blue
    g6 = green << 1
    return (red << 3 | red >> 2, g6 << 2 | g6 >> 4, blue << 3 | blue >> 2, 255), rgb565


def render(frame, bank, palette, flip_x=False, flip_y=False):
    draws = []
    components = []
    for component in frame['components']:
        packed = struct.unpack_from('<I', bank, component['offset'] + 4)[0]
        assert packed == component['packedAttribute0'] | component['packedAttribute1'] << 16
        width, height = component['tileWidth'], component['tileHeight']
        source_x, source_y = packed >> 16 & 511, packed & 255
        # 8C7A0/8C884/8C970/8CA64: flip changes the submission origin by the
        # frame dimension in tiles; no guessed component-width subtraction.
        x = (frame['dimensionBytes'][0] * 8 - source_x if flip_x else source_x) & 511
        y = (frame['dimensionBytes'][1] * 8 - source_y if flip_y else source_y) & 255
        if x >= 376:
            x -= 512  # 78748 uses 376, not generic nine-bit sign extension.
        if y >= 208:
            y -= 256  # 78758 uses 208, not generic eight-bit sign extension.
        native_x, native_y = x, y
        indices = bytearray(width * height * 64)
        tiles = []
        for row in range(height):
            for column in range(width):
                offset = component['tileOffset'] + (row * width + column) * 32
                raw = bank[offset:offset + 32]
                tile = bytes((raw[pixel // 2] >> (4 * (pixel & 1))) & 15 for pixel in range(64))
                tx, ty = native_x + column * (-8 if flip_x else 8), native_y + row * (-8 if flip_y else 8)
                tiles.append((tx, ty, tile))
                draws.append(dict(component=component['index'], tileRow=row, tileColumn=column,
                                  sourceOffset=offset, x=tx, y=ty, flipX=flip_x, flipY=flip_y))
                for py in range(8):
                    start = ((row * 8 + py) * width + column) * 8
                    indices[start:start + 8] = tile[py * 8:py * 8 + 8]
        if flip_x:
            x -= (width - 1) * 8
        if flip_y:
            y -= (height - 1) * 8
        rgba = bytes(channel for index in indices for channel in (palette[index] if index else (0, 0, 0, 0)))
        assembled = Image.frombytes('RGBA', (width * 8, height * 8), rgba)
        if flip_x:
            assembled = ImageOps.mirror(assembled)
        if flip_y:
            assembled = ImageOps.flip(assembled)
        components.append((x, y, assembled, tiles))
    left, top = min(draw['x'] for draw in draws), min(draw['y'] for draw in draws)
    right, bottom = max(draw['x'] + 8 for draw in draws), max(draw['y'] + 8 for draw in draws)
    width, height = right - left, bottom - top
    assert 0 < width <= 512 and 0 < height <= 256
    native = bytearray(width * height * 4)
    independent = Image.new('RGBA', (width, height))
    # Native queue78640 reads count-1 down to0. Components were submitted in
    # physical order, so component0 paints last; tiles do not overlap within a
    # component. Do not sort the components by inferred visual depth.
    for x, y, assembled, tiles in reversed(components):
        independent.alpha_composite(assembled, (x - left, y - top))
        for tx, ty, tile in tiles:
            for py in range(8):
                for px in range(8):
                    index = tile[(7 - py if flip_y else py) * 8 + (7 - px if flip_x else px)]
                    if index:
                        at = ((ty + py - top) * width + tx + px - left) * 4
                        native[at:at + 4] = bytes(palette[index])
    assert independent.tobytes() == native
    return independent, [left, top, width, height], draws


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--catalog', type=Path, default=Path('Sample/Builds/mobile-catalog.json'))
    parser.add_argument('--census', type=Path, default=Path('output/mobile-zodiac-pedestrian-bank/census.json'))
    parser.add_argument('--output', type=Path, default=Path('output/mobile-zodiac-pedestrian-raster-reference'))
    args = parser.parse_args()
    contents = zodiac_contents(args.catalog)
    arm, _, _ = arm_resource(next(contents.rglob('*.prc')).read_bytes())
    bank = next(decode_lvc(raw)[0] for name, _, raw in lvc_members(contents) if name == 'peddata.lvc')
    assert sha(arm) == ARM_SHA and sha(bank) == BANK_SHA
    census = json.loads(args.census.read_text())
    assert census['armSha256'] == ARM_SHA and census['bankSha256'] == BANK_SHA
    word = lambda offset: struct.unpack_from('<I', arm, offset)[0]
    assert word(0x57b8) == 0xa39d0
    palettes = [word(0xa39d0 + level * 60 + 48) for level in range(9)]
    assert palettes == [0x92198] * 9
    colors = [native_rgb(color) for color in struct.unpack_from('<160H', arm, palettes[0])]
    table_palettes = {}
    configs = []
    for literal in range(0x62258, 0x622d4, 4):
        at = word(literal)
        fields = struct.unpack_from('<6I', arm, at)
        table = next(table for table in census['tables'] if table['tableOffset'] == fields[0])
        assert fields[2] in range(5, 10) and table['index'] not in table_palettes
        table_palettes[table['index']] = fields[2]
        configs.append(dict(offset=at, literalOffset=literal, rawHex=arm[at:at + 24].hex(),
                            table=table['index'], palette=fields[2]))
    args.output.mkdir(parents=True, exist_ok=True)
    proofs = []
    for name, start, end, mode in [
        ('palette-load', 0x55a4, 0x55e8, capstone.CS_MODE_ARM),
        ('palette-copy', 0x2e14, 0x2e90, capstone.CS_MODE_ARM),
        ('palette-convert', 0x7cc10, 0x7cc34, capstone.CS_MODE_ARM),
        ('config-palette', 0x8d340, 0x8d390, capstone.CS_MODE_THUMB),
        ('component-submission', 0x8c7a0, 0x8cb68, capstone.CS_MODE_THUMB),
        ('sprite-submit', 0x8cbfc, 0x8cd38, capstone.CS_MODE_THUMB),
        ('sprite-cache', 0x8cef8, 0x8d2e0, capstone.CS_MODE_THUMB),
        ('queue-and-tile-order', 0x78640, 0x78e94, capstone.CS_MODE_ARM),
        ('indexed-pixel-path', 0x7aaf8, 0x7b25c, capstone.CS_MODE_ARM),
    ]:
        decoder = capstone.Cs(capstone.CS_ARCH_ARM, mode)
        decoder.skipdata = True
        (args.output / (name + '.txt')).write_text('\n'.join(
            f'{i.address:08x} {i.mnemonic} {i.op_str}' for i in decoder.disasm(arm[start:end], start)))
        proofs.append(dict(name=name, start=start, end=end, sha256=sha(arm[start:end])))
    frames = {frame['offset']: frame for frame in census['frames']}
    records = []
    thumbnails = []
    for table in census['tables']:
        palette = table_palettes[table['index']]
        for frame_offset in sorted(set(table['frameOffsets'])):
            frame = frames[frame_offset]
            assert sha(bank[frame_offset:frame_offset + frame['length']]) == frame['sha256']
            assert bank[frame_offset:frame_offset + 8].hex() == frame['headerHex']
            for fx, fy in [(False, False), (True, False), (False, True), (True, True)]:
                img, bounds, draws = render(frame, bank, [color[0] for color in colors[palette * 16:palette * 16 + 16]], fx, fy)
                name = f'table_{table["index"]:02d}_frame_{frame["index"]:03d}_flip_{int(fx)}{int(fy)}.png'
                img.save(args.output / name)
                records.append(dict(table=table['index'], frame=frame['index'], frameOffset=frame_offset,
                                    flipX=fx, flipY=fy, palette=palette, bounds=bounds, rgbaSha256=sha(img.tobytes()),
                                    file=name, draws=draws))
                if frame_offset == table['frameOffsets'][0] and not fx and not fy:
                    thumbnails.append((table['index'], img))
    contact = Image.new('RGB', (8 * 120, 4 * 130), (45, 45, 45))
    labels = ImageDraw.Draw(contact)
    for index, (table, img) in enumerate(thumbnails):
        x, y = index % 8 * 120, index // 8 * 130
        contact.paste(img, (x + (120 - img.width) // 2, y + 20), img)
        labels.text((x + 5, y + 4), f'Table {table}', fill='white')
    contact.save(args.output / 'table-first-frames.png')
    report = dict(armSha256=ARM_SHA, bankSha256=BANK_SHA, proofs=proofs, configs=configs,
                  paletteOffset=palettes[0], paletteRawHex=arm[palettes[0]:palettes[0] + 320].hex(),
                  paletteRgb565=[color[1] for color in colors], physicalFrames=len(frames), views=len(records),
                  pixels=sum(row['bounds'][2] * row['bounds'][3] for row in records),
                  tileDecisions=sum(len(row['draws']) for row in records), records=records,
                  policy='Explicit origin zero and global XY flip flags, unscaled native indexed path, full authored tile bounds; native RGB555-to-RGB565 conversion then channel bit replication. Animation and gameplay selection are separate.')
    (args.output / 'reference.json').write_text(json.dumps(report, separators=(',', ':')) + '\n')
    print(json.dumps({key: report[key] for key in ('physicalFrames', 'views', 'pixels', 'tileDecisions', 'policy')}, indent=2))


if __name__ == '__main__':
    main()

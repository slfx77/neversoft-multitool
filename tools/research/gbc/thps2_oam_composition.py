"""Retained THPS2 hardware OAM/VRAM composition and snapshot assembly checks.

No emulator run or static asset census is performed. A transparent sprite plane
has no inferred background priority or HUD timing; actual pixel comparisons use
only retained gameplay rows with independently checked priority conditions.
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path

from PIL import Image

from thps2_oam import (ROOT, ROM, ROM_SHA256, GOLDEN, Assembler, CONTRACT, OBJECTS,
                       contract, execute, seed_memory, obj)
from thps2_levels import capture_bytes, read_fields, sha, word
from thps2_sprites import emit_object


def compose(oam, vram, palette):
    if len(oam) != 160 or len(vram) != 16384 or len(palette) != 64:
        raise ValueError('Composition requires 40 OAM records, both VRAM banks and eight OBJ palettes')
    pixels = bytearray(160 * 144 * 4)
    owners = [-1] * (160 * 144)
    selected = []
    for y in range(144):
        line = [index for index in range(40) if oam[index * 4] - 16 <= y < oam[index * 4]][:10]
        selected.append(line)
        for x in range(160):
            for index in line:
                py, px, tile, flags = oam[index * 4:index * 4 + 4]
                left, top = px - 8, py - 16
                if not left <= x < left + 8:
                    continue
                sy = y - top
                if flags & 64:
                    sy = 15 - sy
                sx = x - left
                bit = sx if flags & 32 else 7 - sx
                at = (8192 if flags & 8 else 0) + (tile & 254) * 16 + sy * 2
                color = (vram[at] >> bit & 1) | (vram[at + 1] >> bit & 1) << 1
                if not color:
                    continue
                rgb = word(palette, (flags & 7) * 8 + color * 2)
                output = (y * 160 + x) * 4
                pixels[output:output + 4] = bytes([((rgb >> shift & 31) * 255 + 15) // 31
                                                  for shift in (0, 5, 10)] + [255])
                owners[y * 160 + x] = index
                break
    return bytes(pixels), owners, selected


def retained(rom, tables, output):
    rows = []
    folder = ROOT / 'TestOutput/gbc-bizhawk/thps2-level-natural-03'
    for frame in (3300, 3600, 3900, 4200):
        stem = folder / f'frame_{frame:06}'
        wram = capture_bytes(stem, 'wram')
        vram = capture_bytes(stem, 'vram')
        oam = capture_bytes(stem, 'oam')
        io = capture_bytes(stem, 'io')
        _, fields = read_fields(stem.with_suffix('.State'))
        palette = fields['p_->cpu/mem_/lcd_/objpData_']
        assert len(palette) == 64 and (io[0x70] & 7 or 1) == 1 and io[0x40] & 4
        assert all(not byte & 128 for byte in vram[0x3800:0x4000])
        rgba, owners, selected = compose(oam, vram, palette)
        actual = Image.open(stem.with_suffix('.png')).convert('RGBA').tobytes()
        compared = []
        opaque = bytearray()
        by_bank = [0, 0]
        for pixel in range(160 * 128):
            owner = owners[pixel]
            if owner < 0:
                continue
            assert not oam[owner * 4 + 3] & 128
            at = pixel * 4
            assert rgba[at:at + 4] == actual[at:at + 4], (frame, pixel % 160, pixel // 160, owner)
            opaque.extend(actual[at:at + 4])
            compared.append(pixel)
            by_bank[bool(oam[owner * 4 + 3] & 8)] += 1
        image_path = output / f'native-{frame}-sprite-plane.png'
        Image.frombytes('RGBA', (160, 144), rgba).save(image_path)

        # Post-renderer object coordinates already include camera adjustment.
        # Calling just the draw helper preserves that explicitly observed boundary.
        memory = seed_memory(rom)
        memory[0xC000:0xE000] = wram[:8192]
        memory[0xFF00:] = io
        expected = bytearray()
        calls = []
        for index in range(20):
            address = OBJECTS[index]
            if not memory[address] & 64:
                continue
            object_bytes = bytes(memory[address:address + 39])
            independent, info = emit_object(rom, object_bytes, index == 7, wram)
            remaining = 40 - len(expected) // 4
            if remaining == 0:
                break
            memory[0xFFFA] = remaining
            memory[0xC007] = 13 if index == 7 else 0
            cursor = 0xDE00 + len(expected)
            before = bytes(memory)
            native = execute(rom, before, entry=0x40A6, object_address=address, cursor=cursor)
            model = Assembler(rom, before, tables).run(entry=0x40A6, object_address=address, cursor=cursor)
            assert native.trace == model.trace
            assert contract(native.mem) == contract(model.memory)
            part = independent[:remaining * 4]
            assert native.mem[cursor:cursor + len(part)] == part
            expected.extend(part)
            memory[:] = native.mem
            calls.append(dict(objectIndex=index, objectAddress=address, objectHex=object_bytes.hex(),
                              inputContractHex=contract(before).hex(), outputContractHex=contract(native.mem).hex(),
                              cursor=cursor, remaining=remaining, instructions=native.executed,
                              orderedWrites=native.trace, sourceFrame=info['frame']))
        for index in range(len(expected), 160, 4):
            memory[0xDE00 + index] = 0xF0
        shadow = bytes(memory[0xDE00:0xDEA0])
        assert shadow == wram[0x1E00:0x1EA0], (frame, 'post-state shadow reassembly')
        hardware_differences = [index for index, (a, b) in enumerate(zip(shadow, oam)) if a != b]
        assert hardware_differences == ([64, 68] if frame == 3900 else [])
        rows.append(dict(frame=frame, sourceStateSha256=sha(stem.with_suffix('.State').read_bytes()),
                         hardwareOamHex=oam.hex(), shadowOamHex=shadow.hex(), hardwareDifferences=hardware_differences,
                         vramHex=vram.hex(), objectPaletteHex=palette.hex(), spritePlaneRgbaSha256=sha(rgba),
                         sourcePngSha256=sha(stem.with_suffix('.png').read_bytes()),
                         nativeOpaquePixelIndices=compared, nativeOpaqueRgbaSha256=sha(opaque),
                         comparedPixelsByVramBank=by_bank, selectedScanlineEntries=selected,
                         helperCalls=calls, helperInstructions=sum(call['instructions'] for call in calls),
                         scope='Post-renderer object/helper source replay; exact current shadow, with a separate prior hardware snapshot. Opaque native gameplay pixels only; no inferred HUD/object-enable timing.'))
    return rows


def synthetic():
    palette = bytes((index * 7 + 3) & 255 for index in range(64))
    vram = bytearray(16384)
    # Two colors in different physical banks, plus an asymmetric tile pair.
    for row in range(16):
        vram[row * 2] = 0xFF
        vram[8192 + row * 2 + 1] = 0xFF
        vram[32 + row * 2] = (1 << (row & 7))
        vram[32 + row * 2 + 1] = (0x81 if row & 1 else 0x18)
    seed = bytearray(160)
    for index in range(40):
        seed[index * 4] = 0xF0
    cases = []
    def add(name, entries):
        oam = bytearray(seed)
        for index, entry in enumerate(entries):
            oam[index * 4:index * 4 + 4] = bytes(entry)
        rgba, owners, selected = compose(oam, vram, palette)
        cases.append(dict(name=name, hardwareOamHex=oam.hex(), rgbaSha256=sha(rgba),
                          opaquePixels=sum(index >= 0 for index in owners),
                          selectedScanlineEntries=selected))
    for flags in (0, 8, 0x20, 0x40, 0x60, 0x68, 0x80, 0xFF):
        for tile in (0, 1, 2, 3, 254, 255):
            add(f'bank-flip-palette-tile-{flags:02X}-{tile}', [(32, 40, tile, flags)])
    for py in (0, 1, 15, 16, 143, 144, 159, 160, 255):
        for px in (0, 1, 7, 8, 159, 160, 167, 168, 255):
            add(f'clip-{py}-{px}', [(py, px, 2, 0x20)])
    add('lower-index-color-wins', [(32, 40, 0, 0), (32, 40, 0, 8)])
    add('transparent-lower-index-falls-through', [(32, 40, 4, 0), (32, 40, 0, 8)])
    add('priority-bit-does-not-change-obj-winner', [(32, 40, 0, 0x80), (32, 40, 0, 8)])
    add('ten-x-zero-entries-consume-quota', [(32, 0, 0, 0)] * 10 + [(32, 40, 0, 8)])
    add('ninth-hidden-leaves-tenth-visible', [(32, 0, 0, 0)] * 9 + [(32, 40, 0, 8), (32, 48, 0, 0)])
    add('transparent-ten-entries-consume-quota', [(32, 40, 4, 0)] * 10 + [(32, 40, 0, 8)])
    by_name = {row['name']: row for row in cases}
    assert by_name['ten-x-zero-entries-consume-quota']['opaquePixels'] == 0
    assert by_name['transparent-ten-entries-consume-quota']['opaquePixels'] == 0
    assert by_name['ninth-hidden-leaves-tenth-visible']['opaquePixels'] == 128
    assert by_name['lower-index-color-wins']['rgbaSha256'] == by_name['priority-bit-does-not-change-obj-winner']['rgbaSha256']
    for flags in (0, 8, 0x20, 0x40, 0x60, 0x68, 0x80, 0xFF):
        for low in (0, 2, 254):
            assert by_name[f'bank-flip-palette-tile-{flags:02X}-{low}']['rgbaSha256'] == by_name[f'bank-flip-palette-tile-{flags:02X}-{low + 1}']['rgbaSha256']
    return dict(vramHex=vram.hex(), objectPaletteHex=palette.hex(), cases=cases,
                policy='Explicit physical 8x16 CGB sprite-plane inputs; synthetic boundaries are not native framebuffer observations')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, default=ROOT / 'TestOutput/gbc-thps2-oam')
    parser.add_argument('--golden', type=Path)
    args = parser.parse_args()
    output = args.output.resolve()
    assert output.is_relative_to(ROOT / 'TestOutput')
    output.mkdir(parents=True, exist_ok=True)
    rom = ROM.read_bytes()
    assert sha(rom) == ROM_SHA256
    source_bytes = GOLDEN.read_bytes()
    tables = json.loads(source_bytes)['pieceCensus']['tables']
    native = retained(rom, tables, output)
    result = dict(schemaVersion=1, romSha256=ROM_SHA256, tableFixtureSha256=sha(source_bytes),
                  contractAddresses=CONTRACT, native=native, synthetic=synthetic(),
                  spritePlanePolicy='CGB lower OAM index wins; first ten Y-eligible objects per scanline including offscreen-X/transparent entries; even tile index, physical VRAM bank, flips and eight palettes; color zero transparent; background priority remains separate',
                  totals=dict(nativeCaptures=len(native), helperCalls=sum(len(row['helperCalls']) for row in native),
                              helperInstructions=sum(row['helperInstructions'] for row in native),
                              nativeOpaquePixels=sum(sum(row['comparedPixelsByVramBank']) for row in native),
                              bank1NativeOpaquePixels=sum(row['comparedPixelsByVramBank'][1] for row in native)))
    report = output / 'native-composition.json'
    report.write_text(json.dumps(result, separators=(',', ':')) + '\n', encoding='utf-8')
    if args.golden:
        args.golden.write_bytes(report.read_bytes())
    assert sha(ROM.read_bytes()) == ROM_SHA256
    print(json.dumps(dict(passed=True, report=str(report), bytes=report.stat().st_size,
                         syntheticCases=len(result['synthetic']['cases']), **result['totals'])), flush=True)


if __name__ == '__main__':
    main()

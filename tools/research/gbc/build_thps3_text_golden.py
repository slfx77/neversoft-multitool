"""THPS3 font/composition fixtures from original SM83 text output and source tile pixels."""
from __future__ import annotations
import argparse
import json
from pathlib import Path
import random

from thps3_runtime_sprites import TextCpu, source_census, text_frame, text_palette
import thps3_sprites as sprites


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('rom', type=Path)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    rom = args.rom.read_bytes()
    assert len(rom) == 1048576 and sprites.sha(rom) == sprites.SHA
    cpu = TextCpu(rom)
    styles = []
    instructions = 0
    for style in range(4):
        cpu.mem[0xD74A] = 255
        cpu.mem[0xFF8B] = 2; cpu.write_mem(0x2150, 2)
        cpu.r[7] = style
        instructions += cpu.call(0x76A6, 2000)
        palette = bytes(cpu.mem[0xD76B:0xD775])
        assert palette == text_palette(rom, style)
        styles.append(dict(index=style, nativePaletteHex=palette.hex()))
    glyphs = []
    for row in range(2):
        for code in range(32, 96):
            raw = sprites.read(rom, 0x2D, 0x6A5F + row*1024 + (code-32)*16, 16)
            rasters = []
            for style in styles:
                colors = sprites.palette_words(bytes.fromhex(style['nativePaletteHex'])[1:])[0]
                rgba = bytearray(256)
                for y in range(8):
                    for x in range(8):
                        color = (raw[y*2] >> (7-x) & 1) | ((raw[y*2+1] >> (7-x) & 1) << 1)
                        if color:
                            at = (y*8+x)*4
                            rgba[at:at+4] = bytes([((colors[color] >> bit & 31)*255+15)//31 for bit in (0, 5, 10)]+[255])
                rasters.append(dict(style=style['index'], rgbaSha256=sprites.sha(rgba)))
            glyphs.append(dict(sheet=row, codepoint=code, width=rom[0x3A55+code-32],
                               rawHex=raw.hex(), rasters=rasters))
    cases = [(b'GET READY', b'3'), (b'GET READY', b'2'), (b'GET READY', b'1'),
             (b'GET READY', b' '), (b'SKATE!', b' '), (b'TOTAL', b'123456'),
             (b'AEIOU'*6, b'Z'*31), (b' '*31, b' '), (b'', b'!')]
    for code in range(32, 96):
        cases.extend(((bytes((code,)), b' '), (b' ', bytes((code,)))))
    rng = random.Random(0x390375D5)
    for _ in range(128):
        first = bytes(rng.randrange(32, 96) for _ in range(rng.randrange(1, 32)))
        second = bytes(rng.randrange(32, 96) for _ in range(rng.randrange(0, 32)))
        cases.append((first, second))
    rows = []
    for first, second in cases:
        cpu.mem[0xC000:0xE000] = bytes(8192)
        cpu.mem[0xD706:0xD726] = first.ljust(32, b'\0')
        cpu.mem[0xD726:0xD746] = second.ljust(32, b'\0')
        cpu.mem[0xD74B:0xD76B] = sprites.read(rom, 2, 0x7463, 32)
        cpu.mem[0xD79A:0xD79C] = (0xD4BA).to_bytes(2, 'little')
        cpu.mem[0xD4C7] = 0x66
        cpu.mem[0xFF8B] = 2; cpu.write_mem(0x2150, 2)
        cpu.mem[0xFF41] = 0
        instructions += cpu.call(0x75D5, 100000)
        pieces = cpu.mem[0xD749]
        assert 1 <= pieces <= 8
        art = bytes(cpu.mem[0xD300:0xD300+pieces*32])
        assert art == cpu.mem[0x8560:0x8560+len(art)]
        template = bytes(cpu.mem[0xD74B:0xD76B])
        record = dict(frameHex=template[:8+pieces*3].hex())
        rasters = []
        for style in styles:
            colors = sprites.palette_words(bytes.fromhex(style['nativePaletteHex'])[1:])
            for flip in (0, 32, 64, 96):
                layout, rgba = sprites.render_source_frame(text_frame(record), art, colors, flip)
                rasters.append(dict(style=style['index'], flip=flip, **layout, rgbaSha256=sprites.sha(rgba)))
        rows.append(dict(first=first.decode(), second=second.decode(),
            effectiveLines=[bytes(cpu.mem[start:start+32]).split(b'\0')[0].decode() for start in (0xD706, 0xD726)],
            lineWidths=list(cpu.mem[0xD746:0xD748]), width=cpu.mem[0xD748], pieceCount=pieces,
            fullTemplateHex=template.hex(), artHex=art.hex(), rasters=rasters))
    source = source_census(rom)['text']
    report = dict(schemaVersion=1, romSha256=sprites.SHA, source=source, styles=styles, glyphs=glyphs,
        cases=rows, sourceInstructions=instructions,
        evidence='Expected effective strings, widths, templates, artwork and palettes come only from original75D5/76A6 SM83 execution; raster expectations decode that original output through the independent source renderer. Deterministic explicit input cases are separate from retained native gameplay captures.')
    output = args.output.resolve()
    assert output != args.rom.resolve()
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(report, indent=2)+'\n')
    assert args.rom.read_bytes() == rom
    print(json.dumps(dict(cases=len(rows), glyphs=len(glyphs), sourceInstructions=instructions,
                         rasterCases=len(rows)*16+len(glyphs)*4, bytes=output.stat().st_size,
                         sha256=sprites.sha(output.read_bytes()), originalsUnchanged=True)))


if __name__ == '__main__':
    main()

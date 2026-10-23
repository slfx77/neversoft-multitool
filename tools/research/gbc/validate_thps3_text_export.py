"""Verify THPS3 font/text exports against source bytes and original text/palette instructions."""
from __future__ import annotations
import argparse
import json
from pathlib import Path
from gbc_sample_paths import build_dir
from PIL import Image

from thps3_runtime_sprites import TextCpu, region, shorten, text_frame
import thps3_sprites as sprites
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import gbc_rom  # noqa: E402

ROOT = Path(__file__).resolve().parents[3]
_DEFAULT_BUILD = "Tony Hawk's Pro Skater 3 (2001-11, GBC - Final)"


def __getattr__(name):
    """Resolve the legacy source path only when it is explicitly requested."""
    if name == "ROM":
        return gbc_rom(_DEFAULT_BUILD)
    raise AttributeError(f"module {__name__!r} has no attribute {name!r}")


def source(rom, bank, address, count):
    value = region(rom, bank, address, count)
    del value['hex']
    return value


def validate(directory, rom_path):
    directory = directory.resolve()
    rom_path = (rom_path or gbc_rom(_DEFAULT_BUILD)).resolve()
    rom = rom_path.read_bytes(); stamp = rom_path.stat().st_mtime_ns
    assert len(rom) == 1048576 and sprites.sha(rom) == sprites.SHA
    manifest_path = directory/'gbc-text-manifest.json'
    doc = json.loads(manifest_path.read_text())
    assert doc['schemaVersion'] == 1 and doc['titleId'] == 'thps3-gbc'
    assert doc['sourceName'] == rom_path.name and doc['sourceSha256'] == sprites.SHA
    assert doc['maximumOutputBytes'] == 32*1024*1024
    assert 'Two explicit ASCII20..5F lines' in doc['inputPolicy']
    assert 'no finite authored group6 frame' in doc['runtimePolicy']
    regions = [(0, 0x3A55, 64), (2, 0x7463, 32), (0, 0x3A95, 6),
               (0, 0x3903, 0x152), (2, 0x75D5, 0x12D)]
    expected_fonts = []
    for sheet in range(2):
        address = 0x6A5F + sheet*1024
        regions.append((0x2D, address, 1024))
        glyphs = []
        for code in range(32, 96):
            glyph_address = address+(code-32)*16
            regions.append((0x2D, glyph_address, 16))
            width = rom[0x3A55+code-32]
            glyphs.append(dict(codepoint=code, storedWidth=width,
                source=source(rom, 0x2D, glyph_address, 16), advance=width-1 if width else 3))
        expected_fonts.append(dict(index=sheet, source=source(rom, 0x2D, address, 1024), glyphs=glyphs))
    assert doc['fonts'] == expected_fonts
    assert doc['styles'] == [dict(index=i, source=source(rom, 2, 0x76E2+i*6, 6)) for i in range(4)]
    regions.extend((2, 0x76E2+i*6, 6) for i in range(4))
    assert [item['source'] for item in doc['evidence']] == [source(rom, *item) for item in regions[2:5]]
    expected_sources = []
    files, kinds, raster_rows = {}, {}, []
    for bank, address, count in regions:
        item = source(rom, bank, address, count)
        path = f"raw/rom_{item['romOffset']:06x}_{count:04x}.bin"
        files[path] = rom[item['romOffset']:item['romOffset']+count]
        kinds[path] = 'sourceRomRegion'
        expected_sources.append(dict(source=item, path=path))
    expected_sources.sort(key=lambda item: (item['source']['romOffset'], item['source']['bytes']))
    assert doc['sources'] == expected_sources
    cpu = TextCpu(rom); instructions = 0; palettes = []

    def raster(path, width, height, rgba, style, sheet, kind):
        with Image.open(directory/path) as image:
            assert image.size == (width, height) and image.convert('RGBA').tobytes() == rgba, path
        files[path] = (directory/path).read_bytes(); kinds[path] = kind
        raster_rows.append(dict(path=path, width=width, height=height,
                                rgbaSha256=sprites.sha(rgba), style=style, fontSheet=sheet))

    for style in range(4):
        cpu.mem[0xD74A] = 255; cpu.mem[0xFF8B] = 2; cpu.write_mem(0x2150, 2)
        cpu.r[7] = style; instructions += cpu.call(0x76A6, 2000)
        native = bytes(cpu.mem[0xD76B:0xD775]); palettes.append(native)
        path = f'palettes/style_{style}.native.bin'
        files[path] = native; kinds[path] = 'constructedNativePalette'
        colors = sprites.palette_words(native[1:])[0]
        for sheet in range(2):
            art = sprites.read(rom, 0x2D, 0x6A5F+sheet*1024, 1024)
            rgba = bytearray(64*64*4)
            for glyph in range(64):
                for y in range(8):
                    low, high = art[glyph*16+y*2:glyph*16+y*2+2]
                    for x in range(8):
                        color = (low >> (7-x) & 1) | ((high >> (7-x) & 1) << 1)
                        if color:
                            at = ((glyph//8*8+y)*64+glyph%8*8+x)*4
                            rgba[at:at+4] = bytes([((colors[color] >> bit & 31)*255+15)//31 for bit in (0, 5, 10)]+[255])
            raster(f'fonts/sheet_{sheet}_style_{style}.png', 64, 64, rgba, style, sheet, 'fontAtlas')
    text = doc['text']
    if text is not None:
        first, second = [value.encode('ascii') for value in text['originalLines']]
        assert all(len(value) <= 31 and all(32 <= byte < 96 for byte in value) for value in (first, second))
        assert first or second
        cpu.mem[0xC000:0xE000] = bytes(8192)
        cpu.mem[0xD706:0xD726] = first.ljust(32, b'\0'); cpu.mem[0xD726:0xD746] = second.ljust(32, b'\0')
        cpu.mem[0xD74B:0xD76B] = sprites.read(rom, 2, 0x7463, 32)
        cpu.mem[0xD79A:0xD79C] = (0xD4BA).to_bytes(2, 'little'); cpu.mem[0xD4C7] = 0x66
        cpu.mem[0xFF8B] = 2; cpu.write_mem(0x2150, 2); cpu.mem[0xFF41] = 0
        instructions += cpu.call(0x75D5, 100000)
        pieces = cpu.mem[0xD749]; assert 1 <= pieces <= 8
        art = bytes(cpu.mem[0xD300:0xD300+pieces*32]); template = bytes(cpu.mem[0xD74B:0xD76B])
        assert art == cpu.mem[0x8560:0x8560+len(art)]
        assert text['effectiveLines'] == [bytes(cpu.mem[at:at+32]).split(b'\0')[0].decode() for at in (0xD706, 0xD726)]
        assert text['lineWidths'] == list(cpu.mem[0xD746:0xD748]) and text['measuredWidth'] == cpu.mem[0xD748]
        assert text['pieceCount'] == pieces and 0 <= text['styleIndex'] < 4
        changes = []
        for line, value in enumerate((first, second)):
            effective, events = shorten(rom, value)
            assert effective.decode() == text['effectiveLines'][line]
            changes.extend(dict(line=line, kind=e['kind'], index=e['index'], original=e['original'], replacement=e.get('replacement')) for e in events)
        assert text['shorteningEvents'] == changes
        assert text['layout'] == dict(pixelWidth=pieces*8, pixelHeight=16, pixelOriginOffsetX=0,
            pixelOriginOffsetY=16, objectAnchorX=0, objectAnchorY=-16, minimumOamOffsetX=8, minimumOamOffsetY=32)
        for key, path in (('image', 'text.png'), ('art', 'text.2bpp.bin'), ('activeTemplate', 'text-frame.bin'), ('fullTemplate', 'text-template.bin')):
            assert text[key] == path
        assert text['palette'] == f"palettes/style_{text['styleIndex']}.native.bin"
        files.update({'text.2bpp.bin': art, 'text-frame.bin': template[:8+pieces*3], 'text-template.bin': template})
        kinds.update({'text.2bpp.bin': 'composedTextArt', 'text-frame.bin': 'activeRuntimeTemplate', 'text-template.bin': 'fullRuntimeTemplate'})
        layout, rgba = sprites.render_source_frame(text_frame(dict(frameHex=template[:8+pieces*3].hex())), art,
                    sprites.palette_words(palettes[text['styleIndex']][1:]))
        raster('text.png', layout['width'], layout['height'], rgba, text['styleIndex'], None, 'composedText')
    assert doc['rasters'] == raster_rows
    assert len(doc['artifacts']) == len(files)
    assert {item['path'] for item in doc['artifacts']} == set(files)
    for item in doc['artifacts']:
        name = item['path']; raw = files[name]
        assert (directory/name).read_bytes() == raw
        assert item == dict(path=name, kind=kinds[name], bytes=len(raw), sha256=sprites.sha(raw))
    actual = {path.relative_to(directory).as_posix() for path in directory.rglob('*') if path.is_file()}
    assert actual == set(files) | {'gbc-text-manifest.json'}
    assert rom_path.read_bytes() == rom and rom_path.stat().st_mtime_ns == stamp
    return dict(passed=True, romSha256=sprites.SHA, originalsUnchanged=True, exportedFiles=len(actual),
        exportBytes=sum((directory/name).stat().st_size for name in actual), sourceRegions=len(expected_sources),
        pngs=len(raster_rows), pixels=sum(row['width']*row['height'] for row in raster_rows),
        textComposed=text is not None, originalInstructions=instructions,
        manifestSha256=sprites.sha(manifest_path.read_bytes()))


def main():
    parser = argparse.ArgumentParser(description=__doc__); parser.add_argument('directory', type=Path)
    parser.add_argument('--rom', type=Path); parser.add_argument('--report', type=Path)
    args = parser.parse_args()
    args.rom = args.rom or gbc_rom(_DEFAULT_BUILD)
    result = validate(args.directory, args.rom)
    report = args.report or args.directory.with_name(args.directory.name+'-source-validation.json')
    if report.resolve() == args.rom.resolve() or (report.exists() and report.samefile(args.rom)) or args.directory.resolve() in report.resolve().parents:
        raise ValueError('Validation report must be outside the export and source')
    report.parent.mkdir(parents=True, exist_ok=True); report.write_text(json.dumps(result, indent=2)+'\n')
    print(json.dumps(result))


if __name__ == '__main__':
    main()

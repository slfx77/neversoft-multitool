"""Bounded THPS2 generic sprite ownership audit, using retained source censuses.

No original instruction execution, emulator, raster production or production
edits. Source-selected menu/HUD contexts are distinct from passive VRAM
observations and from the mutable text producer's ROM prototype records.
"""
from __future__ import annotations

import argparse
from collections import Counter
import hashlib
import json
from pathlib import Path
from gbc_sample_paths import build_dir
import sys

sys.dont_write_bytecode = True
import thps2_screens as screens
import thps2_sprites as sprites
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import gbc_rom  # noqa: E402

ROOT = Path(__file__).resolve().parents[3]
SHA256 = screens.SHA256
ROM = gbc_rom("Tony Hawk's Pro Skater 2 (2000-11, GBC - Final)")


def sha(data):
    return hashlib.sha256(data).hexdigest()


def source(rom, offset, count):
    assert count > 0 and offset // 0x4000 == (offset + count - 1) // 0x4000
    raw = rom[offset:offset + count]
    assert len(raw) == count
    bank = offset // 0x4000
    return dict(bank=bank, address=offset if bank == 0 else 0x4000 + offset % 0x4000,
                romOffset=offset, bytes=count, sha256=sha(raw), sourceHex=raw.hex())


def file_info(path):
    raw = path.read_bytes()
    return dict(path=path.relative_to(ROOT).as_posix(), bytes=len(raw), sha256=sha(raw),
                mtimeNs=path.stat().st_mtime_ns)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, default=ROOT / 'TestOutput/gbc-thps2-generic-art-audit-02')
    args = parser.parse_args()
    assert not args.output.exists(), 'Preserve previous audit output'
    protected = [ROM, ROOT / 'TestOutput/gbc-thps2-sprites/sprites.json',
                 ROOT / 'TestOutput/gbc-thps2-screens/screens.json']
    inputs = [file_info(p) for p in protected]
    rom = ROM.read_bytes()
    assert sha(rom) == SHA256
    retained = json.loads(protected[1].read_bytes())
    screen = json.loads(protected[2].read_bytes())
    assert retained['romSha256'] == screen['rom_sha256'] == SHA256
    tables = retained['pieceCensus']['tables'][:2]
    frames = {f['address']: f for f in retained['pieceCensus']['frames']}
    assert [len(t['records']) for t in tables] == [31, 92]

    # This validates existing generic records against the exact ROM; it does
    # not rerun the 1,187-record structural or 5,275-frame skater census.
    inventory = []
    for table in tables:
        for record in table['records']:
            p = record['pointer']
            assert sha(rom[p['offset']:p['offset'] + p['bytes']]) == p['sha256']
            row = dict(kind=table['kind'], frameIndex=record['index'],
                       pointer=source(rom, p['offset'], 2), address=record['address'], bindings=[])
            if record['address'] >= 0x8000:
                assert (table['kind'], record['index'], record['address']) == (0, 12, 0xC402)
                row.update(status='runtimePiecesRequired', frame=None, pieces=None)
            else:
                frame = frames[record['address']]
                assert sha(rom[frame['offset']:frame['offset'] + frame['bytes']]) == frame['sha256']
                raw = rom[frame['offset']:frame['offset'] + frame['bytes']]
                assert raw[0] == frame['pieceCount'] and len(raw) == 1 + 5 * raw[0]
                assert [list(raw[i:i + 5]) for i in range(1, len(raw), 5)] == frame['pieces']
                row.update(status='emptyTemplate' if not frame['pieceCount'] else 'suppliedVramRequired',
                           frame=source(rom, frame['offset'], frame['bytes']), pieces=frame['pieces'])
            inventory.append(row)
    by_frame = {(r['kind'], r['frameIndex']): r for r in inventory}

    initializers = []
    for index in range(26):
        pointer_at = 0xCAEC + index * 2
        address = int.from_bytes(rom[pointer_at:pointer_at + 2], 'little')
        assert address == 0x4B20 + index * 11
        raw = rom[0x8000 + address:0x8000 + address + 11]
        initializers.append(dict(index=index, pointer=source(rom, pointer_at, 2),
            source=source(rom, 0x8000 + address, 11), kind=raw[0] & 31,
            status=raw[0], flags=raw[1], paletteAddend=raw[2], frameBase=raw[3],
            initialFrame=raw[4], callback=raw[5], tileAddend=raw[6],
            generalPhase=raw[7], generalSelector=raw[8], frameProgram=raw[9], framePhase=raw[10]))
    assert initializers[5]['source']['sourceHex'] == 'c000000300000000000000'
    assert initializers[1]['source']['sourceHex'] == '8000000000002000000001'
    assert initializers[7]['source']['sourceHex'] == '8000030900002000000101'

    transfers = screen['transfer_table']['records']
    menu_art, decode = screens.graphics.decode_lzss(rom, 0x1EB00E, 960)
    old_compression = next(c for b in screen['bound_screens'] if b['mapIndex'] == 7
                           for c in b['compressedSourceEvidence'] if c['selector'] == 3)
    assert sha(menu_art) == old_compression['decoded_sha256']
    assert decode['consumed_size'] == 493 and len(menu_art) == 960
    assert transfers[23]['raw'] == '3c7a00000080'
    menu_palette = bytes.fromhex(screen['palette_table']['records'][11]['source_hex'])
    menu = dict(name='menuFiveIcons', kind=0, initializer=5,
                frameIndices=[3, 8, 6, 7, 4], frameSelection=source(rom, 0x18612, 5),
                script=source(rom, 0x18530, 0x45), creator=source(rom, 0x185C9, 0x49),
                compressionSelector=3, compressionDescriptor=source(rom, 0x1F4C2, 4),
                compressedSource=source(rom, 0x1EB00E, 493), decodedBytes=960,
                decodedSha256=sha(menu_art), transfer=source(rom, transfers[23]['offset'], 6),
                destinationBank=0, destinationAddress=0x8000, tileAddend=0, paletteAddend=0,
                paletteIndex=11, palette=source(rom, screen['palette_table']['records'][11]['source_offset'], 64))
    assert list(rom[0x18612:0x18617]) == [0, 5, 3, 4, 1]
    assert [3 + i for i in rom[0x18612:0x18617]] == menu['frameIndices']
    assert rom[0x1854D:0x18553] == bytes.fromhex('12e4e4e40a0b')
    assert rom[0x1855F:0x18564] == bytes.fromhex('2c030e0117')
    assert rom[0x185F1:0x185F6] == bytes.fromhex('3e05cdff2c')

    assert transfers[7]['raw'] == '121000400082'
    hud_art = rom[0x40000:0x40120]
    programs = [source(rom, 0x10010, 5), source(rom, 0x10015, 9)]
    assert programs[0]['sourceHex'] == '02000201fe'
    assert programs[1]['sourceHex'] == '0200020102020201fe'
    hud = dict(name='gameplayHud', kind=0, initializerIndices=[1, 7],
               creator=source(rom, 0x174BB, 0x53), commonUploads=source(rom, 0x1C76, 0x2C),
               transfer=source(rom, transfers[7]['offset'], 6), tileSource=source(rom, 0x40000, 288),
               destinationBank=0, destinationAddress=0x8200, tileAddend=32,
               framePrograms=programs, frameProgramConsumer=source(rom, 0x2AA6, 0x10E),
               contexts=[dict(initializer=1, objectAddress=0xCAE5, frameBase=0, paletteAddend=0,
                              program=0, orderedProgramFrames=[0, 1], frameIndices=[0, 1]),
                         dict(initializer=7, objectAddress=0xCABE, frameBase=9, paletteAddend=3,
                              program=1, orderedProgramFrames=[0, 1, 2, 1], frameIndices=[9, 10, 11])],
               paletteConsumer=source(rom, 0x1CEA, 0x4D), paletteCensus=retained['palettes'],
               visibilityPolicy='Source-selected potential frames; controller visibility and scheduling are separate.')
    # Retain only source palette metadata, not a duplicate of any future large
    # native comparison additions to the existing palette census.
    assert len(hud['paletteCensus']['variants']) == 39
    assert rom[0x174E2:0x174F2] == bytes.fromhex('21beca3e07cd372d21e5ca3e01cd372d')
    for frame_index in menu['frameIndices']:
        row = by_frame[(0, frame_index)]
        row['bindings'].append(dict(family=menu['name'], tileAddend=0, paletteAddend=0))
    for context in hud['contexts']:
        for frame_index in context['frameIndices']:
            by_frame[(0, frame_index)]['bindings'].append(dict(family=hud['name'],
                initializer=context['initializer'], tileAddend=32, paletteAddend=context['paletteAddend']))
    for row in inventory:
        if not row['bindings']:
            continue
        row['status'] = 'sourceBound'
        for binding in row['bindings']:
            low, high = (0, 960) if binding['family'] == menu['name'] else (512, 800)
            for _, _, tile, xor, or_flags in row['pieces']:
                attributes = ((xor | or_flags) + binding['paletteAddend']) & 255
                actual_tile = ((tile + binding['tileAddend']) & 255) & 254
                assert attributes & 8 == 0
                assert low <= actual_tile * 16 and (actual_tile + 2) * 16 <= high

    # Mutable frame12: source-owned prototypes, not final C402 frames. The
    # three zero general pointers are explicitly bypassed by the producer.
    text_bindings, text_records = [], {}
    text_roots = [(None, 0x624C, 21), (13, 0x64A3, 13), (14, 0x6677, 13), (20, 0x681A, 13)]
    for selector, root, count in text_roots:
        for index in range(count):
            at = 0x8000 + root + index * 2
            address = int.from_bytes(rom[at:at + 2], 'little')
            if address == 0:
                assert selector is None and index in (13, 14, 20)
                continue
            text_bindings.append(dict(selector=index if selector is None else selector,
                character=None if selector is None else index, pointer=source(rom, at, 2), address=address))
    for selector in (254, 255):
        text_bindings.append(dict(selector=selector, character=None, pointer=None, address=0x622A))
    for binding in text_bindings:
        address = binding['address']
        if address in text_records:
            continue
        at = 0x8000 + address
        units, art_address, count = rom[at], int.from_bytes(rom[at + 1:at + 3], 'little'), rom[at + 3]
        assert 3 <= count <= 10 and 0x4000 <= art_address < art_address + units * 32 <= 0x8000
        pieces = [list(rom[p:p + 5]) for p in range(at + 4, at + 4 + count * 5, 5)]
        for _, _, tile, xor, flags in pieces:
            assert xor == 0 and flags in (0, 1)
            start = (tile & 254) * 16
            assert 0x400 <= start and start + 32 <= 0x5A0 or 0x5A0 <= start and start + 32 <= 0x5A0 + units * 32
        text_records[address] = dict(source=source(rom, at, 4 + 5 * count), uploadUnits32=units,
            tileSource=source(rom, 0x2C000 + art_address, units * 32), destinationBank=0,
            destinationAddress=0x85A0, pieceCount=count, pieces=pieces)
    assert len(text_bindings) == 59 and len(text_records) == 57
    assert sum(row['source']['bytes'] for row in text_records.values()) == 1938
    # Exact following records/pointer arrays, including the final 6A34 list,
    # bound every prototype; never infer extents from padding byte patterns.
    boundaries = set(text_records) | {0x624C, 0x64A3, 0x6677, 0x681A, 0x6A34}
    for address, row in text_records.items():
        end = address + row['source']['bytes']
        assert end == min(b for b in boundaries if b > address)
        row['endExclusive'] = end
    runtime = dict(kind=0, frameIndex=12, runtimeAddress=0xC402,
        initializer=initializers[13], producer=source(rom, 0xE0BD, 0x16D),
        uploadBuilder=source(rom, 0x2C36, 0x4C),
        bindings=text_bindings, prototypes=list(text_records.values()),
        commonNumericTransfers=[dict(index=i, descriptor=source(rom, transfers[i]['offset'], 6),
            source=source(rom, transfers[i]['physical_source'], transfers[i]['count'] * 16)) for i in (10, 13)],
        policy='ROM prototype and bank12 word-art ownership only. Final C402 geometry appends numeric/multiplier pieces and depends on C006/C007/C014/C352 plus producer state. No complete producer execution or natural framebuffer claim.')

    # Retained data-plane observations do not become new native execution or
    # pixels. Include draw gates and all 24 slots to expose inactive pools.
    observations, signatures, menu_matches, gameplay_matches = [], Counter(), [], []
    capture_inputs = []
    for directory in sorted((ROOT / 'TestOutput/gbc-bizhawk').glob('thps2-*')):
        if not directory.is_dir():
            continue
        for path in sorted(directory.glob('*_wram.bin')):
            wram = path.read_bytes()
            if len(wram) != 32768:
                continue
            objects = []
            for index in range(24):
                obj = wram[0x800 + index * 39:0x800 + (index + 1) * 39]
                if not obj[0] & 64 or obj[0] & 31 > 1:
                    continue
                signature = (obj[0] & 31, (obj[3] + obj[4]) & 127, obj[1], obj[2], obj[17])
                signatures[signature] += 1
                objects.append(dict(objectIndex=index, kind=signature[0], frameIndex=signature[1],
                    objectHex=obj.hex(), poolEnabled=bool(wram[0x26 if index < 20 else 0x27])))
            item = dict(capture=path.relative_to(ROOT).as_posix(), globalEnabled=bool(wram[0x25]),
                        firstPoolEnabled=bool(wram[0x26]), secondPoolEnabled=bool(wram[0x27]), objects=objects)
            observations.append(item)
            capture_inputs.append(file_info(path))
            vram_path = path.with_name(path.name.replace('_wram.bin', '_vram.bin'))
            if not vram_path.exists():
                continue
            vram = vram_path.read_bytes()
            assert len(vram) == 16384
            capture_inputs.append(file_info(vram_path))
            if directory.name.startswith('thps2-level-natural-') and any(o['kind'] == 0 and o['frameIndex'] in menu['frameIndices'] for o in objects):
                assert vram[:960] == menu_art and wram[0xF6:0x136] == menu_palette
                menu_matches.append(dict(capture=item['capture'], artBytes=960, paletteF6Bytes=64,
                    nativeObjectFrames=[o['frameIndex'] for o in objects if o['kind'] == 0]))
            if directory.name == 'thps2-level-natural-03' and path.stem in [f'frame_{n:06}_wram' for n in (3300, 3600, 3900, 4200)]:
                palette, _ = sprites.body_palette(rom, wram[0x273], wram[0x274])
                assert vram[0x200:0x320] == hud_art
                assert vram[0x2000:0x2200] == rom[0x40120:0x40320]
                assert wram[0xF6:0x136] == wram[0x136:0x176] == palette
                gameplay_matches.append(dict(capture=item['capture'], hudArtBytes=288,
                    commonBank1ArtBytes=512, paletteF6Bytes=64, palette136Bytes=64))
    assert len(menu_matches) == 3 and len(gameplay_matches) == 4
    assert inputs == [file_info(p) for p in protected]
    assert capture_inputs == [file_info(ROOT / item['path']) for item in capture_inputs]

    spans = [('objectInitializer', 0x2D37, 0x6B), ('menuCreator', 0x185C9, 0x49),
             ('gameplayCreator', 0x174BB, 0x53), ('gameplayUploads', 0x1C76, 0x2C),
             ('gameplayPalette', 0x1CEA, 0x4D), ('mutableTextProducer', 0xE0BD, 0x16D),
             ('mutableTextUpload', 0x2C36, 0x4C), ('objPaletteUploadBuffer', 0x59E, 0x11),
             ('objPaletteSourceSelection', 0x1064A, 0x13), ('objBasePaletteCopy', 0x2A2C, 0x14)]
    counts = Counter(row['status'] for row in inventory)
    assert counts['sourceBound'] == 10 and counts['runtimePiecesRequired'] == 1
    report = dict(romSha256=SHA256, inputs=inputs, script=file_info(Path(__file__)),
        scope='Read-only source ownership plus retained WRAM/VRAM observations; no original instructions, emulator or new pixels.',
        coverage=dict(genericPointerRecords=len(inventory), counts=dict(counts),
            sourceBoundKind0Frames=sorted(row['frameIndex'] for row in inventory if row['status'] == 'sourceBound'),
            runtimeTextBindings=59, uniqueRuntimeTextPrototypes=57, runtimeTextPrototypeBytes=1938,
            retainedWramSnapshots=len(observations), menuArtPaletteMatches=len(menu_matches), gameplayArtPaletteMatches=len(gameplay_matches)),
        source=[dict(role=name, source=source(rom, at, size)) for name, at, size in spans],
        inventory=inventory, initializers=initializers, sourceBoundFamilies=[menu, hud],
        mutableText=runtime, retainedObservations=observations, captureInputs=capture_inputs,
        observedSignatures=[dict(kind=k[0], frameIndex=k[1], objectFlags=k[2], paletteAddend=k[3], tileAddend=k[4], occurrences=v)
                            for k, v in sorted(signatures.items())],
        menuMatches=menu_matches, gameplayMatches=gameplay_matches,
        remaining=[
            'Kind1 all92 records retain structural source ownership; no complete art/palette selector closure asserted here.',
            'Kind0 collectible frames13..20 have candidate common transfer11 art and gameplay palette; the object-list type/frame selection edge remains unclosed.',
            'Kinds2..17 skater service assignments cannot supply a generic kind0/1 binding.',
            'High-color prompt uses a separate four-byte OAM template, outside the generic five-byte tables.',
            'Retained native OAM/framebuffer evidence remains in THPS2-OAM.md; supplied VRAM pixels are separate from ROM artwork ownership.'])
    args.output.mkdir(parents=True)
    (args.output / 'audit.json').write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
    lines = []
    for name, at, size in spans:
        lines.append(name)
        end = at + size
        while at < end:
            ins = screens.graphics.gbc_disasm.decode(rom, at)
            lines.append(ins.text())
            at += ins.size
        lines.append('')
    (args.output / 'source.txt').write_text('\n'.join(lines), encoding='utf-8')
    print(json.dumps(dict(status='PASS', **report['coverage'])))


if __name__ == '__main__':
    main()

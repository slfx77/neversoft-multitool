"""Prove ten normalized generic templates and package 200 independent rasters.

Runs only ten bounded original 08:40A6 helper calls, not a native emulator or
the static catalog census. Pixel expectations use the independent Python CGB
sprite compositor. No compiled implementation supplies expected data.
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path
import sys

sys.dont_write_bytecode = True
from thps2_generic_art_audit import ROOT, ROM, SHA256, file_info, sha, source
from thps2_oam import execute, seed_memory, obj, signed
from thps2_oam_composition import compose
from thps2_sprites import body_palette, emit_object
from thps12_graphics import decode_lzss


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, default=ROOT / 'TestOutput/gbc-thps2-generic-sprite-proof-01')
    parser.add_argument('--golden', type=Path, default=ROOT / 'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps2GenericSprites.json')
    args = parser.parse_args()
    assert not args.output.exists() and not args.golden.exists(), 'Preserve prior proof and fixture'
    audit_path = ROOT / 'TestOutput/gbc-thps2-generic-art-audit-02/audit.json'
    assert sha(audit_path.read_bytes()) == 'cf6e5273a2569db3ae1f362a3a9f6d3ff492f96e6c4227ff81f5ee1183b19c49'
    audit = json.loads(audit_path.read_bytes())
    rom = ROM.read_bytes()
    assert sha(rom) == SHA256
    input_info = file_info(ROM)
    selected = [f for f in audit['inventory'] if f['status'] == 'sourceBound']
    assert [f['frameIndex'] for f in selected] == [0, 1, 3, 4, 6, 7, 8, 9, 10, 11]
    menu, hud = audit['sourceBoundFamilies']
    menu_art, metadata = decode_lzss(rom, menu['compressedSource']['romOffset'], 960)
    assert metadata['consumed_size'] == menu['compressedSource']['bytes']
    assert sha(menu_art) == menu['decodedSha256']
    hud_art = bytes.fromhex(hud['tileSource']['sourceHex'])
    menu_palette = bytes.fromhex(menu['palette']['sourceHex'])
    palette_contexts = []
    for character in range(13):
        for clothing in range(3):
            raw, ownership = body_palette(rom, character, clothing)
            palette_contexts.append(dict(character=character, clothing=clothing, rawHex=raw.hex(),
                sha256=sha(raw), skin=source(rom, ownership['skin']['offset'], 16),
                shared=source(rom, ownership['shared']['offset'], 48),
                clothingWord=source(rom, ownership['clothingWord']['offset'], 2)))

    sources = {}

    def keep(role, src):
        key = (src['romOffset'], src['bytes'])
        if key not in sources:
            sources[key] = dict(src, roles=[])
        if role not in sources[key]['roles']:
            sources[key]['roles'].append(role)

    spans = [('drawHelper', 0x200A6, 0x121), ('kind0Root', 0x201C7, 2),
             ('initializerConsumer', 0x2D37, 0x65), ('initializerPointerTable', 0xCAEC, 52),
             ('menuScript', 0x18530, 0x45), ('menuCreator', 0x185C9, 0x49),
             ('menuFrameSelection', 0x18612, 5), ('gameplayCreator', 0x174BB, 0x53),
             ('gameplayUploads', 0x1C76, 0x2C), ('gameplayPaletteBuilder', 0x1CEA, 0x4D),
             ('frameProgramConsumer', 0x2AA6, 0x10E), ('frameProgramPointerTable', 0x10000, 16),
             ('frameProgram0', 0x10010, 5), ('frameProgram1', 0x10015, 9),
             ('menuCompressionDescriptor', 0x1F4C2, 4), ('menuPalettePointer', 0x10728 + 22, 2),
             ('characterSelector', 0x1870A, 0x1B), ('clothingSelector', 0x19DDC, 0x48)]
    for role, at, size in spans:
        keep(role, source(rom, at, size))
    for role, data in [('menuCompressedSource', menu['compressedSource']), ('menuTransfer', menu['transfer']),
                       ('menuPalette', menu['palette']), ('hudTileSource', hud['tileSource']), ('hudTransfer', hud['transfer'])]:
        keep(role, data)
    for index in (1, 5, 7):
        keep(f'initializer{index}', audit['initializers'][index]['source'])
        keep(f'initializer{index}Pointer', audit['initializers'][index]['pointer'])
    for context in palette_contexts:
        for name in ('skin', 'shared', 'clothingWord'):
            keep(f'hudPalette{context["character"]}-{context["clothing"]}-{name}', context[name])

    frames, calls, raster_cases = [], [], []
    for selected_frame in selected:
        frame_index = selected_frame['frameIndex']
        binding = selected_frame['bindings'][0]
        is_menu = binding['family'] == 'menuFiveIcons'
        initializer = 5 if is_menu else binding['initializer']
        initial = audit['initializers'][initializer]
        pieces = selected_frame['pieces']
        if pieces:
            left, top = min(signed(p[1]) for p in pieces), min(signed(p[0]) for p in pieces)
            width = max(signed(p[1]) + 8 for p in pieces) - left
            height = max(signed(p[0]) + 16 for p in pieces) - top
        else:
            left = top = width = height = 0
        preview_width, preview_height = max(1, width), max(1, height)
        assert 0 <= width <= 40 and 0 <= height <= 16 and len(pieces) <= 5
        object_bytes = obj(kind=0, frame=frame_index - initial['frameBase'], status=0x40,
                           frame_base=initial['frameBase'], x=8 - left, y=16 - top,
                           tile_add=binding['tileAddend'], palette_add=binding['paletteAddend'])
        memory = seed_memory(rom)
        memory[0xC007] = 0
        memory[0xC800:0xC827] = object_bytes
        memory[0xFFFA] = 40
        oam = bytearray(160)
        for at in range(0, 160, 4):
            oam[at] = 0xF0
        memory[0xDE00:0xDEA0] = oam
        independent, _ = emit_object(rom, object_bytes, False, memory[0xC000:0xE000])
        original = execute(rom, bytes(memory), entry=0x40A6, object_address=0xC800, cursor=0xDE00, limit=5000)
        assert len(independent) == len(pieces) * 4
        assert original.mem[0xDE00:0xDE00 + len(independent)] == independent
        assert original.mem[0xDE00 + len(independent):0xDEA0] == memory[0xDE00 + len(independent):0xDEA0]
        assert original.mem[0xFFFA] == 40 - len(pieces)
        assert bytes(original.mem[0xC800:0xC827]) == bytes(object_bytes)
        oam[:len(independent)] = independent
        assert bytes(oam) == bytes(original.mem[0xDE00:0xDEA0])
        call = dict(frameIndex=frame_index, entry=0x40A6, objectAddress=0xC800, objectHex=object_bytes.hex(),
            cursor=0xDE00, initialCapacity=40, returnedCapacity=original.mem[0xFFFA],
            originalInstructions=original.executed, orderedWrites=original.trace,
            normalizedOamHex=oam.hex(), independentEmittedHex=independent.hex())
        calls.append(call)
        row = dict(frameIndex=frame_index, family='menuIcons' if is_menu else 'gameplayHud',
            initializer=initializer, tileAddend=binding['tileAddend'], paletteAddend=binding['paletteAddend'],
            pointer=selected_frame['pointer'], pieceSource=selected_frame['frame'], pieces=pieces,
            sourceBounds=dict(left=left, top=top, width=width, height=height),
            sourceAnchor=dict(x=-left, y=-top), previewWidth=preview_width, previewHeight=preview_height,
            isEmpty=not pieces, normalizedOamHex=oam.hex())
        frames.append(row)
        keep(f'frame{frame_index}Pointer', row['pointer'])
        keep(f'frame{frame_index}Pieces', row['pieceSource'])
        vram = bytearray(16384)
        if is_menu:
            vram[:960] = menu_art
            contexts = [(None, None, menu_palette)]
        else:
            vram[0x200:0x320] = hud_art
            contexts = [(c['character'], c['clothing'], bytes.fromhex(c['rawHex'])) for c in palette_contexts]
        for character, clothing, palette in contexts:
            plane, owners, selected_lines = compose(oam, vram, palette)
            rgba = b''.join(plane[y * 160 * 4:y * 160 * 4 + preview_width * 4] for y in range(preview_height))
            assert len(rgba) == preview_width * preview_height * 4
            assert max(map(len, selected_lines)) == len(pieces)
            if not pieces:
                assert rgba == bytes(4)
            raster_cases.append(dict(frameIndex=frame_index, character=character, clothing=clothing,
                width=preview_width, height=preview_height, rgbaSha256=sha(rgba),
                paletteSha256=sha(palette), tileUploadSha256=sha(menu_art if is_menu else hud_art),
                opaquePixels=sum(rgba[p] != 0 for p in range(3, len(rgba), 4))))
    assert len(frames) == len(calls) == 10 and len(raster_cases) == 200
    assert input_info == file_info(ROM)
    provenance = dict(audit=file_info(audit_path), generator=file_info(Path(__file__)),
        dependencies=[file_info(ROOT / 'tools/research/gbc' / name) for name in
            ['thps2_oam.py', 'thps2_sprites.py', 'thps2_oam_composition.py', 'thps12_graphics.py']],
        policy='Ten bounded original-instruction helper calls validate normalized source geometry. The independent Python sprite compositor supplies 200 authored asset rasters. No compiled Core output, emulator run, natural visibility or framebuffer claim.')
    report = dict(schemaVersion=1, romSha256=SHA256, provenance=provenance,
        sources=list(sources.values()), frames=frames, originalCalls=calls,
        paletteContexts=palette_contexts, menuPaletteHex=menu_palette.hex(),
        menuTileUploadHex=menu_art.hex(), hudTileUploadHex=hud_art.hex(), rasters=raster_cases,
        totals=dict(frames=10, palettes=39, rasters=200, originalCalls=10,
            originalInstructions=sum(c['originalInstructions'] for c in calls),
            rgbaPixels=sum(c['width'] * c['height'] for c in raster_cases),
            opaquePixels=sum(c['opaquePixels'] for c in raster_cases), nativeCallBoundaries=0),
        previewPolicy='Signed source bounds and origin are retained. Normalize by placing the source object at OAM(8-left,16-top), then crop the full transparent source box. Empty geometry has zero source extent and an explicitly artificial transparent1x1 preview. Object visibility is not inferred.')
    raw = (json.dumps(report, indent=2) + '\n').encode()
    args.output.mkdir(parents=True)
    (args.output / 'proof.json').write_bytes(raw)
    with args.golden.open('xb') as output:
        output.write(raw)
    print(json.dumps(dict(status='PASS', bytes=len(raw), sha256=sha(raw), **report['totals'])))


if __name__ == '__main__':
    main()

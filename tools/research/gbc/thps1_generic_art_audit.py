"""Bounded THPS1 template-4 artwork ownership audit using retained inputs only.

No emulator, original-instruction execution, compiled program or existing
fixture is run or changed. The four selected frames are distinct from the
current 386-frame catalog; only frame 8 has retained pixel observations here.
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path
import struct

from PIL import Image

from extract_bizhawk_state import read_fields
from thps1_sprites import ROOT, ROM_PATH, SHA256, sha, source, u16, frame, assemble, excerpt
from thps12_graphics import descriptor
from thps2_oam_composition import compose


def file_info(path):
    raw = path.read_bytes()
    return dict(path=path.resolve().as_posix(), bytes=len(raw), sha256=sha(raw), mtimeNs=path.stat().st_mtime_ns)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, default=ROOT / 'TestOutput/gbc-thps1-generic-art-audit-02')
    args = parser.parse_args()
    output = args.output.resolve()
    assert output.is_relative_to(ROOT / 'TestOutput') and not output.exists()
    protected = {}

    def read(path):
        protected[path] = file_info(path)
        return path.read_bytes()

    rom = read(ROM_PATH)
    for name in ('thps1_generic_art_audit.py', 'thps1_sprites.py', 'thps12_graphics.py', 'thps1_levels.py',
                 'thps2_oam_composition.py', 'extract_bizhawk_state.py'):
        read(ROOT / 'tools/research/gbc' / name)
    assert sha(rom) == SHA256
    sprites = json.loads(read(ROOT / 'TestOutput/gbc-thps1-sprites/sprites.json'))
    timeline = json.loads(read(ROOT / 'TestOutput/gbc-thps1-sprite-timeline/timeline.json'))['source']
    old = json.loads(read(ROOT / 'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps1Sprites.json'))
    assert sum(len(context['frames']) for context in old['contexts']) == 386
    assert all(value['group'] != 0 for context in old['contexts'] for value in context['frames'])
    sources = []

    def keep(role, bank, address, size):
        src = source(rom, bank, address, size)
        src['sourceHex'] = rom[src['romOffset']:src['romEndExclusive']].hex()
        src['role'] = role
        sources.append(src)
        return src

    for role, bank, address, size in [
        ('controllerStateSelector', 5, 0x4018, 0x17), ('controllerTemplate4Creator', 5, 0x406D, 0x16),
        ('controllerFrame3CompletionGate', 5, 0x4083, 0xE), ('controllerEnable', 0, 0x1E8A, 0x19),
        ('allocator', 0, 0x314A, 0x2F), ('initializer', 0, 0x3179, 0x57),
        ('initializerPointer', 2, 0x51F7, 2), ('initializer4', 2, 0x527F, 11),
        ('levelScriptSelector', 0, 0x211B, 0x15), ('levelScriptPointers', 0, 0x2234, 10),
        ('commonSpriteTransfers', 0, 0x21BE, 0x19), ('perLevelTransfers', 0, 0x21D7, 0x21),
        ('perLevelTransferIds', 0, 0x21F8, 20), ('finalUiTransfer', 0, 0x22CA, 0x13),
        ('gameplayPaletteSetup', 0, 0x2135, 0x79), ('paletteSelectionPairs', 0, 0x2211, 10),
        ('palette2Pointer', 4, 0x47B9, 2), ('fixedPaletteCopy', 0, 0x2173, 14),
        ('fixedPalette4Through7', 4, 0x5901, 32), ('palette7', 4, 0x5919, 8),
        ('paletteRepack', 4, 0x471A, 0x77), ('script13Pointer', 2, 0x5493, 2),
        ('script13', 2, 0x5676, 0x1A), ('frameGroup0Pointer', 2, 0x41FB, 2),
        ('frameGroup0SelectedPointers', 2, 0x4219, 8), ('cgbObjectHelper', 2, 0x40DB, 0x94),
    ]:
        keep(role, bank, address, size)
    initializer = sprites['objectTemplates'][4]
    assert initializer['hex'] == '8000070700004c010d0000'
    assert rom[0x1406D:0x14075] == bytes.fromhex('3e04015830cd4a31')
    assert u16(rom, 0x1401E) == 0x402F and u16(rom, 0x91F7) == 0x527F
    assert rom[0x1E91:0x1E96] == bytes.fromhex('3e01ea12c3')
    assert rom[0x21BE:0x21D7] == bytes.fromhex('3e04cd1e093e05cd1e093e0fcd1e093e10cd1e09cd5d09afc9')
    assert all(rom[0x2212 + level * 2] == 2 for level in range(5))
    assert u16(rom, 0x107B9) == 0xC198
    transfer = descriptor(rom, 0x1C01C, 5)
    assert (transfer['source_bank'], transfer['source_address'], transfer['destination_address'], transfer['count']) == (17, 0x4520, 0x84C0, 20)
    upload = keep('spriteTransfer5', 7, 0x403A, 6)
    artwork = keep('spriteTransfer5Artwork', 17, 0x4520, 320)
    setup = []
    for level in range(5):
        address = u16(rom, 0x2234 + level * 2)
        raw = rom[address:address + 28]
        assert address == 0x223E + level * 28
        assert raw[:6] == bytes.fromhex('24be2124d721') and raw[11:14] == bytes.fromhex('243521') and raw[-4:] == bytes.fromhex('24ca2200')
        script = keep(f'level{level}SetupScript', 0, address, 28)
        ids = [4, 5, 15, 16] + [i for i in rom[0x21F8 + level * 4:0x21FC + level * 4] if i] + [6]
        owner = [-1] * 16384
        for index in ids:
            item = descriptor(rom, 0x1C01C, index)
            start = item['destination_address'] - 0x8000 + (8192 if item['bank_and_flag'] & 128 else 0)
            size = item['count'] * 16
            owner[start:start + size] = [index] * size
        assert owner[0x4C0:0x600] == [5] * 320
        setup.append(dict(level=level, script=script, orderedTransfers=ids, finalTileOwner=5, objPaletteSelector=2))
    program = timeline['programs'][13]
    commands = {row['address']: row for row in timeline['commands']}
    selected = [commands[pc] for pc in program['commands']]
    assert program['address'] == 0x5676 and program['outcome'] == 'clearObject' and not program['dynamicEdges']
    assert b''.join(bytes.fromhex(row['hex']) for row in selected) == rom[0x9676:0x9690]
    assert [bytes.fromhex(row['hex'])[1] for row in selected if row['opcode'] == 0x18] == [1, 2, 3]
    assert {row['opcode'] for row in selected} == {2, 0x34, 0x20, 0x18, 0x0E}
    raw_palette = rom[0x11919:0x11921]
    effective = b''.join(struct.pack('<H', word | ((word >> 8) & 2)) for (word,) in struct.iter_unpack('<H', raw_palette))
    frames = []
    touched = set()
    for index in range(7, 11):
        row = frame(rom, 0, index * 2)
        pieces = []
        for piece in row['pieces']:
            tile = (piece['tileOffset'] + 0x4C) & 255
            flags = (piece['flagsXor'] | piece['attributesOr']) + 7
            assert flags == 7
            start = (tile & 254) * 16
            assert 0x4C0 <= start and start + 32 <= 0x600
            touched.update(range(start, start + 32))
            pieces.append(dict(**piece, finalTile=tile, finalAttributes=flags, artworkSource=keep(f'frame{index}Piece{piece["index"]}', 17, 0x4520 + start - 0x4C0, 32)))
        left = min(p['xOffset'] for p in row['pieces']);top = min(p['yOffset'] for p in row['pieces'])
        width = max(p['xOffset'] + 8 for p in row['pieces']) - left
        height = max(p['yOffset'] + 16 for p in row['pieces']) - top
        frames.append(dict(group=0, frameIndex=index, initializerIndex=4, frameOffset=index - 7,
            framePointer=row['framePointer'], pieceSource=row['source'], pieceHex=row['hex'], pieces=pieces,
            sourceBounds=dict(left=left, top=top, width=width, height=height),
            objectAnchor=dict(x=8-left, y=16-top), nativeObservationCount=6 if index == 8 else 0))
    assert touched == set(range(0x4C0, 0x600))
    captures = []
    for context in sprites['nativeContexts']:
        objects = [obj for obj in context['objects'] if obj['frame']['group'] == 0 and obj['frame']['selector'] == 8
                   and bytes.fromhex(obj['rawHex'])[13] == 0x4C]
        if not objects:
            continue
        assert len(objects) == 1 and context['hardwareOamPrefixMatchesShadow']
        obj = objects[0];directory = ROOT / 'TestOutput/gbc-bizhawk' / context['capture'];stem = context['stem']
        paths = {kind: directory / f'{stem}_{kind}.bin' for kind in ('wram', 'vram', 'oam', 'io')}
        paths.update(state=directory / f'{stem}.State', png=directory / f'{stem}.png')
        data = {kind: read(path) for kind, path in paths.items()}
        assert all(sha(data[kind]) == context['artifactHashes'][kind] for kind in paths)
        run = json.loads(read(directory / 'run.json'));assert run['originalsUnchanged']
        wram, vram, oam = (data[kind] for kind in ('wram', 'vram', 'oam'))
        raw = bytes.fromhex(obj['rawHex']);at = obj['wramAddress'] - 0xC000
        assert wram[at:at + 35] == raw and raw[2] == 7 and raw[3:5] == b'\x07\x01'
        assert vram[0x4C0:0x600] == bytes.fromhex(artwork['sourceHex'])
        assert wram[0x1D0:0x1D8] == raw_palette
        _, fields = read_fields(paths['state']);palette = fields['p_->cpu/mem_/lcd_/objpData_']
        assert palette[56:64] == effective and data['io'][0x40] & 4
        emitted, _ = assemble(rom, raw)
        first = obj['firstOamIndex'];end = first + len(emitted)
        assert oam[first*4:end*4] == b''.join(emitted) == wram[0x1E00+first*4:0x1E00+end*4]
        rgba, owners, _ = compose(oam, vram, palette)
        with Image.open(paths['png']) as image:
            actual = image.convert('RGBA').tobytes()
        positions = [p for p, owner in enumerate(owners) if first <= owner < end]
        assert positions and all(rgba[p*4:p*4+4] == actual[p*4:p*4+4] for p in positions)
        captures.append(dict(capture=context['capture'], stem=stem,
            contextKind='ordinaryGameplay' if context['capture'] == 'thps1-gameplay-02' else 'retainedControlledLevelSelector',
            objectAddress=obj['wramAddress'], objectHex=raw.hex(), frameIndex=8,
            oamHex=b''.join(emitted).hex(), firstOamIndex=first, pixels=len(positions),
            nativePixelIndices=positions, nativeRgbaSha256=sha(b''.join(actual[p*4:p*4+4] for p in positions)),
            completeUploadBytes=320, palette7Hex=palette[56:64].hex(), artifacts=[protected[path] for path in paths.values()]))
    assert len(captures) == 6
    for path, info in protected.items():assert info == file_info(path)
    report = dict(schemaVersion=1, romSha256=SHA256, scope=__doc__, initializer=initializer,
        sources=sources, setupContexts=setup, frameProgram=dict(**program, commandRecords=selected),
        tileTransfer=upload, tileArtwork=artwork, palette7RawHex=raw_palette.hex(), palette7EffectiveHex=effective.hex(),
        palettePolicy='Fixed slot7 copied from04:5919 through C1D0, selected by gameplay OBJ palette2/C198 and full-brightness repack; no current fade or effect inferred.',
        frames=frames, retainedCaptures=captures, protectedInputs=list(protected.values()),
        totals=dict(frames=4, sourcePieces=10, distinctTileBytes=len(touched), retainedContexts=6,
                    nativeSourceUploadBytes=1920, nativeOpaquePixels=sum(row['pixels'] for row in captures), originalCalls=0, nativeCallBoundaries=0),
        conclusion='Template4 supplies one complete source-bound group0 family outside the existing386 frames: source frames7..10, transfer5 and fixed palette7. Frame8 has six retained pixel observations; other three frames are source-only. Scripts establish selected frames and visibility changes, not a global scheduler or current live palette state.')
    output.mkdir(parents=True)
    (output / '.keep').touch()
    (output / 'audit.json').write_text(json.dumps(report, indent=2)+'\n', encoding='utf-8')
    (output / 'source.txt').write_text('\n'.join(excerpt(rom, src['romOffset'], src['romEndExclusive']) for src in sources if src['role'] in
        ('controllerStateSelector','controllerTemplate4Creator','allocator','initializer','commonSpriteTransfers','fixedPaletteCopy','gameplayPaletteSetup')), encoding='utf-8')
    print(json.dumps(dict(passed=True, **report['totals'], reportSha256=sha((output / 'audit.json').read_bytes()))))


if __name__ == '__main__':main()

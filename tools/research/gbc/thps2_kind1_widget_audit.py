"""Read-only source closure for THPS2 kind1 frames39/40 on the map18 screen.

No original execution, native emulator, pixel generation or active fixture
changes. The source-selected initial widgets remain separate from UI timing.
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path
import sys

sys.dont_write_bytecode = True
from thps2_generic_art_audit import ROOT, ROM, SHA256, file_info, sha, source
import thps2_screens as screens


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, default=ROOT / 'TestOutput/gbc-thps2-kind1-widgets-01')
    args = parser.parse_args()
    assert not args.output.exists(), 'Preserve retained audit output'
    paths = [ROM, ROOT / 'TestOutput/gbc-thps2-screens/screens.json', ROOT / 'TestOutput/gbc-thps2-sprites/sprites.json']
    inputs = [file_info(p) for p in paths]
    rom = ROM.read_bytes()
    assert sha(rom) == SHA256
    screens_report, sprites = [json.loads(p.read_bytes()) for p in paths[1:]]
    script = next(row for row in screens_report['display_scripts'] if row['bank'] == 6 and row['address'] == 0x6E1D)
    events = script['events']
    assert next(e for e in events if e['offset'] == 0x1AE2F)['args'] == [3, 55, 87, 118]
    assert next(e for e in events if e['offset'] == 0x1AE39)['args'] == [0x56, 0x6E]
    assert next(e for e in events if e['offset'] == 0x1AE3C)['args'] == [0x03, 0x6F]
    assert next(e for e in events if e['offset'] == 0x1AE3F)['args'] == [0xE4, 0xE4, 0xE4, 21, 22]
    assert rom[0x1AAB7:0x1AABD] == bytes.fromhex('111d6ecd0a19')
    assert rom[0x1AEE7:0x1AEEF] == bytes.fromhex('2138c93e0bcd372d')
    assert rom[0x1AEF9:0x1AF01] == bytes.fromhex('215fc93e0ccd372d')
    assert rom[0x1AF03:0x1AF0C] == bytes.fromhex('afcd0c08cd4b08afc9')
    frames_by_address = {row['address']: row for row in sprites['pieceCensus']['frames']}
    palette = screens_report['palette_table']['records'][22]
    transfers = screens_report['transfer_table']['records']
    records = []
    for frame_index, initializer, object_address, y, x, transfer_index in [(40, 11, 0xC938, 0x2C, 0x34, 55), (39, 12, 0xC95F, 0x5C, 0x20, 87)]:
        p = 0xCAEC + initializer * 2
        a = int.from_bytes(rom[p:p + 2], 'little')
        raw = rom[0x8000 + a:0x8000 + a + 11]
        assert raw[0] == 0xC1 and raw[1] == 0 and raw[3] == frame_index and raw[4] == 0
        assert raw[5] == raw[7] == raw[8] == raw[9] == raw[10] == 0
        pointer = sprites['pieceCensus']['tables'][1]['records'][frame_index]
        frame = frames_by_address[pointer['address']]
        assert frame['pieceCount'] == (2 if frame_index == 40 else 1)
        t = transfers[transfer_index]
        assert t['source_range_in_rom'] and t['bank_and_flag'] & 128 == 0
        pieces = []
        for dy, dx, tile, xor, flags in frame['pieces']:
            assert dy == 0 and xor == flags == 0
            final_tile = (tile + raw[6]) & 255
            final_flags = ((xor | flags) + raw[2]) & 255
            address = 0x8000 + (final_tile & 254) * 16
            assert final_flags & 8 == 0
            assert t['destination_address'] <= address and address + 32 <= t['destination_address'] + t['count'] * 16
            art_offset = t['physical_source'] + address - t['destination_address']
            pieces.append(dict(sourceX=dx, sourceY=dy, tile=final_tile, attributes=final_flags,
                               tileSource=source(rom, art_offset, 32)))
        records.append(dict(kind=1, frameIndex=frame_index, initializer=initializer,
            initializerPointer=source(rom, p, 2), initializerSource=source(rom, 0x8000 + a, 11),
            objectAddress=object_address, objectY=y, objectX=x, objectDrawEnabled=True,
            globalDrawEnable='C025/C026 remain external; these objects occupy first-pool slots8/9.',
            pointer=source(rom, pointer['pointer']['offset'], 2),
            frame=source(rom, frame['offset'], frame['bytes']), pieces=pieces,
            tileAddend=raw[6], paletteAddend=raw[2], transferIndex=transfer_index,
            transfer=source(rom, t['offset'], 6), tileUpload=source(rom, t['physical_source'], t['count'] * 16),
            destinationBank=0, destinationAddress=t['destination_address'],
            bounds=dict(left=0, top=0, width=len(pieces) * 8, height=16)))
    observed, captures = [], []
    for directory in sorted((ROOT / 'TestOutput/gbc-bizhawk').glob('thps2-*')):
        for path in sorted(directory.glob('*_wram.bin')):
            wram = path.read_bytes()
            if len(wram) != 32768:
                continue
            captures.append(file_info(path))
            for index in range(24):
                obj = wram[0x800 + index * 39:0x800 + (index + 1) * 39]
                if obj[0] & 64 and obj[0] & 31 == 1 and (obj[3] + obj[4]) & 127 in (39, 40):
                    observed.append(dict(capture=path.relative_to(ROOT).as_posix(), objectIndex=index, objectHex=obj.hex()))
    assert len(captures) == 93 and not observed
    assert inputs == [file_info(p) for p in paths]
    spans = [('scriptStarter', 0x1AAB7, 6), ('widgetCreator', 0x1AED6, 0x2D),
             ('mapUploadAfterWidgets', 0x1AF03, 9), ('initializer', 0x2D37, 0x65)]
    report = dict(romSha256=SHA256, inputs=inputs, generator=file_info(Path(__file__)),
        scope='Source ownership only; no original execution, emulator or raster generation.',
        script=source(rom, 0x1AE1D, 0x2F), events=events,
        sourceEvidence=[dict(role=role, source=source(rom, at, n)) for role, at, n in spans],
        paletteIndex=22, palettePointer=source(rom, palette['offset'], 2),
        palette=source(rom, palette['source_offset'], 64), records=records,
        mapUpload=source(rom, transfers[0]['offset'], 6),
        retainedCaptureInputs=captures, observedObjects=observed,
        coverage=dict(sourceBoundFrames=2, originalCalls=0, nativeCalls=0, generatedRasters=0, retainedSnapshots=93, observedFrameObjects=0),
        remaining='The selected initial asset pair has no unknown art/palette inputs. Natural reachability, palette fade timing, global enables and later controller positions are not replayed. A future isolated asset implementation needs a bounded original-helper and independent raster fixture before Core integration.')
    args.output.mkdir(parents=True)
    raw = (json.dumps(report, indent=2) + '\n').encode()
    (args.output / 'audit.json').write_bytes(raw)
    lines = []
    for role, at, n in spans:
        lines.append(role)
        end = at + n
        while at < end:
            ins = screens.graphics.gbc_disasm.decode(rom, at)
            lines.append(ins.text())
            at += ins.size
        lines.append('')
    (args.output / 'source.txt').write_text('\n'.join(lines), encoding='utf-8')
    print(json.dumps(dict(status='PASS', bytes=len(raw), sha256=sha(raw), **report['coverage'])))


if __name__ == '__main__':
    main()

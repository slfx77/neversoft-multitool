"""Package two original-helper/source-palette kind1 widget asset proofs.

No current generic fixture changes, native emulator or compiled execution.
Normalized asset placement is independent of authored initial UI positions.
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path
import sys

sys.dont_write_bytecode = True
from thps2_generic_art_audit import ROOT, ROM, SHA256, file_info, sha, source
from thps2_oam import execute, seed_memory, obj
from thps2_oam_composition import compose
from thps2_sprites import emit_object


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, default=ROOT / 'TestOutput/gbc-thps2-kind1-widget-proof-01')
    parser.add_argument('--golden', type=Path, default=ROOT / 'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps2Kind1Widgets.json')
    args = parser.parse_args()
    assert not args.output.exists() and not args.golden.exists(), 'Preserve prior proof/fixture'
    audit_path = ROOT / 'TestOutput/gbc-thps2-kind1-widgets-01/audit.json'
    old_generic = ROOT / 'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps2GenericSprites.json'
    assert sha(audit_path.read_bytes()) == '8c39d58fd872101ac8364ae6c169de25b9b24e15c7a0605c2e4e0e100606c921'
    assert sha(old_generic.read_bytes()) == '0e6cb1b18163ab25bb2ddd014d80df19f3ccc03fba8c892f364b4b845b2345b2'
    protected = [file_info(p) for p in (ROM, audit_path, old_generic)]
    audit = json.loads(audit_path.read_bytes())
    rom = ROM.read_bytes()
    assert sha(rom) == SHA256
    assert [r['frameIndex'] for r in audit['records']] == [40, 39]
    sources = {}

    def keep(role, record):
        key = record['romOffset'], record['bytes']
        assert rom[key[0]:key[0] + key[1]].hex() == record['sourceHex']
        if key not in sources:
            sources[key] = dict(record, roles=[])
        if role not in sources[key]['roles']:
            sources[key]['roles'].append(role)

    keep('displayScript', audit['script'])
    keep('palettePointer', audit['palettePointer'])
    keep('palette', audit['palette'])
    keep('followingMapUpload', audit['mapUpload'])
    for evidence in audit['sourceEvidence']:
        keep(evidence['role'], evidence['source'])
    for role, at, size in [('drawHelper', 0x200A6, 0x121), ('kind1Root', 0x201C9, 2)]:
        keep(role, source(rom, at, size))
    palette = bytes.fromhex(audit['palette']['sourceHex'])
    records, calls, rasters = [], [], []
    for record in audit['records']:
        kind, index = record['kind'], record['frameIndex']
        assert kind == 1 and index in (39, 40)
        for role in ['initializerPointer', 'initializerSource', 'pointer', 'frame', 'transfer', 'tileUpload']:
            keep(f'kind1Frame{index}-{role}', record[role])
        raw = bytes.fromhex(record['frame']['sourceHex'])
        count = raw[0]
        assert count in (1, 2) and len(raw) == 1 + count * 5
        initial = bytes.fromhex(record['initializerSource']['sourceHex'])
        assert initial[0] == 0xC1 and initial[1] == 0 and initial[3] == index and initial[4] == 0
        authored_object = obj(kind=1, frame=0, status=0xC0, flags=0,
                              frame_base=index, y=record['objectY'], x=record['objectX'],
                              tile_add=record['tileAddend'], palette_add=record['paletteAddend'])
        normalized = bytearray(authored_object)
        normalized[8:10] = (16).to_bytes(2, 'little')
        normalized[13:15] = (8).to_bytes(2, 'little')
        memory = seed_memory(rom)
        memory[0xC007] = 0
        address = record['objectAddress']
        memory[address:address + 39] = normalized
        memory[0xFFFA] = 40
        before_oam = bytearray(160)
        for at in range(0, 160, 4):
            before_oam[at] = 0xF0
        memory[0xDE00:0xDEA0] = before_oam
        independent, _ = emit_object(rom, normalized, False, memory[0xC000:0xE000])
        original = execute(rom, bytes(memory), entry=0x40A6, object_address=address, cursor=0xDE00, limit=5000)
        assert len(independent) == count * 4
        assert original.mem[0xDE00:0xDE00 + len(independent)] == independent
        assert original.mem[0xDE00 + len(independent):0xDEA0] == before_oam[len(independent):]
        assert original.mem[0xFFFA] == 40 - count
        assert original.mem[address:address + 39] == normalized
        oam = bytearray(before_oam)
        oam[:len(independent)] = independent
        assert oam == original.mem[0xDE00:0xDEA0]
        for p, piece in enumerate(record['pieces']):
            assert oam[p * 4:p * 4 + 4] == bytes([16, 8 + p * 8, piece['tile'], piece['attributes']])
            keep(f'kind1Frame{index}-piece{p}Tiles', piece['tileSource'])
        upload = bytes.fromhex(record['tileUpload']['sourceHex'])
        vram = bytearray(16384)
        at = record['destinationAddress'] - 0x8000
        vram[at:at + len(upload)] = upload
        plane, owners, selected_lines = compose(oam, vram, palette)
        width, height = record['bounds']['width'], record['bounds']['height']
        assert (width, height) == (count * 8, 16)
        assert max(map(len, selected_lines)) == count
        rgba = b''.join(plane[y * 160 * 4:y * 160 * 4 + width * 4] for y in range(height))
        assert len(rgba) == width * height * 4
        calls.append(dict(kind=1, frameIndex=index, entry=0x40A6, objectAddress=address,
            authoredInitialObjectHex=authored_object.hex(), normalizedInputObjectHex=normalized.hex(),
            cursor=0xDE00, initialCapacity=40, returnedCapacity=original.mem[0xFFFA],
            normalizedOamHex=oam.hex(), independentEmittedHex=independent.hex(),
            originalInstructions=original.executed, orderedWrites=original.trace))
        records.append(dict(record, normalizedOamHex=oam.hex(), tileUploadHex=upload.hex(),
                            sourceAnchor=dict(x=0, y=0), previewOamOrigin=dict(x=8, y=16)))
        rasters.append(dict(kind=1, frameIndex=index, width=width, height=height,
            rgbaHex=rgba.hex(), rgbaSha256=sha(rgba), paletteSha256=sha(palette),
            tileUploadSha256=sha(upload), normalizedOamSha256=sha(oam),
            opaquePixels=sum(rgba[p] != 0 for p in range(3, len(rgba), 4))))
    assert protected == [file_info(p) for p in (ROM, audit_path, old_generic)]
    report = dict(schemaVersion=1, romSha256=SHA256,
        provenance=dict(audit=file_info(audit_path), generator=file_info(Path(__file__)),
            dependencies=[file_info(ROOT / 'tools/research/gbc' / name) for name in
                ('thps2_oam.py', 'thps2_sprites.py', 'thps2_oam_composition.py')],
            unchangedKind0Fixture=file_info(old_generic),
            policy='Two original08:40A6 helper calls validate explicit normalized kind1 geometry. Independent Python CGB composition supplies two source-owned asset rasters. Authored initial positions remain metadata; no global gate, fade, natural timing or framebuffer claim.'),
        records=records, sources=list(sources.values()), paletteIndex=22, paletteHex=palette.hex(),
        originalCalls=calls, rasters=rasters,
        totals=dict(frames=2, sources=len(sources), sourceBytes=sum(s['bytes'] for s in sources.values()),
            originalCalls=2, originalInstructions=sum(c['originalInstructions'] for c in calls),
            nativeCalls=0, rasters=2, rgbaPixels=sum(r['width'] * r['height'] for r in rasters),
            opaquePixels=sum(r['opaquePixels'] for r in rasters)))
    raw = (json.dumps(report, indent=2) + '\n').encode()
    args.output.mkdir(parents=True)
    (args.output / 'proof.json').write_bytes(raw)
    with args.golden.open('xb') as output:
        output.write(raw)
    print(json.dumps(dict(status='PASS', bytes=len(raw), sha256=sha(raw), **report['totals'])))


if __name__ == '__main__':
    main()

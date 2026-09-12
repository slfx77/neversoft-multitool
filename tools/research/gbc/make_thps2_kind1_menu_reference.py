"""Original-helper and independent pixel fixture for fifteen kind-1 menu assets.

Uses only the separate remaining-kind1 ownership audit. Existing catalogs,
goldens, retained captures and original helpers are immutable inputs. No native
emulator, compiled execution or controller scheduling is performed.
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
    parser.add_argument('--output', type=Path, default=ROOT / 'TestOutput/gbc-thps2-kind1-menu-proof-01')
    parser.add_argument('--golden', type=Path, default=ROOT / 'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps2Kind1Menus.json')
    args = parser.parse_args()
    assert not args.output.exists() and not args.golden.exists(), 'Preserve prior proof/fixture'
    audit_path = ROOT / 'TestOutput/gbc-thps2-kind1-remaining-01/audit.json'
    assert sha(audit_path.read_bytes()) == 'd6ca08de8f454228131001a97fde124eba2077ba0c2094b84c3a6fbec0431c9b'
    helpers = [ROOT / 'tools/research/gbc' / name for name in
               ['thps2_oam.py', 'thps2_sprites.py', 'thps2_oam_composition.py']]
    old_goldens = [ROOT / 'tests/NeversoftMultitool.Tests/GoldenFiles' / name for name in
                   ['GbcThps2GenericSprites.json', 'GbcThps2Kind1Widgets.json', 'GbcThps2Textures.json']]
    protected_paths = [ROM, audit_path, *helpers, *old_goldens]
    protected = [file_info(path) for path in protected_paths]
    audit = json.loads(audit_path.read_bytes())
    rom = ROM.read_bytes()
    assert sha(rom) == SHA256
    sources = {}

    def keep(role, record):
        key = record['romOffset'], record['bytes']
        assert sha(rom[key[0]:key[0] + key[1]]) == record['sha256']
        assert rom[key[0]:key[0] + key[1]].hex() == record['sourceHex']
        if key not in sources:
            sources[key] = dict(record, roles=[])
        if role not in sources[key]['roles']:
            sources[key]['roles'].append(role)
        return record

    for evidence in audit['sourceEvidence']:
        keep(evidence['role'], evidence['source'])
    keep('drawHelper', source(rom, 0x200A6, 0x121))
    keep('kind1Root', audit['kind1Root'])
    keep('initializerConsumer', source(rom, 0x2D37, 0x65))
    families, records, calls, rasters = [], [], [], []
    for family in audit['sourceBoundFamilies']:
        name = family['name']
        used_transfers = sorted({piece['transferIndex'] for record in family['records'] for piece in record['pieces']})
        uploads = [row for row in family['transfers'] if row['index'] in used_transfers]
        keep(name + '-script', family['script'])
        keep(name + '-palettePointer', family['palettePointer'])
        keep(name + '-palette', family['palette'])
        for transfer in family['transfers']:
            keep(f"transfer{transfer['index']}-descriptor", transfer['descriptor'])
        for transfer in uploads:
            keep(f"transfer{transfer['index']}-completeArtwork", transfer['tileSource'])
        palette = bytes.fromhex(family['palette']['sourceHex'])
        vram = bytearray(16384)
        for transfer in uploads:
            start = transfer['destinationBank'] * 8192 + transfer['destinationAddress'] - 0x8000
            raw = bytes.fromhex(transfer['tileSource']['sourceHex'])
            assert 0 <= start < start + len(raw) <= 16384
            vram[start:start + len(raw)] = raw
        families.append(dict(name=name, kind=1, frameIndices=[r['frameIndex'] for r in family['records']],
            script=family['script'], paletteIndex=family['paletteIndex'], palettePointer=family['palettePointer'],
            palette=family['palette'], paletteHex=palette.hex(), orderedTransferIndices=family['orderedTransferIndices'],
            setupTransfers=[{key: value for key, value in t.items() if key != 'tileSource'} for t in family['transfers']],
            ownedUploads=uploads, composedPhysicalVramSha256=sha(vram)))
        for record in family['records']:
            index = record['frameIndex']
            prefix = f'kind1Frame{index}'
            for field in ('pointer', 'frame'):
                keep(prefix + '-' + field, record[field])
            keep(prefix + '-initializerPointer', record['initializer']['pointer'])
            keep(prefix + '-initializerSource', record['initializer']['source'])
            for piece in record['pieces']:
                keep(prefix + f"-piece{piece['index']}Tiles", piece['tileSource'])
            bounds = record['sourceBounds']
            left, top, width, height = [bounds[key] for key in ('left', 'top', 'width', 'height')]
            assert 0 < width <= 160 and 0 < height <= 144 and record['maxScanlineCandidates'] <= 10
            context = record['context']
            frame_base = context.get('frameBase', index)
            frame_offset = context.get('frameOffset', 0)
            assert frame_base + frame_offset == index
            normalized = obj(kind=1, frame=frame_offset, status=0xC0, flags=0, frame_base=frame_base,
                x=8-left, y=16-top, tile_add=record['tileAddend'], palette_add=record['paletteAddend'])
            memory = seed_memory(rom)
            address = 0xC938
            memory[0xC007] = 0
            memory[address:address + 39] = normalized
            memory[0xFFFA] = 40
            before_oam = bytearray(160)
            for slot in range(40):
                before_oam[slot*4:slot*4+4] = bytes([240, (slot*17+3)&255, (slot*29+5)&255, (slot*7+11)&255])
            memory[0xDE00:0xDEA0] = before_oam
            independent, _ = emit_object(rom, normalized, False, memory[0xC000:0xE000])
            original = execute(rom, bytes(memory), entry=0x40A6, object_address=address, cursor=0xDE00, limit=5000)
            count = len(record['pieces'])
            assert len(independent) == count*4
            assert original.mem[0xDE00:0xDE00+count*4] == independent
            assert original.mem[0xDE00+count*4:0xDEA0] == before_oam[count*4:]
            assert original.mem[0xFFFA] == 40-count
            assert original.mem[address:address+39] == normalized
            oam = bytearray(160)
            for slot in range(40): oam[slot*4] = 240
            oam[:count*4] = independent
            for piece in record['pieces']:
                at = piece['index']*4
                assert oam[at:at+4] == bytes([16-top+piece['sourceY'], 8-left+piece['sourceX'],
                                             piece['tile'], piece['attributes']])
                vram_at = piece['destinationBank']*8192 + piece['destinationAddress']-0x8000
                assert vram[vram_at:vram_at+32] == bytes.fromhex(piece['tileSource']['sourceHex'])
            plane, owners, selected = compose(oam, vram, palette)
            assert max(map(len, selected)) == record['maxScanlineCandidates']
            rgba = b''.join(plane[y*160*4:y*160*4+width*4] for y in range(height))
            assert len(rgba) == width*height*4
            consumed_banks = sorted({p['destinationBank'] for p in record['pieces']})
            calls.append(dict(kind=1, frameIndex=index, entry=0x40A6, objectAddress=address,
                normalizedInputObjectHex=normalized.hex(), cursor=0xDE00, initialCapacity=40,
                returnedCapacity=original.mem[0xFFFA], beforeOamHex=before_oam.hex(),
                originalOamHex=bytes(original.mem[0xDE00:0xDEA0]).hex(), independentEmittedHex=independent.hex(),
                originalInstructions=original.executed, orderedWrites=original.trace))
            records.append(dict(family=name, **record, normalizedOamHex=oam.hex(),
                sourceAnchor=dict(x=-left, y=-top), previewOamOrigin=dict(x=8-left, y=16-top),
                consumedVramBanks=consumed_banks))
            rasters.append(dict(kind=1, frameIndex=index, family=name, width=width, height=height,
                rgbaHex=rgba.hex(), rgbaSha256=sha(rgba), paletteSha256=sha(palette),
                normalizedOamSha256=sha(oam), composedPhysicalVramSha256=sha(vram),
                maxScanlineCandidates=max(map(len, selected)), consumedVramBanks=consumed_banks,
                opaquePixels=sum(rgba[p] != 0 for p in range(3, len(rgba), 4))))
    assert [r['frameIndex'] for r in records] == list(range(25, 38)) + [41, 42]
    assert protected == [file_info(path) for path in protected_paths]
    report = dict(schemaVersion=1, romSha256=SHA256,
        provenance=dict(inputs=protected, generator=file_info(Path(__file__)),
            policy=__doc__, objectInputPolicy='Constructed draw-helper input, not a captured or fully replayed post-creator object. Source-selected kind/frame/tile/palette fields are explicit; normalized position and zero filler in unrelated object bytes are fixture input.',
            oamPolicy='Original calls preserve seeded unused OAM canaries; canonical normalized OAM keeps emitted bytes and fills unused slots with F0,0,0,0.',
            nativePolicy='Four retained frame41 WRAM/VRAM observations are copied as audit provenance only. No new native calls, hardware OAM checks or framebuffer pixel comparisons.'),
        families=families, records=records,
        sources=sorted(sources.values(), key=lambda row: (row['romOffset'], row['bytes'])),
        originalCalls=calls, rasters=rasters,
        retainedProgressObservations=audit['retainedProgressObservations'],
        totals=dict(frames=len(records), sources=len(sources), sourceBytes=sum(s['bytes'] for s in sources.values()),
            pieces=sum(len(r['pieces']) for r in records), originalCalls=len(calls),
            originalInstructions=sum(c['originalInstructions'] for c in calls), nativeCalls=0,
            rasters=len(rasters), rgbaPixels=sum(r['width']*r['height'] for r in rasters),
            opaquePixels=sum(r['opaquePixels'] for r in rasters),
            retainedDataPlaneObservations=len(audit['retainedProgressObservations'])))
    raw = (json.dumps(report, indent=2) + '\n').encode()
    args.output.mkdir(parents=True)
    (args.output / '.keep').write_text('Retain original helper calls and independent source-derived kind1 menu rasters.\n')
    (args.output / 'proof.json').write_bytes(raw)
    with args.golden.open('xb') as output:
        output.write(raw)
    print(json.dumps(dict(status='PASS', bytes=len(raw), sha256=sha(raw), **report['totals'])))


if __name__ == '__main__':
    main()

"""Portable THPS3 tile-animation catalog reference and 18 initial-map rasters.

Consumes the frozen original-instruction proof; does not rerun that proof or
use production Core. Outputs only a fresh retained TestOutput directory.
"""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path

from thps3_levels import render
from thps3_vertical_collision import ROM

ROOT = Path(__file__).resolve().parents[3]
PROOF = ROOT / 'TestOutput/gbc-thps3-tile-dma-proof-02'
PROOF_SHA = 'a9c26bd4c152999731e862543a3ac7795b602b899757dbfd9e6f344621c02465'
ROM_SHA = '1320a14ccfcd0e36a578620ea943da13655f85ed2a99f31eb96bd43b7bde57ec'


def sha(raw):
    return hashlib.sha256(raw).hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    output = args.output.resolve()
    assert output.is_relative_to(ROOT / 'TestOutput') and not output.exists()
    protected = {}

    def read(path):
        path = path.resolve(strict=True)
        raw = path.read_bytes()
        protected[path] = (len(raw), path.stat().st_mtime_ns, sha(raw))
        return raw

    rom = read(ROM)
    assert sha(rom) == ROM_SHA
    proof_raw = read(PROOF / 'proof.json')
    assert sha(proof_raw) == PROOF_SHA
    proof = json.loads(proof_raw)
    boundary = json.loads(read(PROOF / 'producer-boundary-cases.json'))
    assert sha(json.dumps(boundary, sort_keys=True, separators=(',', ':')).encode()) == proof['boundarySummary']['casesSha256']
    level_root = ROOT / 'TestOutput/gbc-thps3/levels'
    initial = json.loads(read(level_root / 'levels.json'))['levels']
    for path in ('tools/research/gbc/make_thps3_tile_animation_reference.py',
                 'tools/research/gbc/thps3_levels.py',
                 'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps3Levels.json'):
        read(ROOT / path)
    sources = {}

    def add(offset, count, role):
        assert count > 0 and offset // 16384 == (offset + count - 1) // 16384
        key = offset, count
        if key not in sources:
            raw = rom[offset:offset + count]
            bank = offset // 16384
            sources[key] = dict(bank=bank, address=offset if bank == 0 else 0x4000 + offset % 16384,
                romOffset=offset, bytes=count, sha256=sha(raw), sourceHex=raw.hex(), roles=[])
        owner = sources[key]
        if role not in owner['roles']:
            owner['roles'].append(role)
        return {key: owner[key] for key in ('bank', 'address', 'romOffset', 'bytes', 'sha256')}

    evidence = []
    roles = ('selectorAndProducer', 'inlineDispatch', 'pointerOffsetHelper', 'queueHelpersAndConsumer')
    for role, s in zip(roles, proof['sourceRoutines']):
        evidence.append(dict(role=role, source=add(s['romOffset'], s['bytes'], role)))
    for role, offset, count in (('fixedPresentationCall', 0x25B9, 10), ('levelModeClear', 0x2B80, 10),
                               ('foundryModeOne', 0xC0F7, 5), ('canadaModeOne', 0xC1CC, 5),
                               ('canadaModeZeroAfterOne', 0xC1DB, 4), ('canadaModeTwo', 0xC1E4, 5),
                               ('canadaModeZeroAfterTwo', 0xC1F3, 4)):
        evidence.append(dict(role=role, source=add(offset, count, role)))
    levels = []
    data = {}
    for m in proof['initialMapReferences']:
        index = m['level']
        level = initial[index]
        folder = level_root / f'level_{index:02d}'
        tiles = [read(folder / f'tilesVram{i}.decoded.bin') for i in (0, 1)]
        palette = read(folder / 'palette-rgb555.bin')
        dictionary = read(folder / 'visual-dictionary.bin')
        map_raw = read(folder / 'visual-map-u16le.bin')
        assert sha(tiles[0]) == level['streams'][0]['decodedSha256']
        assert sha(tiles[1]) == level['streams'][1]['decodedSha256']
        assert sha(palette) == level['palette']['sha256']
        assert sha(dictionary) == level['visualDictionary']['sha256']
        assert sha(map_raw) == level['visualMapSha256']
        words = [int.from_bytes(map_raw[i:i + 2], 'little') for i in range(0, len(map_raw), 2)]
        data[index] = tiles, palette, dictionary, words
        descriptor = add(level['descriptorOffset'], 40, f'level{index}Descriptor')
        tile_sources = [add(s['romOffset'], s['bytes'], f'level{index}{s["role"]}') for s in level['streams'][:2]]
        map_sources = [add(s['romOffset'], s['bytes'], f'level{index}{s["role"]}') for s in level['streams'][2:6]]
        palette_source = add(level['palette']['romOffset'], 64, f'level{index}Palette')
        dictionary_source = add(level['visualDictionary']['romOffset'], level['visualDictionary']['bytes'], f'level{index}VisualDictionary')
        levels.append(dict(index=index, name=level['name'], widthMetatiles=level['widthMetatiles'],
            heightMetatiles=level['heightMetatiles'], descriptor=descriptor, initialTileSources=tile_sources,
            visualMapSources=map_sources, palette=palette_source, visualDictionary=dictionary_source,
            visualMapSha256=sha(map_raw), initialBank0Sha256=sha(tiles[0]), initialBank1Sha256=sha(tiles[1]),
            initialBackgroundRgbSha256=level['backgroundRgbSha256'],
            initialBackgroundRgbaSha256=level['backgroundRgbaSha256'],
            initialMapReferences=m['references'], equalTileIndexBank1ReferenceCount=len(m['equalIndexOtherBankReferences'])))
    output.mkdir(parents=True)
    (output / '.keep').write_text('Unpromoted tile-animation portable reference and full-background PNGs. Preserve.\n', encoding='utf-8')
    contexts = []
    for index, (payload, call) in enumerate(zip(proof['sourcePayloads'], proof['representativeProducers'])):
        level = payload['level']
        tiles, palette, dictionary, words = data[level]
        raw = bytes.fromhex(payload['source']['hex'])
        replacement = raw + tiles[0][len(raw):]
        owner = add(payload['source']['romOffset'], len(raw), f'context{index}Payload')
        image = render([replacement, tiles[1]], palette, dictionary, words,
                       initial[level]['widthMetatiles'], initial[level]['heightMetatiles'])
        rgb = image.tobytes()
        rgba = image.convert('RGBA').tobytes()
        name = f'context_{index:02d}.png'
        image.save(output / name)
        comparison = next(c for c in proof['initialMapReferences'][level]['comparisons'] if c['context'] == payload['context'])
        contexts.append(dict(index=index, level=level, levelContextIndex=payload['context'],
            canonicalCounter=call['counter'], canonicalModeC9DC=call['mode'],
            payload=owner, destinationBank=0, destinationAddress=0x9000,
            blockCount=len(raw) // 16, queuePacketHex=call['packetHex'],
            replacementBank0Sha256=sha(replacement), width=image.width, height=image.height,
            backgroundRgbSha256=sha(rgb), backgroundRgbaSha256=sha(rgba),
            changedRgbPixels=comparison['changedRgbPixels'], affectedTilePositions=comparison['tilePositionsCompared'],
            png=name, pngBytes=(output / name).stat().st_size, pngSha256=sha((output / name).read_bytes()),
            originalProducerInstructions=call['originalInstructions'],
            originalPublicationWrites=[dict(address=w['address'], value=w['value']) for w in call['orderedWrites'] if w['kind'] != 'stack']))
        image.close()
    by_address = {c['payload']['address']: c['index'] for c in contexts}
    # A compact seven-byte record: level,counter,mode,gateA,gateB,result,index.
    # Result enum: Selected=0, GateC9A2=1, GateC9B4=2, NoLevelAnimation=3;
    # a skipped index is FF. Values come from retained original cases.
    selection_raw = bytearray()
    for case in boundary:
        reason = 1 if case['gateA'] else 2 if case['gateB'] else 3 if case['selectedAddress'] is None else 0
        selection_raw.extend((case['level'], case['counter'], case['mode'], case['gateA'], case['gateB'],
                              reason, 255 if reason else by_address[case['selectedAddress']]))
    assert len(selection_raw) == 3070 * 7
    inputs = []
    for path, info in protected.items():
        raw = path.read_bytes()
        assert (len(raw), path.stat().st_mtime_ns, sha(raw)) == info
        inputs.append(dict(path=str(path.relative_to(ROOT)), bytes=info[0], mtimeNs=info[1], sha256=info[2]))
    totals = dict(contexts=18, sources=len(sources), sourceBytes=sum(s['bytes'] for s in sources.values()),
        payloadBytes=sum(c['payload']['bytes'] for c in contexts), initialMapReferences=sum(len(l['initialMapReferences']) for l in levels),
        fullBackgroundPixels=sum(c['width'] * c['height'] for c in contexts),
        changedRgbPixels=sum(c['changedRgbPixels'] for c in contexts), selectionCases=3070,
        retainedOriginalCalls=proof['summary']['originalCalls'], retainedOriginalInstructions=proof['summary']['originalInstructions'],
        newOriginalCalls=0, nativeCalls=0, originalInputsUnchanged=True)
    assert totals['sources'] == 74 and totals['payloadBytes'] == 1632 and totals['initialMapReferences'] == 46
    golden = dict(schemaVersion=1, romSha256=ROM_SHA, scope='Source-selected tile replacement in the initial authored map and palette; no native timing or framebuffer claim',
        originalProofSha256=PROOF_SHA, totals=totals, sources=sorted(sources.values(), key=lambda s: (s['romOffset'], s['bytes'])),
        sourceEvidence=evidence, levels=levels, contexts=contexts,
        selectionCaseRecordBytes=7, selectionCaseFields=['level', 'counter', 'modeC9DC', 'gateC9A2', 'gateC9B4', 'result', 'contextIndexOrFF'],
        selectionCaseResultKinds=['Selected', 'GateC9A2', 'GateC9B4', 'NoLevelAnimation'],
        selectionCasesHex=selection_raw.hex(), selectionCasesSha256=sha(selection_raw))
    raw = (json.dumps(golden, indent=2) + '\n').encode()
    (output / 'GbcThps3TileAnimations.json').write_bytes(raw)
    (output / 'run.json').write_text(json.dumps(dict(status='PASS', goldenBytes=len(raw), goldenSha256=sha(raw),
        totals=totals, originalInputsUnchanged=True, inputs=inputs), indent=2) + '\n', encoding='utf-8')
    print(json.dumps(dict(status='PASS', output=str(output), goldenBytes=len(raw), goldenSha256=sha(raw), **totals)))


if __name__ == '__main__':
    main()

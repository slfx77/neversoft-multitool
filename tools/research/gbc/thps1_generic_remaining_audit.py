"""Bounded remaining THPS1 group-0/1 initializer audit from retained census.

No emulator, original helper, renderer, compiled program or existing fixture is
executed or changed. Nominal script frame sets are not controller reachability.
"""
from __future__ import annotations

import argparse
from collections import Counter
import json
from pathlib import Path

from thps1_sprites import ROM_PATH, ROOT, SHA256, sha, source, frame, excerpt
from thps12_graphics import descriptor


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, default=ROOT/'TestOutput/gbc-thps1-generic-remaining-audit-01')
    args = parser.parse_args()
    output = args.output.resolve()
    assert output.is_relative_to(ROOT/'TestOutput') and not output.exists()
    protected = {}

    def read(path):
        raw = path.read_bytes()
        protected[path] = dict(path=path.resolve().as_posix(), bytes=len(raw), sha256=sha(raw), mtimeNs=path.stat().st_mtime_ns)
        return raw

    rom = read(ROM_PATH)
    assert sha(rom) == SHA256
    for name in ('thps1_generic_remaining_audit.py', 'thps1_sprites.py', 'thps12_graphics.py'):
        read(ROOT/'tools/research/gbc'/name)
    census = json.loads(read(ROOT/'TestOutput/gbc-thps1-sprites/sprites.json'))
    timeline = json.loads(read(ROOT/'TestOutput/gbc-thps1-sprite-timeline/timeline.json'))['source']
    old = json.loads(read(ROOT/'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps1Sprites.json'))
    effects = json.loads(read(ROOT/'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps1GenericSprites.json'))
    setup = json.loads(read(ROOT/'TestOutput/gbc-thps1-generic-art-audit-02/audit.json'))
    assert sum(len(context['frames']) for context in old['contexts']) == 386
    assert len(census['objectTemplates']) == 50
    owned = {0: set(), 1: set()}
    owned_contexts = []
    for context in old['contexts']:
        if context['group'] in owned:
            for item in context['frames']:
                owned[context['group']].add(item['selector'])
                owned_contexts.append(dict(context=context['index'], group=context['group'], frameIndex=item['selector'],
                                           paletteAddend=item['paletteAdd'], art=item['art'], palette=context['palettes'][0]['source']))
    owned[0].update(item['frameIndex'] for item in effects['frames'])
    assert owned[0] == {7, 8, 9, 10} and len(owned[1]) == 20
    commands = {row['address']: row for row in timeline['commands']}
    templates = []
    for item in census['objectTemplates']:
        raw = bytes.fromhex(item['hex'])
        group = raw[0] & 15
        if group not in (0, 1):
            continue
        assert rom[item['source']['romOffset']:item['source']['romEndExclusive']] == raw
        program = timeline['programs'][raw[8]]
        selected = [commands[pc] for pc in program['commands']]
        offsets = {raw[4]} | {bytes.fromhex(row['hex'])[1] for row in selected if row['opcode'] == 0x18}
        frames = sorted({(raw[3] + offset) & 127 for offset in offsets})
        templates.append(dict(index=item['index'], source=item['source'], sourceHex=item['hex'],
            group=group, initialFrameBase=raw[3], initialFrameOffset=raw[4], tileAddend=raw[6], paletteAddend=raw[2],
            programIndex=raw[8], program=program, commands=selected, nominalScriptFrames=frames,
            alreadyOwnedGeometry=sorted(set(frames) & owned[group]),
            policy='Initial base plus initial/explicit script offsets only; external writes and setup ownership must be traced separately.'))
    assert len(templates) == 40
    native = Counter((obj['frame']['group'], obj['frame']['selector'])
                     for context in census['nativeContexts'] for obj in context['objects'] if obj['frame']['group'] in (0, 1))
    sources = []

    def keep(role, bank, address, size):
        src = source(rom, bank, address, size)
        src.update(role=role, sourceHex=rom[src['romOffset']:src['romEndExclusive']].hex())
        sources.append(src)
        return src

    for role, bank, address, size in [
        ('initializer2Pointer', 2, 0x51F3, 2), ('initializer2', 2, 0x5269, 11),
        ('frame6Pointer', 2, 0x4217, 2), ('frame6Pieces', 2, 0x42B1, 11),
        ('script5Pointer', 2, 0x5483, 2), ('script5', 2, 0x5554, 3),
        ('caller1', 5, 0x512D, 0x1A), ('caller2', 5, 0x5F10, 0x1A),
        ('ownerRelativeObjectSlotSelector', 5, 0x603A, 0x11), ('objectSlotPointers', 0, 0x2B3D, 16),
        ('transfer4', 7, 0x4034, 6), ('transfer4CompleteUpload', 17, 0x4000, 448),
        ('frame6Artwork', 17, 0x4180, 64), ('fixedPalette6', 4, 0x5911, 8),
        ('template3PaletteInheritance', 5, 0x5F45, 0x11), ('template5ExternalFrameWrite', 5, 0x63F5, 0x14),
        ('template25Caller', 5, 0x7013, 8),
    ]:
        keep(role, bank, address, size)
    for role in ('commonSpriteTransfers', 'perLevelTransfers', 'perLevelTransferIds', 'finalUiTransfer',
                 'levelScriptSelector', 'levelScriptPointers', 'gameplayPaletteSetup', 'paletteSelectionPairs',
                 'palette2Pointer', 'fixedPaletteCopy', 'fixedPalette4Through7', 'paletteRepack', 'initializer'):
        src = next(row for row in setup['sources'] if row['role'] == role)
        keep(role, src['bank'], src['address'], src['bytes'])
    assert rom[0x9269:0x9274] == bytes.fromhex('c000060600013001050000')
    assert rom[0x9483:0x9485] == bytes.fromhex('5455') and rom[0x9554:0x9557] == bytes.fromhex('02080e')
    assert rom[0x1512D:0x1513A] == rom[0x15F10:0x15F1D] == bytes.fromhex('0e00cd3a600100003e02cd7931')
    assert rom[0x1513A:0x15147] == bytes.fromhex('111d0019fa1cc38722233e0877')
    assert rom[0x15F1D:0x15F2A] == bytes.fromhex('111d0019fa1cc38722233ef877')
    slots = [int.from_bytes(rom[0x2B3D+i:0x2B3F+i], 'little') for i in range(0, 16, 2)]
    assert slots == [0xC823, 0xC8AF, 0xC846, 0xC8D2, 0xC869, 0xC8F5, 0xC88C, 0xC918]
    record = frame(rom, 0, 12)
    tiles = [(piece['tileOffset'] + 0x30) & 255 for piece in record['pieces']]
    attrs = [(piece['flagsXor'] | piece['attributesOr']) + 6 for piece in record['pieces']]
    assert tiles == [0x48, 0x4A] and attrs == [6, 6]
    levels = []
    for context in setup['setupContexts']:
        owners = [-1] * 16384
        for index in context['orderedTransfers']:
            transfer = descriptor(rom, 0x1C01C, index)
            start = transfer['destination_address'] - 0x8000 + (8192 if transfer['bank_and_flag'] & 128 else 0)
            size = transfer['count'] * 16
            assert 0 <= start <= 16384-size
            owners[start:start+size] = [index] * size
        assert owners[0x480:0x4C0] == [4]*64
        levels.append(dict(level=context['level'], orderedTransfers=context['orderedTransfers'], finalOwner=4,
                           destinationBank=0, destinationAddress=0x8480, bytes=64, objPaletteSelector=2))
    groups = []
    for group, count in ((0, 50), (1, 66)):
        groups.append(dict(group=group, structuralCount=count, ownedGeometry=sorted(owned[group]),
                           remainingGeometry=sorted(set(range(count))-owned[group]),
                           policy='Structural geometry overlap is not a complete artwork/palette context binding.'))
    candidate = dict(initializerIndex=2, group=0, frameIndex=6, frame=record, tileAddend=0x30,
        finalTiles=tiles, attributes=attrs, paletteSlot=6, paletteSource=sources[13],
        programIndex=5, callerAddresses=[0x5137, 0x5F1A], callerBank=5,
        callerPostWrites='Object byte29 receives C31C*2; byte31 receives +8 or -8. These writes leave frame, tile and palette fields intact.',
        objectSelector='5:603A indexes 00:2B3D with C31C*4+C; both callers pass C=0. C31C bounds/controller ownership remain explicit caller preconditions.',
        slotPointerTable=slots, boundedOwnerIds=list(range(4)), selectedObjects=slots[::2], setupContexts=levels,
        nativeObservationsInRetained14ContextCensus=native[(0, 6)], nativeBoundaryCalls=0,
        nextProof='One initializer and one original object-helper call, preserving unwritten fields and stale OAM; independent 16x16 raster with complete64-byte transfer4 source and fixed palette6; live placement/scheduler remain external.')
    caveats = [
        dict(templates=[1], reason='Fixed C95E initializer is known, but draw-enable/frame controller changes require a separate trace.'),
        dict(templates=[3], reason='5:5F45..5F55 copies the current owner palette into the new object; initializer palette0 is not a fixed source context.'),
        dict(templates=[5], reason='5:5C51..5C59 writes offset from C005; 5:63F5..6408 instead writes base39/47 and offset from C007. Initial frame20 is not the complete caller-selected family.'),
        dict(templates=list(range(7, 17)), reason='Level-object initializer selection and per-level transfer ownership need their own binding; retained visible geometry alone is insufficient.'),
        dict(templates=[17], reason='Literal 5:6ABC creator retains frame22/transfer-bank1 attributes, but its object/level setup requires a separate final-owner check.'),
        dict(templates=[25], reason='5:7016 selects initializer25, which aliases group0 frames7..10 with tile addend0x10 and script40. Existing initializer4 geometry/pixels cannot be reused as an artwork binding.'),
        dict(templates=[row['index'] for row in templates if row['group'] == 1], reason='Twenty group1 geometries already have specific menu artwork/palette contexts. Other initializers require their own bank6 display-script/transfer/palette owners; structural selector equality alone does not add a context.'),
    ]
    for path, info in protected.items():
        assert path.stat().st_mtime_ns == info['mtimeNs'] and sha(path.read_bytes()) == info['sha256']
    report = dict(schemaVersion=1, romSha256=SHA256, scope=__doc__, groups=groups,
        priorOwnedContexts=owned_contexts, templates=templates, sources=sources, candidate=candidate,
        unresolved=caveats, retainedNativeCensus=[dict(group=key[0], frameIndex=key[1], observations=value) for key, value in sorted(native.items())],
        protectedInputs=list(protected.values()), totals=dict(structuralGroup01Frames=116, existingUniqueGroup1Geometry=20,
            existingGroup0Effects=4, remainingStructuralGeometry=92, group01Initializers=40,
            candidateFrames=1, candidateSourceTileBytes=64, sourceLevelBindings=5, originalCalls=0, nativeCalls=0),
        conclusion='Initializer2/group0 frame6 is the next bounded source-owned candidate. Other entries retain exact geometry/creator gaps without claiming whole-ROM reachability or absent artwork.')
    output.mkdir(parents=True)
    (output/'.keep').touch()
    path = output/'audit.json'
    path.write_text(json.dumps(report, indent=2)+'\n', encoding='utf-8')
    (output/'source.txt').write_text('\n'.join(excerpt(rom, row['romOffset'], row['romEndExclusive'])
        for row in sources if row['role'] in ('caller1', 'caller2', 'ownerRelativeObjectSlotSelector',
            'template3PaletteInheritance', 'template5ExternalFrameWrite', 'template25Caller')), encoding='utf-8')
    print(json.dumps(dict(passed=True, reportBytes=path.stat().st_size, reportSha256=sha(path.read_bytes()), **report['totals'])))


if __name__ == '__main__':
    main()

"""Bounded ownership audit for the retained THPS2 kind-1 template family.

Reconcile its 92 records with the 15 kind-1 initializers and the literal
bank-6 creator calls. Close only source-selected options/progress assets.
No original execution, emulator, raster generation or existing-file changes.
"""
from __future__ import annotations

import argparse
from collections import Counter
import json
from pathlib import Path
import sys

sys.dont_write_bytecode = True
from thps2_generic_art_audit import ROOT, ROM, SHA256, file_info, sha, source


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, default=ROOT / 'TestOutput/gbc-thps2-kind1-remaining-01')
    args = parser.parse_args()
    assert not args.output.exists(), 'Preserve retained audit output'
    paths = [ROM, ROOT / 'TestOutput/gbc-thps2-generic-art-audit-02/audit.json',
             ROOT / 'TestOutput/gbc-thps2-screens/screens.json']
    inputs = [file_info(p) for p in paths]
    rom = ROM.read_bytes()
    assert sha(rom) == SHA256
    generic, screens = [json.loads(p.read_bytes()) for p in paths[1:]]
    inventory = [row for row in generic['inventory'] if row['kind'] == 1]
    initializers = [row for row in generic['initializers'] if row['kind'] == 1]
    assert len(inventory) == 92 and len(initializers) == 15
    by_frame = {row['frameIndex']: row for row in inventory}
    by_type = {row['index']: row for row in initializers}
    transfers = screens['transfer_table']['records']
    scripts = {row['address']: row for row in screens['display_scripts'] if row['bank'] == 6}
    evidence = []

    def anchor(role, address, raw):
        at = 0x14000 + address
        assert rom[at:at + len(bytes.fromhex(raw))] == bytes.fromhex(raw), role
        row = dict(role=role, source=source(rom, at, len(bytes.fromhex(raw))))
        evidence.append(row)
        return row['source']

    def span(role, address, count):
        row = dict(role=role, source=source(rom, 0x14000 + address, count))
        evidence.append(row)
        return row['source']

    # Exact source-backed creator/helper entries; the pattern scan below is
    # only a finite literal-call inventory, not a complete control-flow census.
    creators = [(0x4DC1, 22, 0x2D37), (0x4E53, 23, 0x2D37), (0x5725, 19, 0x2D37),
                (0x5826, 20, 0x2D37), (0x5EB7, 19, 0x2D37), (0x6EEC, 11, 0x2D37),
                (0x6EFE, 12, 0x2D37), (0x5A93, 21, 0x2CFF), (0x66ED, 10, 0x2CFF),
                (0x6781, 10, 0x2CFF), (0x7480, 17, 0x2CFF), (0x78AB, 18, 0x2CFF)]
    call_sites = []
    for address, initializer, target in creators:
        at = 0x14000 + address
        assert rom[at:at + 3] == bytes([0xCD, target & 255, target >> 8])
        start = at - (5 if address in (0x4DC1, 0x4E53, 0x5725, 0x5826, 0x5EB7) else 2)
        assert rom[start:start + 2] == bytes([0x3E, initializer])
        call_sites.append(dict(address=address, target=target, initializer=initializer,
                               source=source(rom, start, at + 3 - start)))
    raw_sites = []
    for target in (0x2D37, 0x2CFF):
        marker = bytes([0xCD, target & 255, target >> 8])
        at = 0x18000
        while (at := rom.find(marker, at, 0x1C000)) >= 0:
            raw_sites.append(at - 0x14000)
            at += 3
    assert set(raw_sites) == {row[0] for row in creators} | {0x45F3}
    assert rom[0x185F1:0x185F6] == bytes.fromhex('3e05cdff2c')  # already-owned kind0 menu

    anchor('optionsScriptStarter', 0x6579, '115466cd0a19')
    anchor('optionsSubmenuEntry', 0x6625, '3e01ea56c63e01ea53c6cd9c2dc35467')
    anchor('optionsMainMenuReturn', 0x6644, '3e00ea56c63e03ea53c6cd9c2dc3b766')
    span('optionsMainCreator', 0x66B7, 0x4E)
    span('optionsMainSelection', 0x6705, 0x4F)
    span('optionsSubmenuCreator', 0x6754, 0x45)
    span('optionsSubmenuSelection', 0x6799, 0x4F)
    main_positions = anchor('optionsMainFrameYTable', 0x67E8, '1e28204822682488')
    sub_positions = anchor('optionsSubmenuFrameYTable', 0x67F0, '19301a501c68')
    x_positions = anchor('optionsFrameXTable', 0x67F6, '3048484c4c4840403c38304848')
    anchor('optionsMainFourObjectLoop', 0x66F8, 'fa00c03cfe0420c1')
    anchor('optionsSubmenuThreeObjectLoop', 0x678C, 'fa00c03cfe0320c1')
    anchor('optionsMainFrameAndPaletteUpdate', 0x6705, '213cc90e00fa53c6b920043e0118023e00772b2bee0177')
    anchor('optionsSubmenuFrameAndPaletteUpdate', 0x6799, '2163c90e00fa53c6b920043e0118023e00772b2bee0177')
    anchor('progressScriptStarter', 0x73DF, '111274cd0a19')
    span('progressMapCallback', 0x745D, 15)
    span('progressHeadingCreator', 0x746C, 0x21)
    span('progressConditionalMarkerCreator', 0x785D, 0x6C)
    span('progressMarkerYTable', 0x78C9, 28)
    anchor('progressHeadingInitialFields', 0x746C, '3e18eaafc1afeab0c13e50eab1c1afeab2c13e11cdff2c')
    anchor('progressMarkerInitialFields', 0x789C, 'afeab0c13e10eab1c1afeab2c13e12cdff2c')

    families = []

    def family(name, script_address, transfer_ids, palette_index, selectors):
        script = scripts[script_address]
        actual_transfers = [i for event in script['events'] if event['opcode'] == 14 for i in event['args'][1:]]
        assert actual_transfers == transfer_ids
        palettes = [event for event in script['events'] if event['opcode'] == 18]
        assert len(palettes) == 1 and palettes[0]['args'][-1] == palette_index
        palette = screens['palette_table']['records'][palette_index]
        result = dict(name=name, kind=1, script=source(rom, 0x14000 + script_address,
            script['events'][-1]['offset'] + len(bytes.fromhex(script['events'][-1]['raw'])) - (0x14000 + script_address)),
            paletteIndex=palette_index, palettePointer=source(rom, palette['offset'], 2),
            palette=source(rom, palette['source_offset'], 64), orderedTransferIndices=transfer_ids,
            transfers=[dict(index=i, descriptor=source(rom, transfers[i]['offset'], 6),
                tileSource=source(rom, transfers[i]['physical_source'], transfers[i]['count'] * 16),
                destinationBank=transfers[i]['bank_and_flag'] >> 7,
                destinationAddress=transfers[i]['destination_address']) for i in transfer_ids],
            records=[])
        for index, initializer, palette_add, context in selectors:
            row, initial = by_frame[index], by_type[initializer]
            assert initial['tileAddend'] == 0 and initial['status'] & 64
            p = row['pointer']
            assert source(rom, p['romOffset'], p['bytes']) == p
            assert source(rom, row['frame']['romOffset'], row['frame']['bytes']) == row['frame']
            pieces = []
            for ordinal, (raw_y, raw_x, tile, xor, flags) in enumerate(row['pieces']):
                x, y = raw_x if raw_x < 128 else raw_x - 256, raw_y if raw_y < 128 else raw_y - 256
                attributes = ((xor | flags) + palette_add) & 255
                bank, address = (attributes >> 3) & 1, 0x8000 + (tile & 254) * 16
                owned = []
                for i in transfer_ids:
                    t = transfers[i]
                    if t['bank_and_flag'] >> 7 == bank and t['destination_address'] <= address and address + 32 <= t['destination_address'] + t['count'] * 16:
                        owned.append(i)
                assert owned, (name, index, ordinal, bank, address)
                owner = owned[-1]
                t = transfers[owner]
                pieces.append(dict(index=ordinal, sourceX=x, sourceY=y, tile=tile, attributes=attributes,
                    transferIndex=owner, destinationBank=bank, destinationAddress=address,
                    tileSource=source(rom, t['physical_source'] + address - t['destination_address'], 32)))
            left = min(p['sourceX'] for p in pieces); top = min(p['sourceY'] for p in pieces)
            right = max(p['sourceX'] + 8 for p in pieces); bottom = max(p['sourceY'] + 16 for p in pieces)
            max_candidates = max(sum(p['sourceY'] <= y < p['sourceY'] + 16 for p in pieces) for y in range(top, bottom))
            result['records'].append(dict(kind=1, frameIndex=index, initializerIndex=initializer,
                initializer=initial, context=context, paletteAddend=palette_add, tileAddend=0,
                pointer=p, frame=row['frame'], pieces=pieces,
                sourceBounds=dict(left=left, top=top, width=right-left, height=bottom-top),
                maxScanlineCandidates=max_candidates))
        families.append(result)
        return result

    option_selectors = [(25, 10, 0, dict(menu='submenu', header=True, frameBase=25, frameOffset=0, objectY=48, objectX=48))]
    for menu, bases, ys in [('submenu', [26, 28], [80, 104]), ('main', [30, 32, 34, 36], [40, 72, 104, 136])]:
        for base, y in zip(bases, ys):
            for selected in (False, True):
                index = base + int(selected)
                option_selectors.append((index, 10, 0 if selected else 1,
                    dict(menu=menu, header=False, selected=selected, frameBase=base, frameOffset=int(selected),
                         objectY=y, objectX=rom[0x1A7F6 + index - 25])))
    options = family('optionsMenu', 0x6654, [46, 47, 48, 49, 50, 51, 29, 30, 31, 32], 12, option_selectors)
    progress = family('progressMarkers', 0x7412, [74, 75], 28,
        [(41, 17, 0, dict(objectX=80, objectY=24, allocation='one heading; ordinary allocator capacity applies')),
         (42, 18, 1, dict(objectX=16, objectYSource=source(rom, 0x1B8C9, 28),
            allocation='one per set bit among the four C007 progress bits; level selector chooses the Y row'))])
    assert sorted(row['frameIndex'] for f in families for row in f['records']) == list(range(25, 38)) + [41, 42]

    observations = []
    capture_inputs = []
    for observation in generic['retainedObservations']:
        matches = [obj for obj in observation['objects'] if obj['kind'] == 1 and obj['frameIndex'] in (41, 42)]
        if not matches:
            continue
        wram_path = ROOT / observation['capture']
        vram_path = wram_path.with_name(wram_path.name.replace('_wram', '_vram'))
        capture_inputs.extend([file_info(wram_path), file_info(vram_path)])
        wram, vram = wram_path.read_bytes(), vram_path.read_bytes()
        upload = transfers[75]
        assert vram[:128] == rom[upload['physical_source']:upload['physical_source'] + 128]
        assert wram[0xF6:0x136] == bytes.fromhex(progress['palette']['sourceHex'])
        observations.append(dict(capture=observation['capture'], objects=matches,
            tileUploadMatches=True, paletteF6Matches=True,
            policy='Retained WRAM/VRAM data-plane observation only; no new hardware OAM or framebuffer comparison.'))
    assert len(observations) == 4 and all(obj['frameIndex'] == 41 for o in observations for obj in o['objects'])

    gaps = [
        dict(frames=list(range(0, 22)), initializers=[3, 4, 6, 8],
             missing='No correlated bank6 literal creator in this bounded audit; retained frames2/4/5/7/9 are observations, not source bindings.'),
        dict(frames=[22], initializers=[9], missing='Initializer/frame-program binding exists, but no correlated bank6 literal creator was found.'),
        dict(frames=[23, 24], initializers=[19, 22],
             creators=[0x5725, 0x5EB7, 0x4DC1], missing='Cursor creators are source-owned; palette/artwork overwrite closure and program4 visibility remain to be correlated for each screen.'),
        dict(frames=[38, 90, 91], initializers=[], missing='Not selected by the closed options creator/update tables; their producer edges remain unidentified here.'),
        dict(frames=list(range(43, 82)), initializers=[20], creators=[0x5826],
             missing='Frame is43+3*C273+C664. Dynamic upload builder6:5C8F..5CFA selects four-byte records from6:5EC7/601B and submits0762 to8000/8A00; character/selection source extents and palette composition need separate proof.'),
        dict(frames=[82], initializers=[21], creators=[0x5A93],
             missing='Single piece points to transfer88 at8200 with palette addend1. The list-driven caller/allocation context under6:5A0E is not yet closed.'),
        dict(frames=list(range(83, 90)), initializers=[23], creators=[0x4E53],
             missing='Frame is83+C666[C653]. Dynamic artwork and palette producer/selection extents remain to be proved; retained frame83 is not a family-wide ownership claim.')]
    statuses = {}
    for row in inventory:
        index = row['frameIndex']
        if index in (39, 40): status = 'previouslyOwnedWidget'
        elif index in list(range(25, 38)) + [41, 42]: status = 'newSourceBoundCandidate'
        else: status = 'producerOrOwnershipGap'
        statuses[index] = status
    assert sorted(i for gap in gaps for i in gap['frames']) == [i for i in range(92) if statuses[i] == 'producerOrOwnershipGap']
    assert inputs == [file_info(p) for p in paths]
    assert capture_inputs == [file_info(ROOT / row['path']) for row in capture_inputs]
    result = dict(romSha256=SHA256, inputs=inputs, generator=file_info(Path(__file__)),
        scope=__doc__, sourceEvidence=evidence, kind1Root=source(rom, 0x201C9, 2),
        initializers=initializers, literalBank6CreatorSites=call_sites,
        initializerTypesWithoutCorrelatedBank6LiteralCall=[3, 4, 6, 8, 9],
        literalCallInventoryPolicy='All13 literal CD372D/CDFF2C byte sites in bank6 are reconciled; 12 kind1 creator instructions and one existing kind0 creator. Dynamic calls, tail calls, other banks and whole-ROM reachability are not claimed.',
        inventory=[dict(kind=1, frameIndex=row['frameIndex'], pointer=row['pointer'], frame=row['frame'],
            pieceCount=len(row['pieces']), status=statuses[row['frameIndex']]) for row in inventory],
        sourceBoundFamilies=families, retainedCaptureInputs=capture_inputs, retainedProgressObservations=observations,
        remainingGroups=gaps, visibilityPolicy='Source-correlated potential assets after the creator/selection updates. Allocation success, screen timing, fades, controller scheduling and global draw gates remain external.',
        coverage=dict(kind1Records=92, previouslyOwnedRecords=2, remainingRecords=90, kind1Initializers=15,
            literalBank6Kind1CreatorSites=12, newSourceBoundRecords=15, unresolvedRecords=75,
            sourceBoundPieces=sum(len(r['pieces']) for f in families for r in f['records']),
            retainedProgressObservations=4, originalCalls=0, nativeCalls=0, generatedRasters=0))
    args.output.mkdir(parents=True)
    (args.output / '.keep').write_text('Retain bounded kind1 family ownership audit and original-source anchors.\n')
    raw = (json.dumps(result, indent=2) + '\n').encode()
    (args.output / 'audit.json').write_bytes(raw)
    print(json.dumps(dict(status='PASS', bytes=len(raw), sha256=sha(raw), **result['coverage'])))


if __name__ == '__main__':
    main()

"""Reconcile nine THPS3 presentation entry points against bounded source bodies.

Read-only original/retained evidence. Calls remain named boundaries; this is
not a whole-ROM code partition or an execution, scheduling or absence proof.
"""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path

from thps3_static_census import SHA, gb
from thps3_vertical_collision import ROM

ROOT = Path(__file__).resolve().parents[3]
CALLS = ((0x2569, 1, 0x4C94, 'startupPicturesAndTitle'),
         (0x2573, 1, 0x4CC4, 'menuTask5486'),
         (0x258B, 1, 0x4CDB, 'levelMenuTask5C6C'),
         (0x25EB, 1, 0x4D09, 'resultsAndProgression'),
         (0x25C0, 3, 0x4000, 'levelAnimatedTileDma'),
         (0x2663, 1, 0x4000, 'hudTileAndMapInitialization'),
         (0x2EC1, 2, 0x73D5, 'cameraCoordinateClamp'))
TASKS = ((0x2635, 2, 0x709D, 6, 'cameraTargetAndSmoothing'),
         (0x2647, 1, 0x4151, 255, 'hudCountdownAndResults'))
SUPPORT = ((1, 0x4CF2), (1, 0x4E21), (1, 0x4E31), (1, 0x4EC3),
           (1, 0x4D99), (1, 0x4E13), (1, 0x6E50), (1, 0x6E5D),
           (1, 0x4E7A), (1, 0x40B0), (1, 0x4101), (1, 0x4137),
           (1, 0x4231), (1, 0x432D), (2, 0x7138), (2, 0x7163))


def sha(raw):
    return hashlib.sha256(raw).hexdigest()


def source(rom, bank, address, size):
    offset = address if bank == 0 else bank * 16384 + address - 16384
    assert size > 0 and offset >= 0 and offset + size <= len(rom)
    assert offset // 16384 == (offset + size - 1) // 16384
    raw = rom[offset:offset + size]
    return dict(bank=bank, address=address, romOffset=offset, bytes=size, sha256=sha(raw), hex=raw.hex())


def body(rom, bank, entry, dispatch):
    pending, seen, calls, exits, tables = [entry], {}, [], [], []
    while pending:
        address = pending.pop()
        if address in seen:
            continue
        assert 0x4000 <= address < 0x8000
        offset = bank * 16384 + address - 16384
        ins = gb.decode(rom, offset)
        seen[address] = ins
        assert len(seen) <= 4096, 'Selected body exceeds the bounded instruction inventory'
        opcode = rom[offset]
        if opcode == 0xC7:
            if (bank, address) in dispatch:
                count, policy = dispatch[bank, address]
                row = source(rom, bank, address + 1, count * 2)
                raw = bytes.fromhex(row['hex'])
                targets = [int.from_bytes(raw[i:i + 2], 'little') for i in range(0, len(raw), 2)]
                assert all(0x4000 <= target < 0x8000 for target in targets)
                tables.append(dict(address=address, table=row, targets=targets, selectorPolicy=policy))
                pending.extend(targets)
            else:
                exits.append(dict(address=address, reason='unboundedInlineDispatch'))
            continue
        if ins.flow in ('indirect', 'invalid'):
            exits.append(dict(address=address, reason=ins.flow))
            continue
        if ins.branch_target is not None:
            target = ins.branch_target
            edge = dict(address=address, target=target, flow=ins.flow, conditional=ins.conditional)
            if ins.flow == 'call':
                # No callee is silently included in this body's coverage.
                if target == 0x1468:
                    args = rom[offset - 7:offset]
                    if args[0] == 0x21 and args[3] == 0x0E and args[5] == 0x06:
                        edge['literalTask'] = dict(bank=args[4], entry=int.from_bytes(args[1:3], 'little'),
                                                   taskParameterB=args[6], source=source(rom, bank, address - 7, 10))
                calls.append(edge)
            elif 0x4000 <= target < 0x8000:
                pending.append(target)
            else:
                exits.append(dict(**edge, reason='externalTail'))
        if ins.flow in ('return', 'jump') and not ins.conditional:
            continue
        assert address + ins.size < 0x8000
        pending.append(address + ins.size)
    sources = [source(rom, bank, address, ins.size) for address, ins in sorted(seen.items())]
    return dict(bank=bank, entry=entry, decodedInstructions=len(seen),
                calls=sorted(calls, key=lambda row: row['address']), exits=sorted(exits, key=lambda row: row['address']),
                inlineTables=tables, instructionSources=sources)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    output = args.output.resolve()
    assert output.is_relative_to(ROOT / 'TestOutput') and not output.exists(), 'Use fresh retained evidence'
    protected = {}

    def read(path):
        path = path.resolve(strict=True)
        raw = path.read_bytes()
        protected[path] = (len(raw), path.stat().st_mtime_ns, sha(raw))
        return raw

    rom = read(ROM)
    assert len(rom) == 1048576 and sha(rom) == SHA
    paths = ('TestOutput/gbc-mesh-video-applicability/audit.json',
             'TestOutput/gbc-thps3/levels/levels.json',
             'TestOutput/gbc-thps3-map-task-bindings-03/bindings.json',
             'tools/research/gbc/THPS3-HIGHCOLOR.md', 'tools/research/gbc/THPS3-RUNTIME-SPRITES.md',
             'src/NeversoftMultitool/Core/Formats/Gbc/GbcThps3LevelCatalog.cs',
             'src/NeversoftMultitool/CLI/GbcLevelsCommand.cs',
             'src/NeversoftMultitool/CLI/GbcMapCopiesCommand.cs',
             'tools/research/gbc/audit_thps3_presentation_calls.py')
    retained = {path: read(ROOT / path) for path in paths}
    levels = json.loads(retained[paths[1]])
    tasks = json.loads(retained[paths[2]])
    rows = []
    for at, bank, target, family in CALLS:
        expected = bytes([0x3E, bank, 0xE0, 0x8B, 0xEA, 0x50, 0x21, 0xCD, target & 255, target >> 8])
        assert rom[at - 7:at + 3] == expected
        rows.append(dict(callAddress=at, selectedBank=bank, target=target, family=family,
                         selector=source(rom, 0, at - 7, 10)))
    task_rows = []
    for at, bank, entry, parameter, family in TASKS:
        expected = bytes([0x21, entry & 255, entry >> 8, 0x0E, bank, 0x06, parameter, 0xCD, 0x68, 0x14])
        assert rom[at:at + 10] == expected
        task_rows.append(dict(bank=bank, entry=entry, taskParameterB=parameter, family=family,
                              selector=source(rom, 0, at, 10)))
    assert rom[0xB170:0xB179] == bytes.fromhex('fad4dafe093801afc7')
    dispatch = {(3, 0x400D): (9, 'Existing level menu/source domain 0..8; this consumer has no local range guard.'),
                (2, 0x7178): (9, 'Local CP09 / JR C / XOR A maps every byte selector to 0..8.')}
    entries = sorted({(row[1], row[2]) for row in CALLS} | {(row[1], row[2]) for row in TASKS} | set(SUPPORT))
    bodies = [body(rom, bank, entry, dispatch) for bank, entry in entries]

    # These domains come from the consumer and retained level task writers,
    # not a claim that every mutable C9DC producer in the cartridge is known.
    variants = [(0, state, address, 32, 'D4B3 bit3') for state, address in enumerate((0x4FC0, 0x4FE0))]
    variants += [(1, 0, 0x5080, 128, 'C9DC == 0')]
    variants += [(1, frame + 1, 0x5100 + frame * 128, 128, 'C9DC != 0; (D4B3 >> 1) & 7') for frame in range(8)]
    variants += [(2, state, 0x5540 + state * 64, 64, 'source task writes C9DC in {0,1,2}') for state in range(3)]
    variants += [(3, state, address, 48, 'D4B3 bit3') for state, address in enumerate((0x5630, 0x5660))]
    variants += [(4, state, address, 64, 'D4B3 bit3') for state, address in enumerate((0x56D0, 0x5710))]
    exported_ranges = []
    for level in levels['levels']:
        for row in level['streams'] + [level['palette'], level['visualDictionary'], level['collisionDictionary']]:
            exported_ranges.append((row['romOffset'], row['romOffset'] + row['bytes']))
    payloads = []
    for level, index, address, count, policy in variants:
        src = source(rom, 6, address, count)
        overlaps = [(start, end) for start, end in exported_ranges
                    if start < src['romOffset'] + count and src['romOffset'] < end]
        assert not overlaps, 'Animation payload overlaps an existing initial level source range'
        initial = read(ROOT / f'TestOutput/gbc-thps3/levels/level_{level:02d}/tilesVram0.decoded.bin')
        assert len(initial) == 4096 and sha(initial) == levels['levels'][level]['streams'][0]['decodedSha256']
        raw = bytes.fromhex(src['hex'])
        payloads.append(dict(level=level, context=index, selectorPolicy=policy, source=src,
                             destinationBank=0, destinationAddress=0x9000, hdma5=count // 16 - 1,
                             bytesDifferentFromInitialPrefix=sum(a != b for a, b in zip(raw, initial[:count])),
                             initialPrefixSha256=sha(initial[:count]), initialExportSourceOverlap=False))
    writers = []
    for task in tasks['tasks']:
        instructions = {row['address']: row for row in task.get('instructionSources', [])}
        for at, src in instructions.items():
            if src['hex'] != 'eadcc9':
                continue
            prior = instructions.get(at - 2) or instructions.get(at - 1)
            assert prior is not None
            raw = bytes.fromhex(prior['hex'])
            assert raw == b'\xaf' or raw[0] == 0x3E
            writers.append(dict(level=task['level'], taskKind=task['kind'], bank=3, address=at,
                                value=0 if raw == b'\xaf' else raw[1], source=source(rom, 3, prior['address'], len(raw) + 3)))
    assert [(row['level'], row['value']) for row in writers] == [(1, 1), (2, 1), (2, 0), (2, 2), (2, 0)]
    assert rom[0x2B80:0x2B8A] == bytes.fromhex('afead0daead2daeadcc9')
    evidence = [dict(role=role, source=source(rom, bank, at, count)) for role, bank, at, count in (
        ('restartDispatch', 0, 0, 7), ('restartAddAtoHL', 0, 0x18, 5),
        ('generalMutableHook', 0, 0x1544, 0x1F), ('bankedIndirectCall', 0, 0x1358, 0x17),
        ('taskEntryReplacement', 0, 0x14CE, 0x16), ('taskAllocator', 0, 0x1468, 0x3B),
        ('fixedResultDispatchSelectorAndSevenWords', 0, 0x25EE, 0x12),
        ('logoSequence', 1, 0x6E93, 10), ('highColorTitleSelector', 1, 0x4CB1, 9),
        ('highColorCareerSelector', 1, 0x4DEF, 8), ('cameraClampBody', 2, 0x73D5, 0x44),
        ('hudMapUpload', 1, 0x4137, 0x1A), ('tileDmaQueueProducer', 3, 0x4097, 0x19),
        ('tileDmaQueueConsumer', 0, 0x0CB0, 0x58), ('animationStateReset', 0, 0x2B80, 10))]
    report = dict(schemaVersion=1, romSha256=SHA,
        scope='Nine listed presentation entry points and named helper bodies only. Calls remain boundaries; no whole-ROM code partition, task schedule, asset absence, original execution or native call is claimed.',
        fixedCalls=rows, taskEntries=task_rows, selectedBodies=bodies, evidence=evidence,
        animation=dict(payloads=payloads, contexts=len(payloads), referencedBytes=sum(row['source']['bytes'] for row in payloads),
            sourceTaskWriters=writers, noOpLevels=[5, 6, 7, 8], initialLevelExportOwnsPayloads=False,
            coverage='Existing level exports own the initial compressed tile pools, maps, dictionaries and palettes; their structured source ranges do not overlap these raw bank6 payloads. The complete cartridge snapshot remains internal to Core.',
            nextProof='Validate 18 explicit consumer selections and ordered DMA queue bytes against original instructions; render isolated overlays using existing initial tile/maps/palettes. Supply level, frame-counter byte and source-bounded C9DC explicitly. Do not infer trigger satisfaction, task timing, live palette or all mutable C9DC producers.'),
        remaining=['Fixed D4B9 dispatch at25F1 has no local selector guard; seven retained words are not a producer census.',
                   'Menu tasks5486/5C6C/58BF/64CB and other descendants retain input/controller/task boundaries.',
                   '155F reads its bank/entry from mutable D6EF..D6F1; its full producer census remains open.',
                   'Task scheduler continuations and indirect1358/14CE need caller-specific ownership, not blanket absence claims.',
                   'Ordinary bitmap6 and high-color selector2 remain naturally unbound by this audit.'],
        originalsUnchanged=True, newOriginalInstructions=0, newNativeCalls=0,
        inputs=[dict(path=str(path), bytes=value[0], mtimeNs=value[1], sha256=value[2]) for path, value in protected.items()])
    for path, before in protected.items():
        assert (path.stat().st_size, path.stat().st_mtime_ns, sha(path.read_bytes())) == before
    output.mkdir(parents=True)
    (output / '.keep').write_text('Retain bounded THPS3 presentation callsite and animated tile ownership audit.\n')
    raw = (json.dumps(report, indent=2) + '\n').encode()
    (output / 'audit.json').write_bytes(raw)
    (output / 'selected-bodies.txt').write_text('\n\n'.join(
        f'{row["bank"]:02X}:{row["entry"]:04X}\n' + '\n'.join(
            gb.decode(rom, src['romOffset']).text() for src in row['instructionSources']) for row in bodies))
    print(json.dumps(dict(passed=True, bytes=len(raw), sha256=sha(raw), fixedCalls=len(rows), taskEntries=len(task_rows),
                         selectedBodies=len(bodies), decodedInstructions=sum(row['decodedInstructions'] for row in bodies),
                         animationContexts=len(payloads), animationSourceBytes=report['animation']['referencedBytes'],
                         newOriginalInstructions=0, newNativeCalls=0)))


if __name__ == '__main__':
    main()

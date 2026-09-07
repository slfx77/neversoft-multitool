#!/usr/bin/env python3
"""Source-owned cases and independent verifier for controlled THPS3 collision calls.

Only inputs and flag canaries are changed. Every map cell and dictionary word is
authored in the verified ROM; direct mask invocation is explicitly distinguished
from the native vertical consumer selecting that class.
"""
import argparse
import csv
import json
from pathlib import Path
import subprocess
import sys

from thps3_collision import Collision, guard
from thps3_levels import SHA, compressed, digest, gb, u16

FLAGS = {'D7CC': 0x41, 'D7CD': 0x52, 'D7CE': 0x63, 'D7D1': 0x74}
GROUPS = [(0x10, 0x18, 72, 0), (0x19, 0x21, 72, 1),
          (0x22, 0x27, 48, 0), (0x28, 0x2d, 48, 1),
          (0x2e, 0x31, 32, 0), (0x32, 0x35, 32, 1)]


def cases(rom):
    guard(digest(rom) == SHA, 'Unverified cartridge')
    cells = {}
    for level in (1, 0, 2, 3, 4, 5, 6, 7, 8):
        desc = 0x3610 + level * 40
        height, width = u16(rom, desc + 2), u16(rom, desc + 4)
        grid = b''.join(compressed(rom, desc + field)[1] for field in (27, 30))
        bank, base = rom[desc + 36], u16(rom, desc + 37)
        for index in range(width * height):
            for quadrant in range(4):
                x = (index % width) * 16 + (quadrant % 2) * 8 + 3
                y = (index // width) * 16 + (quadrant // 2) * 8
                # Stay comfortably inside the loader's observed reduced-height
                # domain. Verification also requires actual live clamping not
                # to change this selected point.
                if not 32 <= x < width * 16 - 32 or not 32 <= y < height * 16 - 128:
                    continue
                address = base + grid[index] * 8 + quadrant * 2
                offset = gb.rom_offset(bank, address)
                shape, plane = rom[offset:offset + 2]
                cells.setdefault((shape, plane), dict(level=level, x=x, y=y,
                    cellIndex=index, metatileIndex=grid[index], quadrant=quadrant,
                    shape=shape, plane=plane, sourceBank=bank, sourceAddress=address,
                    sourceOffset=offset, sourceWordHex=rom[offset:offset + 2].hex(),
                    descriptorOffset=desc, mapDescriptorOffset=desc + (27 if index < 4096 else 30),
                    mapDecodedOffset=index & 4095))
    def pick(shape=None, plane=None):
        found = [value for (s, p), value in cells.items()
                 if (shape is None and s in (1, 2, 3) or s == shape)
                 and (plane is None or p == plane)]
        guard(found, f'No authored in-bounds case for shape={shape}, plane={plane}')
        return found[0].copy()
    result = []
    def add(name, kind, cell, active=None):
        result.append(dict(id=name, kind=kind, cell=cell,
            activePlane=(0xa0 | cell['plane']) if active is None else active,
            flagCanaries=FLAGS.copy(),
            entryAddress=0x66c3 if kind == 'mask' else 0x6695,
            purpose='direct mask callee input; class0 is not selected here by the ordinary vertical path'
                if kind == 'mask' else 'source-owned raw query and original native class/anchor consumer'))
    for plane in range(4):
        cell = pick(plane=plane)
        add(f'plane-{plane}-match', 'classify', cell)
        add(f'plane-{plane}-mismatch', 'classify', cell, 0xa0 | ((plane + 1) & 3))
    for shape in (8, *range(0x36, 0x3e)):
        add(f'marker-{shape:02x}', 'classify', pick(shape))
    add('mask-00-empty', 'mask', pick(0))
    for start, end, span, orientation in GROUPS:
        for shape in (start, end):
            add(f'anchor-{span}-{orientation}-{shape:02x}', 'span', pick(shape))
    return result


def classifier_expected(case):
    shape, plane = case['cell']['shape'], case['cell']['plane']
    state = case['flagCanaries'].copy()
    value = Collision.classify(shape, plane, case['activePlane'], state)
    if plane != case['activePlane'] & 3:
        address, flags = 0x66bb, 0x80
    elif shape >= 0x3c:
        address, flags = 0x66c2, 0x80
    elif shape >= 0x36:
        address, flags = 0x66b9, 0xc0 if shape == 0x36 else 0x40
    elif shape == 8:
        address, flags = 0x66b3, 0xc0
    else:
        address, flags = 0x66ab, 0x40 | (0x20 if shape & 15 < 8 else 0) | (0x10 if shape < 8 else 0)
    return dict(A=value, F=flags, address=address, state=state)


def anchor_expected(shape, x, y):
    start, end, span, orientation = next(group for group in GROUPS if group[0] <= shape <= group[1])
    delta = (shape - start) * 8
    local_x = (((x & 65528) - delta) if orientation == 0 else ((x & 65528) | 7) + delta) & 65535
    local_y = ((y & 65528) - (span - 8 - delta)) & 65535
    world_x, world_y = (local_x + 64) & 65535, (local_y + 64) & 65535
    state = bytes((shape, span, orientation, world_x & 255, world_x >> 8, world_y & 255, world_y >> 8))
    flags = (0x80 if local_y >> 8 == 0 else 0) | (0x20 if (local_y & 4095) + 64 > 4095 else 0) | (0x10 if local_y + 64 > 65535 else 0)
    return dict(A=local_y >> 8, BC=world_x, DE=world_y, HL=0xd7bf, F=flags,
                anchorHex=state.hex(), span=span, orientation=orientation, segment=shape-start)


def verify(rom, folder, selected):
    run = json.loads((folder / 'run.json').read_text())
    guard(run['status'] == 'exited' and run['exitCode'] == 0 and run['probeCompleted']
          and run['originalsUnchanged'] and run['originalHashes'][run['originalRom']] == SHA,
          f'Unsuccessful isolated native run: {folder}')
    guard(digest(Path(run['copiedRom']).read_bytes()) == SHA, 'Private executed ROM no longer matches the verified source')
    guard(digest((folder / 'probe.lua').read_bytes()) == run['probeSource']['sha256'], 'Private probe differs from its launch provenance')
    guard(run['intervention']['kind'] == 'sourceOwnedCollisionInputs'
          and run['intervention']['case'] == selected, 'Case provenance differs from fresh ROM-derived selection')
    with (folder / 'collision.tsv').open() as stream:
        rows = list(csv.DictReader(stream, delimiter='\t'))
    phases = {row['phase']: row for row in rows}
    guard(len(phases) == len(rows) and {'before', 'injected', 'return'} <= phases.keys(), 'Missing or repeated probe phase')
    def regs(row):
        r = {key: int(row[key], 16) for key in ('A', 'B', 'C', 'D', 'E', 'F', 'H', 'L', 'PC', 'SP')}
        r.update(BC=r['B']*256+r['C'], DE=r['D']*256+r['E'], HL=r['H']*256+r['L'])
        return r
    before, injected, returned = (regs(phases[k]) for k in ('before', 'injected', 'return'))
    wram = (folder / 'injected_wram.bin').read_bytes()
    before_wram = (folder / 'before_wram.bin').read_bytes()
    after_wram = (folder / 'return_wram.bin').read_bytes()
    guard(len(before_wram) == len(wram) == len(after_wram) == 32768, 'Truncated captured WRAM')
    cell = selected['cell']
    guard(wram[0x9b3] == cell['level'], 'Different level loaded')
    guard(wram[0x9a7:0x9ad] == rom[cell['descriptorOffset']:cell['descriptorOffset']+6],
          'Live dimensions differ from the authored descriptor')
    model = Collision(rom)
    raw = model.query(wram, injected['BC'], injected['DE'])
    for key in ('cellIndex', 'metatileIndex', 'quadrant', 'sourceBank', 'sourceAddress', 'sourceOffset', 'shape', 'plane'):
        guard(raw[key] == cell[key], f'Live/source cell mismatch: {key}')
    guard(raw['matchesInitialMap'] and raw['clampedX'] == cell['x'] and raw['clampedY'] == cell['y'],
          'Selected point was clamped or the live map cell was mutated')
    guard(injected['BC'] == cell['x'] and injected['DE'] == cell['y']
          and injected['SP'] == before['SP'] and injected['PC'] == before['PC'] == selected['entryAddress'],
          'Injected coordinates or retained call context differ')
    guard(all(int(row['bank'], 16) == 2 for row in rows), 'Wrong native ROM bank')
    guard(wram[0x17d0] == selected['activePlane'], 'Active plane differs')
    for name, value in selected['flagCanaries'].items():
        guard(wram[int(name, 16)-0xc000] == value, 'Canary did not persist')
    expected_memory = {int(name, 16): value for name, value in selected['flagCanaries'].items()}
    expected_memory[0xd7d0] = selected['activePlane']
    expected_registers = dict(B=cell['x'] >> 8, C=cell['x'] & 255, D=cell['y'] >> 8, E=cell['y'] & 255)
    if selected['kind'] == 'mask':
        expected_registers['A'] = cell['shape']
    with (folder / 'interventions.tsv').open() as stream:
        changes = list(csv.DictReader(stream, delimiter='\t'))
    guard(len(changes) == 1 + len(expected_memory) + len(expected_registers), 'Unexpected intervention count')
    guard(changes[0]['kind'] == 'register' and changes[0]['target'] == 'A'
          and int(changes[0]['after']) == cell['level'], 'Missing explicit level selector intervention')
    observed_targets = set()
    for change in changes[1:]:
        kind, target = change['kind'], change['target']
        guard((kind, target) not in observed_targets, 'Repeated intervention target')
        observed_targets.add((kind, target))
        if kind == 'register':
            guard(target in expected_registers and int(change['before']) == before[target]
                  and int(change['after']) == expected_registers[target] == injected[target], 'Register change differs from case')
        else:
            address = int(target)
            guard(kind == 'memory' and address in expected_memory
                  and int(change['before']) == before_wram[address-0xc000]
                  and int(change['after']) == expected_memory[address] == wram[address-0xc000], 'State change differs from case')
    guard(all(a == b or offset+0xc000 in expected_memory for offset, (a,b) in enumerate(zip(before_wram,wram))),
          'Input intervention changed memory outside the five declared flag bytes')
    guard(all(injected[key] == value for key, value in before.items() if key not in expected_registers and key not in ('BC','DE','HL')),
          'Input intervention changed an undeclared register')
    if selected['kind'] == 'mask':
        guard(injected['A'] == cell['shape'], 'Mask input class differs')
        expected = model.column(cell['shape'], cell['x'], cell['y'])
        guard(returned['PC'] == 0x6684 and returned['SP'] == injected['SP'] + 2, 'Mask return call context differs')
        fields = ('A', 'B', 'C', 'DE', 'HL', 'F')
        guard(all(after_wram[address-0xc000] == value for address, value in expected_memory.items()),
              'Mask callee changed a per-search flag')
    else:
        guard('raw' in phases and regs(phases['raw'])['HL'] == raw['word'], 'Native raw dictionary return differs')
        classified = classifier_expected(selected)
        classified_row = phases['class'] if selected['kind'] == 'span' else phases['return']
        actual_class = regs(classified_row)
        for key in ('A', 'F'):
            guard(actual_class[key] == classified[key], f'Native classifier {key} differs')
        guard(actual_class['PC'] == classified['address'] and actual_class['SP'] == injected['SP']
              and actual_class['BC'] == cell['x'] and actual_class['DE'] == cell['y']
              and actual_class['HL'] == raw['word'], 'Classifier preserved context differs')
        class_wram = (folder / ('class_wram.bin' if selected['kind'] == 'span' else 'return_wram.bin')).read_bytes()
        for name, value in classified['state'].items():
            guard(class_wram[int(name, 16)-0xc000] == value, f'Native sticky state differs: {name}')
        expected = dict(A=classified['A'], F=classified['F'], BC=cell['x'], DE=cell['y'], HL=raw['word'])
        fields = ('A', 'F', 'BC', 'DE', 'HL')
        if selected['kind'] == 'span':
            anchor_entry = regs(phases['anchor-entry'])
            guard(anchor_entry['PC'] == 0x584a and anchor_entry['A'] == cell['shape']
                  and anchor_entry['BC'] == cell['x'] and anchor_entry['DE'] == cell['y'],
                  'Original vertical caller did not supply selected class/coordinates to anchor consumer')
            expected = anchor_expected(cell['shape'], cell['x'], cell['y'])
            guard(returned['PC'] == 0x58d7 and returned['SP'] == anchor_entry['SP']
                  and after_wram[0x17b9:0x17c0].hex() == expected['anchorHex'], 'Native anchor bytes or return context differ')
            anchor_wram = (folder / 'anchor-entry_wram.bin').read_bytes()
            latched = dict(expected_memory)
            latched[0xd7ce] = latched[0xd7cd]
            guard(all(anchor_wram[address-0xc000] == after_wram[address-0xc000] == value
                      for address, value in latched.items()), 'Initial marker latch copy or preserved anchor flags differ')
    for key in fields:
        guard(returned[key] == expected[key], f'{selected["id"]}: native {key} expected={expected[key]:X} actual={returned[key]:X}')
    log = (folder / 'probe.txt').read_text()
    guard(log.count('level-selector-override ') == 1 and log.count('collision-input-applied ') == 1,
          'Expected exactly one level selector and one input application')
    guard((folder / 'interventions.tsv').exists(), 'Missing explicit before/after intervention record')
    artifact_names = ['collision.tsv', 'interventions.tsv', 'probe.lua', 'probe-config.lua']
    artifact_names += [phase + suffix for phase in phases for suffix in ('_wram.bin', '_io.bin')]
    return dict(id=selected['id'], kind=selected['kind'], capture=str(folder), frame=int(phases['return']['frame']),
                sourceCell=cell, rawQuery=raw, activePlane=selected['activePlane'], expected=expected,
                actualReturn=returned, phases=list(phases), interventions=changes,
                captureArtifactSha256={name: digest((folder / name).read_bytes()) for name in artifact_names},
                validationPassed=True)


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument('rom', type=Path)
    ap.add_argument('--capture-root', type=Path)
    ap.add_argument('--case', action='append', help='Select one or more known case IDs')
    ap.add_argument('--run', action='store_true', help='Run missing cases serially in hidden, isolated bounded native processes')
    ap.add_argument('--output', type=Path, default=Path('TestOutput/gbc-thps3/collision/controlled-cases.json'))
    args = ap.parse_args()
    rom, member = gb.load(args.rom)
    selected = cases(rom)
    if args.case:
        guard(set(args.case) <= {case['id'] for case in selected}, 'Unknown source-owned case ID')
        selected = [case for case in selected if case['id'] in args.case]
    report = dict(schemaVersion=1, sourceSha256=SHA, sourceMember=member, cases=selected,
                  policy='Controlled native consumer tests using authored cells; no authored grid or ROM edits, gameplay reachability and full collision simulation not claimed')
    output = args.output.resolve()
    root = Path(__file__).resolve().parents[3] / 'TestOutput'
    guard(output.is_relative_to(root.resolve()) and output != args.rom.resolve(), 'Output must stay under repository TestOutput')
    output.parent.mkdir(parents=True, exist_ok=True)
    if args.run:
        guard(args.capture_root and args.rom.suffix.lower() in ('.gbc', '.gb'), 'Native launch needs a capture root and imported raw cartridge')
    if args.capture_root:
        report['native'] = []
        for case in selected:
            folder = args.capture_root / case['id']
            if args.run and not folder.exists():
                subprocess.run([sys.executable, str(Path(__file__).with_name('run_bizhawk_probe.py')),
                    str(args.rom), '--output', str(folder), '--frames', '3400', '--capture-every', '3400',
                    '--thps3-collision-case', case['id'], '--timeout', '120'], check=True, timeout=150)
            report['native'].append(verify(rom, folder, case))
            output.write_text(json.dumps(report, indent=2) + '\n')
            print('verified ' + case['id'], flush=True)
        report['validationPassed'] = True
        report['nativeCoverage'] = dict(isolatedRuns=len(selected), rawQueries=sum(c['kind'] != 'mask' for c in selected),
            classifierReturns=sum(c['kind'] != 'mask' for c in selected),
            columnReturns=sum(c['kind'] == 'mask' for c in selected),
            anchorReturns=sum(c['kind'] == 'span' for c in selected),
            initialMarkerLatchCopiesFromCanary=sum(c['kind'] == 'span' for c in selected),
            mismatchCases=sum(c['cell']['plane'] != c['activePlane'] & 3 for c in selected),
            rawPlanes=sorted({c['cell']['plane'] for c in selected}),
            rawClasses=sorted({c['cell']['shape'] for c in selected}),
            anchorFinalFlags=sorted({c['actualReturn']['F'] for c in report['native'] if c['kind'] == 'span'}))
    output.write_text(json.dumps(report, indent=2) + '\n')
    print(json.dumps(dict(cases=len(selected), native=len(report.get('native', [])), output=str(output))))


if __name__ == '__main__':
    main()

"""Bounded THPS2 counted intervals/segments and indexed-path source proof.

Original SM83 calls are compared with independent predicates. This neither
executes a full controller nor infers collision response or image alignment.
Retained natural snapshots are observations, not native helper boundaries.
"""
from __future__ import annotations

import argparse
import csv
import json
from pathlib import Path

from thps2_art_service import ArtCpu, ROOT, ROM, ROM_SHA256
from thps2_levels import gbc_disasm, sha, source_offset, word

OUTPUT = ROOT / 'TestOutput/gbc-thps2-collision/segments-01'
CONTROL = [*range(0xC008, 0xC00D), 0xC021, 0xC277, 0xC5F5, *range(0xFFFA, 0xFFFE)]
FAMILIES = [
    ('interval4728', 11, 0x4728, 1, 4, [0x2EDD]),
    ('interval471c', 11, 0x471C, 1, 4, [0x2EF9]),
    ('interval4710', 11, 0x4710, 1, 4, [0x2F15]),
    ('interval46c8', 11, 0x46C8, 1, 4, [0x2F31]),
    ('classifiedIntervals', 5, 0x7093, 12, 4, [0x2F5E]),
    ('directionalSegments', 11, 0x4734, 2, 6, [0x2FE0]),
    ('slopeSegments', 11, 0x46D4, 5, 6, [0x30A6, 0x31A2]),
    ('anchorZero', 11, 0x474C, 1, 4, [0x323C]),
    ('anchorNonzero', 11, 0x4758, 1, 4, [0x323C]),
]


def region(rom, bank, address, count):
    offset = address if bank == 0 else source_offset(bank, address, count)
    raw = rom[offset:offset + count]
    assert len(raw) == count
    return dict(bank=bank, address=address, romOffset=offset, bytes=count, sha256=sha(raw), sourceHex=raw.hex())


def catalog(rom):
    assert sha(rom) == ROM_SHA256
    families = []
    for name, bank, root, groups, stride, consumers in FAMILIES:
        lists = []
        for selector in range(4):
            assert rom[0x18BBB + selector * 4:0x18BBD + selector * 4] == bytes([1, selector])
            for group in range(groups):
                pointer = region(rom, bank, root + (selector * groups + group) * 3, 3)
                far = bytes.fromhex(pointer['sourceHex'])
                data_bank, address = far[0], word(far, 1)
                count = rom[source_offset(data_bank, address, 1)]
                data = region(rom, data_bank, address, 1 + count * stride)
                raw = bytes.fromhex(data['sourceHex'])
                records = [dict(index=index,
                                source=region(rom, data_bank, address + 1 + index * stride, stride),
                                words=[word(raw, 1 + index * stride + at) for at in range(0, stride, 2)])
                           for index in range(count)]
                lists.append(dict(globalLevel=selector * 2, selector=selector, slot=group, pointer=pointer,
                                  data=data, count=count, recordBytes=stride, records=records))
        families.append(dict(name=name, root=region(rom, bank, root, 4 * groups * 3),
                             slotsPerLevel=groups, consumers=consumers, lists=lists))
    # Explicit caller anchors: first X, last X, and matching last index 0x21E.
    # The next FF bytes are not used to establish this supported prefix.
    assert rom[source_offset(5, 0x723A, 3):source_offset(5, 0x723A, 3) + 3] == bytes.fromhex('21cf63')
    assert rom[source_offset(5, 0x724B, 3):source_offset(5, 0x724B, 3) + 3] == bytes.fromhex('21656e')
    assert rom[source_offset(5, 0x725A, 3):source_offset(5, 0x725A, 3) + 3] == bytes.fromhex('211e02')
    assert 0x63CE + 0x21E * 5 + 1 == 0x6E65
    path = dict(globalLevel=4, selector=2, recordBytes=5, recordCount=543,
                source=region(rom, 11, 0x63CE, 543 * 5), consumer=region(rom, 0, 0x3077, 47),
                gate=region(rom, 5, 0x5BF2, 0x5C32 - 0x5BF2),
                anchors=region(rom, 5, 0x7230, 0x7269 - 0x7230),
                caller=region(rom, 5, 0x7269, 0x7396 - 0x7269),
                exitGate=region(rom, 5, 0x7396, 0x73CB - 0x7396),
                records=[])
    raw = bytes.fromhex(path['source']['sourceHex'])
    for index in range(543):
        offset = index * 5
        path['records'].append(dict(index=index, source=region(rom, 11, 0x63CE + offset, 5),
                                    selectorByte=raw[offset], word0=word(raw, offset + 1), word1=word(raw, offset + 3)))
    return families, path


def selected(families, name, selector, slot=0):
    family = next(item for item in families if item['name'] == name)
    return family['lists'][selector * family['slotsPerLevel'] + slot]


def interval(table, x):
    return next((row['index'] for row in table['records'] if row['words'][0] <= x <= row['words'][1]), None)


def classified(families, selector, x):
    for slot in range(12):
        index = interval(selected(families, 'classifiedIntervals', selector, slot), x)
        if index is not None:
            return slot, index
    return None


def directional(table, x, y, direction):
    for row in table['records']:
        low, high, edge = row['words']
        near = edge < x and edge >= ((x - 8) & 65535) if direction else edge >= x and edge < ((x + 8) & 65535)
        if low < y <= high and near:
            return row['index']
    return None


def slope(families, selector, x, y=None):
    for slot in range(5):
        for row in selected(families, 'slopeSegments', selector, slot)['records']:
            low, high, base = row['words']
            first = (x + 8) & 65535 if slot == 4 else x
            last = (x - 16) & 65535 if slot == 4 else x
            if not (low < first and high >= last):
                continue
            if y is None:
                return slot, row['index'], None
            delta = (first - low) & 65535
            if slot == 4:
                delta = 0
            elif slot >= 2:
                delta = ((delta if delta < 32768 else delta - 65536) >> 1) & 65535
            value = (base + delta * (1 if slot & 1 else -1)) & 65535
            difference = (value - y) & 65535
            if difference <= 3 or difference >= 65532:
                return slot, row['index'], value
    return None


def anchor(table, x, direction):
    for row in table['records']:
        difference = (x - row['words'][0]) & 65535
        if (difference >= 65533) if direction else (difference <= 3):
            return row['index'], difference
    return None


class Original(ArtCpu):
    def __init__(self, rom):
        self.trace, self.reads = [], []
        super().__init__(rom)

    def write_mem(self, address, value):
        if address in (*CONTROL, 0x2000, 0x3000):
            self.trace.append([getattr(self, 'current_pc', 0), address, value & 255])
        super().write_mem(address, value)

    def step(self):
        if self.mem[self.pc] in (0x2A, 0x7E, 0x46, 0x4E, 0x56, 0x5E, 0x66, 0x6E) and 0x4000 <= self.pair(2) < 0x8000:
            self.reads.append([self.pc, self.bank, self.pair(2), self.mem[self.pair(2)]])
        super().step()


def call(cpu, entry, selector, x, y=0, direction=0, ordinal=0, index=0):
    actual, shadow = (ordinal * 31 + 71) & 127, (ordinal * 13 + 5) & 127
    cpu.write_mem(0x2000, actual)
    cpu.mem[0xC021], cpu.mem[0xC5F5], cpu.mem[0xC277] = shadow, selector, direction
    cpu.mem[0xC008:0xC00D] = x.to_bytes(2, 'little') + y.to_bytes(2, 'little') + b'\xa5'
    cpu.mem[0xFFFA:0xFFFE] = b'\x7d\x7e\x7f\x80'
    cpu.r = [0x13, 0x57, 0x24, 0x68, 0x35, 0x79, 0, 0x91]
    cpu.f = 0xB0
    cpu.set_pair(2, index)
    cpu.pc, cpu.sp, cpu.executed = entry, 0xFFD8, 0
    cpu.mem[0xFFD8:0xFFDA] = b'\xfe\x03'
    cpu.trace.clear()
    cpu.reads.clear()
    before_fixed = bytes(cpu.mem[0xC000:0xD000])
    before_control = bytes(cpu.mem[address] for address in CONTROL)
    while cpu.pc != 0x03FE:
        assert cpu.executed < 8192, (entry, selector, x, y)
        cpu.step()
    assert cpu.sp == 0xFFDA
    assert cpu.bank == cpu.mem[0xC021] == cpu.mem[0xFFFA] == shadow
    expected_fixed = bytearray(before_fixed)
    if entry == 0x3077:
        expected_fixed[8:13] = cpu.mem[0xC008:0xC00D]
    assert cpu.mem[0xC000:0xD000] == expected_fixed
    assert all(address in CONTROL or address in (0x2000, 0x3000) for _, address, _ in cpu.trace)
    return dict(entry=entry, selector=selector, globalLevel=selector * 2, x=x, y=y, direction=direction, inputHL=index,
                beforeRomBank=actual, beforeControlHex=before_control.hex(),
                afterControlHex=bytes(cpu.mem[address] for address in CONTROL).hex(), afterRomBank=cpu.bank,
                registers=dict(A=cpu.r[7], F=cpu.f, BC=cpu.pair(0), DE=cpu.pair(1), HL=cpu.pair(2), SP=cpu.sp),
                originalInstructions=cpu.executed, orderedWrites=list(cpu.trace), originalDataReads=list(cpu.reads))


def points(table):
    values = {0, 1, 255, 256, 32767, 32768, 65535}
    for record in table['records']:
        for value in record['words'][:2]:
            values.update((value + delta) & 65535 for delta in (-1, 0, 1))
    return values


def retained_observations():
    observations, traces = [], []
    entries = {0x2EDD, 0x2EF9, 0x2F15, 0x2F31, 0x2F5E, 0x2FE0, 0x3077, 0x30A6, 0x31A2, 0x323C}
    for directory in sorted((ROOT / 'TestOutput/gbc-bizhawk').glob('thps2-*')):
        trace = directory / 'trace.tsv'
        if trace.exists():
            rows = list(csv.DictReader(trace.read_text().splitlines(), delimiter='\t'))
            hits = [row for row in rows if int(row.get('PC', '0'), 16) in entries]
            traces.append(dict(path=trace.relative_to(ROOT).as_posix(), sha256=sha(trace.read_bytes()), rows=len(rows), matchingEntryRows=len(hits)))
    for directory in sorted((ROOT / 'TestOutput/gbc-bizhawk').glob('thps2-level-natural-*')):
        manifest = json.loads((directory / 'run.json').read_bytes())
        assert manifest.get('intervention') is None
        for snapshot in sorted(directory.glob('frame_*_wram.bin')):
            frame = int(snapshot.name.split('_')[1])
            if frame < 3300:
                continue
            data = snapshot.read_bytes()
            assert len(data) == 32768
            observations.append(dict(path=snapshot.relative_to(ROOT).as_posix(), sha256=sha(data), frame=frame,
                                     group=data[0x5F2], selector=data[0x5F5], direction=data[0x277],
                                     scratchX=word(data, 8), scratchY=word(data, 10),
                                     controllerWorldX=word(data, 0x2B3), controllerWorldY=word(data, 0x2B5),
                                     indexedPathPosition=word(data, 0x2C6)))
    return observations, traces


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, default=OUTPUT)
    args = parser.parse_args()
    assert not args.output.exists(), 'Retain every completed or partial proof output'
    rom = ROM.read_bytes()
    families, path = catalog(rom)
    cpu, cases = Original(rom), []
    coverage = set()
    owners = [family['root'] for family in families] + [table['data'] for family in families for table in family['lists']] + [path['source']]

    def invoke(entry, selector, x, y=0, direction=0, index=0):
        result = call(cpu, entry, selector, x, y, direction, len(cases), index)
        for _, bank, address, value in result['originalDataReads']:
            assert any(source['bank'] == bank and source['address'] <= address < source['address'] + source['bytes'] for source in owners), (entry, bank, address)
            assert rom[source_offset(bank, address, 1)] == value
            coverage.add((bank, address))
        cases.append(result)
        return result

    for family in families[:4]:
        for table in family['lists']:
            for x in sorted(points(table)):
                expected = interval(table, x)
                result = invoke(family['consumers'][0], table['selector'], x)
                assert bool(result['registers']['F'] & 0x80) == (expected is None)
                result['expectedMatch'] = expected
    for selector in range(4):
        values = set().union(*(points(selected(families, 'classifiedIntervals', selector, slot)) for slot in range(12)))
        for x in sorted(values):
            expected = classified(families, selector, x)
            result = invoke(0x2F5E, selector, x)
            assert bool(result['registers']['F'] & 0x80) == (expected is not None)
            after = bytes.fromhex(result['afterControlHex'])
            assert after[9] == (expected[0] + 1 if expected else 0)
            if expected:
                assert after[11] == expected[1]
            result['expectedMatch'] = expected
        for direction in range(2):
            table = selected(families, 'directionalSegments', selector, direction)
            inputs = {(0, 0), (65535, 65535)}
            for row in table['records']:
                low, high, edge = row['words']
                for y in ((low - 1) & 65535, low, (low + 1) & 65535, high, (high + 1) & 65535):
                    inputs.update(((edge + delta) & 65535, y) for delta in (-8, -7, -1, 0, 1, 7, 8))
            for x, y in sorted(inputs):
                expected = directional(table, x, y, direction)
                result = invoke(0x2FE0, selector, x, y, direction)
                assert bool(result['registers']['F'] & 0x80) == (expected is not None)
                result['expectedMatch'] = expected
            anchors = selected(families, 'anchorNonzero' if direction else 'anchorZero', selector)
            values = {0, 65535}
            for row in anchors['records']:
                values.update((row['words'][0] + delta) & 65535 for delta in range(-4, 5))
            for x in sorted(values):
                expected = anchor(anchors, x, direction)
                result = invoke(0x323C, selector, x, direction=direction)
                assert result['registers']['BC'] >> 8 == (expected[0] if expected else 255)
                if expected:
                    assert result['registers']['DE'] == expected[1]
                result['expectedMatch'] = expected
        values = set().union(*(points(selected(families, 'slopeSegments', selector, slot)) for slot in range(5)))
        inputs = {(x, 0) for x in values}
        for slot in range(5):
            for row in selected(families, 'slopeSegments', selector, slot)['records']:
                low, high, base = row['words']
                for x in {low, low + 1, (low + high) // 2, high, high + 1, low - 7, high + 16, high + 17}:
                    x &= 65535
                    delta = x - low
                    value = base if slot == 4 else (base + (delta >> (1 if slot >= 2 else 0)) * (1 if slot & 1 else -1)) & 65535
                    inputs.update((x, (value + margin) & 65535) for margin in (-5, -4, -3, 0, 3, 4, 5))
        for x in sorted(values | {x for x, _ in inputs}):
            expected = slope(families, selector, x)
            result = invoke(0x31A2, selector, x)
            assert bool(result['registers']['F'] & 0x80) == (expected is not None)
            result['expectedMatch'] = expected
        for x, y in sorted(inputs):
            expected = slope(families, selector, x, y)
            result = invoke(0x30A6, selector, x, y)
            assert bool(result['registers']['F'] & 0x80) == (expected is not None), (selector, x, y, expected, result)
            if expected:
                assert result['registers']['BC'] == expected[2]
            result['expectedMatch'] = expected
    for index, row in enumerate(path['records']):
        result = invoke(0x3077, 2, 0xA55A, 0x5AA5, index=index)
        state = bytes.fromhex(result['afterControlHex'])
        assert state[:5] == row['word0'].to_bytes(2, 'little') + row['word1'].to_bytes(2, 'little') + bytes([row['selectorByte']])
        assert result['registers']['HL'] == row['source']['address'] + 5

    unique = {(table['data']['bank'], table['data']['address'], table['data']['bytes']): table['data']
              for family in families for table in family['lists']}
    alias_groups = []
    for key, source in unique.items():
        aliases = [dict(family=family['name'], globalLevel=table['globalLevel'], slot=table['slot'])
                   for family in families for table in family['lists']
                   if (table['data']['bank'], table['data']['address'], table['data']['bytes']) == key]
        if len(aliases) > 1:
            alias_groups.append(dict(source=source, bindings=aliases))
    observations, traces = retained_observations()
    assert sum(item['matchingEntryRows'] for item in traces) == 0
    missing = [(source['bank'], address) for source in unique.values()
               for address in range(source['address'], source['address'] + source['bytes']) if (source['bank'], address) not in coverage]
    instructions = sum(case['originalInstructions'] for case in cases)
    report = dict(schemaVersion=1, romSha256=ROM_SHA256, policy=__doc__, controlAddresses=CONTROL,
                  families=families, indexedPath=path, aliasGroups=alias_groups,
                  bindings=sum(len(family['lists']) for family in families), uniqueLists=len(unique),
                  uniqueCountedBytes=sum(source['bytes'] for source in unique.values()),
                  countedRecordBindings=sum(table['count'] for family in families for table in family['lists']),
                  uniqueCountedBytesNotReadByCases=missing, originalCases=cases,
                  originalCallCount=len(cases), originalInstructions=instructions,
                  nativeHelperBoundaries=0, retainedNaturalObservations=observations, inspectedNativeTraces=traces,
                  sourceConsumers=region(rom, 0, 0x2EAC, 0x32A8 - 0x2EAC), mapper=region(rom, 0, 0x12C2, 11),
                  selectionTable=region(rom, 6, 0x4BBB, 14),
                  sourceGeneratorSha256=sha(Path(__file__).read_bytes()))
    args.output.mkdir(parents=True)
    (args.output / 'proof.json').write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
    source_lines = []
    for source in [report['sourceConsumers'], path['gate'], path['anchors'], path['exitGate']]:
        at = source['romOffset']
        while at < source['romOffset'] + source['bytes']:
            instruction = gbc_disasm.decode(rom, at)
            source_lines.append(instruction.text())
            at += instruction.size
    (args.output / 'source.txt').write_text('\n'.join(source_lines) + '\n', encoding='utf-8')
    assert sha(ROM.read_bytes()) == ROM_SHA256
    print(json.dumps(dict(status='PASS', bindings=report['bindings'], uniqueLists=len(unique),
                          uniqueCountedBytes=report['uniqueCountedBytes'], originalCalls=len(cases),
                          originalInstructions=instructions, unreadCountedBytes=len(missing),
                          indexedPathRecords=543, nativeHelperBoundaries=0, naturalObservations=len(observations))))


if __name__ == '__main__':
    main()

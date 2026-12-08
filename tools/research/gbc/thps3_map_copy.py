"""Bounded THPS3 34DA map-copy proof against unchanged original instructions.

No emulator, clock, task scheduler or native capture is run. The local CPU adds
only RST28/RST38 dispatch to the retained banked-WRAM instruction runner. The
independent model retains sequential overlap and all six bank selections/cell.
"""
from __future__ import annotations

import argparse
from collections import Counter
import csv
import json
from pathlib import Path
import struct

from thps3_levels import compressed, dictionary, pointer, render, source, u16
from thps3_sprite_timeline import MappedCpu, sha
from thps3_static_census import SHA, excerpt
from thps3_vertical_collision import ROM, ROOT, VerticalCpu

BINDINGS = ROOT / 'TestOutput/gbc-thps3-map-task-bindings-02/bindings.json'
BINDINGS_SHA = 'a7da4990a0cdad6db88755cd44cac157dc6af122b637fc956b53b121bee96926'
DESCRIPTORS = (0x4108, 0x436D, 0x4381, 0x4395, 0x43A9, 0x4534, 0x4548,
               0x455C, 0x4570, 0x4584, 0x46E0, 0x46F4, 0x4708, 0x471C,
               0x4730, 0x4744, 0x489A, 0x48A4, 0x48AE, 0x48B8)
COPY_READS = {0x34F1: 'visualLow', 0x34F6: 'visualHigh', 0x3518: 'collision'}
COPY_WRITES = {0x3505: 'visualLow', 0x350A: 'visualHigh', 0x3527: 'collision'}


def owner(rom, bank, address, size, role):
    meta, raw = source(rom, bank, address, size)
    return dict(role=role, **meta, hex=raw.hex())


def descriptor(raw):
    if len(raw) != 10:
        raise ValueError('Copy descriptor requires exactly ten bytes')
    width, height, sx, sy, dx, dy = struct.unpack('<BB4H', raw)
    return dict(widthByte=width, heightByte=height, columns=width or 256,
                rows=height or 256, sourceX=sx, sourceY=sy, destinationX=dx,
                destinationY=dy, rawHex=raw.hex())


def physical(width, x, y, visual):
    # Helpers multiply and add modulo 65536, select by bit12, then clear only
    # bit12. Higher index bits are not masked to a valid D000-page offset.
    index = ((y >> 4) * width + (x >> 4)) & 65535
    if index >= 8192:
        raise ValueError('Native index leaves the two source-owned map pages')
    bank = (2 + (index >> 12) * 2) if visual else (6 + (index >> 12))
    return index, bank, 0xD000 + (index & 4095)


def model(wram, raw, address, cell_limit=4096):
    if len(wram) != 32768:
        raise ValueError('Requires all eight WRAM pages')
    desc = descriptor(raw)
    if desc['columns'] * desc['rows'] > cell_limit:
        raise ValueError('Explicit copy-cell budget exceeded')
    width = u16(wram, 0x9AB)
    output = bytearray(wram)
    events, cells = [], []

    def bank(value, pc):
        events.append(['bank', pc, 0xFF70, value])

    def read(selected, at, pc):
        value = output[selected * 4096 + at - 0xD000]
        events.append(['read', pc, selected, at, value])
        return value

    def write(selected, at, value, pc):
        output[selected * 4096 + at - 0xD000] = value
        events.append(['write', pc, selected, at, value])

    for row in range(desc['rows']):
        for column in range(desc['columns']):
            xoff, yoff = column * 16 & 255, row * 16 & 255
            sx = (desc['sourceX'] + xoff) & 65535
            sy = (desc['sourceY'] + yoff) & 65535
            dx = (desc['destinationX'] + xoff) & 65535
            dy = (desc['destinationY'] + yoff) & 65535
            si, sb, sa = physical(width, sx, sy, True)
            di, db, da = physical(width, dx, dy, True)
            # Read the low/high word before writing either destination byte.
            # Re-read each later source from the already modified live state.
            bank(sb, 0x34EF); low = read(sb, sa, 0x34F1)
            bank(sb + 1, 0x34F4); high = read(sb + 1, sa, 0x34F6)
            bank(db, 0x3503); write(db, da, low, 0x3505)
            bank(db + 1, 0x3508); write(db + 1, da, high, 0x350A)
            _, sb, sa = physical(width, sx, sy, False)
            _, db, da = physical(width, dx, dy, False)
            bank(sb, 0x3516); collision = read(sb, sa, 0x3518)
            bank(db, 0x3525); write(db, da, collision, 0x3527)
            cells.append([row, column, si, di, low | high << 8, collision])
    bank(1, 0x353C)
    returned = dict(A=1, F=0xC0 | (0x10 if desc['rows'] % 16 == 0 else 0),
                    BC=desc['widthByte'], DE=((desc['rows'] * 16 & 255) << 8)
                    | (desc['columns'] * 16 & 255), HL=(address + 2) & 65535)
    return bytes(output), events, cells, returned


class CopyCpu(VerticalCpu):
    def __init__(self, rom, wram, initial_bank=1):
        super().__init__(rom, wram, limit=0)
        self.active_pc = None
        self.events = []
        self.executed_addresses = Counter()
        self.write_mem(0x2150, 3)
        self.mem[0xFF8B] = 3
        self.write_mem(0xFF70, initial_bank)
        self.writes.clear()

    def write_mem(self, address, value):
        pc = getattr(self, 'active_pc', None)
        if pc is not None and address == 0xFF70:
            self.events.append(['bank', pc, address, value])
        elif pc in COPY_WRITES:
            assert 0xD000 <= address < 0xE000
            self.events.append(['write', pc, self.wram_bank, address, value])
        super().write_mem(address, value)

    def step(self):
        self.active_pc = self.pc
        self.executed_addresses[self.pc if self.pc < 0x4000 else self.pc + self.bank * 16384 - 0x4000] += 1
        if self.pc in COPY_READS:
            at = self.pair(2)
            assert 0xD000 <= at < 0xE000
            self.events.append(['read', self.pc, self.wram_bank, at, self.mem[at]])
        op = self.mem[self.pc]
        if op in (0xEF, 0xFF):
            # This is CPU dispatch, not a rewritten arithmetic helper. The
            # original instructions at 0028/0038 execute on subsequent steps.
            self.pc = (self.pc + 1) & 65535
            self.executed += 1
            self.push(self.pc)
            self.pc = op & 0x38
        else:
            MappedCpu.step(self)

    def snapshot(self):
        result = bytearray(self.wram)
        result[:4096] = self.mem[0xC000:0xD000]
        result[self.wram_bank * 4096:(self.wram_bank + 1) * 4096] = self.mem[0xD000:0xE000]
        return bytes(result)

    def until(self, stop, limit=2000000):
        start = self.executed
        while self.pc != stop:
            if self.executed - start >= limit:
                raise ValueError(f'Original instruction budget at {self.pc:04X}')
            self.step()


def original(rom, wram, address, initial_bank=1):
    cpu = CopyCpu(rom, wram, initial_bank)
    cpu.pc = 0x34DA; cpu.sp = 0xFFDC
    cpu.set_pair(0, 0x1937); cpu.set_pair(1, 0xAEC3); cpu.set_pair(2, address)
    cpu.r[7] = 0x6D; cpu.f = 0xB0
    cpu.mem[cpu.sp:cpu.sp + 2] = (0x412E).to_bytes(2, 'little')
    cpu.until(0x412E)
    assert cpu.sp == 0xFFDE and cpu.bank == cpu.mem[0xFF8B] == 3
    assert cpu.wram_bank == cpu.mem[0xFF70] == 1
    # The only non-map writes are original stack scratch and bank selectors.
    assert all(0xD000 <= at < 0xE000 or at == 0xFF70 or 0xFFAC <= at < 0xFFDC
               for at, _ in cpu.writes)
    return cpu


def initial_state(rom, level):
    result = bytearray(32768)
    field = 0x3610 + level * 40
    result[0x9AB:0x9AD] = rom[field + 4:field + 6]
    result[0x9B3] = level
    for bank in range(2, 8):
        result[bank * 4096:(bank + 1) * 4096] = compressed(rom, field + 9 + bank * 3)[1]
    return bytes(result)


def pattern_state(width, seed=1):
    result = bytearray(((i * 37 + (i >> 8) * 19 + seed * 53) ^ ((i >> 4) * 7)) & 255
                       for i in range(32768))
    result[0x9AB:0x9AD] = width.to_bytes(2, 'little')
    return bytes(result)


def catalog(rom):
    raw = BINDINGS.read_bytes()
    assert sha(raw) == BINDINGS_SHA
    bindings = json.loads(raw)
    assert bindings['romSha256'] == SHA and not bindings['rawSitesWithoutTaskBinding']
    owners = {row['source']['address']: row['levels'] for row in bindings['literalOwners']}
    assert tuple(sorted(owners)) == DESCRIPTORS
    entries = []
    for address in DESCRIPTORS:
        raw = rom[0x8000 + address:0x8000 + address + 10]
        calls = [dict(level=t['level'], taskKind=t['kind'], taskEntry=t['entry'],
                      selector=row['selector']) for t in bindings['tasks'] for row in t['copyCalls']
                 if row['literalDescriptor'] and row['literalDescriptor']['address'] == address]
        entry = dict(index=len(entries), **descriptor(raw), levels=owners[address],
                     source=owner(rom, 3, address, 10, 'copyDescriptor'), literalCallers=calls)
        if 0x436D <= address <= 0x4744:
            start = address - 10
            parent = owner(rom, 3, start, 20, 'triggerRecordWithCopyTail')
            gate = rom[0x8000 + start:0x8000 + address]
            conditional, helper = (0x4309, 0x42F2) if address < 0x4400 else (
                (0x44CA, 0x44B3) if address < 0x4600 else (0x467A, 0x4663))
            entry['triggerAlias'] = dict(source=parent, mask=gate[0], gate=gate[1:].hex(),
                                         descriptorOffsetWithinRecord=10, gateEntry=0x4916,
                                         conditionalCopyCall=conditional, helperEntry=helper)
        entries.append(entry)
    return entries


def retained_audit():
    traces, boundaries = [], []
    for path in sorted((ROOT / 'TestOutput/gbc-bizhawk').glob('thps3*/**/trace.tsv')):
        rows = list(csv.DictReader(path.open(newline=''), delimiter='\t'))
        hits = [row for row in rows if row.get('PC') and int(row['PC'], 16) in (0x34DA, 0x353E)]
        traces.append(dict(path=str(path.relative_to(ROOT)), bytes=path.stat().st_size,
                           sha256=sha(path.read_bytes()), rows=len(rows), copyBoundaryRows=len(hits)))
        boundaries.extend(dict(path=str(path.relative_to(ROOT)), row=row) for row in hits)
    assert not boundaries, 'New native copy boundaries require independent validation'
    return dict(traceFiles=len(traces), traceRows=sum(t['rows'] for t in traces),
                exactCopyBoundaryRows=0, traces=traces)


def gate_proof(rom, entries):
    cases = []
    for entry in entries:
        alias = entry.get('triggerAlias')
        if alias is None:
            continue
        raw = bytes.fromhex(alias['gate'])
        # 4916 reads active plane, y lower/upper, then x lower/upper. Choose
        # an interior source-owned point; this is an imposed input, not a
        # claim that gameplay naturally satisfies the task's condition.
        plane, ylow, yhigh, xlow, xhigh = struct.unpack('<B4H', raw)
        for kind, plane_in, x, y in (
                ('interior', plane, (xlow + xhigh) // 2, (ylow + yhigh) // 2),
                ('differentPlane', plane ^ 1, xlow, ylow),
                ('lowInclusive', plane, xlow, ylow),
                ('highInclusive', plane, xhigh, yhigh),
                ('belowY', plane, xlow, (ylow - 1) & 65535),
                ('aboveY', plane, xlow, (yhigh + 1) & 65535),
                ('belowX', plane, (xlow - 1) & 65535, ylow),
                ('aboveX', plane, (xhigh + 1) & 65535, ylow)):
            state = bytearray(32768)
            state[0x178E:0x1790] = (0xD500).to_bytes(2, 'little')
            state[0x1796] = 0  # Unrelated byte retained below by whole-WRAM check.
            state[0x17A6] = plane_in
            state[0x1502:0x1504] = x.to_bytes(2, 'little')
            state[0x1505:0x1507] = y.to_bytes(2, 'little')
            cpu = CopyCpu(rom, state)
            cpu.set_pair(2, alias['source']['cpuAddress'] + 1)
            cpu.pc = 0x4916; cpu.sp = 0xFFDC
            cpu.mem[cpu.sp:cpu.sp + 2] = (0x412E).to_bytes(2, 'little')
            cpu.until(0x412E, 512)
            success = plane_in == plane and ylow <= y <= yhigh and xlow <= x <= xhigh
            assert bool(cpu.f & 16) == success, (hex(entry['source']['cpuAddress']), kind)
            assert cpu.sp == 0xFFDE and cpu.snapshot() == state
            if success:
                assert cpu.pair(2) == entry['source']['cpuAddress']
            cases.append(dict(descriptorIndex=entry['index'], kind=kind, plane=plane_in,
                              x=x, y=y, hit=success, returned=cpu.registers(),
                              sourceInstructions=cpu.executed))
    return cases


def raster_proof(rom, level, after, cells):
    """Existing independent research renderer, limited to source-owned assets."""
    field = 0x3610 + level * 40
    width, height = u16(rom, field + 4), u16(rom, field + 2)
    count = width * height

    def maps(wram):
        low = wram[0x2000:0x3000] + wram[0x4000:0x5000]
        high = wram[0x3000:0x4000] + wram[0x5000:0x6000]
        return [a | b << 8 for a, b in zip(low[:count], high[:count])], wram[0x6000:0x8000][:count]

    initial_visual, initial_collision = maps(initial_state(rom, level))
    visual, collision = maps(after)
    assert all(0 <= cell[2] < count and 0 <= cell[3] < count for cell in cells)
    assert set(visual) <= set(initial_visual) and set(collision) <= set(initial_collision)
    visual_meta, visual_dictionary = dictionary(rom, field + 33, [v & 0x7FF for v in initial_visual])
    collision_meta, collision_dictionary = dictionary(rom, field + 36, initial_collision)
    tiles = [compressed(rom, field + slot)[1] for slot in (9, 12)]
    palette_meta, palette = pointer(rom, field + 6, 64)
    background = render(tiles, palette, visual_dictionary, visual, width, height)
    diagnostic = render([rom[0x3AB4:0x3AB4 + 62 * 16], b''], rom[0x35BD:0x35FD],
                        collision_dictionary, collision, width, height, collision=True)
    background_rgba, diagnostic_rgba = background.convert('RGBA'), diagnostic.convert('RGBA')
    result = dict(level=level, widthMetatiles=width, heightMetatiles=height,
                  logicalMapCells=count, visualMapU16LeSha256=sha(struct.pack(f'<{count}H', *visual)),
                  collisionMapSha256=sha(collision), backgroundRgbaSha256=sha(background_rgba.tobytes()),
                  collisionDiagnosticRgbaSha256=sha(diagnostic_rgba.tobytes()),
                  rgbaPixelsPerImage=background.width * background.height,
                  allCopyCellsInsideLogicalMap=True, noNewVisualWords=True, noNewCollisionIndices=True,
                  sourceDictionaryPrefixes=[visual_meta, collision_meta], sourcePalette=palette_meta)
    for image in (background, diagnostic, background_rgba, diagnostic_rgba):
        image.close()
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    assert not args.output.exists(), 'Use a fresh evidence directory'
    original_stat = ROM.stat(); rom = ROM.read_bytes()
    assert len(rom) == 1048576 and sha(rom) == SHA
    entries = catalog(rom)
    states, cases, coverage = {}, [], Counter()
    rasters = []

    def add_state(name, value, kind):
        states[name] = dict(id=name, kind=kind, wramHex=value.hex(), sha256=sha(value))
        return name

    for level in range(9):
        add_state(f'level{level}', initial_state(rom, level), 'initialDecodedSourceMaps')
    for width in (1, 32, 128, 256, 257):
        add_state(f'pattern{width}', pattern_state(width), 'syntheticLiveWram')

    def prove(name, state_id, raw, address=0xC9D2, initial_bank=1, descriptor_index=None):
        before = bytearray.fromhex(states[state_id]['wramHex'])
        if address == 0xC9D2:
            before[0x9D2:0x9DC] = raw
        expected, events, cells, returned = model(before, raw, address)
        cpu = original(rom, before, address, initial_bank)
        assert cpu.snapshot() == expected, (name, 'complete WRAM')
        assert cpu.events == events, (name, 'ordered read/write/bank events')
        assert cpu.registers() == returned, (name, cpu.registers(), returned)
        coverage.update(cpu.executed_addresses)
        cases.append(dict(name=name, stateId=state_id, descriptorIndex=descriptor_index,
                          descriptorHex=raw.hex(), descriptorAddress=address,
                          initialWramBank=initial_bank, initialRomBank=3,
                          beforeWramSha256=sha(before), afterWramSha256=sha(expected),
                          sourceInstructions=cpu.executed, returned=returned,
                          returnedSp=cpu.sp, returnedRomBank=cpu.bank, returnedWramBank=cpu.wram_bank,
                          events=cpu.events, cells=cells))
        if name.startswith('authored') and not name.startswith('authoredPattern'):
            level = entries[descriptor_index]['levels'][0]
            assert not {cell[2] for cell in cells} & {cell[3] for cell in cells}
            rasters.append(dict(caseName=name, descriptorIndex=descriptor_index,
                                **raster_proof(rom, level, expected, cells)))

    for entry in entries:
        raw = bytes.fromhex(entry['rawHex']); index = entry['index']
        prove(f'authored{index}', f"level{entry['levels'][0]}", raw,
              entry['source']['cpuAddress'], descriptor_index=index)
        width = u16(bytes.fromhex(states[f"level{entry['levels'][0]}"]['wramHex']), 0x9AB)
        name = f'authoredPattern{width}'
        if name not in states:
            add_state(name, pattern_state(width, 2), 'syntheticLiveWram')
        prove(f'authoredPattern{index}', name, raw, entry['source']['cpuAddress'], 7, index)

    edges = [
        ('sameCell', 128, 3, 3, 0, 0, 0, 0),
        ('overlapRight', 128, 8, 2, 0, 0, 16, 0),
        ('overlapLeft', 128, 8, 2, 16, 0, 0, 0),
        ('overlapDown', 128, 3, 8, 0, 0, 0, 16),
        ('overlapUp', 128, 3, 8, 0, 16, 0, 0),
        ('overlapDiagonal', 128, 4, 4, 0, 0, 16, 16),
        ('crossPageReadWrite', 128, 3, 3, 0x7F0, 0x1F0, 0x7F0, 0x1E0),
        ('lastOwnedCell', 128, 1, 1, 0x7F0, 0x3F0, 0, 0),
        ('lowPixelBits', 128, 2, 2, 7, 15, 31, 23),
        ('wrapColumn17', 128, 17, 1, 0, 0, 16, 16),
        ('wrapRow17', 128, 1, 17, 0, 0, 16, 16),
        ('zeroColumns256', 128, 0, 1, 0, 0, 16, 16),
        ('zeroRows256', 128, 1, 0, 0, 0, 16, 16),
        ('maximumByteColumns', 128, 255, 1, 0, 0, 16, 16),
        ('maximumByteRows', 128, 1, 255, 0, 0, 16, 16),
        ('coordinateXWrap', 1, 2, 1, 0xFFFF, 0, 0, 0),
        ('coordinateYWrap', 1, 1, 2, 0, 0xFFFF, 0, 0),
        ('bothCoordinatesWrap', 1, 2, 2, 0xFFF0, 0xFFF0, 0, 0),
        ('highWidthByte', 256, 3, 3, 0, 0xF0, 0, 0xE0),
        ('bothWidthBytes', 257, 3, 3, 0, 0xF0, 16, 0xE0),
    ]
    for name, width, columns, rows, sx, sy, dx, dy in edges:
        raw = struct.pack('<BB4H', columns, rows, sx, sy, dx, dy)
        prove(name, f'pattern{width}', raw, initial_bank=6)

    # The source producer is executed up to each exact copy/yield boundary.
    # CALL141A is an external scheduler leaf; resuming at4258 is an explicit
    # harness intervention, never a claimed original task/scheduler replay.
    producer = CopyCpu(rom, bytes.fromhex(states['level2']['wramHex']))
    producer.pc = 0x4222; producer.sp = 0xFFDC
    producer_calls = []
    for ordinal in range(53):
        producer.until(0x424E, 4096)
        raw = bytes(producer.mem[0xC9D2:0xC9DC])
        expected_raw = struct.pack('<BB4H', 1, 16, 0x340 - ordinal * 16, 0x320,
                                   0x340 - ordinal * 16, 0x220)
        assert raw == expected_raw and producer.pair(2) == 0xC9D2
        before = producer.snapshot()
        expected, events, cells, returned = model(before, raw, 0xC9D2)
        start, event_start = producer.executed, len(producer.events)
        producer.step(); producer.until(0x4251)
        assert producer.snapshot() == expected
        assert producer.events[event_start:] == events and producer.registers() == returned
        assert producer.sp == 0xFFD6
        producer_calls.append(dict(ordinal=ordinal, descriptorHex=raw.hex(),
                                   beforeWramSha256=sha(before), afterWramSha256=sha(expected),
                                   events=events, cells=cells, returned=returned,
                                   copyInstructionsIncludingCall=producer.executed - start))
        producer.until(0x4255, 128)
        assert rom[0xC255:0xC258] == bytes.fromhex('cd1a14')
        producer.pc = 0x4258
        producer.until(0x4234 if ordinal < 52 else 0x4262, 128)
    assert producer.sp == 0xFFDC
    coverage.update(producer.executed_addresses)
    rasters.append(dict(caseName='level2CompleteProducer', descriptorIndex=None,
                        **raster_proof(rom, 2, producer.snapshot(),
                                       [cell for call in producer_calls for cell in call['cells']])))

    # Prove gate-tail alias boundaries with original4916, not pointer proximity.
    gates = gate_proof(rom, entries)
    rejected = []
    for name, raw, width in (
            ('badDescriptorLength', b'\0' * 9, 128),
            ('outsideTwoPages', struct.pack('<BB4H', 1, 1, 0, 0x400, 0, 0), 128),
            ('fullZeroBudget', struct.pack('<BB4H', 0, 0, 0, 0, 0, 0), 128)):
        try:
            model(pattern_state(width), raw, 0xC9D2)
            raise AssertionError(name)
        except ValueError as error:
            rejected.append(dict(name=name, reason=str(error), originalExecuted=False))

    regions = [(0, 0x28, 5, 'coordinateAddDE'), (0, 0x38, 5, 'coordinateAddBC'),
               (0, 0x1177, 0x53, 'multiplyHelpers'), (0, 0x0200, 512, 'multiplySquareTable'),
               (0, 0x33F9, 0x85, 'mapIndexHelpers'), (0, 0x34DA, 0x72, 'copyAndCoordinateConsumer'),
               (3, 0x4222, 0x43, 'dynamicDescriptorProducer'), (3, 0x4916, 0x62, 'triggerGateAndPlayerLookup')]
    evidence = [owner(rom, *region) for region in regions]
    report = dict(schemaVersion=1, romSha256=SHA,
                  scope='Original-instruction bounded map-copy proof and independent source-owned resulting-map rasters; native boundary calls zero; no LCD comparison, timing or full task execution.',
                  taskBindings=dict(path=str(BINDINGS.relative_to(ROOT)), sha256=BINDINGS_SHA),
                  descriptorCount=len(entries), descriptors=entries, sourceEvidence=evidence,
                  states=list(states.values()), cases=cases,
                  dynamicProducer=dict(level=2, descriptorAddress=0xC9D2, calls=producer_calls,
                                       skippedSchedulerCalls=53, schedulerCallAddress=0x4255,
                                       resumedAddress=0x4258, sourceInstructions=producer.executed,
                                       finalWramSha256=sha(producer.snapshot())),
                  triggerGateCases=gates, rejectedResearchInputs=rejected,
                  resultingAuthoredRasters=rasters,
                  retainedCaptureAudit=retained_audit(),
                  instructionCoverage=[dict(romOffset=at, executions=count) for at, count in sorted(coverage.items())])
    report['totals'] = dict(independentCopies=len(cases), producerCopies=len(producer_calls),
                           gateCalls=len(gates), copyCells=sum(len(c['cells']) for c in cases + producer_calls),
                           copySourceInstructions=sum(c['sourceInstructions'] for c in cases) + producer.executed,
                           gateSourceInstructions=sum(c['sourceInstructions'] for c in gates),
                           resultingAuthoredRasterContexts=len(rasters),
                           resultingAuthoredRgbaPixels=sum(r['rgbaPixelsPerImage'] * 2 for r in rasters),
                           nativeBoundaryCalls=0)
    assert ROM.read_bytes() == rom and ROM.stat().st_mtime_ns == original_stat.st_mtime_ns
    assert sha(BINDINGS.read_bytes()) == BINDINGS_SHA
    args.output.mkdir(parents=True)
    (args.output / '.keep').write_text('THPS3 original-instruction dynamic-map-copy evidence.\n')
    (args.output / 'source.txt').write_text('\n'.join(excerpt(rom, s['romOffset'], s['romEndExclusive'])
        for s in evidence if s['role'] != 'multiplySquareTable'))
    encoded = (json.dumps(report, indent=2) + '\n').encode()
    (args.output / 'proof.json').write_bytes(encoded)
    print(json.dumps(dict(**report['totals'], reportBytes=len(encoded), reportSha256=sha(encoded))))


if __name__ == '__main__':
    main()

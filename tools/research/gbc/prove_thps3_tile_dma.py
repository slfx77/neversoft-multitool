"""Bounded THPS3 animated-tile queue/DMA instruction and initial-map proof.

No native process, clock, interrupt scheduler, DMA memory emulation or Core
oracle. Original instruction traces and independently stated packet/bus models
are compared with explicit inputs. Only fresh retained evidence is written.
"""
from __future__ import annotations

import argparse
from collections import Counter
import hashlib
import json
from pathlib import Path

from audit_thps3_presentation_calls import source
from thps3_graphics_reference import sentinel, tokens
from thps3_levels import palette_rgb, tile_image
from thps3_sprite_timeline import MappedCpu
from thps3_static_census import SHA
from thps3_vertical_collision import ROM

ROOT = Path(__file__).resolve().parents[3]
AUDIT = ROOT / 'TestOutput/gbc-thps3-presentation-calls-01/audit.json'
AUDIT_SHA = '4df6d2bef3904a44fb6910a345592671d7bd931b15c978fcee7c450ed2636300'
LEVELS = ROOT / 'TestOutput/gbc-thps3/levels'
SELECTORS = (0xC9A2, 0xC9B4, 0xDB47, 0xC9DC, 0xD4B3)
STACK = range(0xFFD8, 0xFFDC)


def sha(raw):
    return hashlib.sha256(raw).hexdigest()


def canonical(value):
    return json.dumps(value, sort_keys=True, separators=(',', ':')).encode()


def choose(level, counter, mode, gate_a=0, gate_b=0):
    """Source-bounded asset contract; ignored selectors are not validated."""
    for value in (gate_a, gate_b):
        if not isinstance(value, int) or not 0 <= value <= 255:
            raise ValueError('Gate must be an explicit byte')
    if gate_a or gate_b:
        return None
    if not isinstance(level, int) or not 0 <= level <= 8:
        raise ValueError('Ungated level is outside the nine source entries')
    if level >= 5:
        return None
    if level == 2:
        if mode not in (0, 1, 2):
            raise ValueError('Canada mode is outside the three retained source task values')
        return 0x5540 + mode * 64, 4
    if level == 1:
        if not isinstance(mode, int) or not 0 <= mode <= 255:
            raise ValueError('Foundry mode must be an explicit byte')
        if mode == 0:
            return 0x5080, 8
    if not isinstance(counter, int) or not 0 <= counter <= 255:
        raise ValueError('Consumed counter must be an explicit byte')
    if level == 1:
        return 0x5100 + ((counter >> 1) & 7) * 128, 8
    first, second, count = {0: (0x4FC0, 0x4FE0, 2), 3: (0x5630, 0x5660, 3),
                            4: (0x56D0, 0x5710, 4)}[level]
    return (second if counter & 8 else first), count


def packet(selected):
    address, count = selected
    return bytes((count - 1, 1, 6, 0, address & 255, address >> 8, 0, 0x90))


def producer_writes(selected):
    if selected is None:
        return []
    return [(0xC918, 1), *[(0xC900 + i, b) for i, b in enumerate(packet(selected))],
            (0xC91B, 8), (0xC919, 1), (0xC918, 0)]


def consumer_writes(raw, bank, vram_read, wram_read):
    return [(0xFF8C, bank), (0xFF8D, vram_read), (0xFF8E, wram_read),
            (0xFF70, raw[1]), (0xFF8B, raw[2]), (0x2150, raw[2]),
            (0xFF4F, raw[3]), (0xFF52, raw[4]), (0xFF51, raw[5]),
            (0xFF54, raw[6]), (0xFF53, raw[7]), (0xFF55, raw[0] & 127),
            (0xFF8B, bank), (0x2150, bank), (0xFF70, wram_read),
            (0xFF4F, vram_read), (0xC91A, 8), (0xC919, 0)]


class DmaCpu(MappedCpu):
    def __init__(self, rom):
        super().__init__(rom)
        self.active = None
        self.bus = []
        self.reads = []
        self.visited = set()

    def write_mem(self, address, value):
        if self.active is not None:
            bank, pc = self.active
            self.bus.append(dict(ordinal=len(self.bus), codeBank=bank, pc=pc,
                                 address=address, value=value & 255,
                                 kind='stack' if address in STACK else
                                 'cartridgeControl' if address < 0x8000 else
                                 'hardwareRegister' if address in (0xFF70, 0xFF4F) or
                                 0xFF51 <= address <= 0xFF55 else 'memory'))
        super().write_mem(address, value)

    def step(self):
        pc = self.pc
        bank = self.bank if pc >= 0x4000 else 0
        assert (bank == 3 and (0x4000 <= pc <= 0x400D or 0x4020 <= pc < 0x40B0)) or (
            bank == 0 and (0 <= pc < 7 or 0x18 <= pc <= 0x1C or 0xC9D <= pc <= 0xD07)), (
                bank, hex(pc), 'Instruction escaped the declared source routines')
        self.active = bank, pc
        self.visited.add(self.active)
        op = self.mem[pc]
        address = None
        if op == 0xFA:
            address = int.from_bytes(self.mem[pc + 1:pc + 3], 'little')
        elif op == 0xF0:
            address = 0xFF00 | self.mem[pc + 1]
        elif (0x40 <= op < 0x80 and op & 7 == 6 and op != 0x76) or op in (0x2A, 0x3A, 0x34, 0x35):
            address = self.pair(2)
        if address is not None:
            self.reads.append(dict(codeBank=bank, pc=pc, address=address, value=self.mem[address]))
        if op in (0xC7, 0xDF):
            self.executed += 1
            self.push(pc + 1)
            self.pc = op & 0x38
        else:
            super().step()
        self.active = None

    def prepare(self, bank=3, vram_read=1, wram_read=1):
        # Seed non-owned mutable bytes to make accidental clearing visible.
        self.mem[0x8000:] = bytes((i * 29 + 0x57) & 255 for i in range(0x8000))
        self.write_mem(0x2150, bank)
        self.mem[0xFF8B] = bank
        self.mem[0xFF4F] = vram_read
        self.mem[0xFF70] = wram_read
        self.mem[0xC918:0xC91C] = bytes(4)
        self.r = [0x21, 0x43, 0x65, 0x87, 0xA9, 0xCB, 0, 0xED]
        self.f = 0xB0
        self.sp = 0xFFDC
        self.mem[self.sp:self.sp + 2] = b'\xFF\x3F'
        self.bus.clear()
        self.reads.clear()
        self.writes.clear()

    def registers(self):
        return dict(zip(('B', 'C', 'D', 'E', 'H', 'L', 'unused', 'A'), self.r)) | dict(
            F=self.f, SP=self.sp, PC=self.pc, actualRomBank=self.bank)

    def run(self, entry):
        self.pc = entry
        before = self.executed
        while self.pc != 0x3FFF:
            assert self.executed - before < 256, 'Per-call original instruction bound'
            self.step()
        assert self.sp == 0xFFDE
        return self.executed - before


def check_memory(cpu, before, expected):
    model = bytearray(before)
    for address, value in expected:
        if address >= 0x8000:
            model[address] = value
    differences = [i for i, (a, b) in enumerate(zip(cpu.mem, model)) if a != b and i not in STACK]
    assert not differences, differences
    assert [(r['address'], r['value']) for r in cpu.bus if r['kind'] != 'stack'] == expected


def run_producer(cpu, level, counter, mode, gate_a=0, gate_b=0, detailed=False):
    selected = choose(level, counter, mode, gate_a, gate_b)
    cpu.prepare()
    for address, value in zip(SELECTORS, (gate_a, gate_b, level, mode, counter)):
        cpu.mem[address] = value
    cpu.pc = 0x4000
    before = bytes(cpu.mem)
    registers = cpu.registers()
    instructions = cpu.run(0x4000)
    expected = producer_writes(selected)
    check_memory(cpu, before, expected)
    assert cpu.bank == cpu.mem[0xFF8B] == 3
    consumed = [r['address'] for r in cpu.reads if r['address'] in SELECTORS]
    expected_reads = [0xC9A2]
    if not gate_a:
        expected_reads.append(0xC9B4)
        if not gate_b:
            expected_reads.append(0xDB47)
            if level in (1, 2):
                expected_reads.append(0xC9DC)
            if level in (0, 3, 4) or (level == 1 and mode):
                expected_reads.append(0xD4B3)
    assert consumed == expected_reads
    row = dict(level=level, counter=counter, mode=mode, gateA=gate_a, gateB=gate_b,
               selectedAddress=None if selected is None else selected[0],
               originalInstructions=instructions, nonStackWrites=len(expected),
               originalStackWrites=sum(r['kind'] == 'stack' for r in cpu.bus),
               selectorReads=consumed, completeMemoryComparedOutsideFourStackBytes=True)
    if detailed:
        row.update(beforeRegisters=registers, afterRegisters=cpu.registers(),
                   beforeQueuePageHex=before[0xC900:0xCA00].hex(),
                   afterQueuePageHex=cpu.mem[0xC900:0xCA00].hex(),
                   packetHex=None if selected is None else packet(selected).hex(),
                   orderedWrites=cpu.bus.copy(), dataReads=cpu.reads.copy())
    return row


def run_consumer(cpu, selected, vram_read, wram_read, mode='normal', detailed=False):
    raw = bytearray(packet(selected))
    cpu.prepare(vram_read=vram_read, wram_read=wram_read)
    cpu.mem[0xC900:0xC908] = raw
    cpu.mem[0xC919] = 1
    cpu.mem[0xC91B] = 8
    if mode == 'busy':
        cpu.mem[0xC918] = 1
    elif mode == 'empty':
        cpu.mem[0xC919] = 0
    elif mode in ('flaggedBlocked', 'flaggedAllowed'):
        raw[0] |= 128
        cpu.mem[0xC900] = raw[0]
        cpu.r[2] = 0 if mode == 'flaggedBlocked' else 1
    assert mode in ('normal', 'busy', 'empty', 'flaggedBlocked', 'flaggedAllowed')
    cpu.pc = 0xCB0
    before = bytes(cpu.mem)
    registers = cpu.registers()
    instructions = cpu.run(0xCB0)
    expected = [] if mode in ('busy', 'empty', 'flaggedBlocked') else consumer_writes(raw, 3, vram_read, wram_read)
    check_memory(cpu, before, expected)
    assert not any(r['kind'] == 'stack' for r in cpu.bus)
    assert cpu.bank == cpu.mem[0xFF8B] == 3
    assert cpu.mem[0xFF4F] == vram_read and cpu.mem[0xFF70] == wram_read
    if not expected:
        assert not any(r['address'] >= 0xFF00 for r in cpu.reads)
    row = dict(selectedAddress=selected[0], mode=mode, readFF4F=vram_read,
               readFF70=wram_read, originalInstructions=instructions, busWrites=len(expected),
               fullMemoryMatchedInUntimedPortLatchModel=True, actualAndShadowBankRestored=True,
               dmaRequest=None if not expected else dict(sourceBank=6, sourceAddress=selected[0],
                   destinationBank=0, destinationAddress=0x9000, bytes=selected[1] * 16,
                   writeFF55=selected[1] - 1, dmaMemoryEffectEmulated=False))
    if detailed:
        row.update(beforeRegisters=registers, afterRegisters=cpu.registers(), packetHex=raw.hex(),
                   beforeQueuePageHex=before[0xC900:0xCA00].hex(),
                   afterQueuePageHex=cpu.mem[0xC900:0xCA00].hex(),
                   orderedWrites=cpu.bus.copy(), dataReads=cpu.reads.copy())
    return row


def map_references(rom, levels, payloads, read):
    results = []
    for level in levels[:5]:
        index = level['selector']
        folder = LEVELS / f'level_{index:02d}'
        decoded = {}
        for owner in level['streams']:
            if owner['role'].startswith('collision'):
                continue
            raw = rom[owner['romOffset']:owner['romEndExclusive']]
            assert sha(raw) == owner['sha256']
            a, used, _ = tokens(raw, maximum=4096)
            b, used2 = sentinel(raw, maximum=4096)
            assert a == b and used == used2 == len(raw)
            assert sha(a) == owner['decodedSha256']
            assert read(folder / (owner['role'] + '.decoded.bin')) == a
            decoded[owner['role']] = a
        low = decoded['visualMapLow0'] + decoded['visualMapLow1']
        high = decoded['visualMapHigh0'] + decoded['visualMapHigh1']
        cells = level['widthMetatiles'] * level['heightMetatiles']
        words = [low[i] | high[i] << 8 for i in range(cells)]
        map_raw = b''.join(w.to_bytes(2, 'little') for w in words)
        assert sha(map_raw) == level['visualMapSha256']
        assert read(folder / 'visual-map-u16le.bin') == map_raw
        dictionary = read(folder / 'visual-dictionary.bin')
        owner = level['visualDictionary']
        assert dictionary == rom[owner['romOffset']:owner['romEndExclusive']]
        assert sha(dictionary) == owner['sha256']
        palette = read(folder / 'palette-rgb555.bin')
        owner = level['palette']
        assert palette == rom[owner['romOffset']:owner['romEndExclusive']]
        assert sha(palette) == owner['sha256']
        colors = palette_rgb(palette)
        choices = [p for p in payloads if p['level'] == index]
        counts = {p['source']['bytes'] // 16 for p in choices}
        assert len(counts) == 1
        count = counts.pop()
        refs, other_bank = [], []
        for cell, word in enumerate(words):
            record = (word & 0x7FF) * 8
            for corner in range(4):
                tile, attr = dictionary[record + corner * 2:record + corner * 2 + 2]
                if tile >= count:
                    continue
                bank = (attr >> 3) & 1
                if bank:
                    other_bank.append(dict(cell=cell, sourceCorner=corner, tile=tile, bank=bank))
                    continue
                final_corner = corner ^ (1 if word & 0x2000 else 0) ^ (2 if word & 0x4000 else 0)
                final_attr = attr ^ (0x20 if word & 0x2000 else 0) ^ (0x40 if word & 0x4000 else 0)
                refs.append(dict(index=len(refs), mapCell=cell, mapWord=word,
                    metatileX=cell % level['widthMetatiles'], metatileY=cell // level['widthMetatiles'],
                    dictionaryIndex=word & 0x7FF, sourceCorner=corner, finalCorner=final_corner,
                    dictionaryPairRomOffset=level['visualDictionary']['romOffset'] + record + corner * 2,
                    tileX=(cell % level['widthMetatiles']) * 2 + final_corner % 2,
                    tileY=(cell // level['widthMetatiles']) * 2 + final_corner // 2,
                    tile=tile, bank=bank, sourceAttributes=attr, finalAttributes=final_attr,
                    palette=attr & 7, paletteRomOffset=level['palette']['romOffset'] + (attr & 7) * 8,
                    destinationAddress=0x9000 + tile * 16))
        comparisons = []
        for choice in choices:
            raw = bytes.fromhex(choice['source']['hex'])
            positions = []
            for ref in refs:
                tile, attr = ref['tile'], ref['finalAttributes']
                initial = tile_image(decoded['tilesVram0'], colors, tile, attr).tobytes()
                changed = tile_image(raw, colors, tile, attr).tobytes()
                differences = sum(initial[i:i + 3] != changed[i:i + 3] for i in range(0, 192, 3))
                positions.append(dict(referenceIndex=ref['index'], sourceTileRomOffset=choice['source']['romOffset'] + tile * 16,
                    initialRgbSha256=sha(initial), replacedRgbSha256=sha(changed), changedRgbPixels=differences))
            comparisons.append(dict(context=choice['context'], source=choice['source'],
                tilePositionsCompared=len(positions), rgbPixelsCompared=len(positions) * 64,
                changedTilePositions=sum(p['changedRgbPixels'] > 0 for p in positions),
                changedRgbPixels=sum(p['changedRgbPixels'] for p in positions), positions=positions))
        assert len({(r['tileX'], r['tileY']) for r in refs}) == len(refs)
        results.append(dict(level=index, name=level['name'], widthMetatiles=level['widthMetatiles'],
            heightMetatiles=level['heightMetatiles'], paletteSource=level['palette'],
            visualDictionarySource=level['visualDictionary'], initialTileSources=level['streams'][:2],
            visualMapSources=[s for s in level['streams'] if s['role'].startswith('visualMap')],
            visualMapSha256=sha(map_raw), references=refs, equalIndexOtherBankReferences=other_bank,
            comparisons=comparisons, palettes=sorted({r['palette'] for r in refs})))
    return results


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    output = args.output.resolve()
    assert output.is_relative_to(ROOT / 'TestOutput') and not output.exists(), 'Fresh TestOutput directory required'
    protected = {}

    def read(path):
        path = path.resolve(strict=True)
        raw = path.read_bytes()
        protected[path] = (len(raw), path.stat().st_mtime_ns, sha(raw))
        return raw

    rom = read(ROM)
    assert len(rom) == 1048576 and sha(rom) == SHA
    audit_raw = read(AUDIT)
    assert sha(audit_raw) == AUDIT_SHA
    audit = json.loads(audit_raw)
    levels = json.loads(read(LEVELS / 'levels.json'))['levels']
    for dependency in ('prove_thps3_tile_dma.py', 'audit_thps3_presentation_calls.py',
                       'thps12_audio_instruction_probe.py', 'thps3_sprite_timeline.py',
                       'thps3_graphics_reference.py', 'thps3_levels.py', 'thps3_static_census.py'):
        read(ROOT / 'tools/research/gbc' / dependency)
    payloads = audit['animation']['payloads']
    assert len(payloads) == 18
    for p in payloads:
        s = p['source']
        assert source(rom, 6, s['address'], s['bytes']) == s
    cpu = DmaCpu(rom)
    boundary = []
    for level, mode in ((0, 0), (1, 0), (1, 1), (2, 0), (2, 1), (2, 2), (3, 0), (4, 0)):
        for counter in range(256):
            boundary.append(run_producer(cpu, level, counter, mode))
    for mode in range(2, 256):
        for counter in (0, 14):
            boundary.append(run_producer(cpu, 1, counter, mode))
    for gate in range(1, 256):
        boundary.append(run_producer(cpu, 255, 255, 255, gate, 255))
        boundary.append(run_producer(cpu, 255, 255, 255, 0, gate))
    for level in range(5, 9):
        boundary.append(run_producer(cpu, level, 255, 255))
    assert len(boundary) == 3070
    rejections = []
    for level, mode in [(level, 0) for level in range(9, 256)] + [(2, mode) for mode in range(3, 256)]:
        try:
            choose(level, 0, mode)
        except ValueError as error:
            rejections.append(dict(level=level, mode=mode, error=str(error), originalInstructions=0))
        else:
            raise AssertionError('Contract accepted an unowned selection')
    # Skipped fields are deliberately not dereferenced by the semantic contract.
    assert choose(None, None, None, 1, 0) is None
    assert choose(5, None, None) is None
    assert choose(1, None, 0) == (0x5080, 8)
    assert choose(2, None, 2) == (0x55C0, 4)
    representatives, consumers = [], []
    for p in payloads:
        level, context = p['level'], p['context']
        mode = context if level == 2 else (1 if level == 1 and context else 0)
        counter = (context - 1) * 2 if level == 1 and context else context * 8 if level in (0, 3, 4) else 0
        selected = choose(level, counter, mode)
        assert selected == (p['source']['address'], p['source']['bytes'] // 16)
        representatives.append(run_producer(cpu, level, counter, mode, detailed=True))
        for vram_read, wram_read in ((1, 1), (0xFE, 0xF9), (0xFF, 0xFF), (0, 0)):
            consumers.append(run_consumer(cpu, selected, vram_read, wram_read, detailed=True))
    for mode in ('busy', 'empty', 'flaggedBlocked', 'flaggedAllowed'):
        consumers.append(run_consumer(cpu, (0x4FC0, 2), 0xFF, 0xFF, mode, detailed=True))
    maps = map_references(rom, levels, payloads, read)
    inputs = []
    for path, (size, mtime, digest) in protected.items():
        raw = path.read_bytes()
        assert (len(raw), path.stat().st_mtime_ns, sha(raw)) == (size, mtime, digest)
        inputs.append(dict(path=str(path.relative_to(ROOT)), bytes=size, mtimeNs=mtime, sha256=digest))
    instruction_sources = []
    for bank, address, size in ((3, 0x4000, 0xB0), (0, 0, 7), (0, 0x18, 5), (0, 0xC9D, 0x6B)):
        instruction_sources.append(source(rom, bank, address, size))
    comparisons = [c for m in maps for c in m['comparisons']]
    summary = dict(payloads=len(payloads), payloadBytes=sum(p['source']['bytes'] for p in payloads),
        boundaryProducerCalls=len(boundary), representativeProducerCalls=len(representatives),
        consumerCalls=len(consumers), originalCalls=len(boundary) + len(representatives) + len(consumers),
        originalInstructions=cpu.executed, nativeCalls=0,
        originalNonStackWrites=sum(r['nonStackWrites'] for r in boundary + representatives) + sum(r['busWrites'] for r in consumers),
        originalStackWrites=sum(r['originalStackWrites'] for r in boundary + representatives),
        dmaRequests=sum(c['dmaRequest'] is not None for c in consumers),
        contractRejectionsBeforeInstructions=len(rejections), initialMapLevels=len(maps),
        uniqueInitialMapTilePositions=sum(len(m['references']) for m in maps),
        payloadTileComparisons=sum(c['tilePositionsCompared'] for c in comparisons),
        rgbPixelsCompared=sum(c['rgbPixelsCompared'] for c in comparisons),
        changedRgbPixels=sum(c['changedRgbPixels'] for c in comparisons),
        payloadsWithInitialMapPixelChanges=sum(c['changedRgbPixels'] > 0 for c in comparisons),
        originalInputsUnchanged=True)
    report = dict(schemaVersion=1, status='PASS', romSha256=SHA, summary=summary,
        scope='Original source instructions and independent selection/queue/bus/pixel models; zero native calls or timing claims',
        contract=dict(producerEntry=dict(bank=3, address=0x4000), consumerEntry=dict(bank=0, address=0xCB0),
            queue='One explicitly empty record at C900; C918..C91B all zero before publication. No ring/capacity inference.',
            selectors='Explicit gate bytes; validate only consumed level/counter/C9DC. Canada accepts source-task values 0..2 only.',
            actualAndShadowRomBank=3,
            consumerHardware='FF4F/FF70 are caller-supplied raw read values. Saved values are written back exactly; no hardware readback normalization is modeled.',
            dma='FF55 is an ordered request only. No VRAM transfer, hardware completion, interrupts, cycle count, clocks or live scheduling are emulated.',
            stack='Synthetic return 3FFF at FFDC; actual original writes at FFD8..FFDB are retained separately, excluded from semantic mutable-memory comparison.',
            memory='Every other 64 KiB byte is compared under an untimed port-latch model; mapper writes switch the ROM window without mutating ROM.',
            pixelScope='Independent replacement of only the selected prefix in initial decoded bank-0 tiles; authored maps/attributes and initial RGB555 palettes. No PNG/full level runtime claim.'),
        sourceRoutines=instruction_sources, executedInstructionLocations=[dict(bank=b, address=a) for b, a in sorted(cpu.visited)],
        sourceTaskWriters=audit['animation']['sourceTaskWriters'], sourcePayloads=payloads,
        boundarySummary=dict(cases=len(boundary), instructions=sum(r['originalInstructions'] for r in boundary),
            selectedPayloadCounts=dict(Counter('skip' if r['selectedAddress'] is None else f"{r['selectedAddress']:04X}" for r in boundary)),
            casesSha256=sha(canonical(boundary))),
        representativeProducers=representatives, consumers=consumers, contractRejections=rejections,
        initialMapReferences=maps, originalInputsUnchanged=True, inputs=inputs)
    output.mkdir(parents=True)
    (output / '.keep').write_text('Unpromoted original tile-DMA and source map evidence. Preserve.\n', encoding='utf-8')
    raw = (json.dumps(report, indent=2) + '\n').encode()
    (output / 'proof.json').write_bytes(raw)
    (output / 'producer-boundary-cases.json').write_text(json.dumps(boundary, indent=2) + '\n', encoding='utf-8')
    print(json.dumps(dict(status='PASS', output=str(output), reportBytes=len(raw), reportSha256=sha(raw), **summary)))


if __name__ == '__main__':
    main()

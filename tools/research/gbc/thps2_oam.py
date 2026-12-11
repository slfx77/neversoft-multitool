"""Original-code THPS2 OAM assembly proof; explicit memory, no frame clock.

Uses the existing source table fixture without rebuilding its static census.
The semantic assembler is independent of the original-instruction interpreter.
Retained frame-end captures are reassembled as snapshots, not native intervals.
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path
from gbc_sample_paths import build_dir

from PIL import Image

from thps2_levels import ROOT, ROM_SHA256, capture_bytes, read_fields, sha, word
from thps2_sprites import TimelineCpu, emit_object
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import gbc_rom  # noqa: E402

ROM = gbc_rom("Tony Hawk's Pro Skater 2 (2000-11, GBC - Final)")
GOLDEN = ROOT / 'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps2Sprites.json'
OBJECT_BYTES = 39
OBJECTS = tuple(0xC800 + index * OBJECT_BYTES for index in range(24))
GLOBALS = (0xC007, *range(0xC014, 0xC018), *range(0xC025, 0xC028),
           0xC191, 0xC197, 0xC467, 0xC468, *range(0xFFFA, 0xFFFF))
CONTRACT = tuple(sorted((*GLOBALS, *range(0xC800, 0xCBA8), *range(0xDE00, 0xDEA0))))


def signed(value):
    return value - 256 if value & 128 else value


def seed_memory(rom):
    memory = bytearray(65536)
    memory[:0x4000] = rom[:0x4000]
    memory[0x4000:0x8000] = rom[0x20000:0x24000]
    memory[0xC000:0xE000] = bytes((index * 37 + 11) & 255 for index in range(8192))
    memory[0xC800:0xCBA8] = bytes(936)
    memory[0xC025:0xC028] = bytes((1, 1, 0))
    memory[0xC191] = memory[0xC197] = memory[0xC467] = memory[0xC468] = 0
    memory[0xFFFA:0xFFFF] = bytes((0x91, 0xA2, 0xB3, 0xC4, 0xD5))
    return memory


def obj(kind=2, frame=0, *, status=0x40, flags=0, y=80, x=80,
        frame_base=0, tile_add=0, palette_add=0):
    data = bytearray(39)
    data[0:5] = bytes((status | kind, flags, palette_add, frame_base, frame))
    data[8:10] = (y & 65535).to_bytes(2, 'little')
    data[13:15] = (x & 65535).to_bytes(2, 'little')
    data[17] = tile_add
    return data


class OamCpu(TimelineCpu):
    def __init__(self, rom, memory):
        super().__init__(rom)
        self.mem[:] = memory
        self.current_pc = 0
        self.trace = []
        self.objects = []
        self.pieces = []

    def write_mem(self, address, value):
        super().write_mem(address, value)
        if not 0xC7E0 <= address < 0xC800:
            self.trace.append((self.current_pc, address, value & 255))

    def step(self):
        self.current_pc = self.pc
        if self.pc == 0x40A6:
            self.objects.append(self.pair(2))
        if self.pc == 0x4150:
            self.pieces.append(self.pair(2))
        super().step()


def execute(rom, memory, *, entry=0x4000, object_address=0xC800,
            cursor=0xDE00, limit=100000):
    cpu = OamCpu(rom, memory)
    cpu.set_pair(0, 0x1234)
    cpu.set_pair(1, cursor)
    cpu.set_pair(2, object_address)
    cpu.r[7] = 0x5A
    cpu.f = 0xB0
    cpu.call(entry, limit)
    return cpu


class Assembler:
    def __init__(self, rom, memory, tables, *, max_pieces=6120, max_writes=4096):
        self.rom = rom
        self.memory = bytearray(memory)
        self.tables = tables
        self.trace = []
        self.objects = []
        self.pieces = []
        self.max_pieces = max_pieces
        self.max_writes = max_writes
        self.cursor = 0xDE00

    def put(self, pc, address, value):
        if len(self.trace) >= self.max_writes:
            raise ValueError('Ordered write bound')
        if not (0xC000 <= address < 0xE000 or 0xFFFA <= address < 0xFFFF):
            raise ValueError(f'Write outside explicit mapped state: {address:04X}')
        self.memory[address] = value & 255
        self.trace.append((pc, address, value & 255))

    def camera(self, address):
        memory = self.memory
        flags = memory[address + 1]
        for mask, offset, delta_address, lo_pc, hi_pc in (
            (2, 8, 0xC191, 0x4088, 0x408B), (1, 13, 0xC197, 0x409F, 0x40A2)):
            if flags & mask:
                value = (word(memory, address + offset) + signed(memory[delta_address])) & 65535
                self.put(lo_pc, address + offset, value)
                self.put(hi_pc, address + offset + 1, value >> 8)

    def frame(self, address):
        memory = self.memory
        kind = memory[address] & 31
        index = (memory[address + 3] + memory[address + 4]) & 127
        if kind >= len(self.tables) or index >= len(self.tables[kind]['records']):
            raise ValueError('Frame selector outside the retained source table')
        record = self.tables[kind]['records'][index]
        pointer = record['pointer']['offset'] - 0x1C000
        frame_address = word(memory, pointer)
        assert frame_address == record['address']
        if frame_address >= 0x8000 and frame_address != 0xC402:
            raise ValueError('Unowned runtime template pointer')
        count = memory[frame_address]
        if frame_address == 0xC402:
            assert frame_address + 1 + count * 5 <= 0xD000
        else:
            assert 0x4000 <= frame_address < frame_address + 1 + count * 5 <= 0x8000
        return frame_address, count

    def draw(self, address):
        self.objects.append(address)
        memory = self.memory
        flags = memory[address + 1] & 0xF0
        self.put(0x40B2, 0xFFFE, memory[address + 2])
        y = (word(memory, address + 8) - (16 if flags & 64 else 0)) & 65535
        x = (word(memory, address + 13) - (8 if flags & 32 else 0)) & 65535
        self.put(0x40C4 if flags & 64 else 0x40CF, 0xC014, y)
        self.put(0x40CA if flags & 64 else 0x40D3, 0xC015, y >> 8)
        self.put(0x40E0 if flags & 32 else 0x40EB, 0xC016, x)
        self.put(0x40E6 if flags & 32 else 0x40EF, 0xC017, x >> 8)
        self.put(0x40F5, 0xFFFD, memory[address + 17])
        if memory[0xC007]:
            for coordinate, delta, lo_pc, hi_pc in ((0xC014, 0xC467, 0x410F, 0x4116),
                                                   (0xC016, 0xC468, 0x412B, 0x4132)):
                if memory[delta]:
                    value = (word(memory, coordinate) + signed(memory[delta])) & 65535
                    self.put(lo_pc, coordinate, value)
                    self.put(hi_pc, coordinate + 1, value >> 8)
        frame_address, count = self.frame(address)
        y, x = word(memory, 0xC014), word(memory, 0xC016)
        for index in range(count):
            if len(self.pieces) >= self.max_pieces:
                raise ValueError('Source piece visit bound')
            at = frame_address + 1 + index * 5
            self.pieces.append(at)
            dy, dx, tile, xor_flags, or_flags = memory[at:at + 5]
            py = (y + signed((-dy) & 255 if flags & 64 else dy)) & 65535
            if py >= 160:
                continue
            self.put(0x4175, 0xFFFB, py)
            px = (x + signed((-dx) & 255 if flags & 32 else dx)) & 65535
            if px >= 168:
                continue
            if not 0xDE00 <= self.cursor <= 0xDE9C:
                raise ValueError('Piece output cursor outside explicit OAM shadow')
            for pc, value in ((0x41A1, py), (0x41A4, px),
                              (0x41AB, tile + memory[0xFFFD]),
                              (0x41B5, ((xor_flags ^ flags) | or_flags) + memory[0xFFFE])):
                self.put(pc, self.cursor, value)
                self.cursor += 1
            remaining = (memory[0xFFFA] - 1) & 255
            self.put(0x41BA, 0xFFFA, remaining)
            if remaining == 0:
                return

    def run(self, *, entry=0x4000, object_address=0xC800, cursor=0xDE00):
        self.cursor = cursor
        memory = self.memory
        if entry == 0x4070:
            self.camera(object_address)
            return self
        if entry == 0x40A6:
            if not 1 <= memory[0xFFFA] <= 40:
                raise ValueError('Direct helper requires 1..40 remaining pieces')
            self.draw(object_address)
            return self
        assert entry == 0x4000
        if not memory[0xC025]:
            return self
        self.put(0x4007, 0xFFFA, 40)
        for enabled, first, count in ((0xC026, 0xC800, 20), (0xC027, 0xCB0C, 4)):
            if not memory[enabled]:
                continue
            self.cursor = 0xDE00
            if first == 0xCB0C:
                self.put(0x403E, 0xC007, 0)
            for index in range(count):
                address = first + index * 39
                if first == 0xC800:
                    self.put(0x401D, 0xC007, 13 if index == 7 else 0)
                if memory[address] & 128:
                    self.camera(address)
                if memory[address] & 64:
                    self.draw(address)
                if memory[0xFFFA] == 0:
                    return self
        for index in range(memory[0xFFFA]):
            at = self.cursor + index * 4
            if not 0xDE00 <= at < 0xDEA0:
                raise ValueError('Tail output cursor outside explicit OAM shadow')
            self.put(0x406A, at, 0xF0)
        return self


def contract(memory):
    return bytes(memory[address] for address in CONTRACT)


def differences(before, after):
    return [[index, value] for index, value in enumerate(after) if before[index] != value]


def source_cases(rom, tables):
    baseline = seed_memory(rom)
    for table in tables:
        for record in table['records']:
            if record['address'] >= 0x8000:
                continue
            for flip in (0, 0x20, 0x40, 0x60):
                memory = bytearray(baseline)
                memory[0xC800:0xC827] = obj(table['kind'], record['index'], flags=flip,
                                                tile_add=0xF3, palette_add=0xFD)
                yield f"source-{table['kind']:02}-{record['index']:03}-{flip:02X}", memory, {}
    for status in (0, 0x40, 0x80, 0xC0):
        for flags in (0, 1, 2, 3, 0x63):
            for delta in (0, 1, 127, 128, 255):
                memory = bytearray(baseline)
                memory[0xC800:0xC827] = obj(status=status, flags=flags, y=0xFFFF, x=0)
                memory[0xC191] = delta
                memory[0xC197] = 255 - delta
                yield f"camera-{status:02X}-{flags:02X}-{delta:02X}", memory, {}
    for flip in (0, 0x20, 0x40, 0x60):
        for y in (0, 1, 15, 16, 127, 143, 144, 159, 160, 255, 256, 65535):
            for x in (0, 7, 8, 159, 167, 168, 255, 256, 65535):
                memory = bytearray(baseline)
                memory[0xC800:0xC827] = obj(flags=flip, y=y, x=x)
                yield f"clip-{flip:02X}-{y}-{x}", memory, {}
    for remaining in (1, 2, 15, 16, 17, 39, 40):
        for flip in (0, 0x60):
            memory = bytearray(baseline)
            memory[0xC800:0xC827] = obj(flags=flip)
            memory[0xFFFA] = remaining
            yield f"capacity-{remaining}-{flip}", memory, dict(entry=0x40A6, cursor=0xDE00 + (40 - remaining) * 4)
    for index in (0, 7, 19, 20, 23):
        for flip in (0, 0x60):
            for shake in (0, 1, 127, 128, 255):
                memory = bytearray(baseline)
                at = OBJECTS[index]
                memory[at:at + 39] = obj(flags=flip)
                memory[0xC467], memory[0xC468] = shake, 255 - shake
                memory[0xC027] = 1
                yield f"shake-{index}-{flip}-{shake}", memory, {}
    for base, frame in ((0, 0), (128, 0), (255, 1), (127, 1), (255, 2), (250, 7)):
        memory = bytearray(baseline)
        memory[0xC800:0xC827] = obj(frame=frame, frame_base=base)
        yield f"frame-wrap-{base}-{frame}", memory, {}
    for enable in (0, 1, 255):
        for primary in (0, 1, 255):
            for secondary in (0, 1, 255):
                memory = bytearray(baseline)
                memory[0xC025:0xC028] = bytes((enable, primary, secondary))
                memory[0xC800:0xC827] = obj()
                memory[0xCB0C:0xCB33] = obj(frame=1, x=24)
                yield f"groups-{enable}-{primary}-{secondary}", memory, {}
    for primary_count in (1, 2, 3, 20):
        memory = bytearray(baseline)
        memory[0xC027] = 1
        for index in range(primary_count):
            at = OBJECTS[index]
            memory[at:at + 39] = obj(x=40 + index)
        memory[0xCB0C:0xCB33] = obj(x=120)
        yield f"primary-exhaustion-{primary_count}", memory, {}
    for count in (0, 1, 4, 39, 40, 41, 64, 255):
        for clipped in (False, True):
            if clipped and count == 255:
                continue  # Would consume the harness's synthetic call stack as template bytes.
            memory = bytearray(baseline)
            memory[0xC800:0xC827] = obj(kind=0, frame=12, y=1000 if clipped else 80)
            memory[0xC402] = count
            for index in range(count):
                at = 0xC403 + index * 5
                memory[at:at + 5] = bytes((0, index % 16, index * 2 & 255, 0x60, index % 8))
            # A long caller-owned template can overlap object storage. Only slot0 is drawn.
            memory[0xC800:0xC827] = obj(kind=0, frame=12, y=1000 if clipped else 80)
            yield f"runtime-{count}-{int(clipped)}", memory, dict(entry=0x40A6)


def prove(rom, tables):
    baseline = seed_memory(rom)
    base_contract = contract(baseline)
    rows = []
    total_instructions = total_writes = total_pieces = 0
    for name, memory, options in source_cases(rom, tables):
        if options.get('entry') == 0x40A6 and name.startswith('runtime-'):
            memory[0xFFFA] = 40
        before = bytes(memory)
        native = execute(rom, before, **options)
        model = Assembler(rom, before, tables).run(**options)
        assert native.trace == model.trace, (name, 'ordered writes', native.trace[:10], model.trace[:10])
        assert native.objects == model.objects and native.pieces == model.pieces, (name, 'visits')
        assert contract(native.mem) == contract(model.memory), (name, 'contract')
        assert all(native.mem[at] == model.memory[at] for at in range(0xC000, 0xE000)
                   if not 0xC7E0 <= at < 0xC800), (name, 'non-stack WRAM')
        initial = contract(before)
        runtime = None
        if name.startswith('runtime-'):
            runtime = before[0xC402:0xC403 + before[0xC402] * 5].hex()
        rows.append(dict(name=name, options=options, initialChanges=differences(base_contract, initial),
                         runtimeFrameHex=runtime, expectedChanges=differences(initial, contract(native.mem)),
                         expectedSha256=sha(contract(native.mem)), orderedWrites=native.trace,
                         objectVisits=native.objects, pieceVisits=native.pieces,
                         finalRegisters=dict(a=native.r[7], f=native.f, bc=native.pair(0), de=native.pair(1),
                                             hl=native.pair(2), sp=native.sp), instructions=native.executed))
        total_instructions += native.executed
        total_writes += len(native.trace)
        total_pieces += len(native.pieces)
    return dict(contractAddresses=CONTRACT, baseContractHex=base_contract.hex(), cases=rows,
                totals=dict(cases=len(rows), instructions=total_instructions, orderedWrites=total_writes,
                            piecesVisited=total_pieces, contractBytes=len(CONTRACT)))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, default=ROOT / 'TestOutput/gbc-thps2-oam')
    parser.add_argument('--golden', type=Path)
    args = parser.parse_args()
    rom = ROM.read_bytes()
    assert len(rom) == 2097152 and sha(rom) == ROM_SHA256
    existing_bytes = GOLDEN.read_bytes()
    fixture = json.loads(existing_bytes)
    assert fixture['romSha256'] == ROM_SHA256
    tables = fixture['pieceCensus']['tables']
    result = prove(rom, tables)
    result.update(schemaVersion=1, romSha256=ROM_SHA256, tableFixtureSha256=sha(existing_bytes),
                  provenance='Original bank8:4000/40A6 calls and independent semantic assembly; explicit source inputs, no native interval or timing claim',
                  sourceBytesHex=rom[0x20000:0x201C7].hex(), sourceSha256=sha(rom[0x20000:0x201C7]))
    output = args.output.resolve()
    assert output.is_relative_to(ROOT / 'TestOutput')
    output.mkdir(parents=True, exist_ok=True)
    report = output / 'source-comparison.json'
    report.write_text(json.dumps(result, separators=(',', ':')) + '\n', encoding='utf-8')
    if args.golden:
        args.golden.write_bytes(report.read_bytes())
    print(json.dumps(dict(passed=True, report=str(report), bytes=report.stat().st_size, **result['totals'])), flush=True)


if __name__ == '__main__':
    main()

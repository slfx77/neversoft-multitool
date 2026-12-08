"""Bounded original-code proof of THPS1 tile-to-terrain lookups.

Retained snapshots supply explicit input state only. They are not observations
of these call boundaries, and this program never starts a native emulator.
"""
from __future__ import annotations

import argparse
from collections import Counter
import json
from pathlib import Path

from thps1_sprites import ROM_PATH, ROOT, SHA256, sha, u16
from thps1_levels import source
from thps1_sprite_timeline import TimelineCpu, cpu_registers
from thps2_levels import gbc_disasm


OUTPUT = ROOT / "TestOutput/gbc-thps1-collision"
CLASS_ROOT = 0x1D43C
CLASS_ADDRESSES = (0x5446, 0x5846, 0x5C46, 0x6046, 0x6446)
GLOBALS = tuple(sorted({0xC008, 0xC009, 0xC021, 0xC32C, 0xC446,
                        0xC448, 0xC449, 0xC1F7, 0xC1FD, 0xC1FE,
                        *range(0xC1DB, 0xC1E6), *range(0xC405, 0xC407),
                        *range(0xC40D, 0xC40F), *range(0xFFFA, 0xFFFF)}))


def region(rom, bank, address, count):
    offset = address if bank == 0 else source(bank, address, count)
    raw = rom[offset:offset+count]
    assert len(raw) == count
    return dict(bank=bank, address=address, romOffset=offset, bytes=count,
                sha256=sha(raw), sourceHex=raw.hex())


def catalog(rom):
    assert tuple(u16(rom, CLASS_ROOT+i*2) for i in range(5)) == CLASS_ADDRESSES
    tables = []
    for level, address in enumerate(CLASS_ADDRESSES):
        raw = rom[source(7, address, 1024):source(7, address, 1024)+1024]
        tables.append(dict(level=level, pointer=region(rom, 7, 0x543C+level*2, 2),
                           records=region(rom, 7, address, 1024),
                           words=dict(Counter(f"{u16(raw, at):04x}" for at in range(0, 1024, 2)))))
    return tables


class LookupCpu(TimelineCpu):
    def __init__(self, rom, before, bank, a, b, c):
        super().__init__(rom)
        self.mem[:] = before
        self.mem[:0x4000] = rom[:0x4000]
        self.mem[0x4000:0x8000] = rom[bank*16384:(bank+1)*16384]
        self.bank = bank
        self.r = [b, c, 0xA5, 0x3C, 0xD7, 0x29, 0, a]
        self.f = 0xB0
        self.sp = 0xFFDC
        self.mem[self.sp:self.sp+2] = (0xFFF0).to_bytes(2, "little")
        self.reads = []
        self.bus_writes = []

    def write_mem(self, address, value):
        self.bus_writes.append(dict(pc=self.executing_pc, address=address, value=value & 255))
        super().write_mem(address, value)

    def step(self):
        if self.pc in (0x3231, 0x3238, 0x324D, 0x324F, 0x3264, 0x3268,
                       0x335F, 0x3370, 0x3372, 0x3374, 0x3386, 0x3388,
                       0x33B3, 0x33B6):
            address = self.pair(2)
            self.reads.append(dict(pc=self.pc, space="mappedWram" if address >= 0xC000 else "rom",
                                   bank=self.bank if 0x4000 <= address < 0x8000 else None,
                                   address=address, value=self.mem[address]))
        super().step()


def read_rom(rom, bank, address):
    assert 0 <= bank < 64 and 0x4000 <= address < 0x8000, (bank, hex(address))
    return rom[bank*16384+address-0x4000]


def model(rom, before, entry, a, b, c, bank):
    memory = bytearray(before)
    level = memory[0xC446]
    assert level < 5
    lookup = dict(entry=entry, sample=a if entry == 0x32B7 else None)
    shadow = memory[0xC021]
    if entry == 0x3215:
        x = (memory[0xC1FD]+b-8) & 248
        if memory[0xC1FE] and x == 0:
            memory[0xC448:0xC44A] = bytes((0, 16))
            return memory, bank, lookup | dict(outcome="ringRightBorder")
        y = (memory[0xC1F7]+c-16) & 248
        offset = y*4+x//8
        memory[0xC008:0xC00A] = offset.to_bytes(2, "little")
        tile, attr = memory[0xD000+offset], memory[0xD400+offset]
        lookup |= dict(ringOffset=offset, tile=tile, attribute=attr)
    else:
        assert entry == 0x32B7
        dx, dy = ((8, 24), (16, 16), (0, 16), (8, 16), (0, 24))[min(a, 4)]
        x = (u16(memory, 0xC40D)-dx) & 65535
        y = (u16(memory, 0xC405)-dy) & 65535
        memory[0xFFFC], memory[0xFFFD] = y & 255, x & 255
        lookup |= dict(mapX=x, mapY=y)
        if x >> 8 not in (0, 1):
            memory[0xC448:0xC44A] = bytes((0, 16))
            return memory, bank, lookup | dict(outcome="worldHorizontalBorder")
        memory[0xFFFE] = shadow
        grid_index = ((y >> 8)*2+(x >> 8)) & 255
        chunk_id = read_rom(rom, memory[0xC1DF], u16(memory, 0xC1DD)+grid_index)
        pointer = u16(memory, 0xC1E4)+(chunk_id*3 & 255)
        address = read_rom(rom, 7, pointer) | read_rom(rom, 7, pointer+1) << 8
        chunk_bank = read_rom(rom, 7, pointer+2)
        cell = (y & 240) | ((x & 240) >> 4)
        metatile = read_rom(rom, chunk_bank, address+cell) | read_rom(rom, chunk_bank, address+cell+256) << 8
        pair = u16(memory, 0xC1E0) + ((metatile*8+1) & 65535) + (4 if y & 8 else 0) + (2 if x & 8 else 0)
        tile = read_rom(rom, memory[0xC1E2], pair)
        attr = read_rom(rom, memory[0xC1E2], pair-1)
        lookup |= dict(gridIndex=grid_index, chunkId=chunk_id, chunkPointer=pointer,
                       chunkBank=chunk_bank, chunkAddress=address, chunkCell=cell,
                       metatile=metatile, pairAddress=pair-1, tile=tile, attribute=attr,
                       withinAuthoredGrid=grid_index < memory[0xC1DB]*memory[0xC1DC])
    memory[0xFFFA], memory[0xFFFB] = shadow, tile
    record = CLASS_ADDRESSES[level]+(512 if attr & 8 else 0)+tile*2
    low, high = read_rom(rom, 7, record), read_rom(rom, 7, record+1)
    memory[0xC448:0xC44A] = bytes((low, 0 if memory[0xC32C] else high))
    lookup |= dict(outcome="classified", classAddress=record, rawWord=low | high << 8,
                   resultWord=u16(memory, 0xC448))
    return memory, shadow, lookup


def execute(rom, before, *, entry, a=0, b=0, c=0, bank=5, name):
    expected, expected_bank, lookup = model(rom, before, entry, a, b, c, bank)
    cpu = LookupCpu(rom, before, bank, a, b, c)
    cpu.pc = entry
    while cpu.pc != 0xFFF0:
        assert cpu.executed < 1000
        cpu.step()
    assert cpu.sp == 0xFFDE
    assert cpu.mem[0xC000:0xE000] == expected[0xC000:0xE000], name
    assert cpu.mem[0xFFFA:] == expected[0xFFFA:], name
    assert cpu.bank == expected_bank, name
    writes = [row for row in cpu.bus_writes if not 0xFFD0 <= row['address'] < 0xFFE0]
    assert all(row['address'] in GLOBALS or row['address'] == 0x2100 for row in writes), writes
    return dict(name=name, entry=entry, inputA=a, inputB=b, inputC=c, inputRomBank=bank,
                beforeHex=bytes(before[address] for address in GLOBALS).hex(),
                afterHex=bytes(cpu.mem[address] for address in GLOBALS).hex(),
                outputRomBank=cpu.bank, lookup=lookup, reads=cpu.reads, writes=writes,
                registers=cpu_registers(cpu), instructions=cpu.executed)


def native_inputs():
    result = []
    for level in range(5):
        directory = ROOT / f"TestOutput/gbc-bizhawk/thps1-level-selector-{level:02d}"
        path = directory / "frame_003000_wram.bin"
        wram = path.read_bytes()
        io = (directory / "frame_003000_io.bin").read_bytes()
        bank = (io[0x70] & 7) or 1
        memory = bytearray(65536)
        memory[0xC000:0xD000] = wram[:4096]
        memory[0xD000:0xE000] = wram[bank*4096:(bank+1)*4096]
        memory[0xFF00:] = io
        assert memory[0xC446] == level and memory[0xC1DC] == 2
        result.append((memory, dict(level=level, path=str(path.relative_to(ROOT)),
                                    wramSha256=sha(wram), ioSha256=sha(io),
                                    physicalWramBank=bank, nativeCallBoundary=False)))
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=OUTPUT)
    parser.add_argument("--golden", type=Path)
    args = parser.parse_args()
    rom = ROM_PATH.read_bytes()
    assert sha(rom) == SHA256
    tables = catalog(rom)
    seeds = native_inputs()
    cases = []
    for level, (seed, _) in enumerate(seeds):
        for attr in (0, 8):
            for tile in range(256):
                for override in (0, 1):
                    memory = bytearray(seed)
                    memory[0xC1FD:0xC1FF] = bytes(2)
                    memory[0xC1F7] = 0
                    memory[0xD000], memory[0xD400] = tile, attr
                    memory[0xC32C] = override
                    memory[0xC021] = (tile*13+level*7+5) & 63
                    cases.append(execute(rom, memory, entry=0x3215, b=8, c=16,
                                         bank=(tile*19+11)&63, name=f"class-{level}-{attr}-{tile}-{override}"))
        for cx in range(2):
            for cy in range(seed[0xC1DB]):
                for xlow, ylow in ((0, 0), (8, 0), (0, 8), (8, 8), (127, 127), (248, 248)):
                    memory = bytearray(seed)
                    # Sample0 subtracts8/24; these explicit positions resolve to the selected authored cell.
                    memory[0xC40D:0xC40F] = (cx*256+xlow+8).to_bytes(2, "little")
                    memory[0xC405:0xC407] = (cy*256+ylow+24).to_bytes(2, "little")
                    cases.append(execute(rom, memory, entry=0x32B7,
                                         name=f"world-{level}-{cx}-{cy}-{xlow}-{ylow}"))
        for sample in (0, 1, 2, 3, 4, 255):
            for x, y in ((0, 0), (8, 24), (16, 16), (511, 255), (512, 256), (65535, 65535)):
                memory = bytearray(seed)
                memory[0xC40D:0xC40F], memory[0xC405:0xC407] = x.to_bytes(2, "little"), y.to_bytes(2, "little")
                # Calls that can leave the authored grid need a separate unowned-source audit.
                dx, dy = ((8,24),(16,16),(0,16),(8,16),(0,24))[min(sample,4)]
                if ((x-dx)&65535) >> 8 in (0,1) and ((y-dy)&65535) >= seed[0xC1DB]*256:
                    continue
                cases.append(execute(rom, memory, entry=0x32B7, a=sample,
                                     name=f"world-edge-{level}-{sample}-{x}-{y}"))
        for camera in (0, 1, 255, 256, 511, 65535):
            for b, c in ((0,0),(8,16),(16,24),(255,255)):
                memory = bytearray(seed)
                memory[0xC1FD:0xC1FF] = camera.to_bytes(2,"little")
                memory[0xC32C] = 1
                cases.append(execute(rom, memory, entry=0x3215, b=b, c=c,
                                     name=f"ring-edge-{level}-{camera}-{b}-{c}"))
    for attr in range(256):
        memory = bytearray(seeds[0][0])
        memory[0xC1FD:0xC1FF] = bytes(2)
        memory[0xC1F7] = 0
        memory[0xD000], memory[0xD400] = 0x2D, attr
        cases.append(execute(rom, memory, entry=0x3215, b=8, c=16, name=f"attribute-{attr}"))
    for level, (seed, _) in enumerate(seeds):
        for sample in range(5):
            memory = bytearray(seed)
            memory[0xC40D:0xC40F] = (160).to_bytes(2, 'little')
            memory[0xC405:0xC407] = (128).to_bytes(2, 'little')
            memory[0xC32C] = 255
            memory[0xC021] = 3
            cases.append(execute(rom, memory, entry=0x32B7, a=sample, bank=17,
                                 name=f"world-override-{level}-{sample}"))
    report = dict(romSha256=SHA256, nativeCallBoundaries=0,
                  policy="Original calls against explicit source/retained-state inputs; no native lookup-boundary observation, collision response, movement or clock",
                  globals=list(GLOBALS), tables=tables, nativeInputs=[item[1] for item in seeds],
                  cases=cases, originalInstructions=sum(item['instructions'] for item in cases),
                  outcomes=dict(Counter(item['lookup']['outcome'] for item in cases)))
    args.output.mkdir(parents=True, exist_ok=True)
    (args.output / ".keep").write_text("Unfinished THPS1 terrain ownership and original-call proof.\n")
    (args.output / "lookup-proof.json").write_text(json.dumps(report, separators=(",", ":"))+"\n")
    excerpts = []
    for start, end in ((0x3215,0x33BE),(0x160D1,0x16180)):
        at = start
        while at < end:
            instruction = gbc_disasm.decode(rom, at)
            excerpts.append(instruction.text())
            at += instruction.size
    (args.output / "lookup-source.txt").write_text("\n".join(excerpts)+"\n")
    if args.golden:
        portable = dict(romSha256=SHA256, policy=report['policy'], nativeCallBoundaries=0,
                        globals=list(GLOBALS), tables=tables, nativeInputs=report['nativeInputs'],
                        ringSeeds=[seed[0xD000:0xD800].hex() for seed, _ in seeds],
                        originalInstructions=report['originalInstructions'], outcomes=report['outcomes'], cases=[])
        for row in cases:
            before = bytes.fromhex(row['beforeHex'])
            level = before[GLOBALS.index(0xC446)]
            patches = []
            if row['name'].startswith(('class-', 'attribute-')):
                patches = [[0, row['lookup']['tile']], [1024, row['lookup']['attribute']]]
            writes = b''.join(item['pc'].to_bytes(2,'little') + item['address'].to_bytes(2,'little') + bytes((item['value'],)) for item in row['writes'])
            reads = b''.join(item['pc'].to_bytes(2,'little') + bytes((255 if item['space']=='mappedWram' else item['bank'],)) + item['address'].to_bytes(2,'little') + bytes((item['value'],)) for item in row['reads'])
            portable['cases'].append(dict(name=row['name'], entry=row['entry'], inputA=row['inputA'],
                inputB=row['inputB'], inputC=row['inputC'], ringSeed=level, ringPatches=patches,
                beforeHex=row['beforeHex']+f"{row['inputRomBank']:02x}",
                afterHex=row['afterHex']+f"{row['outputRomBank']:02x}",
                lookup=row['lookup'], writesHex=writes.hex(), readsHex=reads.hex(),
                instructions=row['instructions']))
        args.golden.write_text(json.dumps(portable,separators=(',',':'))+'\n')
    print(json.dumps(dict(passed=True, cases=len(cases), originalInstructions=report['originalInstructions'],
                         nativeCallBoundaries=0, outcomes=report['outcomes'])))


if __name__ == "__main__":
    main()

"""Original THPS3 6619 execution with banked WRAM and bounded source/native checks.

Expected register, flag and ordered lookup/mask results execute original ROM
instructions. The separate collision transcription is checked, not used to
generate expected outputs. No emulator, controller or interrupt clock is run.
"""
from __future__ import annotations

import argparse
from collections import Counter
import json
from pathlib import Path
from gbc_sample_paths import build_dir

from thps3_collision import Collision, captures
from thps3_levels import compressed, u16
from thps3_sprite_timeline import MappedCpu, sha
from thps3_static_census import SHA
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import gbc_rom  # noqa: E402

ROOT = Path(__file__).resolve().parents[3]
_DEFAULT_BUILD = "Tony Hawk's Pro Skater 3 (2001-11, GBC - Final)"


def __getattr__(name):
    """Resolve the legacy source path only when it is explicitly requested."""
    if name == "ROM":
        return gbc_rom(_DEFAULT_BUILD)
    raise AttributeError(f"module {__name__!r} has no attribute {name!r}")
FLAG_ADDRESSES = (0xD7CC, 0xD7CD, 0xD7CE, 0xD7D1)


class SearchLimit(ValueError):
    pass


class VerticalCpu(MappedCpu):
    def __init__(self, rom, wram, limit):
        super().__init__(rom)
        assert len(wram) == 32768
        self.wram = bytearray(wram)
        self.wram_bank = 1
        self.mem[0xC000:0xE000] = wram[:8192]
        self.mem[0xFF70] = 1
        self.limit = limit
        self.queries, self.columns = [], []
        self.query_pending = False
        self.column_pending = False
        self.previous_pc = None

    def write_mem(self, address, value):
        if address == 0xFF70:
            self.wram[self.wram_bank * 4096:(self.wram_bank + 1) * 4096] = self.mem[0xD000:0xE000]
            self.wram_bank = value & 7 or 1
            self.mem[0xD000:0xE000] = self.wram[self.wram_bank * 4096:(self.wram_bank + 1) * 4096]
        super().write_mem(address, value)

    def flags(self):
        assert self.wram_bank == 1
        return {f'{at:04X}': self.mem[at] for at in FLAG_ADDRESSES}

    def registers(self):
        return dict(A=self.r[7], F=self.f, BC=self.pair(0), DE=self.pair(1), HL=self.pair(2))

    def step(self):
        if self.pc in (0x6695, 0x66C3) and self.bank == 2:
            if len(self.queries) + len(self.columns) >= self.limit:
                raise SearchLimit('lookup/mask budget')
            if self.pc == 0x6695:
                assert not self.query_pending
                self.queries.append(dict(x=self.pair(0), y=self.pair(1), beforeFlags=self.flags()))
                self.query_pending = True
            else:
                assert not self.column_pending
                self.columns.append(dict(shape=self.r[7], x=self.pair(0), y=self.pair(1)))
                self.column_pending = True
        if self.pc == 0x6698 and self.bank == 2:
            assert self.query_pending
            self.queries[-1]['rawWord'] = self.pair(2)
        if self.pc in (0x663B, 0x6656, 0x6670, 0x668C) and self.bank == 2:
            assert self.query_pending
            self.queries[-1].update(resultClass=self.r[7], flags=self.flags(),
                                    returnFlags=self.f, nativeReturnAddress=self.previous_pc)
            self.query_pending = False
        if self.pc == 0x6684 and self.bank == 2:
            assert self.column_pending
            self.columns[-1].update(returned=self.registers(), hit=not bool(self.f & 128))
            self.column_pending = False
        previous = self.pc
        super().step()
        self.previous_pc = previous


def run_original(rom, wram, x, y, plane, limit=512):
    cpu = VerticalCpu(rom, wram, limit)
    cpu.write_mem(0x2150, 2)
    cpu.mem[0xFF8B] = 2
    cpu.set_pair(0, x); cpu.set_pair(1, y); cpu.r[7] = plane
    cpu.pc = 0x6619; cpu.sp = 0xFFDC
    cpu.mem[cpu.sp:cpu.sp + 2] = (0x412E).to_bytes(2, 'little')
    try:
        while cpu.pc != 0x412E:
            assert cpu.executed < 500000, ('instruction bound', hex(cpu.pc))
            cpu.step()
        assert cpu.bank == 2 and cpu.wram_bank == 1 and cpu.sp == 0xFFDE
        assert not cpu.query_pending and not cpu.column_pending
        result = dict(returned=cpu.registers(), returnedFlags=cpu.flags(),
                      planeLatch=cpu.mem[0xD7D0], bounded=True)
    except SearchLimit:
        result = dict(bounded=False)
    return dict(**result, instructions=cpu.executed, queries=cpu.queries, columns=cpu.columns)


def compare_model(rom, wram, x, y, plane, result, limit):
    try:
        model = Collision(rom).vertical(wram, x, y, plane, limit)
    except ValueError as error:
        assert not result['bounded'] and 'bound' in str(error), (error, result)
        return
    assert result['bounded']
    for name in ('A', 'BC', 'DE', 'HL'):
        assert model[name] == result['returned'][name], (name, x, y, plane, model, result)
    assert model['flags'] == result['returnedFlags']
    assert model['D7D0'] == result['planeLatch']
    assert len(model['queries']) == len(result['queries']) and len(model['columns']) == len(result['columns'])
    for expected, actual in zip(result['queries'], model['queries']):
        assert (expected['x'], expected['y'], expected['rawWord'], expected['resultClass']) == (
            actual['inputX'], actual['inputY'], actual['word'], actual['resultClass'])
        assert actual['matchesInitialMap']
    for expected, actual in zip(result['columns'], model['columns']):
        assert expected['shape'] == actual['shape'] and expected['hit'] == actual['hit']
        for name in ('A', 'F', 'DE', 'HL'):
            assert expected['returned'][name] == actual[name]


def initial_wram(rom, level, height_reduction=0):
    base = 0x3610 + level * 40
    width, height = u16(rom, base + 4), u16(rom, base + 2)
    assert width and height and height_reduction < height * 16
    wram = bytearray(32768)
    wram[0x9AB:0x9AD] = width.to_bytes(2, 'little')
    wram[0x9B0:0x9B3] = rom[base + 36:base + 39]
    wram[0x9B3] = level
    wram[0x9CE:0x9D0] = (width * 16 - 1).to_bytes(2, 'little')
    wram[0x9D0:0x9D2] = (height * 16 - 1 - height_reduction).to_bytes(2, 'little')
    wram[0x1812:0x1814] = height_reduction.to_bytes(2, 'little')
    for i, offset in enumerate((27, 30)):
        _, decoded, _ = compressed(rom, base + offset)
        wram[(6 + i) * 4096:(6 + i) * 4096 + len(decoded)] = decoded
    return wram, width, height


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--rom', type=Path)
    parser.add_argument('--output', type=Path, default=ROOT/'TestOutput/gbc-thps3-vertical-collision')
    parser.add_argument('--golden', type=Path)
    args = parser.parse_args()
    args.rom = args.rom or gbc_rom(_DEFAULT_BUILD)
    rom = args.rom.read_bytes(); stamp = args.rom.stat().st_mtime_ns
    assert sha(rom) == SHA and len(rom) == 1048576
    native = []
    folder = ROOT/'TestOutput/gbc-bizhawk/thps3-collision-solver-return-01'
    for row, regs, wram, stem in captures(folder, 0x412E, allow_other_banks=True):
        x, y, plane = u16(wram, 0x179D), u16(wram, 0x17A0), wram[0x17A6]
        result = run_original(rom, wram, x, y, plane)
        assert result['bounded'] and all(result['returned'][name] == regs[name] for name in ('A', 'F', 'BC', 'DE', 'HL'))
        assert result['returnedFlags'] == {f'{at:04X}': wram[at - 0xC000] for at in FLAG_ADDRESSES}
        compare_model(rom, wram, x, y, plane, result, 512)
        native.append(dict(name=f"native-{row['frame']}", level=wram[0x9B3], x=x, y=y, plane=plane,
                           heightReduction=u16(wram, 0x1812), limit=512, **result,
                           evidence=dict(path=str(stem), wramSha256=sha(wram))))
    assert len(native) == 5
    cases = []
    model = Collision(rom)
    for level in range(9):
        wram, width, height = initial_wram(rom, level)
        owners = {}
        for y in range(0, height * 16, 8):
            for x in range(0, width * 16, 8):
                item = model.query(wram, x, y)
                owners.setdefault((item['shape'], item['plane']), (x, y))
        coordinates = [(f"class-{shape:02X}-plane-{plane}-column-{column}", x + 64 + column,
                        y + 64, plane, 0) for (shape, plane), (x, y) in sorted(owners.items()) for column in (0, 3, 7)]
        coordinates += [(f"edge-{i}", x, y, plane, reduction) for i, (x, y, plane, reduction) in enumerate([
            (0, 0, 0, 0), (63, 63, 0, 0), (64, 64, 0, 0), (65535, 65535, 255, 0),
            (32767, 32767, 3, 0), (32768, 32768, 0, 0), (128, 128, 0xFC, 0),
            (width * 16 + 64, height * 16 + 64, 0, 0), (128, 128, 0, 8)])]
        for name, x, y, plane, reduction in coordinates:
            selected = wram if reduction == 0 else initial_wram(rom, level, reduction)[0]
            limit = 128
            result = run_original(rom, selected, x, y, plane, limit)
            compare_model(rom, selected, x, y, plane, result, limit)
            cases.append(dict(name=f"level-{level}-{name}", level=level, x=x, y=y, plane=plane,
                              heightReduction=reduction, limit=limit, **result))
        print(json.dumps(dict(level=level, classes=len(owners), cases=len(cases))), flush=True)
    assert args.rom.read_bytes() == rom and args.rom.stat().st_mtime_ns == stamp
    report = dict(schemaVersion=1, romSha256=SHA, originalsUnchanged=True,
                  expectedValueProvenance='Original ROM instruction results; five retained natural native returns also match every exposed register and sticky flag. Model transcription is checked independently.',
                  native=native, source=cases, totals=dict(nativeCases=len(native), sourceCases=len(cases),
                  bounded=sum(row['bounded'] for row in cases), rejected=sum(not row['bounded'] for row in cases),
                  instructions=sum(row['instructions'] for row in native + cases),
                  returnedClasses=dict(sorted(Counter(row['returned']['A'] for row in cases if row['bounded']).items()))))
    args.output.mkdir(parents=True, exist_ok=True)
    (args.output/'source-comparison.json').write_text(json.dumps(report, indent=2)+'\n')
    if args.golden:
        args.golden.parent.mkdir(parents=True, exist_ok=True)
        args.golden.write_text(json.dumps(report, indent=2)+'\n')
    print(json.dumps(report['totals']), flush=True)


if __name__ == '__main__':
    main()

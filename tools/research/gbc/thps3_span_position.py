"""Execute original THPS3 58F2 span-position math and retain portable expectations.

This is an untimed original-instruction oracle, not a replacement game loop.
The separate semantic calculation is checked against original results. Existing
native anchor outputs supply additional inputs, not native 58F2 observations.
"""
from __future__ import annotations

import argparse
from collections import Counter
import json
from pathlib import Path
from gbc_sample_paths import build_dir

from thps3_sprite_timeline import MappedCpu, sha
from thps3_static_census import SHA, excerpt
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
TABLE_OFFSET = 4 * 16384


def calculate(rom, x, y, anchor_x, anchor_y, span, orientation):
    dx = (x - anchor_x) & 65535
    dy = (y - 13 - anchor_y) & 65535
    negative_x = bool(dx & 32768)
    magnitude_x = (-dx if negative_x else dx) & 65535
    magnitude_y = 0 if dy & 32768 else dy
    a, b = magnitude_x, magnitude_y
    while a and b and (a > 255 or b > 255):
        a >>= 1
        b >>= 1
    while a and b and (a > 128 or b > 128):
        a >>= 1
        b >>= 1
    source = None
    if not a:
        quarter = 0
        angle = 512
    elif not b:
        quarter = 256
        angle = 768 if negative_x else 256
    else:
        source = 0x4000 + (a - 1) * 128 + b - 1
        quarter = rom[TABLE_OFFSET + source - 0x4000]
        angle = 512 + quarter if negative_x else 512 - quarter
    oriented = ((angle - 512) if orientation else (512 - angle)) & 65535
    return dict(deltaX=dx, deltaY=dy, magnitudeX=magnitude_x, magnitudeY=magnitude_y,
                negativeX=negative_x, reducedX=a, reducedY=b,
                lookupAddress=source, tableValue=quarter if source is not None else None,
                rawAngle=angle, orientedAngle=oriented, position=oriented * span & 65535)


def original(rom, values):
    x, y, anchor_x, anchor_y, span, orientation = values
    cpu = MappedCpu(rom)
    cpu.write_mem(0x2150, 2)
    cpu.mem[0xFF8B] = 2
    for at, value in ((0xD79D, x), (0xD7A0, y), (0xD7BC, anchor_x), (0xD7BE, anchor_y)):
        cpu.mem[at:at+2] = value.to_bytes(2, 'little')
    cpu.mem[0xD7BA] = span
    cpu.mem[0xD7BB] = orientation
    cpu.mem[0xD7C0:0xD7C2] = bytes.fromhex('a55a')
    cpu.pc = 0x58F2
    cpu.sp = 0xFFDC
    cpu.mem[cpu.sp:cpu.sp+2] = (0x3FFF).to_bytes(2, 'little')
    observed = dict(lookupAddress=None, tableValue=None)
    while cpu.pc != 0x3FFF:
        assert cpu.executed < 4096, hex(cpu.pc)
        if cpu.pc == 0x12BA:
            observed.update(magnitudeX=cpu.pair(1), magnitudeY=cpu.pair(0), negativeX=bool(cpu.pair(2) & 128))
        elif cpu.pc == 0x1331:
            assert cpu.bank == 4
            observed.update(lookupAddress=cpu.pair(1), tableValue=cpu.mem[cpu.pair(1)])
        elif cpu.pc == 0x58DB:
            observed['rawAngle'] = cpu.pair(1)
        elif cpu.pc == 0x58F8:
            observed['orientedAngle'] = cpu.pair(2)
        cpu.step()
    assert cpu.bank == cpu.mem[0xFF8B] == 2 and cpu.sp == 0xFFDE
    observed['position'] = int.from_bytes(cpu.mem[0xD7C0:0xD7C2], 'little')
    observed['registers'] = [cpu.r[7], cpu.f, cpu.pair(0), cpu.pair(1), cpu.pair(2)]
    assert all(at in (0xD7C0, 0xD7C1, 0xFF8B) or 0xFFD0 <= at <= 0xFFDD for at, _ in cpu.writes)
    expected = calculate(rom, *values)
    for name, value in observed.items():
        if name != 'registers':
            assert value == expected[name], (values, name, value, expected[name])
    return observed, cpu.executed


def original_anchor(rom, shape, x, y):
    cpu = MappedCpu(rom)
    cpu.write_mem(0x2150, 2)
    cpu.mem[0xFF8B] = 2
    cpu.r[7] = shape
    cpu.set_pair(0, x); cpu.set_pair(1, y)
    cpu.pc = 0x584A; cpu.sp = 0xFFDC
    cpu.mem[cpu.sp:cpu.sp+2] = (0x3FFF).to_bytes(2, 'little')
    while cpu.pc != 0x3FFF:
        assert cpu.executed < 4096
        cpu.step()
    return bytes(cpu.mem[0xD7B9:0xD7C0]), cpu.executed


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--rom', type=Path)
    parser.add_argument('--output', type=Path, default=ROOT/'TestOutput/gbc-thps3-span-position')
    parser.add_argument('--golden', type=Path)
    args = parser.parse_args()
    args.rom = args.rom or gbc_rom(_DEFAULT_BUILD)
    rom = args.rom.read_bytes()
    assert len(rom) == 1048576 and sha(rom) == SHA
    cases = []
    seen = set()
    def add(kind, values):
        if values not in seen:
            seen.add(values)
            cases.append((kind, values))
    # Every authored lookup-table byte is executed by the original consumer.
    for dx in range(1, 129):
        for dy in range(1, 129):
            add('table', (dx + 1024, dy + 1037, 1024, 1024, 72, 0))
    # Axis, sign, truncation and 16-bit wrap boundaries for all six families.
    edges = (0, 1, 2, 7, 13, 127, 128, 129, 255, 256, 257, 32767, 32768, 32769, 65535)
    for span in (32, 48, 72):
        for orientation in (0, 1):
            for dx in edges:
                for dy in edges:
                    add('boundary', ((65530 + dx) & 65535, (65530 + 13 + dy) & 65535,
                                     65530, 65530, span, orientation))
    # Preserve the provenance boundary: these are source executions seeded from
    # retained native anchor/actor bytes, not newly observed native math calls.
    native_inputs = []
    native_root = ROOT/'TestOutput/gbc-bizhawk/thps3-collision-controlled-01'
    for path in sorted(native_root.glob('anchor-*/return_wram.bin')):
        raw = path.read_bytes()
        word = lambda at: int.from_bytes(raw[at-0xC000:at-0xC000+2], 'little')
        values = (word(0xD79D), word(0xD7A0), word(0xD7BC), word(0xD7BE), raw[0x17BA], raw[0x17BB])
        add('retainedAnchorInput', values)
        native_inputs.append(dict(path=path.relative_to(ROOT).as_posix(), sha256=sha(raw), inputs=values))
    assert len(native_inputs) == 12
    records = []
    instructions = 0
    lookup_addresses = set()
    for kind, values in cases:
        result, count = original(rom, values)
        instructions += count
        if result['lookupAddress'] is not None:
            lookup_addresses.add(result['lookupAddress'])
        records.append([kind, list(values), result['magnitudeX'], result['magnitudeY'],
                        result['negativeX'], result['lookupAddress'], result['tableValue'],
                        result['rawAngle'], result['orientedAngle'], result['position'], result['registers']])
    assert len(lookup_addresses) == 16384
    sources = []
    for name, start, end in (('math', 0x12BA, 0x1358), ('spanPosition', 0x98D8, 0x9965),
                              ('lookupTable', TABLE_OFFSET, TABLE_OFFSET + 16384)):
        sources.append(dict(role=name, romOffset=start, bytes=end-start, sha256=sha(rom[start:end])))
    vertical = json.loads((ROOT/'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps3VerticalCollision.json').read_text())
    vertical_cases = []
    for level in range(9):
        search = next(row for row in vertical['source'] if row['level'] == level and row['bounded']
                      and 0x10 <= row['returned']['A'] <= 0x35)
        returned = search['returned']
        anchor, count = original_anchor(rom, returned['A'], returned['BC'], returned['DE'])
        instructions += count
        values = (search['x'], search['y'], int.from_bytes(anchor[3:5], 'little'),
                  int.from_bytes(anchor[5:7], 'little'), anchor[1], anchor[2])
        result, count = original(rom, values)
        instructions += count
        vertical_cases.append(dict(searchInput={key: search[key] for key in ('level','x','y','plane','heightReduction','limit')},
                                   anchorHex=anchor.hex(), inputs=values, result=result))
    golden = dict(schemaVersion=1, sourceSha256=SHA,
        expectationPolicy='Original unmodified 58F2 instructions; separate semantic calculation checked against them. Retained native anchors are inputs only; no native 58F2 return or frame timing claim.',
        fields=['kind','inputs(x,y,anchorX,anchorY,span,orientation)','magnitudeX','magnitudeY','negativeX',
                'lookupAddress','tableValue','rawAngle','orientedAngle','position','registers(A,F,BC,DE,HL)'],
        sources=sources, retainedAnchorInputs=native_inputs, verticalCases=vertical_cases, cases=records)
    args.output.mkdir(parents=True, exist_ok=True)
    if args.golden:
        args.golden.parent.mkdir(parents=True, exist_ok=True)
        args.golden.write_text(json.dumps(golden, separators=(',', ':'))+'\n', encoding='utf-8')
    for name, start, end in (('span-position', 0x98D8, 0x9965), ('angle-lookup', 0x12BA, 0x1358)):
        (args.output/(name+'.txt')).write_text(excerpt(rom, start, end), encoding='utf-8')
    report = dict(cases=len(records), caseKinds=dict(Counter(kind for kind, _ in cases)),
                  instructions=instructions, originalTableReads=len(lookup_addresses), verticalCases=len(vertical_cases), sources=sources,
                  originalRomUnchanged=sha(args.rom.read_bytes()) == SHA)
    (args.output/'source-comparison.json').write_text(json.dumps(report, indent=2)+'\n', encoding='utf-8')
    print(json.dumps(report))


if __name__ == '__main__':
    main()

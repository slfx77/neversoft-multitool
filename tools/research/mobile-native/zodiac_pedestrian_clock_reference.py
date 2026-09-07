#!/usr/bin/env python3
"""Original-byte Zodiac 12-byte pedestrian clip clock and authored configs.

Never executes game code. Literal cursor updates are independently compared to
a cycle formula for every authored clip. Placement records preserve source
selectors and XYZ without claiming simultaneous spawning or gameplay motion.
"""
import argparse
from collections import Counter
import hashlib
import json
from pathlib import Path
import struct

import capstone
from inspect_zodiac_lvc import zodiac_contents, lvc_members, decode_lvc
from inspect_zodiac_native import arm_resource, ARM_SHA, NAMES
from inspect_zodiac_pedestrian_bank import BANK_SHA
from inspect_zodiac_raster_origin import veneer


def sha(data):
    return hashlib.sha256(data).hexdigest()


def i32(value):
    return (value + (1 << 31)) % (1 << 32) - (1 << 31)


def advance(cursor, step, count, restart):
    if count == 0:
        return cursor, False
    cursor = i32(cursor + step)
    crossed = cursor >> 8 >= count
    if crossed:
        cursor = i32(((cursor >> 8) - count + restart) << 8)
    return cursor, crossed


def formula(at, step, count, restart):
    """Authored steps are positive and below256: one exact first/loop cycle."""
    assert 0 < step < 256 and 0 <= restart < count
    first = (count * 256 + step - 1) // step
    if at < first:
        return at * step, False
    period = ((count - restart) * 256 + step - 1) // step
    phase = (at - first) % period
    return (restart << 8) + phase * step, phase == 0


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--catalog', type=Path, default=Path('Sample/Builds/mobile-catalog.json'))
    parser.add_argument('--census', type=Path, default=Path('output/mobile-zodiac-pedestrian-bank/census.json'))
    parser.add_argument('--output', type=Path, default=Path('output/mobile-zodiac-pedestrian-clock-reference'))
    args = parser.parse_args()
    contents = zodiac_contents(args.catalog)
    arm, _, _ = arm_resource(next(contents.rglob('*.prc')).read_bytes())
    bank = next(decode_lvc(raw)[0] for name, _, raw in lvc_members(contents) if name == 'peddata.lvc')
    assert sha(arm) == ARM_SHA and sha(bank) == BANK_SHA
    census = json.loads(args.census.read_text())
    assert census['armSha256'] == ARM_SHA and census['bankSha256'] == BANK_SHA
    word = lambda at: struct.unpack_from('<I', arm, at)[0]
    assert veneer(arm, 0x13664) == 0x8ea99
    assert veneer(arm, 0x13240) == 0x8eb01
    assert veneer(arm, 0x142f0) == 0x7ff71
    assert word(0x119cc) == 0xa39d0
    literals = {word(at): at for at in range(0x62258, 0x622d4, 4)}
    assert sorted(literals) == list(range(0x9b8f4, 0x9bbdc, 24))
    raw_configs = [struct.unpack_from('<6I', arm, at) for at in sorted(literals)]
    tables = {table['tableOffset']: table for table in census['tables']}
    pool_starts = sorted({pointer for config in raw_configs for pointer in config[:2]})
    physical = {frame['offset']: frame['index'] for frame in census['frames']}
    configs, comparisons, intervals = [], 0, 0
    for index, (at, fields) in enumerate(zip(sorted(literals), raw_configs)):
        table = tables[fields[0]]
        end = min(pointer for pointer in pool_starts if pointer > fields[1])
        assert (end - fields[1]) % 12 == 0
        clips = []
        for clip_index, clip_at in enumerate(range(fields[1], end, 12)):
            step, first, count, restart, flags = struct.unpack_from('<4hI', arm, clip_at)
            assert 0 <= first < len(table['frameOffsets']) and 0 < count <= len(table['frameOffsets']) - first
            assert 0 <= restart < count and flags in (0, 0x10000000)
            cursor, crossed, samples = 0, False, []
            limit = (count * 256 + step - 1) // step + 3 * (((count - restart) * 256 + step - 1) // step) + 2
            for update in range(limit + 1):
                assert (cursor, crossed) == formula(update, step, count, restart)
                reference = first + (cursor >> 8)
                source_offset = table['frameOffsets'][reference]
                samples.append(dict(update=update, cursor=cursor, crossedEnd=crossed,
                                    tick=cursor >> 8, frameReference=reference,
                                    physicalFrame=physical[source_offset], frameOffset=source_offset))
                cursor, crossed = advance(cursor, step, count, restart)
                comparisons += 1
            clips.append(dict(index=clip_index, offset=clip_at, rawHex=arm[clip_at:clip_at + 12].hex(),
                              step=step, first=first, count=count, restart=restart, drawFlags=flags, samples=samples))
            intervals += count
        configs.append(dict(index=index, offset=at, literalOffset=literals[at], rawHex=arm[at:at + 24].hex(),
                            rawWords=list(fields), frameTableIndex=table['index'], paletteIndex=fields[2], clips=clips))
    assert sum(len(config['clips']) for config in configs) == 236
    levels = []
    all_headers = [word(0xa39d0 + i * 60 + 52) for i in range(9)]
    all_pointers = [word(header + at) for header in all_headers for at in range(8, 48, 4)]
    for index, header in enumerate(all_headers):
        start = word(header + 40)
        end = min([len(arm)] + [pointer for pointer in all_pointers if pointer > start])
        at, records = start, []
        while True:
            assert at + 36 <= end and len(records) < 4096
            config = word(at + 32)
            if config == 0:
                break
            assert config in literals
            xyz = struct.unpack_from('<3h', arm, at + 20)
            records.append(dict(index=len(records), offset=at, rawHex=arm[at:at + 36].hex(),
                                configIndex=(config - 0x9b8f4) // 24, configOffset=config,
                                selectorByte1=arm[at + 1], selectorHalfword8=struct.unpack_from('<H', arm, at + 8)[0],
                                storedXYZ=list(xyz), rawXYZ=[value << 8 for value in xyz], word28=word(at + 28)))
            at += 36
        levels.append(dict(index=index, name=NAMES[index], parentOffset=0xa39d0 + index * 60, headerOffset=header,
                           tableOffset=start, terminalOffset=at, terminalHex=arm[at:at + 36].hex(),
                           rawHex=arm[start:at + 36].hex(), records=records))
    proofs = []
    args.output.mkdir(parents=True, exist_ok=True)
    for name, start, end, mode in [
        ('clock-constructor-selector', 0x7feb4, 0x7ffd4, capstone.CS_MODE_THUMB),
        ('config-frame-lookup', 0x8d2e0, 0x8d390, capstone.CS_MODE_THUMB),
        ('sprite-object-submit', 0x8ea98, 0x8eb54, capstone.CS_MODE_THUMB),
        ('placement-loader', 0x118c4, 0x119d0, capstone.CS_MODE_ARM),
        ('placement-constructor', 0x15180, 0x152dc, capstone.CS_MODE_ARM),
        ('stored-xyz-conversion', 0x46d0, 0x4738, capstone.CS_MODE_ARM),
        ('state-dependent-clip-selector', 0x14164, 0x142f0, capstone.CS_MODE_ARM),
    ]:
        decoder = capstone.Cs(capstone.CS_ARCH_ARM, mode); decoder.skipdata = True
        (args.output / (name + '.txt')).write_text('\n'.join(
            f'{item.address:08x} {item.mnemonic} {item.op_str}' for item in decoder.disasm(arm[start:end], start)) + '\n')
        proofs.append(dict(name=name, offset=start, end=end, sha256=sha(arm[start:end])))
    report = dict(armSha256=ARM_SHA, bankSha256=BANK_SHA, proofs=proofs, configs=configs, levels=levels,
                  clips=sum(len(config['clips']) for config in configs), clockComparisons=comparisons,
                  clipFrameReferences=intervals, placements=sum(len(level['records']) for level in levels),
                  authoredSteps=dict(Counter(clip['step'] for config in configs for clip in config['clips'])),
                  policy='Separate 2D signed-step 8.8 cursor; single endpoint adjustment drops fractional overshoot. Explicit update units, no FPS. Scene records retain selectors and XYZ; no claim all spawn together or constructor clip0 remains selected.')
    (args.output / 'reference.json').write_text(json.dumps(report, separators=(',', ':')) + '\n')
    print(json.dumps({key: value for key, value in report.items() if key not in ('configs', 'levels', 'proofs')}, indent=2))
    print('level records', [(level['name'], len(level['records'])) for level in levels])


if __name__ == '__main__':
    main()

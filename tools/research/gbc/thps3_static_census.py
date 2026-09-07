#!/usr/bin/env python3
"""Reproduce the initial THPS3 GBC static loader/audio census, without execution.

Code reached by direct control flow is distinct from raw opcode/pointer patterns.
Indirect flow and cross-bank calls are retained as unresolved; this is not a
whole-ROM code/data partition and does not claim a decoded asset inventory.
"""
import argparse
import hashlib
import json
from pathlib import Path
import re
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / 'reverse-engineering' / 'gbc'))
import gbc_disasm as gb

SHA = '1320a14ccfcd0e36a578620ea943da13655f85ed2a99f31eb96bd43b7bde57ec'


def walk(rom, roots, bank):
    seen, pending, unresolved = {}, list(roots), []
    def resolve(address):
        if 0 <= address < 0x4000:
            return address
        if bank != 0 and 0x4000 <= address < 0x8000:
            return gb.rom_offset(bank, address)
        return None
    while pending:
        offset = pending.pop()
        if offset in seen:
            continue
        try:
            ins = gb.decode(rom, offset)
        except ValueError:
            unresolved.append({'offset': offset, 'reason': 'unreadable instruction'})
            continue
        seen[offset] = ins
        if ins.branch_target is not None:
            target = resolve(ins.branch_target)
            if target is not None:
                pending.append(target)
            else:
                unresolved.append({'offset': offset, 'reason': 'unresolved target bank or non-ROM target',
                                   'cpu_target': ins.branch_target})
        if ins.flow in ('invalid', 'indirect'):
            unresolved.append({'offset': offset, 'reason': ins.flow})
            continue
        if ins.flow in ('return', 'jump') and not ins.conditional:
            continue
        # HALT and STOP can resume. Preserve their instruction boundary, do not
        # pretend the static walker knows interrupt/power/speed-switch timing.
        if (offset + ins.size) // 0x4000 == offset // 0x4000:
            pending.append(offset + ins.size)
    return seen, unresolved


def excerpt(rom, start, end):
    lines = []
    while start < end:
        ins = gb.decode(rom, start)
        lines.append(ins.text())
        start += ins.size
    return '\n'.join(lines) + '\n'


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('rom')
    parser.add_argument('--output', type=Path, default=Path('TestOutput/gbc-thps3'))
    args = parser.parse_args()
    rom, member = gb.load(args.rom)
    assert hashlib.sha256(rom).hexdigest() == SHA, 'Unverified THPS3 ROM'
    out = args.output
    out.mkdir(parents=True, exist_ok=True)
    fixed, unresolved = walk(rom, [0x100, 0x40, 0x48, 0x50, 0x58, 0x60], 0)
    # Four jump veneers at 3D:4000/4003/4006/4009; 4000 and 4009 are
    # explicitly selected by fixed startup 2196..21B7, and all four are
    # retained as audio-driver inspection roots, not claimed runtime calls.
    audio, audio_unresolved = walk(rom, [0xf4000, 0xf4003, 0xf4006, 0xf4009], 0x3d)
    regions = {'startup.txt': (0x58e, 0x6c3), 'decompress.txt': (0xe17, 0xea4),
               'bitmap-loader.txt': (0xdba, 0xe17), 'graphics-dma.txt': (0xc94, 0xd17),
               'wave-stream.txt': (0x95e, 0x9f7), 'audio-selector.txt': (0x2196, 0x2265),
               'audio-driver-init.txt': (0xf45ee, 0xf47bf), 'helpers.txt': (0x40, 0x100)}
    for name, (start, end) in regions.items():
        (out / name).write_text(excerpt(rom, start, end))
    (out / 'fixed-direct-flow.txt').write_text(''.join(ins.text() + '\n' for ins in sorted(fixed.values(), key=lambda x: x.offset)))
    (out / 'audio-direct-flow.txt').write_text(''.join(ins.text() + '\n' for ins in sorted(audio.values(), key=lambda x: x.offset)))
    calls = {}
    for ins in fixed.values():
        if (ins.flow == 'call' or ins.mnemonic == 'JP') and ins.branch_target is not None:
            calls.setdefault(f'{ins.branch_target:04X}', []).append(ins.record())
    def sites(predicate, instructions):
        return [ins.record() for ins in sorted(instructions.values(), key=lambda x: x.offset) if predicate(ins)]
    writes = lambda i: i.memory_access == 'write' and i.memory_target is not None
    strings = []
    for match in re.finditer(rb'[ -~]{8,}', rom):
        value = match.group().decode('ascii')
        if any(term in value.lower() for term in ('hawk', 'hotgen', 'music', 'sound', 'activision', 'level', 'credits')):
            address = gb.cpu_address(match.start())
            pattern = address.to_bytes(2, 'little')
            raw_sites = [i for i in range(len(rom) - 1) if rom[i:i + 2] == pattern and i % 0x4000 != 0x3fff]
            strings.append({'offset': match.start(), 'bank': match.start() // 0x4000,
                            'address': address, 'text': value,
                            'raw_u16_address_occurrences_not_proven_consumers': raw_sites})
    descriptor = rom[0x587:0x58e]
    records = []
    for start in (0, 3):
        bank = descriptor[start]
        address = int.from_bytes(descriptor[start + 1:start + 3], 'little')
        records.append({'bank': bank, 'address': address, 'offset': gb.rom_offset(bank, address)})
    report = {'schema_version': 1, 'rom_member': member, 'header': gb.header(rom),
              'scope': 'Static initial census; no execution and no whole-ROM code/data or asset completeness claim',
              'entry': {'offset': 0x101, 'target': 0x58e},
              'fixed_traversal_roots': [0x100, 0x40, 0x48, 0x50, 0x58, 0x60],
              'root_policy': 'Header entry and hardware interrupt vectors, including vectors not yet proven enabled',
              'fixed_direct_flow_instructions': len(fixed), 'fixed_unresolved': unresolved,
              'audio_driver_direct_flow_instructions': len(audio), 'audio_unresolved': audio_unresolved,
              'bank_switches_from_direct_fixed_flow': sites(lambda i: writes(i) and 0x2000 <= i.memory_target < 0x4000, fixed),
              'audio_register_writes_from_driver_flow': sites(lambda i: writes(i) and 0xff10 <= i.memory_target < 0xff40, audio),
              'graphics_dma_writes_from_fixed_flow': sites(lambda i: writes(i) and 0xff51 <= i.memory_target <= 0xff55, fixed),
              'loader_calls': {key: calls.get(key, []) for key in ('0DBA', '0E17', '0E2A', '2196', '21EA', '21C6', '005B', '0064', '008F')},
              'non_cgb_fallback_bitmap_descriptor': {'offset': 0x587, 'raw': descriptor.hex(), 'streams': records,
                                            'selection': '06AD..06B5: only when boot model flag FF89 differs from 11 hex',
                                            'trailing_byte_to_C600': descriptor[6]},
              'audio_source_tables': [{'bank': 0x3d, 'address': 0x485a, 'offset': 0xf485a,
                                       'selector_stride': 14, 'consumer_offset': 0xf45ee,
                                       'record_count': None, 'note': 'Native E selector times 14; extent not yet proven'},
                                      {'bank': 0x3d, 'address': 0x4a1a, 'offset': 0xf4a1a,
                                       'selector_stride': 2, 'consumer_offset': 0xf404b,
                                       'record_count': None, 'note': 'Native byte selector times 2; extent not yet proven'},
                                      {'bank': 0, 'address': 0x2140, 'offset': 0x2140,
                                       'selector_stride': 2, 'consumer_offset': 0x21f8,
                                       'record_count': None, 'note': 'Flags plus sound index queue source; extent not yet proven'}],
              'strings': strings}
    (out / 'census.json').write_text(json.dumps(report, indent=2) + '\n')
    print(json.dumps({'fixed_instructions': len(fixed), 'audio_instructions': len(audio),
                      'fixed_unresolved': len(unresolved), 'audio_unresolved': len(audio_unresolved),
                      'startup_streams': records, 'output': str(out)}, indent=2))


if __name__ == '__main__':
    main()

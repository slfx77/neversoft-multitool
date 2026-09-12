"""Bounded source call graph from THPS3 level task roots to map-copy consumers.

Both conditional branches are retained. Fixed-bank calls are external leaves;
this does not execute task scheduling or establish natural branch reachability.
"""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path

from thps3_static_census import SHA, gb
from thps3_vertical_collision import ROM


def sha(data):
    return hashlib.sha256(data).hexdigest()


def source(rom, bank, address, count):
    offset = address if bank == 0 else bank * 16384 + address - 0x4000
    raw = rom[offset:offset + count]
    assert len(raw) == count
    return dict(bank=bank, address=address, romOffset=offset, bytes=count,
                sha256=sha(raw), hex=raw.hex())


def walk(rom, root):
    pending = [root]
    seen, external, unresolved, spawned = {}, [], [], []
    while pending:
        address = pending.pop()
        if address in seen:
            continue
        assert 0x4000 <= address < 0x8000
        ins = gb.decode(rom, 0x8000 + address)
        seen[address] = ins
        assert len(seen) <= 8192, 'Bounded task graph exceeds its instruction limit'
        opcode = rom[ins.offset]
        # Inline RST00 tables require a proven selector extent. They must not
        # be decoded as instructions merely because the dispatch returns.
        if opcode == 0xC7 or ins.flow in ('indirect', 'invalid'):
            unresolved.append(dict(address=address, reason='inlineDispatch' if opcode == 0xC7 else ins.flow))
            continue
        if ins.branch_target is not None:
            target = ins.branch_target
            if 0x4000 <= target < 0x8000:
                pending.append(target)
            elif target < 0x4000:
                external.append(dict(address=address, target=target, flow=ins.flow,
                                     conditional=ins.conditional))
                # Original allocator1468 stores C as code bank, B as a raw
                # task parameter and HL as saved entry. Only this literal
                # three-instruction argument chain adds a spawned root.
                before = rom[ins.offset - 7:ins.offset]
                if target == 0x1468 and len(before) == 7 and before[0] == 0x21 and before[3] == 0x0E and before[5] == 0x06:
                    assert all(at in seen and seen[at].size == size
                               for at, size in ((address - 7, 3), (address - 4, 2), (address - 2, 2)))
                    assert before[4] == 3
                    spawned_entry = int.from_bytes(before[1:3], 'little')
                    assert 0x4000 <= spawned_entry < 0x8000
                    spawned.append(dict(address=address, entry=spawned_entry, bank=before[4], taskParameterB=before[6],
                                        selector=source(rom, 3, address - 7, 10)))
                    pending.append(spawned_entry)
            else:
                unresolved.append(dict(address=address, reason='nonRomTarget', target=target))
        if ins.flow in ('return', 'jump') and not ins.conditional:
            continue
        if address + ins.size < 0x8000:
            pending.append(address + ins.size)
    return seen, external, unresolved, spawned


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    assert not args.output.exists(), 'Use a fresh evidence directory'
    original = ROM.stat()
    rom = ROM.read_bytes()
    assert len(rom) == 1048576 and sha(rom) == SHA
    assert rom[0x2B59:0x2B61] == bytes.fromhex('060221162ccdb82b')
    assert rom[0x2B69:0x2B78] == bytes.fromhex('fab7d4fe002810060321312ccdb82b')
    assert rom[0x2BB8:0x2BCA] == bytes.fromhex('fa47db5f8783df4e232a666fb4b1c8c36814')
    tasks, owners = [], {}
    for level in range(9):
        for kind, table, slot, condition in (
                ('primary', 0x2C16, 2, None), ('secondary', 0x2C31, 3, 'D4B7 != 0')):
            pointer = table + level * 3
            bank = rom[pointer]
            entry = int.from_bytes(rom[pointer + 1:pointer + 3], 'little')
            task = dict(level=level, kind=kind, taskParameterB=slot, condition=condition,
                        pointer=source(rom, 0, pointer, 3), bank=bank, entry=entry)
            if bank == entry == 0:
                task.update(null=True, instructions=0, copyCalls=[], externalCalls=[], unresolved=[], spawnedTasks=[])
            else:
                assert bank == 3
                instructions, external, unresolved, spawned = walk(rom, entry)
                copies = []
                for call in external:
                    if call['target'] != 0x34DA:
                        continue
                    at = call['address']
                    binding = dict(**call, source=source(rom, bank, at, 3))
                    previous = instructions.get(at - 3)
                    if previous is not None and rom[previous.offset] == 0x21:
                        descriptor = int.from_bytes(rom[previous.offset + 1:previous.offset + 3], 'little')
                        assert 0x4000 <= descriptor <= 0x7FF6
                        binding['literalDescriptor'] = source(rom, bank, descriptor, 10)
                        binding['selector'] = source(rom, bank, at - 3, 6)
                        owners.setdefault(descriptor, set()).add(level)
                    else:
                        binding['literalDescriptor'] = None
                    copies.append(binding)
                task.update(null=False, instructions=len(instructions), copyCalls=sorted(copies, key=lambda x: x['address']),
                            externalCalls=sorted(external, key=lambda x: (x['address'], x['target'])),
                            unresolved=sorted(unresolved, key=lambda x: x['address']),
                            spawnedTasks=sorted(spawned, key=lambda x: x['address']),
                            instructionSources=[source(rom, bank, at, ins.size) for at, ins in sorted(instructions.items())])
            tasks.append(task)
    raw_sites = [at for at in range(len(rom) - 2)
                 if rom[at:at + 3] in (bytes.fromhex('cdda34'), bytes.fromhex('c3da34'))]
    bound_sites = sorted({0x8000 + row['address'] for task in tasks for row in task['copyCalls']})
    report = dict(schemaVersion=1, romSha256=SHA,
                  scope='Conservative source branch/call reachability from source-selected level tasks; no task execution, timing, native capture or full dispatch closure.',
                  taskSelector=source(rom, 0, 0x2B59, 0x7C - 0x59),
                  indexedSelector=source(rom, 0, 0x2BB8, 0x12),
                  taskAllocator=source(rom, 0, 0x1468, 0x3B),
                  tasks=tasks, rawCopyOpcodeSites=raw_sites, boundCopySites=bound_sites,
                  rawSitesWithoutTaskBinding=sorted(set(raw_sites) - set(bound_sites)),
                  literalOwners=[dict(source=source(rom, 3, address, 10), levels=sorted(levels))
                                 for address, levels in sorted(owners.items())])
    assert ROM.read_bytes() == rom and ROM.stat().st_mtime_ns == original.st_mtime_ns
    args.output.mkdir(parents=True)
    (args.output / '.keep').write_text('Bounded THPS3 level task / dynamic-map-copy source evidence.\n')
    encoded = (json.dumps(report, indent=2) + '\n').encode()
    (args.output / 'bindings.json').write_bytes(encoded)
    print(json.dumps(dict(tasks=len(tasks), nonnullTasks=sum(not task['null'] for task in tasks),
                          rawCopySites=len(raw_sites), boundCopySites=len(bound_sites), literalOwners=len(owners),
                          unresolved=sum(len(task['unresolved']) for task in tasks), reportBytes=len(encoded),
                          reportSha256=sha(encoded))))


if __name__ == '__main__':
    main()

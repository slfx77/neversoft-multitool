#!/usr/bin/env python3
"""Independent original-DTRZ bank selection for all22 roots and three native states.

Uses the separately audited bounded TRG boot command parser and raw PSX object
records. No game or multitool code executes. Mode10 has no inferred mode name.
"""
import argparse
import hashlib
import json
import struct
from pathlib import Path

from inspect_ngage_scene import load, boot_nodes


def sha(data):
    return hashlib.sha256(data).hexdigest()


def bank_objects(data):
    count = struct.unpack_from('<I', data, 8)[0]
    assert count < 4096 and 12 + count * 36 + 4 <= len(data)
    mesh_count = struct.unpack_from('<I', data, 12 + count * 36)[0]
    at = struct.unpack_from('<I', data, 4)[0]
    for _ in range(18):
        tag, = struct.unpack_from('<I', data, at)
        if tag == 0xffffffff: at += 4; break
        length, = struct.unpack_from('<I', data, at + 4); at += 8 + length
        assert at < len(data)
    else: raise ValueError('bounded PSX metadata terminator')
    hashes = struct.unpack_from('<' + 'I' * mesh_count, data, at)
    result = []
    for index in range(count):
        at = 12 + index * 36
        flags, x, y, z = struct.unpack_from('<I3i', data, at)
        mesh, = struct.unpack_from('<H', data, at + 22)
        assert mesh < mesh_count
        result.append(dict(index=index, sourceOffset=at, flags=flags, positionRaw=[x, y, z], meshIndex=mesh, modelChecksum=hashes[mesh]))
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--json', type=Path, default=Path('output/mobile-ngage-startup-staging/NgageStartup.json'))
    args = parser.parse_args()
    native, _, original = load()
    members = {name.casefold(): (name, data) for name, data in original.items()}
    assert len(members) == len(original)
    rows = []
    for name, data in sorted(original.items(), key=lambda x: x[0].casefold()):
        if not name.casefold().endswith('.psx'): continue
        stem = Path(name).stem
        base = stem[:-2] if stem.casefold().endswith(('_2', '_h')) else stem
        trigger = members.get((base + '_t.trg').casefold())
        if not trigger: continue
        boot = boot_nodes(trigger[1])
        states = []
        for players, mode in ((1, 0), (2, 0), (2, 10)):
            use2 = players == 2 and mode != 10 and any(n['type'] == 15 for n in boot)
            nodes = [n for n in boot if n['type'] == (15 if use2 else 4)]
            assert nodes
            bank = ''
            for node in nodes:
                for command in node['commands']:
                    if command['opcode'] == 0x8e: bank = command['operands'][0] + '.psx'
            bank_name, bank_data = members[bank.casefold()] if bank else ('', None)
            states.append(dict(players=players, nativeMode=mode, usesAutoexec2=use2,
                               bootNodeIndices=[node['index'] for node in nodes], bootNodes=nodes, bank=bank,
                               bankMember=bank_name, bankSha256=sha(bank_data) if bank_data else None,
                               bankObjects=bank_objects(bank_data) if bank_data else []))
        rows.append(dict(geometry=name, geometrySha256=sha(data), trigger=trigger[0], triggerSha256=sha(trigger[1]), states=states))
    assert len(rows) == 22
    args.json.parent.mkdir(parents=True, exist_ok=True)
    args.json.write_text(json.dumps(dict(nativeSha256=sha(native), roots=rows), separators=(',', ':')) + '\n')
    print('22 original geometry roots,66 startup-state selections;', args.json)


if __name__ == '__main__':
    main()

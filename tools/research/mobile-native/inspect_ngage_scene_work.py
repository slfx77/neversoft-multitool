#!/usr/bin/env python3
"""Original-byte census of conservative N-Gage scene expansion work; no game execution."""
import argparse
import json
import struct
from pathlib import Path
from inspect_ngage_scene import load, node_ranges, boot_nodes


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--json', type=Path, default=Path('output/mobile-ngage-work-census.json'))
    args = parser.parse_args()
    _, _, originals = load(); counts = {}; members = {n.casefold(): d for n, d in originals.items()}
    for name, data in originals.items():
        if not name.casefold().endswith('.psx'): continue
        assert struct.unpack_from('<I', data)[0] == 0x00020004
        objects = struct.unpack_from('<I', data, 8)[0]; at = 12 + 36 * objects
        meshes = struct.unpack_from('<I', data, at)[0]; costs = []
        for pointer in struct.unpack_from('<' + 'I' * meshes, data, at + 4):
            _, vertices, normals, faces = struct.unpack_from('<4H', data, pointer)
            assert pointer + 28 + 8 * (vertices + normals) <= len(data)
            costs.append(vertices + normals + 2 * faces)
        placed = [costs[struct.unpack_from('<H', data, 12 + 36 * i + 22)[0]] for i in range(objects)]
        counts[name.casefold()] = dict(sourceWork=objects + sum(costs), placedWork=sum(placed),
                                      maximumObjectWork=max(placed, default=0), objects=objects)
    item = counts['items.psx']
    traffic = max(counts[name]['placedWork'] for name in
                  ('c_taxi.psx', 'taxi.psx', 'c_police.psx', 'c_van.psx', 'c_cable.psx', 'c_kart.psx', 'c_mar.psx') if name in counts)
    rows = []
    for name in originals:
        if not name.casefold().endswith('.psx'): continue
        stem = Path(name).stem; level = stem[:-2] if stem.casefold().endswith(('_2', '_h')) else stem
        trigger = members.get((level + '_t.trg').casefold())
        if trigger is None: continue
        boot = boot_nodes(trigger); nodes = len(node_ranges(trigger))
        for players, mode in ((1, 0), (2, 0), (2, 10)):
            kind = 15 if players == 2 and mode != 10 and any(n['type'] == 15 for n in boot) else 4
            bank = ''
            for node in boot:
                if node['type'] != kind: continue
                for command in node['commands']:
                    if command['opcode'] == 0x8e: bank = command['operands'][0].casefold() + '.psx'
            b = counts.get(bank, dict(placedWork=0, maximumObjectWork=0, objects=0))
            work = counts[name.casefold()]['placedWork'] + b['placedWork'] + b['objects'] * item['maximumObjectWork']
            work += nodes * (b['maximumObjectWork'] + item['maximumObjectWork'] + traffic)
            assert work <= 2_000_000
            rows.append(dict(geometry=name, players=players, nativeMode=mode, work=work))
    assert len(rows) == 66
    report = dict(sourceWork=sum(r['sourceWork'] for r in counts.values()), maximumSceneWork=max(r['work'] for r in rows),
                  rawCounts=counts, scenes=rows)
    args.json.parent.mkdir(parents=True, exist_ok=True); args.json.write_text(json.dumps(report, indent=2) + '\n')
    print('source', report['sourceWork'], 'maximum scene', report['maximumSceneWork'])


if __name__ == '__main__':
    main()

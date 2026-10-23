#!/usr/bin/env python3
"""Static source-table and default rotation-order reference for DHJ track placements.

Reads literal short-array bytecode without executing a game class. Preserves
the Java fixed-point shift after each product in bk.c(III)V case zero.
"""
import hashlib
import argparse
import importlib.util
import json
import math
from pathlib import Path
import struct
import zipfile
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402

_spec = importlib.util.spec_from_file_location('game_class_reader', Path(__file__).parents[1] / 'mobile-jamdat/inspect_gamemidlet_media.py')
_module = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(_module)


def literal_table(code):
    r = _module.Reader(code)

    def integer():
        op = r.u1()
        if 2 <= op <= 8:
            return op - 3
        if op == 16:
            return struct.unpack('b', r.take(1))[0]
        if op == 17:
            return struct.unpack('>h', r.take(2))[0]
        raise ValueError(f'nonliteral integer opcode {op}')

    count = integer()
    if count != 1025 or r.take(2) != bytes([188, 9]):
        raise ValueError('expected 1025-element short array')
    values = []
    for index in range(count):
        if r.u1() != 89 or integer() != index:
            raise ValueError('noncontiguous literal index')
        values.append(integer())
        if r.u1() != 86:
            raise ValueError('expected sastore')
    if r.u1() != 179:
        raise ValueError('expected putstatic')
    field = r.u2()
    if r.u1() != 177 or r.position != len(code):
        raise ValueError('unexpected static initializer tail')
    return values, field


def matrix(rotation, table):
    def sine(angle):
        n = angle & 4095
        if n >= 3072: return -table[4096 - n]
        if n >= 2048: return -table[n - 2048]
        if n >= 1024: return table[2048 - n]
        return table[n]

    sx, sy, sz = [sine(n) for n in rotation]
    cx, cy, cz = [-sine(n - 1024) for n in rotation]
    a = cx * cz >> 12
    b = cz * sx >> 12
    c = sy * sz >> 12
    return [[cy * cz >> 12, -(cy * sz >> 12), sy],
            [(b * sy >> 12) + (cx * sz >> 12), a - (c * sx >> 12), -(cy * sx >> 12)],
            [-(a * sy >> 12) + (sx * sz >> 12), b + (c * cx >> 12), cx * cy >> 12]]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--golden', type=Path)
    args = parser.parse_args()
    report = json.loads(Path('output/mobile-dhj-tracks.json').read_text())
    profiles = []
    canonical = None
    for package in report['loaders']:
        with zipfile.ZipFile(mobile_package(package['packageSha256'])) as archive:
            raw = archive.read('da.class')
            _, methods = _module.class_file(raw)
            initializer, = [m for m in methods if m['name'] == '<clinit>' and m['descriptor'] == '()V']
            values, field = literal_table(initializer['code'])
            if canonical is None: canonical = values
            if values != canonical: raise ValueError('different trigonometric table')
            expected = [math.floor(math.sin(i * math.pi / 2048) * 4096 + 0.5) for i in range(1025)]
            if values != expected: raise ValueError('native table differs from rounded quarter-wave sine')
            profiles.append(dict(packageSha256=package['packageSha256'], classSha256=hashlib.sha256(raw).hexdigest(),
                                 placementCallerSha256=hashlib.sha256(archive.read('af.class')).hexdigest(),
                                 transformClassSha256=hashlib.sha256(archive.read('bk.class')).hexdigest(),
                                 methodCodeFileOffset=initializer['codeOffset'], fieldConstantIndex=field,
                                 initializerSha256=hashlib.sha256(initializer['code']).hexdigest()))
    rotations = {}
    tracks = []
    for digest, entry in report['resources'].items():
        cells = []
        for cell in entry['data']['cells']:
            placed = []
            for item in cell['models']:
                rotation = item['rotationRaw']
                basis = matrix(rotation, canonical)
                rotations[tuple(rotation)] = basis
                world = [item['translation'][0] + cell['xy'][0] * 4096, item['translation'][1], item['translation'][2] + cell['xy'][1] * 4096]
                placed.append(dict(offset=item['offset'], rotationRaw=rotation, translation=item['translation'], worldTranslation=world, basisFixed12=basis))
            cells.append(dict(offset=cell['offset'], xy=cell['xy'], models=placed))
        tracks.append(dict(sha256=digest, gridSize=entry['data']['gridSize'], startCell=entry['data']['startCell'], cells=cells))
    if len({p['placementCallerSha256'] for p in profiles}) != 1 or len({p['transformClassSha256'] for p in profiles}) != 1:
        raise ValueError('different placement or transform caller profile')
    document = dict(scope='World translation uses cell X/Z times4096 plus stored local translation; af.a(IIII)V temporarily adds relative-cell offsets and restores the original object position.',
                    profiles=profiles, roundedSineMatches=1025,
                    distinctRotations=[dict(rotationRaw=list(key), basisFixed12=value) for key, value in sorted(rotations.items())], tracks=tracks)
    Path('output/mobile-dhj-transforms.json').write_text(json.dumps(document, indent=2) + '\n')
    if args.golden:
        args.golden.parent.mkdir(parents=True, exist_ok=True)
        args.golden.write_text(json.dumps(document, separators=(',', ':')) + '\n')
    print(json.dumps(dict(profiles=len(profiles), distinctRotations=len(rotations), placements=sum(len(c['models']) for t in tracks for c in t['cells']))))


if __name__ == '__main__':
    main()

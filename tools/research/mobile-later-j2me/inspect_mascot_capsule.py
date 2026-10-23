#!/usr/bin/env python3
"""Static MBAC/MTRA reference for the supplied Downhill Jam corpus.

Format reference: J2ME-Loader's public Mascot Capsule Loader.java, by
Yury Kharchenko (Apache-2.0), inspected 2026-09-05:
https://github.com/nikita36078/J2ME-Loader/blob/master/app/src/main/java/com/mascotcapsule/micro3d/v3/Loader.java

This independently structured reader handles the observed v5 profiles only.
It retains raw transforms, material flags, pattern assignments and the opaque
20-byte footer. It neither executes Java/native code nor asserts footer integrity.
"""
from __future__ import annotations

import argparse
from collections import Counter
import hashlib
import json
import math
from pathlib import Path
import struct
import zipfile
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package_sources  # noqa: E402


class Reader:
    def __init__(self, data: bytes):
        if len(data) > 4 * 1024 * 1024:
            raise ValueError('oversized resource')
        self.data = data
        self.bit = 0

    def bits(self, count: int, signed: bool = False) -> int:
        if not 0 <= count <= 32 or self.bit + count > len(self.data) * 8:
            raise ValueError(f'bit extent at {self.bit}, width {count}')
        value = 0
        for shift in range(count):
            value |= ((self.data[self.bit // 8] >> (self.bit % 8)) & 1) << shift
            self.bit += 1
        return value - (1 << count) if signed and count and value & (1 << (count - 1)) else value

    def align(self) -> dict:
        start = self.bit
        count = (-start) % 8
        return dict(bitOffset=start, bitCount=count, value=self.bits(count))

    def scalar(self, fmt: str) -> int:
        if self.bit % 8:
            raise ValueError('unaligned scalar')
        size = struct.calcsize('<' + fmt)
        offset = self.bit // 8
        if offset + size > len(self.data):
            raise ValueError(f'truncated scalar at {offset}')
        self.bit += size * 8
        return struct.unpack_from('<' + fmt, self.data, offset)[0]

    def vector(self, count: int, fmt: str = 'h') -> list[int]:
        return [self.scalar(fmt) for _ in range(count)]

    def footer(self) -> dict:
        if self.bit % 8 or len(self.data) - self.bit // 8 != 20:
            raise ValueError(f'expected exactly 20 footer bytes at bit {self.bit}')
        return dict(offset=self.bit // 8, hex=self.data[self.bit // 8:].hex(), interpretation='opaque')


def mbac(data: bytes) -> dict:
    r = Reader(data)
    if r.vector(4, 'B') != [77, 66, 5, 0]:
        raise ValueError('unsupported MBAC header')
    formats = r.vector(4, 'B')
    if formats not in ([2, 0, 3, 1], [2, 2, 3, 1]):
        raise ValueError(f'unsupported MBAC formats {formats}')
    nv, nt3, nt4, nb, nc3, nc4, ntex, npat, ncol = r.vector(9, 'H')
    if not 0 < nv <= 21845 or not 0 < nb <= nv or (nc3, nc4, ntex, ncol) != (0, 0, 1, 0) or not 0 < npat <= 33:
        raise ValueError('unsupported MBAC counts')
    patterns = [[r.vector(2, 'H') for _ in range(ntex + 1)] for _ in range(npat)]
    if any(p[0] != [0, 0] for p in patterns) or [sum(p[1][i] for p in patterns) for i in range(2)] != [nt3, nt4]:
        raise ValueError('pattern polygon coverage mismatch')
    vertices = []
    offsets = dict(vertices=r.bit // 8)
    while len(vertices) < nv:
        chunk = r.bits(8)
        count, width = (chunk & 63) + 1, [8, 10, 13, 16][chunk >> 6]
        if count > nv - len(vertices):
            raise ValueError('vertex chunk exceeds declared vertex count')
        vertices.extend([[r.bits(width, True) for _ in range(3)] for _ in range(count)])
    padding = [r.align()]
    offsets['normals'] = r.bit // 8
    normals = []
    if formats[1] == 2:
        for _ in range(nv):
            x = r.bits(7)
            if x == 64:
                axis = r.bits(3)
                if axis > 5:
                    raise ValueError('invalid axis normal')
                pool = [0, 0, 64, 0, 0, -64, 0, 0]
                normals.append(list(reversed(pool[axis:axis + 3])))
            else:
                x = x - 128 if x & 64 else x
                y, sign = r.bits(7, True), r.bits(1)
                z = int(math.sqrt(max(0, 4096 - x * x - y * y)) + 0.5)
                normals.append([x, y, -z if sign else z])
    padding.append(r.align())
    offsets['polygons'] = r.bit // 8
    material_bits, index_bits, uv_bits, reserved = r.vector(4, 'B')
    if not 0 <= material_bits <= 16 or not 0 < index_bits <= 16 or not 0 < uv_bits <= 8 or reserved:
        raise ValueError('unsupported polygon widths/reserved field')
    polygons = []
    for count, arity in ((nt3, 3), (nt4, 4)):
        for _ in range(count):
            start = r.bit
            material = r.bits(material_bits)
            indices = [r.bits(index_bits) for _ in range(arity)]
            if material & 0xFC08 or any(i >= nv for i in indices):
                raise ValueError('invalid polygon material or vertex index')
            uv = [[r.bits(uv_bits), r.bits(uv_bits)] for _ in range(arity)]
            polygons.append(dict(bitOffset=start, material=material, indices=indices, uv=uv))
    cursors = [0, nt3]
    for pattern_id, pattern in enumerate(patterns):
        for shape in range(2):
            for _ in range(pattern[1][shape]):
                polygons[cursors[shape]].update(patternIndex=pattern_id, textureIndex=0)
                cursors[shape] += 1
    padding.append(r.align())
    offsets['bones'] = r.bit // 8
    bones = []
    vertex_start = 0
    for bone_id in range(nb):
        start = r.bit // 8
        count, parent = r.scalar('H'), r.scalar('h')
        if not -1 <= parent < bone_id or count > nv - vertex_start:
            raise ValueError('bone parent or contiguous vertex extent invalid')
        bones.append(dict(offset=start, vertexStart=vertex_start, vertexCount=count,
                          parent=parent, affineRaw=r.vector(12)))
        vertex_start += count
    if vertex_start != nv:
        raise ValueError('bone vertex coverage mismatch')
    return dict(kind='MBAC', version=5, formats=formats, counts=dict(vertices=nv,
                texturedTriangles=nt3, texturedQuads=nt4, bones=nb, patterns=npat),
                offsets=offsets, padding=padding, patterns=patterns, vertices=vertices,
                normals=normals, polygons=polygons, bones=bones, footer=r.footer())


def mtra(data: bytes) -> dict:
    r = Reader(data)
    if r.vector(4, 'B') != [77, 84, 5, 0]:
        raise ValueError('unsupported MTRA header')
    na, nb = r.vector(2, 'H')
    types = r.vector(8, 'H')
    declared_size = r.scalar('I')
    if not 0 < na <= 256 or not 0 < nb <= 256:
        raise ValueError('action/bone budget exceeded')
    actions = []
    actual_types = Counter()
    key_total = 0
    for _ in range(na):
        frames = r.scalar('H')
        bones = []
        for _ in range(nb):
            start = r.bit // 8
            kind = r.scalar('B')
            actual_types[kind] += 1
            bone = dict(offset=start, type=kind)

            def keys(components: int) -> list[list[int]]:
                nonlocal key_total
                count = r.scalar('H')
                key_total += count
                if key_total > 1000000:
                    raise ValueError('key budget exceeded')
                values = [[r.scalar('H'), *r.vector(components)] for _ in range(count)]
                if any(a[0] > b[0] for a, b in zip(values, values[1:])):
                    raise ValueError('unordered animation keys')
                return values

            if kind == 0:
                bone['affineRaw'] = r.vector(12)
            elif kind == 1:
                bone['identity'] = True
            elif kind == 2:
                for field in ('translation', 'scale', 'rotationAxis', 'roll'):
                    bone[field] = keys(1 if field == 'roll' else 3)
            elif kind == 3:
                bone['translationConstant'] = r.vector(3)
                bone['rotationAxis'] = keys(3)
                bone['rollConstant'] = r.scalar('h')
            elif kind in (4, 5, 6):
                if kind == 6:
                    bone['translation'] = keys(3)
                bone['rotationAxis'] = keys(3)
                if kind in (4, 6):
                    bone['roll'] = keys(1)
            else:
                raise ValueError(f'unsupported bone action {kind}')
            bones.append(bone)
        dynamic = [[r.scalar('H'), r.scalar('I')] for _ in range(r.scalar('H'))]
        if any(a[0] > b[0] for a, b in zip(dynamic, dynamic[1:])):
            raise ValueError('unordered dynamic patterns')
        actions.append(dict(frameCount=frames, bones=bones, dynamic=dynamic))
    if types != [actual_types[i] for i in range(8)]:
        raise ValueError('declared transform counts mismatch')
    return dict(kind='MTRA', version=5, boneCount=nb, declaredDataSize=declared_size,
                transformCounts=types, keyCount=key_total, actions=actions, footer=r.footer())


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    source = parser.add_mutually_exclusive_group()
    source.add_argument('--root', type=Path, help='Legacy root containing SHA-256/original.jar and Contents trees')
    source.add_argument('--title', help='mobile-catalog title id (default: thdj-j2me)')
    parser.add_argument('--output', type=Path, default=Path('output/mobile-mascot-capsule.json'))
    args = parser.parse_args()
    unique = {}
    locations = []
    packages = []
    for catalogued, package, contents in mobile_package_sources(args.title or 'thdj-j2me', args.root):
        package_sha = hashlib.sha256(package.read_bytes()).hexdigest()
        if package_sha != catalogued:
            raise ValueError(f'original package hash mismatch: {package}')
        packages.append(dict(path=package.as_posix(), sha256=package_sha))
        with zipfile.ZipFile(package) as archive:
            for entry in sorted(archive.infolist(), key=lambda e: e.filename):
                suffix = Path(entry.filename).suffix.lower()
                if suffix not in ('.mbac', '.mtra'):
                    continue
                if entry.file_size > 4 * 1024 * 1024:
                    raise ValueError('announced resource byte budget')
                data = archive.read(entry)  # ZIP length and CRC validation.
                path = contents / entry.filename
                if path.read_bytes() != data:
                    raise ValueError(f'imported member differs from original JAR: {path}')
                digest = hashlib.sha256(data).hexdigest()
                if digest not in unique:
                    model = (mbac if suffix == '.mbac' else mtra)(data)
                    canonical = json.dumps(model, sort_keys=True, separators=(',', ':')).encode()
                    unique[digest] = dict(size=len(data), typedSha256=hashlib.sha256(canonical).hexdigest(), data=model)
                locations.append(dict(path=path.as_posix(), packageSha256=package_sha, member=entry.filename, sha256=digest))
    if not locations:
        raise ValueError('no Mascot Capsule resources found')
    summary = dict(packages=len(packages), locations=len(locations), distinct=len(unique), kinds=dict(Counter(x['data']['kind'] for x in unique.values())),
                   vertices=sum(x['data']['counts']['vertices'] for x in unique.values() if x['data']['kind'] == 'MBAC'),
                   polygons=sum(len(x['data']['polygons']) for x in unique.values() if x['data']['kind'] == 'MBAC'),
                   animationKeys=sum(x['data']['keyCount'] for x in unique.values() if x['data']['kind'] == 'MTRA'))
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(dict(summary=summary, packages=packages, locations=locations, resources=unique), indent=2) + '\n', encoding='utf-8')
    print(json.dumps(summary))


if __name__ == '__main__':
    main()

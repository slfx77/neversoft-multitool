#!/usr/bin/env python3
"""Independent static Downhill Jam track reader from bi.class loader states.

Field names that lack complete caller semantics remain explicit raw records.
All data comes from preserved JARs; no game code is executed.
"""
import argparse
from collections import Counter
import hashlib
import json
from pathlib import Path
import struct
import zipfile
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package_sources  # noqa: E402


class Reader:
    def __init__(self, data):
        if len(data) > 4 * 1024 * 1024:
            raise ValueError('track byte budget')
        self.data, self.pos = data, 0

    def values(self, fmt):
        size = struct.calcsize('<' + fmt)
        if size > len(self.data) - self.pos:
            raise ValueError(f'truncated track at {self.pos}')
        values = list(struct.unpack_from('<' + fmt, self.data, self.pos))
        self.pos += size
        return values

    def count(self, fmt='B'):
        value = self.values(fmt)[0]
        if not 0 <= value <= 100000:
            raise ValueError('record count budget')
        return value

    def name(self):
        end = self.data.find(b'\0', self.pos, min(self.pos + 257, len(self.data)))
        if end < 0:
            raise ValueError('unterminated resource name')
        name = self.data[self.pos:end].decode('ascii')
        self.pos = end + 1
        if not name or '\\' in name or any(p in ('', '.', '..') for p in name.split('/')):
            raise ValueError('invalid resource name')
        return 'data/3d/' + name

    def vectors(self, count, fmt):
        if not 0 <= count <= 100000:
            raise ValueError('vector budget')
        return [self.values(fmt) for _ in range(count)]

    def transform(self):
        return dict(translation=self.values('hih'), rotationRaw=self.values('hhh'))


def parse(data):
    r = Reader(data)
    grid = r.values('HH')
    if not all(0 < n <= 2048 for n in grid) or grid[0] * grid[1] > 1000000:
        raise ValueError('grid budget')
    result = dict(gridSize=grid, startCell=r.values('HH'), startPosition=r.values('iii'), startRotationRaw=r.values('hhh'))
    if any(value >= bound for value, bound in zip(result['startCell'], grid)):
        raise ValueError('starting cell outside grid')
    textures = [r.name() + '.bmp' for _ in range(r.count())]
    sky = dict(offset=r.pos, model=r.name() + '.mbac', textureIndex=r.count())
    models = []
    for _ in range(r.count()):
        models.append(dict(offset=r.pos, model=r.name() + '.mbac', textureIndex=r.count(), rawConstructorArgument=r.count('H')))
    for binding in [sky, *models]:
        if binding['textureIndex'] >= len(textures):
            raise ValueError('texture index outside track table')
        binding['texture'] = textures[binding['textureIndex']]
    # bi/bu register these resources using the four trailing decimal digits
    # and the native environment prefix. A conflicting alias would invalidate
    # a direct filename binding, even when the serialized indices are valid.
    def resource_id(name):
        stem = name.rsplit('.', 1)[0]
        number = int(stem[-5:-1])
        return number + (30000 if '/cn_' in stem else 20000 if '/r_' in stem else 10000 if '/sf_' in stem else 0)
    for names in (textures, [binding['model'] for binding in [sky, *models]]):
        registered = {}
        for name in names:
            key = resource_id(name)
            if key in registered and registered[key] != name:
                raise ValueError('conflicting native resource-ID registration')
            registered[key] = name
    collision = []
    for _ in range(r.count()):
        offset, flag = r.pos, r.count()
        nv, nt, ne = r.values('HHH')
        vertices = r.vectors(nv, 'hhh')
        triangles = r.vectors(nt, 'HHH')
        if any(i >= nv for t in triangles for i in t):
            raise ValueError('collision triangle index')
        collision.append(dict(offset=offset, flag=flag, vertices=vertices, triangles=triangles, unusedSixShortRecords=r.vectors(ne, 'hhhhhh')))
    auxiliary = []
    for _ in range(r.count()):
        offset = r.pos
        nv, nt = r.values('HH')
        vertices, triangles = r.vectors(nv, 'hhh'), r.vectors(nt, 'HHH')
        if any(i >= nv for t in triangles for i in t):
            raise ValueError('auxiliary triangle index')
        auxiliary.append(dict(offset=offset, vertices=vertices, triangles=triangles))
    cells = []
    occupied = set()
    for _ in range(r.count('I')):
        offset, xy = r.pos, r.values('HH')
        if xy[0] >= grid[0] or xy[1] >= grid[1] or tuple(xy) in occupied:
            raise ValueError('duplicate/outside cell')
        occupied.add(tuple(xy))
        placed = []
        for _ in range(r.count()):
            entry_offset = r.pos
            model, flags = r.values('BB')
            if model >= len(models):
                raise ValueError('placed model outside model table')
            placed.append(dict(offset=entry_offset, modelIndex=model, flags=flags, **r.transform()))
        solid = []
        for _ in range(r.count()):
            entry_offset, index = r.pos, r.count('b')
            if index >= len(collision):
                raise ValueError('placed collision index')
            solid.append(dict(offset=entry_offset, index=index, **r.transform()))
        aux = []
        for _ in range(r.count('b')):
            entry_offset = r.pos
            index, a, b = r.values('BHH')
            if index >= len(auxiliary):
                raise ValueError('placed auxiliary index')
            aux.append(dict(offset=entry_offset, index=index, rawValues=[a, b], **r.transform()))
        cells.append(dict(offset=offset, xy=xy, models=placed, collision=solid, auxiliary=aux))
    paths = []
    for _ in range(r.count('H')):
        offset = r.pos
        references = r.vectors(r.count('I'), 'HH')
        if any(tuple(xy) not in occupied for xy in references):
            raise ValueError('path refers to absent cell')
        paths.append(dict(offset=offset, cells=references, points=r.vectors(r.count('H'), 'iii')))
    nodes = []
    node_count = r.count('H')
    for _ in range(node_count):
        node = dict(offset=r.pos, position=r.values('iii'), rawValues=r.values('HH'))
        node['links'] = r.vectors(r.count(), 'H')
        if any(link[0] >= node_count for link in node['links']):
            raise ValueError('navigation link outside node table')
        nodes.append(node)
    if r.pos != len(data):
        raise ValueError(f'{len(data) - r.pos} trailing bytes at {r.pos}')
    result.update(textures=textures, sky=sky, models=models, collision=collision, auxiliary=auxiliary, cells=cells, paths=paths, navigation=nodes, parsedEnd=r.pos)
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    source = parser.add_mutually_exclusive_group()
    source.add_argument('--root', type=Path, help='Legacy root containing SHA-256/original.jar and Contents trees')
    source.add_argument('--title', help='mobile-catalog title id (default: thdj-j2me)')
    parser.add_argument('--output', type=Path, default=Path('output/mobile-dhj-tracks.json'))
    parser.add_argument('--golden', type=Path, help='Write every field for the ten distinct tracks from one preserved package')
    args = parser.parse_args()
    resources, locations, loaders = {}, [], []
    for catalogued, jar, contents in mobile_package_sources(args.title or 'thdj-j2me', args.root):
        package = hashlib.sha256(jar.read_bytes()).hexdigest()
        if package != catalogued:
            raise ValueError('original JAR identity')
        with zipfile.ZipFile(jar) as archive:
            loaders.append(dict(packageSha256=package, classes={name: hashlib.sha256(archive.read(name)).hexdigest()
                            for name in ('bi.class', 'bu.class', 'ct.class', 'am.class', 'f.class', 'bk.class')}))
            for entry in sorted(archive.infolist(), key=lambda item: item.filename):
                if not entry.filename.endswith('.track'):
                    continue
                if entry.file_size > 4 * 1024 * 1024:
                    raise ValueError('announced track byte budget')
                data = archive.read(entry)
                if (contents / entry.filename).read_bytes() != data:
                    raise ValueError('imported track mismatch')
                digest = hashlib.sha256(data).hexdigest()
                if digest not in resources:
                    track = parse(data)
                    for binding in [track['sky'], *track['models']]:
                        for field in ('model', 'texture'):
                            if binding[field] not in archive.namelist():
                                raise ValueError(f'missing bound resource {binding[field]}')
                    resources[digest] = dict(size=len(data), data=track)
                locations.append(dict(packageSha256=package, member=entry.filename, sha256=digest))
    summary = dict(locations=len(locations), distinct=len(resources), cells=sum(len(t['data']['cells']) for t in resources.values()),
                   placements=sum(len(c['models']) for t in resources.values() for c in t['data']['cells']),
                   boundModels=len({b['model'] for t in resources.values() for b in [t['data']['sky'], *t['data']['models']]}))
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(dict(summary=summary, loaders=loaders, resources=resources, locations=locations), indent=2) + '\n', encoding='utf-8')
    if args.golden:
        package = loaders[0]['packageSha256']
        tracks = [dict(member=item['member'], sha256=item['sha256'], data=resources[item['sha256']]['data'])
                  for item in locations if item['packageSha256'] == package]
        if {item['sha256'] for item in tracks} != set(resources):
            raise ValueError('selected package does not cover every distinct track')
        args.golden.parent.mkdir(parents=True, exist_ok=True)
        args.golden.write_text(json.dumps(dict(packageSha256=package, tracks=tracks), separators=(',', ':')) + '\n', encoding='utf-8')
    print(json.dumps(summary))


if __name__ == '__main__':
    main()

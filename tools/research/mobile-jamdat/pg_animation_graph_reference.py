"""Independent PG authored-action graph census from all original packages.

Static class parsing identifies the exact resource loader; no Java executes.
Typed records retain packed input, Java signed storage and unused native slots.
"""
import collections
import hashlib
import json
from pathlib import Path
import struct
import sys
import zipfile

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / 'tools/research/mobile-later-j2me'))
from p8_canvas_audit import class_file
from pg_scene_source_audit import normalize
from resource_census import read_bundle


def sha(raw): return hashlib.sha256(raw).hexdigest()
def canonical(value): return json.dumps(value, sort_keys=True, separators=(',', ':')).encode()
def signed_byte(value): return (value + 128) % 256 - 128


class Cursor:
    def __init__(self, raw): self.raw, self.offset = raw, 0
    def take(self, size):
        assert 0 <= size <= len(self.raw) - self.offset
        start = self.offset; self.offset += size; return self.raw[start:self.offset]
    def u8(self): return self.take(1)[0]
    def s8(self): return signed_byte(self.u8())
    def u16(self): return int.from_bytes(self.take(2), 'big')
    def s16(self): return int.from_bytes(self.take(2), 'big', signed=True)
    def s32(self): return int.from_bytes(self.take(4), 'big', signed=True)
    def record(self, start, **values):
        return dict(offset=start, length=self.offset-start, rawHex=self.raw[start:self.offset].hex(), **values)


def parse(raw):
    c = Cursor(raw)
    clip_ids = [c.u8() for _ in range(c.u16())]
    points = []
    for index in range(c.u16()):
        start = c.offset; phase, x, y = c.u16(), c.s16(), c.s16()
        points.append(c.record(start, index=index, phase=phase, x=x, y=y))
    actions = []
    for index in range(c.u16()):
        start = c.offset; packed = c.u8(); kind, flags = packed & 15, packed & 240
        b, s, i = [0]*8, [0, -1], [0]*4
        b[:2] = [kind, signed_byte(flags)]
        target_words = None
        if kind in (4, 5): s[1] = c.s16()
        if kind in (0, 1, 4, 5, 6):
            b[2], b[3] = c.s8(), c.s8()
            motion = c.u16(); s[0], b[4] = motion & 2047, motion >> 11
            if flags & 16: i[2], i[3] = c.u16(), c.u16()
        if kind == 2 or kind in (4, 5) and s[1] != -1:
            i[0], i[1] = c.s32(), c.s32()
        if kind == 3:
            target_words = [c.u16(), c.u16()]
            b[5:7] = [signed_byte(v) for v in target_words]
        actions.append(c.record(start, index=index, packedKindFlags=packed, kind=kind, flags=flags,
            nativeBytes=b, nativeShorts=s, nativeIntegers=i, targetWords=target_words))
    edges = [c.u8() for _ in range(c.u16())]
    nodes = []
    for index in range(c.u16()):
        start = c.offset; packed = c.u16(); x, y, action = c.s16(), c.s16(), c.u8()
        native = [packed & 1023, (packed >> 10) & 15, action, x, y, packed >> 14, 0, 0]
        nodes.append(c.record(start, index=index, packedLinksMirror=packed, nativeShorts=native,
            linkStart=native[0], linkCount=native[1], action=action, x=x, y=y, mirrorCode=native[5]))
    areas = []
    for index in range(c.u16()):
        start = c.offset; node_start, node_count, scene = c.u16(), c.u8(), c.u8()
        areas.append(c.record(start, index=index, nodeStart=node_start, nodeCount=node_count,
            scene=scene, nativeIntegers=[node_start, node_count, scene, 0]))
    routes = []
    for index in range(c.u16()):
        start = c.offset; first, second = c.u16(), c.u16()
        routes.append(c.record(start, index=index, areaStart=first, retainedSecondWord=second))
    assert c.offset == len(raw), (c.offset, len(raw))
    return dict(clipIds=clip_ids, motionKeys=points, actions=actions, edgeTargets=edges,
        nodes=nodes, areas=areas, routes=routes)


def validate(graph, body, scene_count):
    assert all(value < len(body['clipOffsets']) for value in graph['clipIds'])
    for a in graph['actions']:
        b, s = a['nativeBytes'], a['nativeShorts']
        if a['kind'] in (0, 1, 4, 5, 6):
            assert 0 <= b[2] <= len(graph['clipIds']) and 0 <= b[3] <= len(graph['clipIds']) - b[2]
            assert 0 <= s[0] <= len(graph['motionKeys']) and b[4] <= len(graph['motionKeys']) - s[0]
            if a['flags'] & 32: assert b[4] % 2 == 0
        if a['kind'] == 3:
            assert 0 <= b[5] < len(graph['routes'])
            assert 0 <= graph['routes'][b[5]]['areaStart'] + b[6] < len(graph['areas'])
    for n in graph['nodes']: assert n['action'] < len(graph['actions'])
    for area in graph['areas']:
        start, count = area['nodeStart'], area['nodeCount']
        assert 0 <= start <= len(graph['nodes']) and 0 < count <= len(graph['nodes']) - start
        assert area['scene'] < scene_count
        for node in graph['nodes'][start:start+count]:
            if node['linkCount'] == 1: targets = [node['linkStart']]
            elif node['linkCount'] > 1:
                a, n = node['linkStart'], node['linkCount']; assert a+n <= len(graph['edgeTargets'])
                targets = graph['edgeTargets'][a:a+n]
            else: targets = []
            assert all(0 <= t < count for t in targets), (area, node, targets)
    assert all(r['areaStart'] < len(graph['areas']) for r in graph['routes'])


def main():
    rows = json.loads((ROOT / 'output/mobile-pg-body-source-inventory.json').read_text())['variants']
    profiles = {r['package']:r for r in json.loads((ROOT / 'output/mobile-pg-scene-render-bindings.json').read_text())['variants']}
    scenes = {r['package']:r for r in json.loads((ROOT / 'output/mobile-pg-scene-census.json').read_text())['variants']}
    variants, proofs, totals, shapes, payloads = [], {}, collections.Counter(), collections.Counter(), {}
    output = ROOT / 'output/mobile-pg-animation-graph-reference'; output.mkdir(exist_ok=True)
    for row in rows:
        source_path = ROOT / row['path']; assert sha(source_path.read_bytes()) == row['package']
        candidates, resources = [], {}
        with zipfile.ZipFile(source_path) as jar:
            for source in profiles[row['package']]['sourceClasses']:
                raw = jar.read(source['entry']); assert sha(raw) == source['sha256']
                methods, pool = class_file(raw, include_pool=True)
                for method in methods:
                    if method[1] != '()V': continue
                    calls = [o['ref'] for o in method[2] if o['ref'] and o['ref'][0] == 'java/io/DataInputStream']
                    if sum(c[1] == 'readShort' for c in calls) < 10: continue
                    routes = [dict(offset=o['offset'], resourceId=method[2][i-1]['literal'], target=o['ref'])
                        for i,o in enumerate(method[2]) if i > 0 and method[2][i-1]['literal'] is not None
                        and o['ref'] and o['ref'][2] == '(I)Ljava/io/DataInputStream;']
                    assert len(routes) == 1
                    norm, aliases = normalize(method, pool, source['entry'][:-6], routes[0]['target'][0], {'graph': routes[0]})
                    digest = sha(canonical(norm)); shapes[digest] += 1
                    proofs.setdefault(digest, dict(original=method, normalized=norm, aliases=aliases))
                    candidates.append(dict(sourceClass=source['entry'], sourceSha256=source['sha256'], method=method[:2],
                        instructionCount=len(method[2]), normalizedSha256=digest, resource=routes[0]))
            assert len(candidates) == 1
            selected = candidates[0]; rid = selected['resource']['resourceId']
            for name in jar.namelist():
                if not name.startswith('res') or not name.endswith('.raw'): continue
                raw = jar.read(name)
                for entry in read_bundle(raw):
                    if entry['id'] != rid: continue
                    assert not resources
                    blob = raw[entry['offset']:entry['offset']+entry['length']]
                    resources = dict(**entry, archive=name, sha256=sha(blob))
            assert resources
        try: graph = parse(blob)
        except Exception:
            print(row['package'], resources); raise
        body = json.loads((ROOT / 'output/mobile-pg-body-reference' / (row['package']+'.json')).read_text())
        validate(graph, body, len(scenes[row['package']]['levels']))
        encoded = canonical(graph); typed_hash = sha(encoded)
        if resources['sha256'] in payloads: assert payloads[resources['sha256']]['typedSha256'] == typed_hash
        else: payloads[resources['sha256']] = dict(typedSha256=typed_hash, package=row['package'])
        (output / (row['package']+'.json')).write_bytes(json.dumps(graph,indent=2).encode()+b'\n')
        counts = {key:len(value) for key,value in graph.items()}
        totals.update(counts)
        variants.append(dict(package=row['package'], path=row['path'], source=selected, resource=resources,
            typedSha256=typed_hash, counts=counts, kinds=dict(collections.Counter(a['kind'] for a in graph['actions']))))
    result = dict(packages=len(variants), payloads=payloads, loaderShapes=dict(shapes), totals=dict(totals), variants=variants, proof=proofs)
    (ROOT / 'output/mobile-pg-animation-graph-census.json').write_text(json.dumps(result,indent=2)+'\n')
    print(json.dumps(dict(packages=len(variants), uniquePayloads=len(payloads), loaderShapes=dict(shapes), totals=dict(totals)),indent=2))


if __name__ == '__main__': main()

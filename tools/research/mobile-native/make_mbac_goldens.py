#!/usr/bin/env python3
"""Compact MBAC field fingerprints plus independent float64 static poses.

Run inspect_mascot_capsule.py and mascot_pose_reference.py first. The field
fingerprint is fixed-width little-endian signed int32 with explicit array
counts, followed by the twenty uninterpreted footer bytes.
"""
import hashlib
import json
import struct
import zipfile
from pathlib import Path


def fingerprint(data, payload):
    values = []
    def array(rows):
        values.append(len(rows))
        values.extend(rows)
    array(data['formats'])
    for key in ('vertices', 'normals', 'polygons', 'bones'):
        values.append(data['offsets'][key])
    values.extend(payload[data['offsets']['polygons']:data['offsets']['polygons'] + 3])
    values.extend([data['counts']['texturedTriangles'], data['counts']['texturedQuads']])
    values.append(len(data['patterns']))
    for row in data['patterns']:
        assert row[0] == [0, 0]
        values.extend(row[1])
    for field in ('vertices', 'normals'):
        values.append(len(data[field]))
        for row in data[field]: values.extend(row)
    values.append(len(data['polygons']))
    for polygon in data['polygons']:
        values.extend(polygon[field] for field in ('bitOffset', 'material', 'patternIndex', 'textureIndex'))
        array(polygon['indices'])
        values.append(len(polygon['uv']))
        for uv in polygon['uv']: values.extend(uv)
    values.append(len(data['bones']))
    for bone in data['bones']:
        values.extend(bone[field] for field in ('offset', 'vertexStart', 'vertexCount', 'parent'))
        array(bone['affineRaw'])
    values.append(len(data['padding']))
    for padding in data['padding']:
        values.extend(padding[field] for field in ('bitOffset', 'bitCount', 'value'))
    values.append(data['footer']['offset'])
    return hashlib.sha256(struct.pack('<' + 'i' * len(values), *values)
                          + bytes.fromhex(data['footer']['hex'])).hexdigest()


def main():
    report = json.loads(Path('output/mobile-mascot-capsule.json').read_text())
    poses = json.loads(Path('output/mobile-mascot-poses.json').read_text())['staticModels']
    package = report['packages'][0]
    rows = []
    with zipfile.ZipFile(package['path']) as archive:
        for entry in sorted(archive.infolist(), key=lambda entry: entry.filename):
            if not entry.filename.endswith('.mbac'): continue
            payload = archive.read(entry)
            sha = hashlib.sha256(payload).hexdigest()
            data = report['resources'][sha]['data']
            rows.append(dict(member=entry.filename, sha256=sha, bytes=len(payload),
                             fieldsSha256=fingerprint(data, payload), pose=poses[sha]))
    assert len(rows) == 256 and len({row['sha256'] for row in rows}) == 256
    result = dict(packageSha256=package['sha256'], fingerprint='See make_mbac_goldens.py',
                  positionTolerance=0.01, normalTolerance=0.002, models=rows)
    output = Path('tests/NeversoftMultitool.Tests/GoldenFiles/MascotCapsuleModels.json')
    output.write_text(json.dumps(result, separators=(',', ':')) + '\n', encoding='utf-8')
    print(output, output.stat().st_size)


if __name__ == '__main__':
    main()

#!/usr/bin/env python3
"""Compact all ten independent DHJ OBJ references into corpus-test geometry.

Run build_dhj_scene_reference.py for track indices 0..9 first. The OBJ vertices
come from original-JAR parsing and NumPy; no multitool output is read here.
"""
import argparse
import base64
import hashlib
import json
import struct
import zipfile
import zlib
from pathlib import Path


def packed(rows):
    flat = [value for row in rows for value in row]
    return base64.b64encode(zlib.compress(struct.pack('<' + 'd' * len(flat), *flat), 9)).decode()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, default=Path('tests/NeversoftMultitool.Tests/GoldenFiles/DhjScenes.json'))
    args = parser.parse_args()
    resources = json.loads(Path('output/mobile-mascot-capsule.json').read_text())
    tracks = json.loads(Path('output/mobile-dhj-tracks.json').read_text())['resources']
    package = resources['packages'][0]
    assert hashlib.sha256(Path(package['path']).read_bytes()).hexdigest() == package['sha256']
    result = []
    with zipfile.ZipFile(package['path']) as archive:
        names = set(archive.namelist())
        for reference_path in sorted(Path('TestOutput/dhj-scene-reference').glob('*/scene-reference.json')):
            reference = json.loads(reference_path.read_text())
            assert reference['packageSha256'] == package['sha256']
            track = tracks[reference['trackSha256']]['data']
            assert hashlib.sha256(archive.read(reference['member'])).hexdigest() == reference['trackSha256']
            vertices, normals = [], []
            obj = reference_path.with_name('scene.obj')
            for line in obj.read_text().splitlines():
                if line.startswith('v '): vertices.append([float(value) for value in line.split()[1:]])
                elif line.startswith('vn '): normals.append([float(value) for value in line.split()[1:]])
            rows = []; vertex_start = normal_start = 0
            for item in reference['objects']:
                model_sha = hashlib.sha256(archive.read(item['model'])).hexdigest()
                model = resources['resources'][model_sha]['data']
                action_member = str(Path(item['model']).with_suffix('.mtra')).replace('\\', '/')
                action_sha = hashlib.sha256(archive.read(action_member)).hexdigest() if action_member in names else None
                basis = item['basisFixed12']; translation = item['worldTranslation']
                matrix = [basis[column][row] / 4096 for row in range(3) for column in range(3)]
                matrix = matrix[:3] + [0] + matrix[3:6] + [0] + matrix[6:] + [0]
                matrix += [translation[0] - track['startCell'][0] * 4096, translation[1],
                           translation[2] - track['startCell'][1] * 4096, 1]
                rows.append(dict(**item, modelSha256=model_sha, actionSha256=action_sha,
                                 textureSha256=hashlib.sha256(archive.read(item['texture'])).hexdigest(),
                                 vertexStart=vertex_start, vertexCount=len(model['vertices']), normalStart=normal_start,
                                 normalCount=len(model['normals']), matrix=matrix))
                vertex_start += len(model['vertices']); normal_start += len(model['normals'])
            assert vertex_start == len(vertices) and normal_start == len(normals)
            result.append(dict(member=reference['member'], sha256=reference['trackSha256'],
                               referenceObjSha256=hashlib.sha256(obj.read_bytes()).hexdigest(),
                               submittedTriangles=reference['submittedTriangles'], objects=rows,
                               positionsZlibFloat64Base64=packed(vertices), normalsZlibFloat64Base64=packed(normals)))
    assert len(result) == 10 and sum(len(row['objects']) for row in result) == 1118
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(dict(packageSha256=package['sha256'], positionTolerance=0.02,
                                         normalTolerance=0.002, tracks=result), separators=(',', ':')) + '\n', encoding='utf-8')
    print(args.output, args.output.stat().st_size, 'bytes; 10 tracks, 1118 placements')


if __name__ == '__main__':
    main()

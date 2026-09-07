#!/usr/bin/env python3
"""Check actual static mascot-model output against original-JAR parsing/NumPy poses.

Run inspect_mascot_capsule.py and mascot_pose_reference.py first. No game code
is executed. Geometry checks retain triangle winding, UVs and pattern/material
groups. Normal differences are counted separately to detect exporter smoothing.
"""
import argparse
import base64
import collections
import hashlib
import io
import json
import struct
import zipfile
from pathlib import Path

import numpy as np
from PIL import Image

from validate_ngage_sky_export import accessor, glb as glb_with_binary


def glb(path):
    data = path.read_bytes()
    assert struct.unpack_from('<3I', data) == (0x46546C67, 2, len(data))
    count, kind = struct.unpack_from('<2I', data, 12)
    assert kind == 0x4E4F534A and 20 + count <= len(data)
    if len(data) == 20 + count:
        return json.loads(data[20:]), b'', hashlib.sha256(data).hexdigest()
    return glb_with_binary(path)


def normalize(rows):
    rows = np.asarray(rows, dtype=np.float64)
    lengths = np.linalg.norm(rows, axis=-1, keepdims=True)
    return np.divide(rows, lengths, out=np.tile([0., 0., 1.], (*rows.shape[:-1], 1)), where=lengths > 0)


def validate_manifest(manifest, raw, source, pose, glb_hash, mask, texture):
    assert manifest['schemaVersion'] == 1 and manifest['format'] == 'MBAC v5'
    assert manifest['sourceSha256'] == hashlib.sha256(raw).hexdigest()
    assert manifest['sourceBytes'] == len(raw) and manifest['glbSha256'] == glb_hash
    assert manifest['patternMask'] == mask
    for field in ('formats', 'vertices', 'normals', 'polygons', 'bones', 'padding'):
        assert manifest[field] == source[field], field
    for field in ('vertices', 'normals', 'polygons', 'bones'):
        assert manifest['offsets'][field] == source['offsets'][field]
    assert manifest['offsets']['footer'] == source['footer']['offset']
    assert manifest['footerHex'] == source['footer']['hex']
    assert list(manifest['polygonBits'].values()) == list(raw[source['offsets']['polygons']:source['offsets']['polygons'] + 3])
    assert manifest['triangleCount'] == source['counts']['texturedTriangles']
    assert manifest['quadCount'] == source['counts']['texturedQuads']
    expected = [dict(index=i, mask=0 if i == 0 else 1 << i,
                     selected=i == 0 or bool(mask & (1 << i)), triangles=p[1][0], quads=p[1][1])
                for i, p in enumerate(source['patterns'])]
    assert manifest['patterns'] == expected
    if texture:
        assert manifest['texture']['sha256'] == hashlib.sha256(texture.read_bytes()).hexdigest()
    else:
        assert 'texture' not in manifest


def validate(path, raw, source, pose, mask, texture):
    document, blob, digest = glb(path.with_suffix('.glb'))
    manifest = json.loads(path.with_suffix('.json').read_text())
    validate_manifest(manifest, raw, source, pose, digest, mask, texture)
    positions = np.frombuffer(base64.b64decode(pose['positionsFloat64Base64']), '<f8').reshape(-1, 3)
    normals = np.frombuffer(base64.b64decode(pose['normalsFloat64Base64']), '<f8').reshape(-1, 3)
    if len(normals): normals = normalize(normals)
    groups = collections.defaultdict(list)
    for polygon in source['polygons']:
        if polygon['patternIndex'] and not mask & (1 << polygon['patternIndex']): continue
        groups[(polygon['patternIndex'], polygon['material'])].append(polygon)
    expected_groups = {f'pattern_{pattern:02}_flags_{material:04X}': polygons for (pattern, material), polygons in groups.items()}
    polygon_indices = {polygon['bitOffset']: index for index, polygon in enumerate(source['polygons'])}
    meshes = {mesh['name']: mesh for mesh in document.get('meshes', [])}
    assert len(meshes) == len(document.get('meshes', []))
    assert set(meshes) <= set(expected_groups)
    triangles = 0
    omitted_coincident = []
    max_position_error = max_uv_error = max_normal_error = 0.
    differing_normal_corners = 0
    divisor = np.array(Image.open(texture).size if texture else (1, 1))
    for mesh_name, polygons in expected_groups.items():
        mesh = meshes.get(mesh_name)
        expected_positions, expected_uv, expected_normals = [], [], []
        for polygon in polygons:
            ids = polygon['indices']
            face = normalize(np.cross(positions[ids[1]] - positions[ids[0]], positions[ids[2]] - positions[ids[0]]))
            for corners in ((0, 1, 2), (2, 1, 3))[:len(ids) - 2]:
                triangle_positions = [positions[ids[i]] for i in corners]
                if len({tuple(point) for point in triangle_positions}) < 3:
                    omitted_coincident.append(dict(sourcePolygonIndex=polygon_indices[polygon['bitOffset']],
                                                   corners=list(corners), bitOffset=polygon['bitOffset'], indices=[ids[i] for i in corners],
                                                   positions=[point.tolist() for point in triangle_positions]))
                    continue
                expected_positions.append(triangle_positions)
                expected_uv.append([np.asarray(polygon['uv'][i]) / divisor for i in corners])
                expected_normals.append([normals[ids[i]] if len(normals) else face for i in corners])
        if not expected_positions:
            assert mesh is None or not mesh['primitives'], (path, mesh_name, 'unexpected geometry in collapsed source group')
            continue
        assert mesh is not None, (path, mesh_name, 'missing drawable source group')
        actual_positions, actual_uv, actual_normals = [], [], []
        for primitive in mesh['primitives']:
            assert primitive.get('mode', 4) == 4
            flags = polygons[0]['material']
            material = document['materials'][primitive['material']]
            assert material.get('doubleSided', False) == bool(flags & 16)
            assert ('KHR_materials_unlit' in material.get('extensions', {})) == (not flags & 32)
            alpha = 'BLEND' if flags & 6 else 'MASK' if texture and flags & 1 else 'OPAQUE'
            assert material.get('alphaMode', 'OPAQUE') == alpha, (path, flags, material)
            attrs = primitive['attributes']
            ids = np.asarray(accessor(document, blob, primitive['indices'])).reshape(-1, 3)
            actual_positions.extend(np.asarray(accessor(document, blob, attrs['POSITION']))[ids])
            actual_uv.extend(np.asarray(accessor(document, blob, attrs['TEXCOORD_0']))[ids])
            actual_normals.extend(np.asarray(accessor(document, blob, attrs['NORMAL']))[ids])
        assert len(actual_positions) == len(expected_positions), (path, mesh['name'], len(actual_positions), len(expected_positions))
        p_error = float(np.max(np.abs(np.asarray(actual_positions) - expected_positions)))
        uv_error = float(np.max(np.abs(np.asarray(actual_uv) - expected_uv)))
        n_error = np.max(np.abs(np.asarray(actual_normals) - expected_normals), axis=-1)
        assert p_error <= 0.01, (path, mesh['name'], 'position', p_error)
        assert uv_error <= 1e-6, (path, mesh['name'], 'uv', uv_error)
        max_position_error = max(max_position_error, p_error)
        max_uv_error = max(max_uv_error, uv_error)
        max_normal_error = max(max_normal_error, float(n_error.max()))
        differing_normal_corners += int(np.count_nonzero(n_error > 0.002))
        triangles += len(actual_positions)
    submitted = triangles + len(omitted_coincident)
    # The initial generic writer count denotes submitted triangles. The MBAC
    # manifest now separates them explicitly; both versions remain auditable.
    assert manifest.get('submittedTriangles', manifest['exportTriangles']) == submitted
    if 'submittedTriangles' in manifest:
        assert manifest['exportTriangles'] == triangles
        expected_omitted = [dict(sourcePolygonIndex=row['sourcePolygonIndex'], corners=row['corners'],
                                sourceVertexIndices=row['indices']) for row in omitted_coincident]
        key = lambda row: (row['sourcePolygonIndex'], row['corners'])
        assert sorted(manifest['omittedCoincidentTriangles'], key=key) == sorted(expected_omitted, key=key)
        if len(normals): assert differing_normal_corners == 0, (path, 'authored normal changed', max_normal_error)
    for node in document.get('nodes', []):
        assert 'matrix' not in node and 'translation' not in node and 'rotation' not in node and 'scale' not in node, node
    texture_checks = []
    if texture:
        indexed = Image.open(texture)
        assert indexed.mode == 'P'
        indices = np.asarray(indexed)
        opaque = np.asarray(indexed.convert('RGBA'))
        keyed = opaque.copy(); keyed[indices == 0, 3] = 0
        for image in document.get('images', []):
            view = document['bufferViews'][image['bufferView']]
            payload = blob[view.get('byteOffset', 0):view.get('byteOffset', 0) + view['byteLength']]
            pixels = np.asarray(Image.open(io.BytesIO(payload)).convert('RGBA'))
            is_keyed = 'index0_keyed' in image.get('name', '')
            # The generic writer may not retain the source texture name.
            matches = [name for name, candidate in [('opaque', opaque), ('index0_keyed', keyed)] if np.array_equal(pixels, candidate)]
            assert matches, (path, image.get('name'))
            texture_checks.append(dict(name=image.get('name'), matches=matches,
                                       rgbaSha256=hashlib.sha256(pixels.tobytes()).hexdigest()))
        for sampler in document.get('samplers', []):
            assert sampler.get('magFilter') == 9728 and sampler.get('minFilter') == 9728
            assert sampler.get('wrapS') == 33071 and sampler.get('wrapT') == 33071
    return dict(source=manifest['source'], sourceSha256=manifest['sourceSha256'], glbSha256=digest,
                vertices=len(positions), sourcePolygons=len(source['polygons']), triangles=triangles,
                submittedTriangles=submitted, omittedCoincidentTriangles=omitted_coincident,
                emptyPose=triangles == 0,
                maxPositionError=max_position_error, maxUvError=max_uv_error,
                sourceHasNormals=bool(len(normals)), maxNormalError=max_normal_error,
                differingNormalCorners=differing_normal_corners, textureChecks=texture_checks)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('output', type=Path)
    parser.add_argument('--member', help='One original JAR member; otherwise validate every MBAC')
    parser.add_argument('--texture', type=Path)
    parser.add_argument('--pattern-mask', type=int, default=0)
    parser.add_argument('--json', type=Path, required=True)
    args = parser.parse_args()
    report = json.loads(Path('output/mobile-mascot-capsule.json').read_text())
    poses = json.loads(Path('output/mobile-mascot-poses.json').read_text())['staticModels']
    package = report['packages'][0]
    assert hashlib.sha256(Path(package['path']).read_bytes()).hexdigest() == package['sha256']
    rows = []
    with zipfile.ZipFile(package['path']) as archive:
        members = [args.member] if args.member else sorted(name for name in archive.namelist() if name.endswith('.mbac'))
        for member in members:
            payload = archive.read(member)
            sha = hashlib.sha256(payload).hexdigest()
            path = args.output / (Path(member).name if args.member else member)
            rows.append(validate(path, payload, report['resources'][sha]['data'], poses[sha], args.pattern_mask, args.texture))
    summary = dict(models=len(rows), vertices=sum(row['vertices'] for row in rows),
                   sourcePolygons=sum(row['sourcePolygons'] for row in rows), triangles=sum(row['triangles'] for row in rows),
                   submittedTriangles=sum(row['submittedTriangles'] for row in rows),
                   omittedCoincidentTriangles=sum(len(row['omittedCoincidentTriangles']) for row in rows),
                   maxPositionError=max(row['maxPositionError'] for row in rows),
                   maxUvError=max(row['maxUvError'] for row in rows),
                   differingNormalCorners=sum(row['differingNormalCorners'] for row in rows),
                   authoredNormalCornersChanged=sum(row['differingNormalCorners'] for row in rows if row['sourceHasNormals']))
    result = dict(packageSha256=package['sha256'], positionTolerance=0.01, uvTolerance=1e-6,
                  normalComparisonTolerance=0.002, summary=summary, models=rows)
    args.json.parent.mkdir(parents=True, exist_ok=True)
    args.json.write_text(json.dumps(result, indent=2) + '\n', encoding='utf-8')
    print(json.dumps(summary, indent=2))


if __name__ == '__main__':
    main()

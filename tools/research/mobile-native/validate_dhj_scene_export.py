#!/usr/bin/env python3
"""Check saved DHJ scenes against original-JAR metadata and independent OBJ geometry.

The only optional executable is the multitool CLI. No game code executes.
Run the original-JAR track/model/pose audits and all ten OBJ references first.
"""
import argparse
import base64
import collections
import hashlib
import io
import json
import subprocess
import zipfile
import zlib
from pathlib import Path

import numpy as np
from PIL import Image
from validate_mascot_model_export import accessor, glb, normalize
from validate_mascot_pose_export import action_metadata


def digest(data):
    return hashlib.sha256(data).hexdigest()


def vector(value):
    return [value[key] for key in ('x', 'y', 'z') if key in value]


def track_metadata(actual):
    def binding(value, sky=False):
        row = dict(value)
        radius = row.pop('cullingRadius')
        if not sky: row['rawConstructorArgument'] = radius
        return row
    def solid(value):
        return {key: [vector(v) for v in item] if key in ('vertices', 'triangles') else item
                for key, item in value.items()}
    def placement(value, kind):
        row = dict(value)
        row['translation'] = vector(row['translation']); row['rotationRaw'] = vector(row['rotationRaw'])
        if kind == 'models': row['modelIndex'] = row.pop('index')
        else: assert row.pop('flags') == 0
        if kind == 'auxiliary': row['rawValues'] = vector(row['rawValues'])
        else: assert row.pop('rawValues') is None
        return row
    return dict(gridSize=vector(actual['gridSize']), startCell=vector(actual['startCell']),
                startPosition=vector(actual['startPosition']), startRotationRaw=vector(actual['startRotationRaw']),
                textures=actual['textures'], sky=binding(actual['sky'], True),
                models=[binding(v) for v in actual['models']],
                collision=[solid(v) for v in actual['collisionModels']],
                auxiliary=[solid(v) for v in actual['auxiliaryModels']],
                cells=[dict(offset=c['offset'], xy=vector(c['xy']), **{kind: [placement(v, kind) for v in c[kind]]
                           for kind in ('models', 'collision', 'auxiliary')}) for c in actual['cells']],
                paths=[dict(offset=v['offset'], cells=[vector(c) for c in v['cells']], points=[vector(p) for p in v['points']])
                       for v in actual['paths']],
                navigation=[dict(offset=v['offset'], position=vector(v['position']), rawValues=vector(v['rawValues']),
                                 links=[[i] for i in v['links']]) for v in actual['navigation']], parsedEnd=actual['parsedEnd'])


def model_metadata(actual, raw, reference):
    assert list(base64.b64decode(actual['formats'])) == reference['formats']
    for field in ('vertices', 'normals'):
        assert [vector(v) for v in actual[field]] == reference[field], field
    polygons = [dict(p, uv=[[uv['u'], uv['v']] for uv in p['uv']]) for p in actual['polygons']]
    assert polygons == reference['polygons']
    assert actual['bones'] == reference['bones'] and actual['sectionPadding'] == reference['padding']
    assert [[p['triangleCount'], p['quadCount']] for p in actual['patterns']] == [p[1] for p in reference['patterns']]
    assert actual['triangleCount'] == reference['counts']['texturedTriangles']
    assert actual['quadCount'] == reference['counts']['texturedQuads']
    for left, right in [('vertexOffset', 'vertices'), ('normalOffset', 'normals'), ('polygonOffset', 'polygons'), ('boneOffset', 'bones')]:
        assert actual[left] == reference['offsets'][right]
    assert actual['footerOffset'] == reference['footer']['offset']
    assert base64.b64decode(actual['footer']).hex() == reference['footer']['hex']
    assert [actual[k] for k in ('materialBits', 'indexBits', 'uvBits')] == list(raw[actual['polygonOffset']:actual['polygonOffset'] + 3])


def texture_material(document, blob, material, flags, member, archive, cache):
    key = (member, bool(flags & 1))
    if key not in cache:
        indexed = Image.open(io.BytesIO(archive.read(member)))
        assert indexed.mode == 'P'
        rgba = np.array(indexed.convert('RGBA'))
        if key[1]: rgba[np.array(indexed) == 0, 3] = 0
        cache[key] = rgba
    assert material.get('doubleSided', False) == bool(flags & 16)
    assert ('KHR_materials_unlit' in material.get('extensions', {})) == (not flags & 32)
    assert material.get('alphaMode', 'OPAQUE') == ('BLEND' if flags & 6 else 'MASK' if flags & 1 else 'OPAQUE')
    info = material['pbrMetallicRoughness']['baseColorTexture']
    texture = document['textures'][info['index']]
    sampler = document['samplers'][texture['sampler']]
    assert sampler.get('magFilter') == sampler.get('minFilter') == 9728
    assert sampler.get('wrapS') == sampler.get('wrapT') == 33071
    image = document['images'][texture['source']]
    view = document['bufferViews'][image['bufferView']]
    pixels = np.array(Image.open(io.BytesIO(blob[view.get('byteOffset', 0):view.get('byteOffset', 0) + view['byteLength']])).convert('RGBA'))
    assert np.array_equal(pixels, cache[key]), (member, flags, 'embedded pixels')
    return np.array([pixels.shape[1], pixels.shape[0]])


def geometry(document, blob, meshes, source, positions, normals, local_positions, basis, mask, texture, archive, cache,
             preserve_generated_normals=True):
    expected = collections.defaultdict(lambda: [[], [], []])
    omitted = []
    groups = collections.defaultdict(list)
    for index, polygon in enumerate(source['polygons']):
        if polygon['patternIndex'] and not mask & (1 << polygon['patternIndex']): continue
        groups[(polygon['patternIndex'], polygon['material'])].append((index, polygon))
    size = np.array(Image.open(io.BytesIO(archive.read(texture))).size)
    for (_, flags), polygons in groups.items():
        for index, polygon in polygons:
            ids = polygon['indices']
            face = normalize(np.cross(local_positions[ids[1]] - local_positions[ids[0]], local_positions[ids[2]] - local_positions[ids[0]]))
            face = normalize(face @ basis.T)
            for corners in ((0, 1, 2), (2, 1, 3))[:len(ids) - 2]:
                p = [positions[ids[i]] for i in corners]
                if len({tuple(v) for v in p}) < 3:
                    omitted.append(dict(sourcePolygonIndex=index, corners=list(corners), sourceVertexIndices=[ids[i] for i in corners]))
                    continue
                expected[flags][0].append(p)
                expected[flags][1].append([np.array(polygon['uv'][i]) / size for i in corners])
                expected[flags][2].append([normals[ids[i]] if len(normals) else face for i in corners])
    actual = collections.defaultdict(lambda: [[], [], []])
    for mesh in meshes:
        for primitive in mesh['primitives']:
            material = document['materials'][primitive['material']]
            flags = int(material['name'].split('mbac_flags_')[-1], 16)
            texture_material(document, blob, material, flags, texture, archive, cache)
            indices = np.array(accessor(document, blob, primitive['indices'])).reshape(-1, 3)
            for slot, attribute in enumerate(('POSITION', 'TEXCOORD_0', 'NORMAL')):
                actual[flags][slot].extend(np.array(accessor(document, blob, primitive['attributes'][attribute]))[indices])
    assert set(expected) == set(actual), (set(expected), set(actual))
    errors = [0., 0., 0.]
    triangles = 0
    for flags, values in expected.items():
        for slot, tolerance in enumerate((0.02, 1e-6, 0.002)):
            if slot == 2 and not len(normals) and not preserve_generated_normals: continue
            assert np.shape(actual[flags][slot]) == np.shape(values[slot])
            error = float(np.max(np.abs(np.array(actual[flags][slot]) - values[slot])))
            assert error <= tolerance, (flags, slot, error)
            errors[slot] = max(errors[slot], error)
        triangles += len(values[0])
    return triangles, omitted, errors


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('output', type=Path)
    parser.add_argument('--dll', type=Path, default=Path('output/mobile-wiring-build/bin/NeversoftMultitool/debug_net10.0/NeversoftMultitool.dll'))
    parser.add_argument('--run', action='store_true')
    parser.add_argument('--json', type=Path, required=True)
    args = parser.parse_args()
    census = json.loads(Path('output/mobile-mascot-capsule.json').read_text())
    poses = json.loads(Path('output/mobile-mascot-poses.json').read_text())
    tracks = json.loads(Path('output/mobile-dhj-tracks.json').read_text())['resources']
    golden = json.loads(Path('tests/NeversoftMultitool.Tests/GoldenFiles/DhjScenes.json').read_text())
    package = census['packages'][0]
    source = Path(package['path'])
    assert digest(source.read_bytes()) == package['sha256'] == golden['packageSha256']
    if args.run:
        args.output.mkdir(parents=True, exist_ok=True)
        result = subprocess.run(['dotnet', str(args.dll), 'dhj-scene', str(source.parent / 'Contents'), '-o', str(args.output)], capture_output=True)
        (args.output / 'cli.log').write_bytes(result.stdout + result.stderr)
        assert result.returncode == 0, (result.returncode, result.stdout[-3000:], result.stderr[-3000:])
    posed = {a['modelSha256']: a['poses'][0] for a in poses['animations']}
    rows = []
    with zipfile.ZipFile(source) as archive:
        for reference in golden['tracks']:
            folder = args.output / Path(reference['member']).stem
            manifest = json.loads((folder / 'scene.json').read_text())
            raw = archive.read(reference['member']); track = tracks[reference['sha256']]['data']
            assert manifest['sourceSha256'] == digest(raw) == reference['sha256']
            assert manifest['sourceBytes'] == len(raw) and manifest['source'] == reference['member']
            assert track_metadata(manifest['track']) == track
            assert len(manifest['sourceClassSha256']) == 8
            for member, sha in manifest['sourceClassSha256'].items(): assert digest(archive.read(member)) == sha
            for model in manifest['models']:
                raw_model = archive.read(model['member']); sha = digest(raw_model)
                assert model['sha256'] == sha
                model_metadata(model['data'], raw_model, census['resources'][sha]['data'])
                if model['actionMember']:
                    raw_action = archive.read(model['actionMember'])
                    assert model['actionSha256'] == digest(raw_action)
                    actual = dict(model['action'], sourceBytes=len(raw_action), sha256=digest(raw_action), sourceFrame=0,
                                  selectedAction=0, initialPatternMask=0, footerHex=base64.b64decode(model['action']['footer']).hex())
                    action_metadata(actual, census['resources'][digest(raw_action)]['data'], raw_action, 0, 0)
            for texture in manifest['textures']:
                raw_texture = archive.read(texture['member']); image = Image.open(io.BytesIO(raw_texture))
                assert digest(raw_texture) == texture['sha256'] and image.size == (texture['width'], texture['height'])
            document, blob, sha = glb(folder / 'scene.glb')
            assert manifest['sceneOutput']['sha256'] == sha
            assert manifest['sceneOutput']['bytes'] == (folder / 'scene.glb').stat().st_size
            mesh_map = {mesh['name']: mesh for mesh in document.get('meshes', [])}
            assert len(mesh_map) == len(reference['objects']) == len(manifest['placements'])
            positions = np.frombuffer(zlib.decompress(base64.b64decode(reference['positionsZlibFloat64Base64'])), '<f8').reshape(-1, 3)
            normals = np.frombuffer(zlib.decompress(base64.b64decode(reference['normalsZlibFloat64Base64'])), '<f8').reshape(-1, 3)
            cache = {}; saved = omitted_count = 0; max_errors = np.zeros(3)
            for index, (item, instance) in enumerate(zip(reference['objects'], manifest['placements'])):
                assert instance['index'] == index and instance['name'] == item['name']
                assert instance['binding']['model'] == item['model'] and instance['binding']['texture'] == item['texture']
                assert vector(instance['cell']) == item['cell'] and instance['placement']['offset'] == item['sourceOffset']
                assert instance['patternMask'] == item['patternMask']
                # JSON uses the shortest decimal that round-trips a float32;
                # compare its native bits, not an incidental float64 spelling.
                assert np.array_equal(np.array(instance['worldMatrix'], dtype=np.float32), np.array(item['matrix'], dtype=np.float32))
                assert instance['hasAction'] == bool(item['actionSha256'])
                raw_placement = next(p for c in manifest['track']['cells'] for p in c['models'] if p['offset'] == item['sourceOffset'])
                assert instance['placement'] == raw_placement
                assert instance['binding'] == manifest['track']['models'][raw_placement['index']]
                model = census['resources'][item['modelSha256']]['data']
                local_pose = posed[item['modelSha256']] if item['actionSha256'] else poses['staticModels'][item['modelSha256']]
                local = np.frombuffer(base64.b64decode(local_pose['positionsFloat64Base64']), '<f8').reshape(-1, 3)
                points = positions[item['vertexStart']:item['vertexStart'] + item['vertexCount']]
                directions = normals[item['normalStart']:item['normalStart'] + item['normalCount']]
                count, omitted, errors = geometry(document, blob, [mesh_map[item['name']]], model, points, directions, local,
                                                  np.array(item['basisFixed12']) / 4096, item['patternMask'], item['texture'], archive, cache)
                assert sorted(instance['omittedCoincidentTriangles'], key=lambda x: (x['sourcePolygonIndex'], x['corners'])) == sorted(omitted, key=lambda x: (x['sourcePolygonIndex'], x['corners']))
                assert instance['submittedTriangles'] == count + len(omitted)
                saved += count; omitted_count += len(omitted); max_errors = np.maximum(max_errors, errors)
            for node in document.get('nodes', []):
                assert not any(key in node for key in ('matrix', 'translation', 'rotation', 'scale'))
                assert not node.get('extras', {}).get('neversoftSky')
            assert manifest['sceneOutput']['exportTriangles'] == saved
            assert manifest['sceneOutput']['submittedTriangles'] == saved + omitted_count == reference['submittedTriangles']
            sky_doc, sky_blob, sky_sha = glb(folder / 'sky.glb')
            assert sky_sha == manifest['skyOutput']['sha256']
            assert manifest['skyOutput']['bytes'] == (folder / 'sky.glb').stat().st_size
            sky = manifest['track']['sky']; sky_model = next(m for m in manifest['models'] if m['member'] == sky['model'])
            assert sky_model['actionMember'] is None and sky_model['action'] is None
            sky_pose = poses['staticModels'][sky_model['sha256']]
            sky_points = np.frombuffer(base64.b64decode(sky_pose['positionsFloat64Base64']), '<f8').reshape(-1, 3)
            sky_normals = np.frombuffer(base64.b64decode(sky_pose['normalsFloat64Base64']), '<f8').reshape(-1, 3)
            if len(sky_normals): sky_normals = normalize(sky_normals)
            sky_count, sky_omitted, sky_errors = geometry(sky_doc, sky_blob, sky_doc['meshes'],
                census['resources'][sky_model['sha256']]['data'], sky_points, sky_normals, sky_points, np.eye(3), 0, sky['texture'], archive, cache,
                preserve_generated_normals=False)
            assert manifest['skyOutput']['exportTriangles'] == sky_count
            assert manifest['skyOutput']['submittedTriangles'] == sky_count + len(sky_omitted)
            assert manifest['sky']['binding'] == sky and manifest['sky']['omittedCoincidentTriangles'] == sky_omitted
            assert all(mesh.get('extras', {}).get('neversoftSky') for mesh in sky_doc['meshes'])
            rows.append(dict(member=reference['member'], sourceSha256=reference['sha256'], placements=len(reference['objects']),
                             submittedTriangles=saved + omitted_count, savedTriangles=saved, omittedCoincidentTriangles=omitted_count,
                             skyTriangles=sky_count, sceneSha256=sha, skySha256=sky_sha,
                             maxPositionError=float(max_errors[0]), maxUvError=float(max_errors[1]), maxNormalError=float(max_errors[2])))
            print('Validated', reference['member'], len(reference['objects']), 'placements', saved, 'triangles', flush=True)
    summary = {key: sum(row[key] for row in rows) for key in ('placements', 'submittedTriangles', 'savedTriangles', 'omittedCoincidentTriangles', 'skyTriangles')}
    summary.update(tracks=len(rows), maxPositionError=max(row['maxPositionError'] for row in rows),
                   maxUvError=max(row['maxUvError'] for row in rows), maxNormalError=max(row['maxNormalError'] for row in rows))
    assert summary['tracks'] == 10 and summary['placements'] == 1118
    args.json.parent.mkdir(parents=True, exist_ok=True)
    args.json.write_text(json.dumps(dict(packageSha256=package['sha256'], summary=summary, tracks=rows), indent=2) + '\n')
    print(json.dumps(summary, indent=2))


if __name__ == '__main__':
    main()

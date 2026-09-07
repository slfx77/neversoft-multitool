#!/usr/bin/env python3
"""Audit all 66 actual N-Gage startup exports against original archive bytes.

The original ARM boot rule and bounded TRG parser are separate research inputs.
Indexed PSX pixels are decoded directly from the original palette/index arrays;
portable glTF ABR alpha approximations are checked separately from source pixels.
No game code executes. --run invokes only the multitool CLI.
"""
import argparse
import base64
import collections
import hashlib
import io
import json
import math
import re
import struct
import subprocess
from pathlib import Path

import numpy as np
from PIL import Image
from inspect_ngage_scene import load, node_ranges, boot_nodes
from inspect_ngage_startup import bank_objects
from validate_mascot_model_export import glb, accessor


def sha(data):
    return hashlib.sha256(data).hexdigest()


def psx_textures(data):
    """Raw indexed PS1 pages in authored row order (no C# decoder dependency)."""
    u32 = lambda p: struct.unpack_from('<I', data, p)[0]
    objects = u32(8); meshes = u32(12 + 36 * objects); at = u32(4)
    for _ in range(18):
        tag = u32(at); at += 4
        if tag == 0xffffffff: break
        length = u32(at); at += 4 + length
        assert at <= len(data)
    else: raise ValueError('PSX metadata bound')
    at += 4 * meshes
    count = u32(at); at += 4
    names = struct.unpack_from('<' + 'I' * count, data, at); at += count * 4
    palettes = {}
    for size in (16, 256):
        count = u32(at); at += 4
        for _ in range(count):
            key = u32(at); at += 4
            colors = np.array(struct.unpack_from('<' + 'H' * size, data, at), dtype=np.uint16); at += 2 * size
            rgba = np.zeros((size, 4), dtype=np.uint8)
            rgba[:, :3] = np.stack([(colors >> shift & 31) * 255 // 31 for shift in (0, 5, 10)], axis=-1)
            key_slots = (colors & 0x7fff) == 0x7c1f
            if np.any(key_slots):
                first = int(np.flatnonzero(key_slots)[0])
                stp = (colors & 0x8000 != 0) | (colors == 0) | (np.arange(size) > first)
                rgba[:, 3] = np.where(stp, 254, 253)
                rgba[key_slots] = 0
            else: rgba[:, 3] = 254
            palettes[size, key] = rgba
    count = u32(at); at += 4 + count * 4
    result = []
    for index in range(count):
        offset = at
        _, size, palette, name, width, height = struct.unpack_from('<4I2H', data, at); at += 20
        assert size in (16, 256) and 0 < width <= 4096 and 0 < height <= 4096
        stride = ((width + 3) & ~3) // 2 if size == 16 else ((width + 1) & ~1)
        length = stride * height
        assert at + length <= len(data)
        encoded = np.frombuffer(data[at:at + length], dtype=np.uint8).reshape(height, stride)
        if size == 16:
            indices = np.stack([encoded & 15, encoded >> 4], axis=-1).reshape(height, stride * 2)[:, :width]
        else: indices = encoded[:, :width]
        result.append(dict(hash=names[name], offset=offset, rgba=palettes[size, palette][indices]))
        at += length
        padding = 2 if height & 1 and stride & 3 else 0
        if not (index == count - 1 and at == len(data)): at += padding
    assert at == len(data), ('PSX texture EOF', at, len(data))
    return result


def portable(rgba, rate):
    rgba = rgba.copy(); opaque = rgba[:, :, 3] == 253; stp = rgba[:, :, 3] == 254
    rgba[opaque, 3] = 255
    if rate is None: rgba[stp, 3] = 255
    elif rate == 0: rgba[stp, 3] = 128
    elif rate == 2:
        rgba[stp, 3] = np.max(rgba[stp, :3], axis=1); rgba[stp, :3] = 0
    elif rate in (1, 3):
        if not np.any(opaque): rgba[stp, 3] = 255 if rate == 1 else 64
        else:
            rgb = rgba[stp, :3].astype(np.int32)
            luma = (rgb @ [77, 150, 29]) >> 8
            rgba[stp, 3] = luma if rate == 1 else np.rint(luma * .25).astype(np.uint8)
            rgba[stp, :3] = 255
    else: raise ValueError(rate)
    return rgba


def rotation(angles):
    x, y, z = [(v & 4095) * 2 * math.pi / 4096 for v in angles]
    rx = np.array([[1, 0, 0], [0, math.cos(x), -math.sin(x)], [0, math.sin(x), math.cos(x)]])
    ry = np.array([[math.cos(y), 0, math.sin(y)], [0, 1, 0], [-math.sin(y), 0, math.cos(y)]])
    rz = np.array([[math.cos(z), -math.sin(z), 0], [math.sin(z), math.cos(z), 0], [0, 0, 1]])
    flip = np.diag([1, -1, -1])
    return (flip @ ry @ rx @ rz @ flip).T


def placement_checks(manifest, trigger, objects):
    nodes = node_ranges(trigger); raw_nodes = {}; models = {}; alternates = set()
    assert len(manifest['triggerNodes']) == len(nodes)
    for row in manifest['triggerNodes']:
        index, start, end, kind = nodes[row['index']]
        assert row['offset'] == start and row['typeId'] == kind
        if kind != 1: continue
        subtype, priority, links = struct.unpack_from('<3H', trigger, start + 2)
        assert row['subType'] == subtype
        at = start + 8 + links * 2
        if priority in (0x1000, 0x1001):
            stop = trigger.index(255, at, end)
            assert row['baddyFlags'] == list(trigger[at:stop])
            assert row['startupCreateFlagOne'] == (1 in trigger[at:stop])
            at = (stop + 4) & ~3
        else: at = (at + 3) & ~3
        if 'positionRaw' in row:
            assert row['positionRaw'] == list(struct.unpack_from('<3i', trigger, at)), (index, 'position')
            assert row['anglesRaw'] == list(struct.unpack_from('<3h', trigger, at + 12)), (index, 'angles')
            raw_nodes[index] = row
            script = at + 18
            if subtype == 402:
                refs = [(p, struct.unpack_from('<I', trigger, (p + 5) & ~3)[0]) for p in range(script, end - 5, 2)
                        if trigger[p:p + 2] == b'\x2f\x21']
                # The exact supplied scripts have one model reference, except
                # four Roswell records whose first instruction sets the default
                # model before two later conditional replacements.
                assert len(refs) in (1, 3)
                if len(refs) == 3: assert refs[0][0] == script
                models[index] = refs[0][1]
            elif subtype == 401:
                script = (script + 3) & ~3
                checksum, associated = struct.unpack_from('<2I', trigger, script)
                assert row['modelChecksum'] == checksum
                models[index] = checksum
                if associated:
                    at = script + 8; alternate = []
                    while at + 4 <= end:
                        value = struct.unpack_from('<I', trigger, at)[0]; at += 4
                        if value == 0: break
                        alternate.append(value)
                    assert row.get('alternateModelChecksums', []) == alternate
                    alternates.update(alternate)
    object_indices = collections.defaultdict(list)
    for obj in objects: object_indices[obj['modelChecksum']].append(obj['index'])
    expected_placements = {obj['index']: [-1] for obj in objects}; instanced = set()
    for index, checksum in models.items():
        if checksum not in object_indices: continue
        instanced.add(checksum); node = raw_nodes[index]
        point = np.array(node['positionRaw']) / 2.25
        candidates = object_indices[checksum]
        coincident = next((i for i in candidates if np.linalg.norm(np.array(objects[i]['positionRaw']) / 9216 - point) <= 16), None)
        target = candidates[0] if coincident is None else coincident
        if coincident is not None and -1 in expected_placements[target]: expected_placements[target].remove(-1)
        expected_placements[target].append(index)
    for checksum in alternates - instanced:
        for index in object_indices.get(checksum, []):
            if -1 in expected_placements[index]: expected_placements[index].remove(-1)
    assert [(row['bankObjectIndex'], row['triggerNodeIndex']) for row in manifest['authoredBankPlacements']] == [
        (index, node) for index, placements in expected_placements.items() for node in sorted(placements)], 'complete authored placement census'
    error = 0.
    for row in manifest['authoredBankPlacements']:
        actual = np.array(row['matrix']).reshape(4, 4); expected = np.eye(4)
        if row['triggerNodeIndex'] == -1:
            expected[3, :3] = np.array(objects[row['bankObjectIndex']]['positionRaw']) / 9216 * [1, -1, -1]
        else:
            node = raw_nodes[row['triggerNodeIndex']]
            expected[:3, :3] = rotation(node['anglesRaw'])
            expected[3, :3] = np.array(node['positionRaw']) / 2.25 * [1, -1, -1]
        delta = float(np.max(np.abs(actual - expected)))
        assert np.allclose(actual, expected, rtol=2e-7, atol=.002), (row, expected.tolist(), delta)
        error = max(error, delta)
    return error


def node_matrix(node):
    if 'matrix' in node: return np.array(node['matrix']).reshape(4, 4)
    x, y, z, w = node.get('rotation', [0, 0, 0, 1])
    result = np.eye(4)
    result[:3, :3] = np.array([[1-2*(y*y+z*z), 2*(x*y-z*w), 2*(x*z+y*w)],
                              [2*(x*y+z*w), 1-2*(x*x+z*z), 2*(y*z-x*w)],
                              [2*(x*z-y*w), 2*(y*z+x*w), 1-2*(x*x+y*y)]]).T
    result[:3, :3] = np.diag(node.get('scale', [1, 1, 1])) @ result[:3, :3]
    result[3, :3] = node.get('translation', [0, 0, 0])
    return result


def saved_placements(manifest, document, require_map):
    if 'sceneMeshes' not in manifest:
        assert not require_map, 'sceneMeshes provenance required for final placement join'
        return None
    meshes = manifest['sceneMeshes']; nodes = manifest['sceneNodes']; parents = {}
    for node in nodes:
        for child in node['children']:
            assert child not in parents
            parents[child] = node['index']
    world_cache = {}
    def world(index):
        if index not in world_cache:
            matrix = np.array(nodes[index]['matrix']).reshape(4, 4)
            world_cache[index] = matrix @ world(parents[index]) if index in parents else matrix
        return world_cache[index]
    expected = collections.defaultdict(list)
    for node in nodes:
        if 'meshIndex' not in node: continue
        mesh = meshes[node['meshIndex']]
        assert mesh['index'] == node['meshIndex']
        if mesh['isSkinned'] or not mesh['submittedTriangles']: continue
        shift = np.eye(4); shift[3, :3] = mesh['exportLocalSeparation']
        expected[mesh['name']].append((node['index'], shift @ world(node['index'])))
    count = 0; maximum = 0.
    for node in document.get('nodes', []):
        if 'mesh' not in node or 'skin' in node: continue
        name = document['meshes'][node['mesh']]['name']; actual = node_matrix(node)
        matches = [i for i, (_, matrix) in enumerate(expected[name]) if np.allclose(actual, matrix, rtol=2e-7, atol=.002)]
        assert matches, ('saved mesh lacks authored placement', name, actual.tolist())
        _, matrix = expected[name].pop(matches[0]); maximum = max(maximum, float(np.max(np.abs(matrix - actual))))
        count += 1
    assert not any(expected.values()), ('authored drawable omitted from GLB', [(name, len(values)) for name, values in expected.items() if values])
    return dict(nodes=count, maximumMatrixError=maximum, basis='authored world matrix with explicitly recorded existing local overlay separation')


def authored_scene_nodes(manifest, geometry):
    object_count = struct.unpack_from('<I', geometry, 8)[0]
    bank = collections.defaultdict(list)
    for placement in manifest['authoredBankPlacements']: bank[placement['bankObjectIndex']].append(placement)
    count = 0; rebased = 0
    for node in manifest['sceneNodes']:
        match = re.match(r'(object|objects)_(\d+)(?:_node_(-?\d+))?', node['name'])
        if not match: continue  # pickups keep the shared terrain-grounding policy
        if '__blend' in node['name']:
            # Existing PS1 export moves per-face transparent origins to their
            # centroids and subtracts that local centre from the vertices.
            # Their document-to-GLB transforms are checked by saved_placements;
            # the separate complete bank census retains authored object origins.
            rebased += 1; continue
        index = int(match[2]); actual = np.array(node['matrix']).reshape(4, 4)
        if match[1] == 'object':
            assert index < object_count
            raw = struct.unpack_from('<3i', geometry, 12 + 36 * index + 4)
            expected = np.eye(4); expected[3, :3] = np.array(raw) / 9216 * [1, -1, -1]
            candidates = [expected]
        else:
            candidates = [np.array(p['matrix']).reshape(4, 4) for p in bank[index]
                          if match[3] is None or p['triggerNodeIndex'] == int(match[3])]
        assert any(np.allclose(actual, candidate, rtol=2e-7, atol=.002) for candidate in candidates), ('source-to-document placement', node)
        count += 1
    return dict(directAuthoredOriginNodes=count, transparentCentroidRebasedNodes=rebased)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('output', type=Path)
    parser.add_argument('--dll', type=Path)
    parser.add_argument('--run', action='store_true')
    parser.add_argument('--require-mesh-map', action='store_true')
    parser.add_argument('--json', type=Path, required=True)
    args = parser.parse_args()
    native, _, originals = load(); members = {name.casefold(): (name, data) for name, data in originals.items()}
    golden = json.loads(Path('tests/NeversoftMultitool.Tests/GoldenFiles/NgageStartup.json').read_text())
    assert sha(native) == golden['nativeSha256']
    if args.run:
        assert args.dll
        catalog = json.loads(Path('Sample/Builds/mobile-catalog.json').read_text(encoding='utf-8-sig'))
        variant = next(v for v in catalog['variants'] if v.get('title', {}).get('id') == 'thps-ngage' and v['status'] == 'imported')
        archive = next((Path('Sample/Builds') / variant['outputPath'] / 'Contents').rglob('game_data.dz'))
        args.output.mkdir(parents=True, exist_ok=True)
        for players, mode in ((1, 0), (2, 0), (2, 10)):
            result = subprocess.run(['dotnet', str(args.dll), 'ngage-scene', str(archive), '-o', str(args.output / f'p{players}-m{mode}'),
                                     '--players', str(players), '--mode', str(mode)], capture_output=True)
            (args.output / f'p{players}-m{mode}.log').write_bytes(result.stdout + result.stderr)
            assert result.returncode == 0, (players, mode, result.stdout[-3000:], result.stderr[-3000:])
            print('CLI succeeded', players, mode, flush=True)
    source_textures = {name.casefold(): psx_textures(data) for name, data in originals.items() if name.casefold().endswith('.psx')}
    texture_variants = {}
    for name, textures in source_textures.items():
        for texture in textures:
            for rate in (None, 0, 1, 2, 3):
                rgba = portable(texture['rgba'], rate)
                texture_variants.setdefault((name, texture['hash']), []).append((rate, sha(rgba.tobytes()), rgba.shape, texture['offset']))
    rows = []
    for root in golden['roots']:
        trigger = members[root['trigger'].casefold()][1]
        boot = boot_nodes(trigger)
        for state in root['states']:
            folder = args.output / f"p{state['players']}-m{state['nativeMode']}" / Path(root['geometry']).stem
            actual = json.loads((folder / 'scene.json').read_text())
            for field in ('geometry', 'geometrySha256', 'triggerSha256'): assert actual[field] == root[field], field
            for field in ('players', 'nativeMode', 'usesAutoexec2', 'bootNodeIndices', 'bank', 'bankSha256'): assert actual[field] == state[field], field
            assert base64.b64decode(actual['originalTriggerBytes']) == trigger
            objects = bank_objects(members[state['bank'].casefold()][1]) if state['bank'] else []
            assert actual['bankObjects'] == [{k:v for k,v in row.items() if k != 'sourceOffset'} for row in objects]
            expected_spools = list(dict.fromkeys(c['operands'][0] + '.psx' for n in boot if n['index'] in state['bootNodeIndices']
                                                for c in n['commands'] if c['opcode'] == 0x7e))
            assert actual['startupSpooledRegions'] == expected_spools
            position_error = placement_checks(actual, trigger, objects)
            source_node_checks = authored_scene_nodes(actual, members[root['geometry'].casefold()][1])
            read_names = set()
            for source in actual['sourceMembers']:
                name, raw = members[source['name'].casefold()]
                assert source == dict(name=name, sha256=sha(raw), bytes=len(raw))
                read_names.add(name.casefold())
            document, blob, digest = glb(folder / 'scene.glb')
            assert digest == actual['glbSha256'] and (folder / 'scene.glb').stat().st_size == actual['glbBytes']
            assert not any(mesh.get('extras', {}).get('neversoftSky') for mesh in document.get('meshes', []))
            placement_join = saved_placements(actual, document, args.require_mesh_map)
            triangles = sum(len(accessor(document, blob, primitive['indices'])) // 3
                            for mesh in document.get('meshes', []) for primitive in mesh['primitives'])
            assert triangles == actual['exportTriangles']
            texture_metadata = collections.defaultdict(list)
            for texture in actual['textures']:
                if 'pngSha256' in texture: texture_metadata[texture['pngSha256']].append(texture)
            texture_checks = []
            for image in document.get('images', []):
                view = document['bufferViews'][image['bufferView']]
                png = blob[view.get('byteOffset', 0):view.get('byteOffset', 0) + view['byteLength']]
                assert sha(png) in texture_metadata, ('untracked embedded image', folder, image)
                pixels = np.array(Image.open(io.BytesIO(png)).convert('RGBA'))
                pixel_hash = sha(pixels.tobytes()); matches = []
                for texture in texture_metadata[sha(png)]:
                    for name in read_names:
                        for rate, reference_hash, shape, offset in texture_variants.get((name, texture['nativeChecksum']), []):
                            if reference_hash == pixel_hash and shape == pixels.shape:
                                matches.append(dict(member=members[name][0], textureOffset=offset, nativeChecksum=texture['nativeChecksum'], portableAbrRate=rate))
                assert matches, ('pixels differ from original palette/index data', folder, image, texture_metadata[sha(png)])
                texture_checks.append(dict(name=image.get('name'), rgbaSha256=pixel_hash, width=pixels.shape[1], height=pixels.shape[0], sourceMatches=matches))
            rows.append(dict(geometry=root['geometry'], players=state['players'], nativeMode=state['nativeMode'], bank=state['bank'],
                             bankObjects=len(objects), authoredPlacements=len(actual['authoredBankPlacements']), savedPlacements=placement_join,
                             sourceNodeChecks=source_node_checks,
                             maxPlacementError=position_error, triangles=triangles, textures=texture_checks, glbSha256=digest))
            print('verified', folder, triangles, len(texture_checks), flush=True)
    for root in golden['roots']:
        a = args.output / 'p1-m0' / Path(root['geometry']).stem / 'scene.glb'
        b = args.output / 'p2-m10' / Path(root['geometry']).stem / 'scene.glb'
        assert a.read_bytes() == b.read_bytes(), ('mode10 geometry mismatch', root['geometry'])
    report = dict(nativeSha256=sha(native), scenes=len(rows), states=[[1,0],[2,0],[2,10]],
                  mode10ByteIdenticalToSinglePlayer=True, sourceTextureRecords=sum(map(len, source_textures.values())),
                  triangles=sum(row['triangles'] for row in rows), textureChecks=sum(len(row['textures']) for row in rows), rows=rows)
    args.json.parent.mkdir(parents=True, exist_ok=True); args.json.write_text(json.dumps(report, indent=2) + '\n')
    print('verified all 66 exports', args.json)


if __name__ == '__main__':
    main()

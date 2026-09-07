#!/usr/bin/env python3
"""NumPy affine/axis-angle reference for the independently decoded MBAC/MTRA.

References are J2ME-Loader Action.java and micro3d/src/utils.cpp, recorded in
mobile-mascot-capsule.md. Uses double precision for comparison tolerances;
it does not execute the game's classes or claim native handset pixel fidelity.
"""
import argparse
import base64
import hashlib
import json
import math
from pathlib import Path

import numpy as np


def affine(values):
    result = np.eye(4)
    result[:3] = np.asarray(values, dtype=np.float64).reshape(3, 4)
    result[:3, :3] /= 4096
    return result


def interpolate(keys, frame):
    if not keys or any(a[0] >= b[0] for a, b in zip(keys, keys[1:])):
        raise ValueError('empty/unordered keys')
    if frame < keys[0][0]:
        raise ValueError('reference frame precedes first authored key')
    if frame >= keys[-1][0]:
        return np.asarray(keys[-1][1:], dtype=np.float64)
    for first, last in zip(keys, keys[1:]):
        if first[0] <= frame < last[0]:
            weight = (frame - first[0]) / (last[0] - first[0])
            return np.asarray(first[1:]) * (1 - weight) + np.asarray(last[1:]) * weight
    raise ValueError('unreachable interpolation')


def axis_rotation(direction):
    x, y, z = direction
    if x == 0 and y == 0:
        return np.diag([1, -1, -1]) if z < 0 else np.eye(3)
    direction = np.asarray(direction) / np.linalg.norm(direction)
    axis = np.cross([0, 0, 1], direction)
    sine = np.linalg.norm(axis)
    axis /= sine
    cosine = direction[2]
    x, y, z = axis
    cross = np.asarray([[0, -z, y], [z, 0, -x], [-y, x, 0]])
    return np.eye(3) * cosine + np.outer(axis, axis) * (1 - cosine) + cross * sine


def action_matrix(bone, frame):
    kind = bone['type']
    if kind == 0:
        return affine(bone['affineRaw'])
    result = np.eye(4)
    if kind == 1:
        return result
    if 'translation' in bone:
        result[:3, 3] = interpolate(bone['translation'], frame)
    elif 'translationConstant' in bone:
        result[:3, 3] = bone['translationConstant']
    basis = axis_rotation(interpolate(bone['rotationAxis'], frame))
    roll = float(interpolate(bone['roll'], frame)[0]) if 'roll' in bone else bone.get('rollConstant', 0)
    radians = roll * math.pi / 2048
    sine, cosine = math.sin(radians), math.cos(radians)
    basis = basis @ np.asarray([[cosine, -sine, 0], [sine, cosine, 0], [0, 0, 1]])
    if 'scale' in bone:
        basis = basis @ np.diag(interpolate(bone['scale'], frame) / 4096)
    result[:3, :3] = basis
    return result


def pose(model, action=None, frame=0):
    bones = model['bones']
    if action is not None and (len(action['bones']) != len(bones) or not 0 <= frame <= action['frameCount']):
        raise ValueError('incompatible action or frame')
    original = np.asarray(model['vertices'], dtype=np.float64)
    positions = np.zeros_like(original)
    normals = np.zeros((len(model['normals']), 3), dtype=np.float64)
    matrices = []
    for i, bone in enumerate(bones):
        parent = np.eye(4) if bone['parent'] == -1 else matrices[bone['parent']]
        matrix = parent @ affine(bone['affineRaw'])
        if action is not None:
            matrix = matrix @ action_matrix(action['bones'][i], frame)
        matrices.append(matrix)
        start, count = bone['vertexStart'], bone['vertexCount']
        source = original[start:start + count]
        positions[start:start + count] = source @ matrix[:3, :3].T + matrix[:3, 3]
        if len(normals):
            normals[start:start + count] = np.asarray(model['normals'][start:start + count]).reshape(-1, 3) @ matrix[:3, :3].T
    mask = 0
    if action is not None:
        for key, value in action['dynamic']:
            if key <= int(frame):
                mask = value
    triangles = 0
    for polygon in model['polygons']:
        pattern = polygon['patternIndex']
        bits = 0 if pattern == 0 else 1 << pattern
        if (mask & bits) == bits:
            triangles += len(polygon['indices']) - 2
    return dict(frame=frame, patternMask=mask, visibleTriangles=triangles,
                bounds=[positions.min(axis=0).tolist(), positions.max(axis=0).tolist()],
                positionsFloat64Base64=base64.b64encode(positions.astype('<f8').tobytes()).decode(),
                normalsFloat64Base64=base64.b64encode(normals.astype('<f8').tobytes()).decode(),
                boneMatrices=[matrix[:3].reshape(-1).tolist() for matrix in matrices])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--input', type=Path, default=Path('output/mobile-mascot-capsule.json'))
    parser.add_argument('--output', type=Path, default=Path('output/mobile-mascot-poses.json'))
    parser.add_argument('--action-golden', type=Path, help='Optional compact production-test golden with every action field and sampled pose')
    args = parser.parse_args()
    corpus = json.loads(args.input.read_text(encoding='utf-8'))
    reference_package = corpus['locations'][0]['packageSha256']
    members = {row['member']:row['sha256'] for row in corpus['locations'] if row['packageSha256'] == reference_package}
    models, animations = {}, []
    for digest, resource in corpus['resources'].items():
        if resource['data']['kind'] == 'MBAC':
            models[digest] = pose(resource['data'])
    for member, digest in members.items():
        if not member.endswith('.mtra'):
            continue
        model_hash = members[member[:-5] + '.mbac']
        model = corpus['resources'][model_hash]['data']
        table = corpus['resources'][digest]['data']
        for index, action in enumerate(table['actions']):
            frames = [0, 0.5, action['frameCount'] / 2, action['frameCount']]
            animations.append(dict(member=member, modelSha256=model_hash, actionSha256=digest, actionIndex=index,
                                   poses=[pose(model, action, frame) for frame in frames]))
    summary = dict(staticModels=len(models), actions=len(animations), sampledPoses=sum(len(a['poses']) for a in animations))
    document = dict(summary=summary, arithmetic='float64 independent reference; compare production float32 with an explicit tolerance',
                    staticModels=models, animations=animations)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(document, indent=2) + '\n', encoding='utf-8')
    if args.action_golden:
        rows = [dict(member=a['member'], sha256=a['actionSha256'], modelMember=a['member'][:-5] + '.mbac',
                     modelSha256=a['modelSha256'], data=corpus['resources'][a['actionSha256']]['data'], poses=a['poses'])
                for a in animations]
        args.action_golden.parent.mkdir(parents=True, exist_ok=True)
        args.action_golden.write_text(json.dumps(dict(packageSha256=reference_package, actions=rows), separators=(',', ':')) + '\n', encoding='utf-8')
    print(json.dumps(summary))


if __name__ == '__main__':
    main()

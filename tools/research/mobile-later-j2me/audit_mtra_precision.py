#!/usr/bin/env python3
"""Compare float32 angle construction against the independent double MTRA poses."""
import base64
import json
from pathlib import Path
import zipfile
import numpy as np
from inspect_mascot_capsule import mbac
from mascot_pose_reference import interpolate, affine
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402


def action(bone, frame, mode):
    if bone['type'] == 0:
        return affine(bone['affineRaw']).astype('float32')
    result = np.eye(4, dtype='float32')
    if bone['type'] == 1:
        return result
    direction = interpolate(bone['rotationAxis'], frame).astype('float32')
    if direction[0] == direction[1] == 0:
        basis = np.diag([1, -1, -1]).astype('float32') if direction[2] < 0 else np.eye(3, dtype='float32')
    else:
        unit = direction / np.linalg.norm(direction)
        axis = np.cross(np.array([0, 0, 1], dtype='float32'), unit)
        axis /= np.linalg.norm(axis)
        angle = np.arccos(np.clip(unit[2], np.float32(-1), np.float32(1))) if mode == 'acos' else np.float32(np.arctan2(np.hypot(float(direction[0]), float(direction[1])), float(direction[2])))
        sine, cosine = np.sin(angle), np.cos(angle)
        x, y, z = axis
        cross = np.array([[0, -z, y], [z, 0, -x], [-y, x, 0]], dtype='float32')
        basis = np.eye(3, dtype='float32') * cosine + np.outer(axis, axis) * (1 - cosine) + cross * sine
    roll = interpolate(bone['roll'], frame)[0] if 'roll' in bone else bone.get('rollConstant', 0)
    radians = np.float32(roll) * (np.float32(np.pi) / np.float32(2048))
    sine, cosine = np.sin(radians), np.cos(radians)
    basis = basis @ np.array([[cosine, -sine, 0], [sine, cosine, 0], [0, 0, 1]], dtype='float32')
    if 'scale' in bone:
        basis = basis @ np.diag(interpolate(bone['scale'], frame).astype('float32') / np.float32(4096))
    result[:3, :3] = basis
    if 'translation' in bone:
        result[:3, 3] = interpolate(bone['translation'], frame).astype('float32')
    elif 'translationConstant' in bone:
        result[:3, 3] = bone['translationConstant']
    return result


def main():
    golden = json.loads(Path('tests/NeversoftMultitool.Tests/GoldenFiles/MascotCapsuleActions.json').read_text())
    results = {}
    with zipfile.ZipFile(mobile_package(golden['packageSha256'])) as archive:
        for mode in ('acos', 'atan2'):
            maximum = dict(position=0.0, normal=0.0)
            worst = {}
            for entry in golden['actions']:
                model = mbac(archive.read(entry['modelMember']))
                for sample in entry['poses']:
                    matrices = []
                    for i, bone in enumerate(model['bones']):
                        parent = matrices[bone['parent']] if bone['parent'] >= 0 else np.eye(4, dtype='float32')
                        matrix = parent @ affine(bone['affineRaw']).astype('float32') @ action(entry['data']['actions'][0]['bones'][i], sample['frame'], mode)
                        matrices.append(matrix)
                        start, end = bone['vertexStart'], bone['vertexStart'] + bone['vertexCount']
                        if start == end:
                            continue
                        for kind, field, encoded in [('position', 'vertices', 'positionsFloat64Base64'), ('normal', 'normals', 'normalsFloat64Base64')]:
                            if not model[field]:
                                continue
                            values = np.array(model[field][start:end], dtype='float32') @ matrix[:3, :3].T
                            if kind == 'position':
                                values += matrix[:3, 3]
                            expected = np.frombuffer(base64.b64decode(sample[encoded]), dtype='<f8').reshape(-1, 3)[start:end]
                            error = float(np.abs(values - expected).max())
                            if error > maximum[kind]:
                                maximum[kind] = error
                                worst[kind] = dict(member=entry['member'], frame=sample['frame'], bone=i)
            results[mode] = dict(maximum=maximum, worst=worst)
    Path('output/mobile-mtra-precision.json').write_text(json.dumps(results, indent=2) + '\n')
    print(json.dumps(results))


if __name__ == '__main__':
    main()

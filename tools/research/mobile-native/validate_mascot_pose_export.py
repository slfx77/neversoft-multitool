#!/usr/bin/env python3
"""Export/check all 14 original MTRA bindings at 56 independent source-frame poses.

Only the multitool CLI executes; no game code runs. Action/model inputs are
hash-checked against the original JAR. --texture bindings are explicit and may
be repeated as original/model.mbac=original/texture.bmp.
"""
import argparse
import hashlib
import json
import subprocess
import zipfile
from pathlib import Path

from validate_mascot_model_export import validate


def action_metadata(actual, reference, raw, frame, action_index):
    assert actual['sourceBytes'] == len(raw)
    assert actual['sha256'] == hashlib.sha256(raw).hexdigest()
    assert actual['sourceFrame'] == frame and actual['selectedAction'] == action_index
    assert actual['initialPatternMask'] == 0
    for field in ('boneCount', 'declaredDataSize', 'transformCounts'):
        assert actual[field] == reference[field], field
    assert actual['footerOffset'] == reference['footer']['offset']
    assert actual['footerHex'] == reference['footer']['hex']
    assert len(actual['actions']) == len(reference['actions'])
    for clip, expected in zip(actual['actions'], reference['actions']):
        assert clip['frameCount'] == expected['frameCount']
        assert [[row['frame'], row['mask']] for row in clip['dynamicPatterns']] == expected['dynamic']
        assert len(clip['bones']) == len(expected['bones'])
        for bone, source in zip(clip['bones'], expected['bones']):
            for field in ('offset', 'type', 'affineRaw', 'translationConstant', 'rollConstant'):
                assert bone[field] == source.get(field), field
            for field in ('translation', 'scale', 'rotationAxis', 'roll'):
                transformed = None if bone[field] is None else [[key['frame'], *key['values']] for key in bone[field]]
                assert transformed == source.get(field), field


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('output', type=Path)
    parser.add_argument('--dll', type=Path, default=Path('output/mobile-wiring-build/bin/NeversoftMultitool/debug_net10.0/NeversoftMultitool.dll'))
    parser.add_argument('--validate-only', action='store_true')
    parser.add_argument('--resume', action='store_true', help='Validate existing outputs and export only missing frame pairs')
    parser.add_argument('--texture', action='append', default=[])
    parser.add_argument('--json', type=Path, required=True)
    args = parser.parse_args()
    resources = json.loads(Path('output/mobile-mascot-capsule.json').read_text())
    animations = json.loads(Path('output/mobile-mascot-poses.json').read_text())['animations']
    package = resources['packages'][0]
    original = Path(package['path'])
    assert hashlib.sha256(original.read_bytes()).hexdigest() == package['sha256']
    contents = original.parent / 'Contents'
    textures = dict(binding.split('=', 1) for binding in args.texture)
    rows = []
    with zipfile.ZipFile(original) as archive:
        for animation in animations:
            action_member = animation['member']
            model_member = str(Path(action_member).with_suffix('.mbac')).replace('\\', '/')
            model_bytes = archive.read(model_member)
            action_bytes = archive.read(action_member)
            assert hashlib.sha256(model_bytes).hexdigest() == animation['modelSha256']
            assert hashlib.sha256(action_bytes).hexdigest() == animation['actionSha256']
            assert model_bytes == (contents / model_member).read_bytes()
            assert action_bytes == (contents / action_member).read_bytes()
            texture = contents / textures[model_member] if model_member in textures else None
            if texture:
                assert texture.read_bytes() == archive.read(textures[model_member])
            for pose in animation['poses']:
                frame = pose['frame']
                folder = args.output / Path(model_member).with_suffix('') / ('frame_' + format(frame, 'g').replace('.', 'p'))
                path = folder / Path(model_member).name
                exists = path.with_suffix('.glb').exists() and path.with_suffix('.json').exists()
                if not args.validate_only and not (args.resume and exists):
                    folder.mkdir(parents=True, exist_ok=True)
                    command = ['dotnet', str(args.dll), 'mascot-model', str(contents / model_member),
                               '--action', str(contents / action_member), '--action-index', str(animation['actionIndex']),
                               '--frame', str(frame), '-o', str(folder)]
                    if texture: command.extend(['--texture', str(texture)])
                    result = subprocess.run(command, capture_output=True)
                    (folder / 'cli.log').write_bytes(result.stdout + result.stderr)
                    assert result.returncode == 0, (action_member, frame, result.returncode, result.stdout[-2000:], result.stderr[-2000:])
                metadata = json.loads(path.with_suffix('.json').read_text())
                assert metadata['patternMask'] == pose['patternMask']
                action_metadata(metadata['action'], resources['resources'][animation['actionSha256']]['data'],
                                action_bytes, frame, animation['actionIndex'])
                checked = validate(path, model_bytes, resources['resources'][animation['modelSha256']]['data'],
                                   pose, pose['patternMask'], texture)
                checked.update(actionMember=action_member, actionSha256=animation['actionSha256'],
                               frame=frame, patternMask=pose['patternMask'], output=str(folder))
                rows.append(checked)
                print(f"Validated {len(rows):02}/56: {action_member}, source frame {frame:g}", flush=True)
    assert len(animations) == 14 and len(rows) == 56
    summary = dict(actionBindings=len(animations), poses=len(rows), triangles=sum(row['triangles'] for row in rows),
                   emptyPoses=sum(row['emptyPose'] for row in rows),
                   submittedTriangles=sum(row['submittedTriangles'] for row in rows),
                   omittedCoincidentTriangles=sum(len(row['omittedCoincidentTriangles']) for row in rows),
                   maxPositionError=max(row['maxPositionError'] for row in rows),
                   maxUvError=max(row['maxUvError'] for row in rows),
                   authoredNormalCornersChanged=sum(row['differingNormalCorners'] for row in rows if row['sourceHasNormals']))
    args.json.parent.mkdir(parents=True, exist_ok=True)
    args.json.write_text(json.dumps(dict(packageSha256=package['sha256'], summary=summary, poses=rows), indent=2) + '\n', encoding='utf-8')
    print(json.dumps(summary, indent=2))


if __name__ == '__main__':
    main()

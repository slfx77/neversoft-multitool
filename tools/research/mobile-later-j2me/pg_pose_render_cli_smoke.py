"""Verify real selected-body CLI exports against independent source and raster equations.

Three states per original exercise native and full-bounds canvases, reflection,
and positive/negative source position and camera. Original code is never run.
"""
import argparse
import collections
import hashlib
import json
from pathlib import Path
import subprocess
import time
import zipfile

from PIL import Image

from pg_pose_body_reference import atlas_images, route, select
from pg_pose_joint_reference import sample
from stage_pg_pose_render_golden import canonical as commands_canonical


def sha(raw): return hashlib.sha256(raw).hexdigest()
def canonical(value): return json.dumps(value, sort_keys=True, separators=(',', ':')).encode()


def reference(data, images, binding, canvas, mode, clip, phase, mirror, state, viewport):
    pose = sample(data, clip, phase, mirror); pose['mirror'] = mirror
    commands, world = select(data, pose, binding, state)
    retained = {}; draws = []
    for command in commands:
        if 'orientation' not in command: continue
        asset = images[(command['part'], command['variant'], command['orientation'])]
        x = command['center'][0] + asset['x']; y = command['center'][1] + asset['y']
        command.update(x=x, y=y, width=asset['image'].width, height=asset['image'].height, transform=asset['transform'])
        if mode == 'cached-sheet':
            command.update(nativeSheetX=asset['sheetX'], nativeSheetWidth=asset['sheetWidth'], nativeSheetHeight=asset['sheetHeight'])
        key = command['part'], command['variant'], command['cell']
        atlas = next(a for a in data['atlases'] if (a['part'], a['variant']) == key[:2])
        cell = atlas['cells'][key[2]]; retained[key] = cell['width'] * cell['height']
        draws.append((asset['image'], x, y))
    left = min((x for image, x, y in draws), default=0); top = min((y for image, x, y in draws), default=0)
    right = max((x + image.width for image, x, y in draws), default=1)
    bottom = max((y + image.height for image, x, y in draws), default=1)
    bounds = dict(x=left, y=top, width=right-left, height=bottom-top)
    view = dict(x=0, y=0, width=canvas['width'], height=canvas['height']) if viewport else bounds
    png = Image.new('RGBA', (view['width'], view['height']))
    for image, x, y in draws: png.alpha_composite(image, (x-view['x'], y-view['y']))
    return dict(pose=pose, commands=commands, worldBounds=dict(zip(('left','top','right','bottom'), world)),
        bounds=bounds, view=view, retainedCellPixels=sum(retained.values()), retainedCellBytes=sum(retained.values())*4,
        rgbaSha256=sha(png.tobytes()), commandsSha256=sha(commands_canonical(commands))), png


def verify_pose(actual, expected, data, clip, phase, mirror):
    record = next(item for item in data['clips'] if item['offset'] == data['clipOffsets'][clip])
    assert actual['clipId'] == clip and actual['clipOffset'] == record['offset']
    assert actual['requestedPhase'] == phase and actual['mirror'] == mirror
    for target, source in [('phase','phase'),('firstKeyIndex','firstKey'),('nextKeyIndex','nextKey'),('wrap','wrap'),
        ('fraction256','fraction256'),('orderKey','orderKey'),('orderIndex','order'),('components','components')]:
        assert actual[target] == expected[source], (target, actual[target], expected[source])
    assert actual['positionsQ8'] == [dict(joint=i, x=xy[0], y=xy[1]) for i, xy in enumerate(expected['positionsQ8'])]
    assert actual['decisions'] == [dict(joint=d['joint'], selector=d['selector'], sourceAngle=d['sourceAngle'],
        targetAngle=d['targetAngle'], sourceRadius256=d['sourceRadius256'], targetRadius256=d['targetRadius256'],
        fraction256=d['fraction'], offsetXQ8=d['offsetQ8'][0], offsetYQ8=d['offsetQ8'][1]) for d in expected['decisions']]
    return record


def verify_profile(profile, binding, canvas, mode, expected_methods, jar):
    px, py = binding['projections']; adjustment = binding['screenYAdjustments']
    expected = dict(nativeWidth=canvas['width'], nativeHeight=canvas['height'], centerX=px['center'], centerY=py['center'],
        scale=px['scale'], bias=px['bias'], denominator=px['denominator'], footCenterOffset=binding['feet'][0]['offset'],
        component10Y=adjustment[0]['component10'] if adjustment else 0, otherY=adjustment[0]['other'] if adjustment else 0,
        mode={'midp-cropped':'MidpRegions','nokia-cropped':'NokiaCells','cached-cells':'CachedCells','cached-sheet':'CachedSheet'}[mode])
    assert {key: profile[key] for key in expected} == expected
    methods = {(row['classEntry'], row['classSha256'], row['name'], row['descriptor'], row['methodSha256'])
        for row in profile['sourceMethods']}
    assert methods == expected_methods
    for entry, class_sha, name, descriptor, method_sha in methods:
        assert sha(jar.read(entry)) == class_sha, (entry, name, descriptor)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--dll', type=Path)
    parser.add_argument('--output', type=Path, default=Path('output/mobile-pg-pose-render-cli-smoke'))
    parser.add_argument('--prepare-only', action='store_true')
    parser.add_argument('--package-prefix', action='append', default=[])
    args = parser.parse_args()
    assert args.prepare_only or args.dll and args.dll.is_file()
    source = json.loads(Path('output/mobile-pg-body-source-inventory.json').read_text())['variants']
    drawing = json.loads(Path('output/mobile-pg-body-drawing-audit.json').read_text())
    drawing_rows = {v['package']: v for v in drawing['variants']}
    bindings = {v['package']: v for v in json.loads(Path('output/mobile-pg-body-draw-bindings.json').read_text())['variants']}
    scenes = {v['package']: v for v in json.loads(Path('output/mobile-pg-scene-render-bindings.json').read_text())['variants']}
    cache_audit = {v['package']: v for v in json.loads(Path('output/mobile-pg-body-cache-audit.json').read_text())['variants']}
    joint_audit = {v['package']: v for v in json.loads(Path('output/mobile-pg-pose-evaluation-audit.json').read_text())['variants']}
    totals = collections.Counter(); summaries = []; started = time.monotonic()
    args.output.mkdir(parents=True, exist_ok=True)
    for row in source:
        package = row['package']
        if args.package_prefix and not any(package.startswith(prefix) for prefix in args.package_prefix): continue
        original = Path(row['path']); assert sha(original.read_bytes()) == package
        before = {str(path): sha(path.read_bytes()) for path in original.parent.iterdir() if path.is_file()}
        data = json.loads(Path('output/mobile-pg-body-reference', package+'.json').read_text())
        mode = route(drawing_rows[package], drawing); images, cache_images = atlas_images(data, original, mode)
        binding = bindings[package]; canvas = scenes[package]['canvas']; cases = []
        methods = [(binding['sourceClass'], binding['classSha256'], *binding['method'], binding['originalShape'])]
        for method in [cache_audit[package]['loader'], joint_audit[package], *binding['helpers'],
            *cache_audit[package]['helpers'], *joint_audit[package]['helpers']]:
            methods.append((method['sourceClass'], method.get('classSha256', method.get('sourceSha256')),
                *method['method'], method['normalizedSha256']))
        with zipfile.ZipFile(original) as jar:
            for order, (clip, phase, mirror, state, viewport) in enumerate([
                (0, 0, False, (0,0,0,0), False),
                (7, 32768, True, (-300,400,50,-100), True),
                (28, 32768, False, (300,-400,-50,100), False),
            ]):
                expected, png = reference(data, images, binding, canvas, mode, clip, phase, mirror, state, viewport)
                destination = args.output / package[:12] / str(order)
                if not args.prepare_only:
                    command = ['dotnet', str(args.dll), 'pg-pose-render', str(original), '-o', str(destination),
                        '--clip', str(clip), '--phase', str(phase), '--player-x', str(state[0]), '--player-y', str(state[1]),
                        '--camera-x', str(state[2]), '--camera-y', str(state[3])]
                    if mirror: command.append('--mirror')
                    if viewport: command.append('--viewport')
                    result = subprocess.run(command, capture_output=True, text=True, timeout=120)
                    (args.output/(package[:12]+f'-{order}.log')).write_text(result.stdout+'\n'+result.stderr)
                    assert result.returncode == 0, (package, order, result.stdout, result.stderr)
                    manifest = json.loads((destination/'pose.json').read_text(encoding='utf-8-sig'))
                    render = manifest['render']; assert manifest['schemaVersion'] == 1 and manifest['sourceSha256'] == package
                    for key in ('resources','joints','components','atlases'): assert canonical(manifest[key]) == canonical(data[key]), key
                    for resource in manifest['resources']:
                        raw = jar.read(resource['archive'])[resource['archiveOffset']:resource['archiveOffset']+resource['length']]
                        assert sha(raw) == resource['sha256']
                    actual_pose = render['pose']; record = verify_pose(actual_pose, expected['pose'], data, clip, phase, mirror)
                    assert canonical(manifest['clip']) == canonical(record)
                    assert canonical(manifest['firstPose']) == canonical(data['poses'][record['keys'][actual_pose['firstKeyIndex']]['pose']])
                    assert canonical(manifest['nextPose']) == canonical(data['poses'][record['keys'][actual_pose['nextKeyIndex']]['pose']])
                    assert render['state'] == dict(clipId=clip, phase=phase, mirror=mirror, x=state[0], y=state[1], cameraX=state[2], cameraY=state[3])
                    verify_profile(render['profile'], binding, canvas, mode, set(methods), jar)
                    assert render['profile']['sourceRevisionSha256'] == manifest['bodyProfile']['sourceRevisionSha256']
                    for key in ('bounds','view','worldBounds','retainedCellPixels','retainedCellBytes'): assert render[key] == expected[key], key
                    assert commands_canonical(render['components']) == commands_canonical(expected['commands'])
                    assert manifest['rgbaSha256'] == expected['rgbaSha256']
                    with Image.open(destination/'pose.png') as image:
                        assert image.size == png.size and image.convert('RGBA').tobytes() == png.tobytes(), (package, order, 'PNG')
                    assert {p.relative_to(destination).as_posix() for p in destination.rglob('*') if p.is_file()} == {'pose.png','pose.json'}
                summary = dict(order=order, clip=clip, phase=phase, mirror=mirror, state=state, viewport=viewport,
                    view=expected['view'], rgbaSha256=expected['rgbaSha256'], commandsSha256=expected['commandsSha256'],
                    decisions=len(expected['commands']), retainedCellPixels=expected['retainedCellPixels'])
                cases.append(summary); totals.update(views=1, pixels=png.width*png.height, decisions=len(expected['commands']))
        after = {str(path): sha(path.read_bytes()) for path in original.parent.iterdir() if path.is_file()}
        assert before == after, package+' adjacent original changed'
        summaries.append(dict(package=package, mode=mode, cases=cases, sourceFilesPreserved=len(before)))
        totals.update(packages=1, sourceFilesPreserved=len(before))
        print(package[:12], mode, len(cases), 'views', 'prepared' if args.prepare_only else 'verified', flush=True)
        report = dict(preparedOnly=args.prepare_only, elapsedSeconds=time.monotonic()-started, totals=dict(totals), variants=summaries)
        (args.output/('reference.json' if args.prepare_only else 'verification.json')).write_text(json.dumps(report, indent=2)+'\n')
    print(json.dumps(dict(totals=totals, elapsedSeconds=time.monotonic()-started), indent=2))


if __name__ == '__main__': main()

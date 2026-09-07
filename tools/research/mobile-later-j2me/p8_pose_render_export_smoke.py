"""Compare real p8-pose-render exports with independent original-byte readers.

Every original gets a native viewport export. Additional content-bound exports
cover each angle-width/cache/projection/center family, with nonzero signed source
positions. This script runs the multitool only; it never runs game bytecode.
"""
import argparse
import hashlib
import json
import pathlib
import re
import struct
import subprocess
import time
import zipfile
from PIL import Image
from p8_body_cell_census import read
from p8_body_generate_profiles import MODES
from p8_pose_body_reference import images, select
from p8_pose_joint_reference import div, i32, mul, sample


def digest(raw): return hashlib.sha256(raw).hexdigest()
def load(name): return json.loads(pathlib.Path('output', name + '.json').read_text())
def rows(name): return {row['package']: row for row in load(name)['variants']}


def resources(path, base):
    blobs = {}
    with zipfile.ZipFile(path) as jar:
        for name in jar.namelist():
            if not re.fullmatch(r'res[0-9]*\.raw', name): continue
            raw = jar.read(name)
            assert int.from_bytes(raw[:4], 'big') == len(raw) - 4
            payload = 5 + raw[4] * 10
            for index in range(raw[4]):
                rid, _, offset, length = struct.unpack_from('>BBII', raw, 5 + index * 10)
                assert rid not in blobs and payload + offset + length <= len(raw)
                blobs[rid] = dict(id=rid, archive=name, archiveOffset=payload + offset,
                                 encodedLength=length, sha256=digest(raw[payload + offset:payload + offset + length]))
    kinds = ['hierarchy', 'maximum-lengths', 'body-lookup', 'body-metrics', 'poses',
             'clip-offsets', 'clips', 'body-atlases'] + [f'level-{index}-paths' for index in range(5)]
    return [dict(**blobs[base + delta], kind=kind) for delta, kind in zip(range(-8, 5), kinds)]


def commands_at_state(body, positions, projection, request):
    commands = select(body, positions, projection)
    # Derive the source midpoint again before applying world state: translating
    # an already rounded pixel coordinate would be wrong for signed division.
    for command, component in zip(commands, body['components']):
        pair = component['direction']; first, second = positions[pair['first']], positions[pair['second']]
        world = [mul(i32(first[axis] + second[axis]), 5) >> 8 for axis in (0, 1)]
        world[0] += request['playerX'] - request['cameraX']
        world[1] += request['cameraY'] - request['playerY']
        projected = [div(i32(mul(value, projection['numerator']) + 3000), 6000) for value in world]
        command['center'] = [projection['centerX'] + projected[0], projection['centerY'] - projected[1]]
        if 'orientation' in command:
            command['x'] = command['center'][0] + command['rotation']['offsetX']
            command['y'] = command['center'][1] + command['rotation']['offsetY']
        else:
            command.update(orientation=None, cell=None, rotation=None, x=None, y=None)
    return commands


def expected_image(commands, pixels, viewport, native):
    draws = [(command, pixels[(command['part'], command['variant'], command['orientation'])])
             for command in commands if command['orientation'] is not None]
    if draws:
        x0 = min(command['x'] for command, _ in draws); y0 = min(command['y'] for command, _ in draws)
        x1 = max(command['x'] + image.width for command, image in draws)
        y1 = max(command['y'] + image.height for command, image in draws)
        bounds = dict(x=x0, y=y0, width=x1 - x0, height=y1 - y0)
    else: bounds = dict(x=0, y=0, width=1, height=1)
    view = dict(x=0, y=0, width=viewport['width'], height=viewport['height']) if native else bounds
    canvas = Image.new('RGBA', (view['width'], view['height']))
    for command, image in draws:
        assert set(image.getchannel('A').tobytes()) <= {0, 255}
        canvas.paste(image, (command['x'] - view['x'], command['y'] - view['y']), image.getchannel('A'))
    return canvas, bounds, view


def verify(row, directory, request, audit, body_audit, trig, projection, viewport):
    package = row['package']; directory = pathlib.Path(directory)
    actual = json.loads((directory / 'pose.json').read_text(encoding='utf-8-sig'))
    data = json.loads(pathlib.Path('output/mobile-p8-pose-reference', package + '.json').read_text())
    clip_offset = next(item['clipOffset'] for item in data['clipReferences'] if item['id'] == request['clipId'])
    clip = next(item for item in data['clips'] if item['offset'] == clip_offset)
    joint = sample(data, clip, request['phase'], request['mirror'])
    pose = dict(clipId=request['clipId'], clipOffset=clip_offset, requestedPhase=request['phase'],
                mirror=request['mirror'], **joint)
    positions = pose['positionsQ8']
    pose['positionsQ8'] = [dict(joint=index, x=x, y=y) for index, (x, y) in enumerate(positions)]
    cache_mode = MODES[body_audit['cropAndStrideSha256']]
    commands = commands_at_state(row['data'], positions, projection['projection'], request)
    source = read(row['path'], row['base'], include_pixels=True)
    pixels = images(source, cache_mode)
    image, bounds, view = expected_image(commands, pixels, viewport, request['viewport'])
    assert actual['sourceSha256'] == package == digest(pathlib.Path(row['path']).read_bytes())
    assert pathlib.Path(actual['source']).resolve() == pathlib.Path(row['path']).resolve()
    assert actual['resources'] == resources(row['path'], row['base']), (package, '13 resource hashes/routes')
    assert actual['jointDefinitions'] == data['jointDefinitions']
    assert actual['firstPose'] == data['poses'][clip['keys'][joint['firstKeyIndex']]['pose']]
    assert actual['nextPose'] == data['poses'][clip['keys'][joint['nextKeyIndex']]['pose']]
    assert actual['clip'] == clip and actual['body'] == row['data']
    assert actual['render'] == dict(pose=pose, request=request, bounds=bounds, view=view, components=commands), (package, 'full render plan')
    assert actual['poseProfile'] == dict(classSha256=audit['classSha256'], resourceBase=row['base'],
        frameBytes=audit['frameBytes'], angleBitWidth=audit['angleBitWidth'],
        evaluatorSha256=audit['evaluatorSha256'], timingMotionControllerSha256=audit['timingMotionControllerSha256'])
    assert actual['assemblyProfile'] == dict(classSha256=audit['classSha256'], resourceBase=row['base'],
        viewportWidth=viewport['width'], viewportHeight=viewport['height'], projectionNumerator=projection['projection']['numerator'],
        centerSource=projection['projection']['centerSource'], cacheMode=cache_mode,
        componentDrawSha256=projection['componentDrawSha256'], frontSelectionSha256=projection['frontSelectionSha256'],
        cacheBuilderSha256=body_audit['cropAndStrideSha256'], cacheDrawSha256=body_audit['drawSha256'],
        sinSha256=trig['helpers'][0]['sourceSha256'], cosSha256=trig['helpers'][1]['sourceSha256'])
    with Image.open(directory / 'pose.png') as png:
        assert png.size == image.size and png.convert('RGBA').tobytes() == image.tobytes(), (package, 'every RGBA byte')
    assert actual['rgbaSha256'] == digest(image.tobytes())
    assert {item.relative_to(directory).as_posix() for item in directory.rglob('*') if item.is_file()} == {'pose.png', 'pose.json'}
    return dict(rgbaSha256=actual['rgbaSha256'], view=view, bounds=bounds, components=len(commands),
                drawn=sum(command['orientation'] is not None for command in commands), resources=len(actual['resources']))


def main():
    parser = argparse.ArgumentParser(); parser.add_argument('--dll', required=True)
    parser.add_argument('--all', action='store_true'); parser.add_argument('--resume', action='store_true')
    parser.add_argument('--pause-file', default='output/mobile-p8-pose-render-smoke.pause')
    args = parser.parse_args()
    corpus = load('mobile-p8-body-cell-census')['variants']
    audit = rows('mobile-p8-pose-source-audit'); body = rows('mobile-p8-body-source-audit')
    trig = rows('mobile-p8-pose-trig-audit'); projection = rows('mobile-p8-pose-body-source-audit')
    viewport = rows('mobile-p8-canvas-audit'); families = set(); work = []
    for index, row in enumerate(corpus):
        package = row['package']; shape = projection[package]['projection']
        family = (audit[package]['angleBitWidth'], MODES[body[package]['cropAndStrideSha256']], shape['numerator'], shape['centerSource'])
        if args.all or family not in families:
            work.append((row, 'native', dict(clipId=28, phase=32767, mirror=bool(index % 2), viewport=True,
                                           playerX=0, playerY=0, cameraX=0, cameraY=0)))
        if family not in families:
            work.append((row, 'bounds', dict(clipId=3, phase=0, mirror=True, viewport=False,
                                           playerX=-250, playerY=100, cameraX=125, cameraY=-200)))
            families.add(family)
    report = pathlib.Path('output/mobile-p8-pose-render-export-smoke.json')
    previous = {(row['package'], row['case']): row for row in json.loads(report.read_text())} if args.resume and report.exists() else {}
    result = []
    for row, case, request in work:
        if pathlib.Path(args.pause_file).exists(): print('Paused before next CLI launch.', flush=True); break
        package = row['package']; output = 'TestOutput/mobile-p8-pose-render-' + package[:12] + '-' + case
        started = time.monotonic(); old = previous.get((package, case))
        if old is None:
            command = ['dotnet', args.dll, 'p8-pose-render', row['path'], '-o', output]
            for key, value in request.items():
                option = '--' + re.sub(r'([A-Z])', lambda match: '-' + match[1].lower(), key)
                if key == 'clipId': option = '--clip'
                if isinstance(value, bool):
                    if value: command.append(option)
                else: command.extend([option, str(value)])
            process = subprocess.run(command, capture_output=True, text=True)
            assert process.returncode == 0, (package, case, process.stdout, process.stderr)
        checked = verify(row, output, request, audit[package], body[package], trig[package], projection[package], viewport[package])
        if old is not None: assert old['reference'] == checked and old['request'] == request
        result.append(old or dict(package=package, case=case, output=output, request=request,
                                 seconds=round(time.monotonic() - started, 3), reference=checked))
        report.write_text(json.dumps(result, indent=2))
        print(package[:12], case, 'complete manifest, source routes and every RGBA byte match', flush=True)
    print('Verified', len(result), 'exports across', len({row['package'] for row in result}), 'packages;', len(families), 'body families.', flush=True)


if __name__ == '__main__': main()

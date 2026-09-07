"""Read-only native P8 component selection and representative pose pixels.

Uses original atlas bytes and independently decoded joint samples. It evaluates
the verified front-plane draw equations at player/camera origin zero. This is
a bounded research reference, not gameplay execution or production rendering.
"""
import collections
import functools
import hashlib
import json
import pathlib
from PIL import Image
from p8_body_cell_census import read
from p8_body_generate_profiles import MODES
from p8_pose_joint_reference import div, i32, mul


@functools.lru_cache(maxsize=32768)
def root(value):
    # The source returns the first nondecreasing Newton estimate. That is not
    # interchangeable with a library floor-sqrt (e.g. source root(3) == 2).
    result = value
    if value > 0:
        while True:
            previous = result
            result = i32(previous + div(value, previous)) >> 1
            if not (result < previous and result > 0): break
    return result


@functools.lru_cache(maxsize=32768)
def angle16(dx, dy):
    if dx == 0 and dy == 0: return 0
    x, y = dx, -dy
    while -2048 < x < 2048 and -2048 < y < 2048: x, y = i32(x << 1), i32(y << 1)
    while x > 4096 or y > 4096 or x < -4096 or y < -4096: x, y = x >> 1, y >> 1
    ax, ay = abs(x), abs(y)
    vertical = ay > ax
    result = 0 if vertical else -1440
    radius = root(i32(mul(x, x) + mul(y, y)))
    t = div(i32((x if vertical else y) << 10), radius)
    if (y if vertical else x) > 0: result += 2880
    else: t = -t
    squared = mul(t, t)
    polynomial = i32(77 + (mul(squared, 46) >> 20))
    polynomial = i32(171 + (mul(squared, polynomial) >> 20))
    polynomial = i32(1024 + (mul(squared, polynomial) >> 20))
    polynomial = i32(mul(mul(t, polynomial) >> 4, 3667) + 131072) >> 18
    result += (-1 if vertical else 1) * polynomial
    if result < 0: result += 5760
    assert 0 <= result <= 5760
    return result


def select(body, positions, projection):
    atlases = collections.defaultdict(list)
    for atlas in body['atlases']:
        if atlas['plane'] == 0: atlases[atlas['part']].append(atlas)
    commands = []
    def vector(pair):
        a, b = positions[pair['first']], positions[pair['second']]
        return [i32(b[axis] - a[axis]) >> 8 for axis in (0, 1)]
    def length(pair):
        x, y = vector(pair)
        return root(i32(mul(x, x) + mul(y, y)))
    for component in body['components']:
        direction = component['direction']; dx, dy = vector(direction)
        distance, bend, extent = length(direction), 0, 0
        if component['bend']:
            x, y = vector(component['bend']); bend = length(component['bend'])
            if i32(mul(x, dy) - mul(y, dx)) > 0: bend = -bend
        if component['extent']: extent = length(component['extent'])
        first, second = positions[direction['first']], positions[direction['second']]
        world = [mul(i32(first[axis] + second[axis]), 5) >> 8 for axis in (0, 1)]
        projected = [div(i32(mul(value, projection['numerator']) + 3000), 6000) for value in world]
        center = [projection['centerX'] + projected[0], projection['centerY'] - projected[1]]
        selected, best = None, 999999
        for atlas in atlases[component['part']]:
            errors = [distance - atlas['length'], bend - atlas['bend'], extent - atlas['extent']]
            error = i32(sum(mul(value, value) for value in errors))
            if error < best: selected, best = atlas, error
        item = dict(component=component['index'], part=component['part'], length=distance,
                    bend=bend, extent=extent, angle16=angle16(dx, dy), center=center,
                    variant=None if selected is None else selected['variant'], metricError=best)
        if selected is not None and selected['rotationCount'] != 0:
            orientation = div(i32(mul(item['angle16'], selected['rotationCount']) + 2880), 5760)
            if orientation == selected['rotationCount']: orientation = 0
            cell = selected['cells'][orientation % selected['cellCount']]
            rotation = next(row for row in cell['orientations'] if row['index'] == orientation)
            item.update(orientation=orientation, cell=cell['index'], rotation=rotation,
                        x=center[0] + rotation['offsetX'], y=center[1] + rotation['offsetY'])
        commands.append(item)
    return commands


def images(source, cache_mode):
    result = {}
    for atlas in source['records']:
        if atlas['plane'] != 0: continue
        native_height = max(max(row['width'], row['height']) for row in atlas['cropped'])
        zero = atlas['paletteZeroColor']
        zero_rgba = (zero >> 16, (zero >> 8) & 255, zero & 255, 0 if atlas['transparent'] else 255)
        for cell in atlas['cropped']:
            base = Image.frombytes('RGBA', (cell['width'], cell['height']), cell['rgba'])
            for turn in range(4):
                rotated = base if turn == 0 else base.transpose([None, Image.Transpose.ROTATE_270,
                                                               Image.Transpose.ROTATE_180, Image.Transpose.ROTATE_90][turn])
                if cache_mode == 'cached-sheet':
                    # The native cache concatenates all orientations, pads every
                    # column with palette zero, then clips to logical cell height.
                    height = min(native_height, atlas['cellWidth'] if turn % 2 else atlas['height'])
                    padded = Image.new('RGBA', (rotated.width, height), zero_rgba)
                    padded.paste(rotated, (0, 0)); rotated = padded
                result[(atlas['part'], atlas['variant'], cell['id'] + turn * atlas['cells'])] = rotated
    return result


def main():
    assert root(3) == 2 and root(8) == 3 and root(10) == 3
    assert [angle16(x, y) for x, y in [(0, 1), (1, 0), (0, -1), (-1, 0)]] == [0, 1440, 2880, 4320]
    census = json.loads(pathlib.Path('output/mobile-p8-body-cell-census.json').read_text())['variants']
    routing = {row['package']: row for row in json.loads(pathlib.Path('output/mobile-p8-body-source-audit.json').read_text())['variants']}
    projection = {row['package']: row['projection'] for row in json.loads(pathlib.Path('output/mobile-p8-pose-body-source-audit.json').read_text())['variants']}
    viewports = {row['package']: row for row in json.loads(pathlib.Path('output/mobile-p8-canvas-audit.json').read_text())['variants']}
    joint_cache, results = {}, []
    output = pathlib.Path('output/mobile-p8-body-pose-reference'); output.mkdir(exist_ok=True)
    previous_path = pathlib.Path('output/mobile-p8-body-pose-reference.resume.json')
    previous = {row['package']: row for row in json.loads(previous_path.read_text())} if previous_path.exists() else {}
    for row in census:
        package = row['package']
        if package in previous:
            for png in previous[package]['pngs']:
                with Image.open(output / png['file']) as image:
                    assert hashlib.sha256(image.convert('RGBA').tobytes()).hexdigest() == png['rgbaSha256']
            results.append(previous[package]); continue
        pose = json.loads((pathlib.Path('output/mobile-p8-pose-reference') / (package + '.json')).read_text())
        digest = next(r['sha256'] for r in pose['resources'] if r['kind'] == 'poses')
        if digest not in joint_cache:
            joint_cache[digest] = json.loads((pathlib.Path('output/mobile-p8-joint-reference') / (digest + '.json')).read_text())
        samples = joint_cache[digest]
        shape = projection[package]; selected_hash = hashlib.sha256(); counts = collections.Counter()
        selected_views = []
        for sample in samples:
            for mirror in (False, True):
                positions = [[-x, y] if mirror else [x, y] for x, y in sample['positionsQ8']]
                commands = select(row['data'], positions, shape)
                record = dict(clipId=sample['clipId'], phase=sample['requestedPhase'], mirror=mirror, commands=commands)
                selected_hash.update(json.dumps(record, sort_keys=True, separators=(',', ':')).encode() + b'\n')
                counts['samples'] += 1; counts['components'] += len(commands)
                counts['drawn'] += sum('orientation' in command for command in commands)
                if sample['clipId'] in (3, 28, 117) and sample['requestedPhase'] == (32767 if sample['clipId'] == 28 else 0):
                    selected_views.append(record)
        source = read(row['path'], row['base'], include_pixels=True)
        cache_mode = MODES[routing[package]['cropAndStrideSha256']]
        pixels = images(source, cache_mode); viewport = viewports[package]; pngs = []
        for record in selected_views:
            canvas = Image.new('RGBA', (viewport['width'], viewport['height']))
            for command in record['commands']:
                if 'orientation' not in command: continue
                tile = pixels[(command['part'], command['variant'], command['orientation'])]
                # All source alpha is binary. Masked paste reproduces source
                # transparency without copying arbitrary RGB under zero alpha.
                assert set(tile.getchannel('A').tobytes()) <= {0, 255}
                canvas.paste(tile, (command['x'], command['y']), tile.getchannel('A'))
            name = f"{package[:12]}_clip_{record['clipId']:03d}_phase_{record['phase']:05d}_mirror_{int(record['mirror'])}.png"
            canvas.save(output / name)
            pngs.append(dict(file=name, rgbaSha256=hashlib.sha256(canvas.tobytes()).hexdigest()))
        (output / (package + '.json')).write_text(json.dumps(selected_views, indent=2))
        results.append(dict(package=package, cacheMode=cache_mode, counts=dict(counts),
                            selectionSha256=selected_hash.hexdigest(), pngs=pngs))
        pathlib.Path('output/mobile-p8-body-pose-reference.json').write_text(json.dumps(results, indent=2))
        print(package[:12], counts['samples'], counts['drawn'], 'selected components;', len(pngs), 'native views', flush=True)


if __name__ == '__main__': main()

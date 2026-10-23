"""Independent native-size PG scene views from statically inspected Java consumers.

Only the two explicitly reviewed renderers below are enabled. This is a Pillow
reference, not game execution. It retains draw calls separately from pixels so
MIDP triangle-edge differences can be assessed without changing authored order.
The selected state has no saved pickups, no moving pickup offset, and no rider.
"""
import argparse
import hashlib
import io
import json
import pathlib
import zipfile

from PIL import Image, ImageDraw

from packed_image_census import image
from resource_census import read_bundle
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402


PROFILES = {
    '06fc12bbf51d9e2e53de2811ead2799ab3bfba98ca62d083dd725852fc50328e': (128, 149),
    '1768d8c629a79669c5cedbbe8e6111d3d7d9f32480f2700750f526895ff1196d': (128, 160),
}


def digest(data): return hashlib.sha256(data).hexdigest()
def i32(value): return (value + 2**31) % 2**32 - 2**31
def shl(value, bits): return i32(value << bits)
def div(a, b): return abs(a) // abs(b) * (-1 if (a < 0) != (b < 0) else 1)


def coordinate(raw):
    value = i32(raw * 10)
    return i32(value | 0xff000000) if value & 0x800000 else value


def point_bounds(points):
    maximum = [0, 0]
    minimum = [0x7fffffff, 0x7fffffff]
    for point in points:
        for axis in range(2):
            if point[axis] > maximum[axis]: maximum[axis] = point[axis]
            elif point[axis] < minimum[axis]: minimum[axis] = point[axis]
    return [i32(maximum[i] - minimum[i]) for i in range(2)]


def load(row):
    path = package_in(pathlib.Path('Sample/Builds') / row['outputPath'])
    assert digest(path.read_bytes()) == row['package']
    resources = {}
    with zipfile.ZipFile(path) as jar:
        assert jar.testzip() is None
        for name in jar.namelist():
            if not (name.startswith('res') and name.endswith('.raw')): continue
            raw = jar.read(name)
            for entry in read_bundle(raw):
                assert entry['id'] not in resources
                resources[entry['id']] = raw[entry['offset']:entry['offset'] + entry['length']]
        for call in row['sourceCalls']:
            assert digest(jar.read(call['sourceClass'])) == call['sourceSha256']
    for rid, source in row['sources'].items():
        assert digest(resources[int(rid)]) == source['sha256']
    sprites = {}
    for bank in row['imageBanks']:
        for record in bank['images']:
            if 'rgbaSha256' not in record: continue
            raw = resources[bank['atlasResource']][record['offset'] + 2:record['end']]
            decoded = image(raw, include_pixels=True)
            assert digest(decoded['rgba']) == record['rgbaSha256']
            sprites[bank['slot'], record['index']] = Image.frombytes('RGBA',
                (record['width'], record['height']), decoded['rgba'])
    for record in row['collectibleOverrides']['images']:
        with Image.open(io.BytesIO(resources[record['resourceId']])) as encoded:
            sprite = encoded.convert('RGBA')
        assert digest(sprite.tobytes()) == record['rgbaSha256']
        sprites[3, record['slot']] = sprite
    backdrops = []
    for record in row['backdropImages']:
        start = record['offset'] + 2
        decoded = image(resources[row['matrixResource'] + 5][start:start + record['encodedLength']], include_pixels=True)
        assert digest(decoded['rgba']) == record['rgbaSha256']
        backdrops.append(Image.frombytes('RGBA', (record['width'], record['height']), decoded['rgba']))
    # Both reviewed consumers bind the seven visibility bytes immediately after
    # their paired image routing tables. This is explicit profile evidence.
    visibility_id = row['imageBankCalls'][1]['resourceId'] + 1
    visibility = list(resources[visibility_id])
    assert len(visibility) == 7 and all(value in (0, 1) for value in visibility)
    return sprites, backdrops, visibility


def render(row, sprites, backdrops, visibility, level, camera):
    width, height = PROFILES[row['package']]
    cx, cy = camera
    assert abs(cx) <= 1000000 and abs(cy) <= 1000000
    output = Image.new('RGBA', (width, height))
    clip = (0, 0, width, height)
    calls = []
    layer = -1
    placement = -1

    def record(kind, **arguments):
        calls.append(dict(layer=layer, placement=placement, kind=kind, clip=list(clip), **arguments))

    def fill(x, y, w, h, color):
        record('fillRect', x=x, y=y, width=w, height=h, color=color)
        left, top = max(0, clip[0], x), max(0, clip[1], y)
        right, bottom = min(width, clip[2], x + w), min(height, clip[3], y + h)
        if right > left and bottom > top:
            output.paste(tuple(color) + (255,), (left, top, right, bottom))

    def draw(sprite, x, y, source):
        record('drawImage', x=x, y=y, source=source, width=sprite.width, height=sprite.height)
        left, top = max(0, clip[0], x), max(0, clip[1], y)
        right, bottom = min(width, clip[2], x + sprite.width), min(height, clip[3], y + sprite.height)
        if right > left and bottom > top:
            piece = sprite.crop((left - x, top - y, right - x, bottom - y))
            output.alpha_composite(piece, (left, top))

    def triangle(points, color):
        record('fillTriangle', points=points, color=color)
        mask = Image.new('L', output.size)
        ImageDraw.Draw(mask).polygon(points, fill=255)
        # Every triangle path in these two consumers uses the full native clip.
        assert clip == (0, 0, width, height)
        output.paste(tuple(color) + (255,), (0, 0, width, height), mask)

    scales = row['scales']
    backdrop = backdrops[level['backdrop']] if backdrops else None
    horizon = height // 2 - (div(shl(cy, 8), i32(12000 * scales[1]) >> 8) if scales[1] else 0)
    backdrop_height = backdrop.height if backdrop else 0
    colors = row['backdropColors'][level['backdrop']]
    if horizon - backdrop_height > 0: fill(0, 0, width, horizon - backdrop_height, colors[:3])
    if backdrop:
        offset = (div(shl(cx, 8), i32(12000 * scales[0]) >> 8) - width // 2) % backdrop.width
        for x in range(0, width + backdrop.width, backdrop.width):
            draw(backdrop, x - offset, horizon - backdrop.height, ['backdrop', level['backdrop']])
    if horizon < height: fill(0, horizon, width, height - horizon, colors[3:])

    for layer in range(6):
        selected = level['layers'][layer]
        if layer == 4 or selected['resourceId'] == -1 or visibility[layer + 1] != 1: continue
        sx, sy = (i32(12000 * scales[2 * (layer + 1) + axis]) >> 8 for axis in range(2))
        dx, dy = div(shl(cx, 8), sx), div(shl(cy, 8), sy)
        project_x = lambda x: i32(width // 2 + div(shl(x, 8), sx) - dx)
        project_y = lambda y: i32(height // 2 + div(shl(y, 8), sy) - dy)
        left, top = cx - (i32(width * sx) >> 8), cy - (i32(height * sy) >> 8)
        right, bottom = cx + (i32(width * sx) >> 8), cy + (i32(height * sy) >> 8)
        definitions = row['definitions'][layer]['records']
        for item in selected['placements']:
            placement = item['index']
            if item['hidden']: continue
            definition = definitions[item['definition']]
            flags = definition.get('flags', definition.get('rawFlagsAtOffset'))
            index = item['definition']
            x, y = coordinate(item['x24']), coordinate(item['y24'])
            sprite = sprites.get((layer, index))
            if x < right and y < bottom:
                if flags & 1:
                    x1, y1 = i32(x + item['extentX'] * 10), i32(y + item['extentY'] * 10)
                    if x1 > left and y1 > top:
                        px, py, px1, py1 = project_x(x), project_y(y), project_x(x1), project_y(y1)
                        if px < width and py < height and px1 > 0 and py1 > 0:
                            if sprite:
                                if flags & 4:
                                    first, last = sprites.get((layer, index + 1)), sprites.get((layer, index + 2))
                                    fw, lw = first.width if first else 0, last.width if last else 0
                                    run, rise = definition['slope']; run = run or 1
                                    if first: draw(first, px, py, [layer, index + 1])
                                    clip = (px + fw, 0, px1 - lw, height)
                                    for origin in range(px + fw, px1 - lw, sprite.width):
                                        draw(sprite, origin, py + div(i32((origin - px) * rise), run), [layer, index])
                                    clip = (0, 0, width, height)
                                    if last: draw(last, px1 - lw, py + div(i32((px1 - lw - px) * rise), run), [layer, index + 2])
                                else:
                                    clip = (px, py, px1, py1)
                                    for ty in range(py, py1, sprite.height):
                                        for tx in range(px, px1, sprite.width): draw(sprite, tx, ty, [layer, index])
                                    clip = (0, 0, width, height)
                            else: fill(px, py, px1 - px, py1 - py, definition['color'])
                elif x > left and y > top and sprite:
                    px, py = project_x(x) - (sprite.width >> 1), project_y(y) - sprite.height + 1
                    if px < width and py < height and px + sprite.width > 0 and py + sprite.height > 0:
                        draw(sprite, px, py, [layer, index])
            if flags & 8:
                bw, bh = point_bounds(definition['points'])
                if x >= right or i32(x + bw * 10) <= left or y <= top or i32(y - bh * 10) >= bottom: continue
                px, py = project_x(x), project_y(y)
                previous = None
                for point in definition['points']:
                    # The source deliberately uses the vertical divisor for both axes.
                    qx = i32(div(shl(point[0] * 10, 8), sy) + px)
                    qy = i32(py - div(shl(point[1] * 10, 8), sy))
                    if previous:
                        ax, ay = previous
                        baseline = ay if ay > qy else qy
                        corner = (qx, ay) if ay > qy else (ax, qy)
                        triangle([(ax, ay), (qx, qy), corner], definition['color'])
                        fill(min(ax, qx), baseline, abs(qx - ax), py - baseline, definition['color'])
                    previous = qx, qy
    return output, calls


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--output', type=pathlib.Path, default=pathlib.Path('output/mobile-pg-scene-render-reference'))
    args = parser.parse_args()
    census = json.loads(pathlib.Path('output/mobile-pg-scene-census.json').read_text())
    summaries = []
    for row in census['variants']:
        if row['package'] not in PROFILES: continue
        sprites, backdrops, visibility = load(row)
        for level in row['levels']:
            positions = [(coordinate(p['x24']), coordinate(p['y24'])) for p in level['layers'][2]['placements']]
            xs = sorted(x for x, _ in positions)
            cameras = [(0, 0), (xs[len(xs) // 2], -500), (xs[-1], 500), (-777, -333)]
            for selection, camera in enumerate(cameras):
                rendered, calls = render(row, sprites, backdrops, visibility, level, camera)
                directory = args.output / row['package'][:8] / f"area_{level['index']:02d}" / str(selection)
                directory.mkdir(parents=True, exist_ok=True)
                rendered.save(directory / 'view.png')
                proof = dict(package=row['package'], area=level['index'], camera=list(camera),
                             viewport=list(rendered.size), state='authored placements, uncollected, no rider or moving pickup offset',
                             trianglePolicy='Pillow coverage; retain native draw calls for separate MIDP edge comparison',
                             rgbaSha256=digest(rendered.tobytes()), calls=calls)
                (directory / 'calls.json').write_text(json.dumps(proof, indent=2))
                summaries.append({key: value for key, value in proof.items() if key != 'calls'} | dict(drawCalls=len(calls)))
    (args.output / 'summary.json').write_text(json.dumps(summaries, indent=2))
    print(json.dumps(dict(views=len(summaries), drawCalls=sum(row['drawCalls'] for row in summaries))))


if __name__ == '__main__': main()

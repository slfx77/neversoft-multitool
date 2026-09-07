"""Independent Pillow/NumPy validation of actual P8 scene exports.

Usage: script ORIGINAL.jar EXPORT_DIR NATIVE_WIDTH NATIVE_HEIGHT PROJECTION
All sprites are decoded from the source JAR. Pillow supplies triangle coverage;
differences are permitted only within one native pixel of a triangle edge.
Nothing is written and no game bytecode is executed.
"""
import hashlib
import json
import pathlib
import struct
import sys
import zipfile
import numpy as np
from PIL import Image, ImageDraw
from packed_image_census import image
from p8_scene_reference import reference, verify_export
from p8_canvas_audit import class_file
from p8_remaining_layout_census import slope_tile


def div(a, b): return abs(a) // abs(b) * (-1 if (a < 0) != (b < 0) else 1)
def sin(angle):
    angle = (angle + 180) % 360 - 180
    if angle > 135: return sin(180 - angle)
    if angle > 45: return cos(angle - 90)
    if angle < -135: return -sin(angle + 180)
    if angle < -45: return -cos(angle + 90)
    x = angle * 143 >> 3
    t = div((x * x >> 11) * x, 3) >> 10
    return x - t + (div((t * x >> 12) * x, 5) >> 10)
def cos(angle):
    angle = (angle + 180) % 360 - 180
    if angle > 135: return -cos(180 - angle)
    if angle > 45: return sin(90 - angle)
    if angle < -135: return -cos(angle + 180)
    if angle < -45: return sin(90 + angle)
    x = angle * 143 >> 3
    t = x * x >> 11
    return 1024 - t + (((div(t * x, 3) >> 10) * x) >> 12)


def main(package, directory, native_width, native_height, projection):
    expected = reference(package)
    manifests = verify_export(expected, directory)
    resources = {}
    with zipfile.ZipFile(package) as jar:
        builders = [method for method in class_file(jar.read('a.class')) if method[1] == '(IIIIIBBB)V']
        assert len(builders) <= 1
        cell = 0
        if builders:
            code = builders[0][2]
            constants = [item['literal'] for i, item in enumerate(code[:-1])
                         if item['literal'] is not None and item['literal'] > 2 and code[i + 1]['op'] == 181]
            assert len(constants) == 2 and constants[0] == constants[1]
            cell = constants[0]
        for name in jar.namelist():
            if name.startswith('res') and name.endswith('.raw'):
                data = jar.read(name); base = 5 + 10 * data[4]
                for i in range(data[4]):
                    rid, _, start, length = struct.unpack_from('>BBII', data, 5 + 10 * i)
                    resources[rid] = data[base + start:base + start + length]
    sprites = {}
    for record in expected['images']:
        if record['missing']: continue
        with Image.open(pathlib.Path(directory) / record['fileName']) as exported_image:
            assert exported_image.size == (record['width'], record['height'])
            assert hashlib.sha256(exported_image.convert('RGBA').tobytes()).hexdigest() == record['rgbaSha256']
        start = record['offset'] + 2
        decoded = image(resources[record['resourceId']][start:start + record['encodedLength']], include_pixels=True)
        sprites[record['slot'], record['id']] = np.frombuffer(decoded['rgba'], np.uint8).reshape(decoded['height'], decoded['width'], 4)
    logical_verified = len(sprites)
    generated_metadata = []
    if cell:
        for definition in expected['objectTypes']:
            if not definition['flags'] & 2 or (definition['layer'], definition['id']) in sprites: continue
            tile = slope_tile(definition, cell, include_pixels=True)
            name = f"images/generated_slopes/layer_{definition['layer']:02d}_image_{definition['id']:03d}.png"
            with Image.open(pathlib.Path(directory) / name) as exported:
                assert exported.size == (tile['width'], tile['height'])
                assert hashlib.sha256(exported.convert('RGBA').tobytes()).hexdigest() == tile['rgbaSha256']
            sprites[definition['layer'], definition['id']] = np.frombuffer(tile['rgba'], np.uint8).reshape(tile['height'], tile['width'], 4)
            generated_metadata.append(dict(slot=definition['layer'], id=definition['id'],
                definitionResourceId=expected['resourceBase'] + 14, definitionOffset=definition['offset'],
                angle=definition['angle'], color=definition['color'], width=tile['width'], height=tile['height'],
                fileName=name, rgbaSha256=tile['rgbaSha256']))
    types = {(item['layer'], item['id']): item for item in expected['objectTypes']}
    results = []
    for manifest in sorted(pathlib.Path(directory).glob('level_*/scene.json')):
        actual = json.loads(manifest.read_text())
        assert (actual['nativeWidth'], actual['nativeHeight'], actual['projection']) == (native_width, native_height, projection)
        if cell or 'cachedSlopeCellSize' in actual:
            assert actual['cachedSlopeCellSize'] == cell
            assert actual['generatedSlopeImages'] == generated_metadata
        level = expected['levels'][actual['level']['index']]
        environment = expected['environments'][level['environment']]
        view = actual['view']; width, height, step = view['width'], view['height'], view['scale']
        xs = view['x'] + np.arange(width, dtype=np.int64) * step
        ys = view['y'] + np.arange(height, dtype=np.int64) * step
        edge_mask = np.zeros((height, width), bool)
        layers = [np.zeros((height, width, 4), np.uint8) for _ in range(5)]
        def area(left, top, right, bottom):
            return tuple(int(value) for value in (np.searchsorted(xs, left), np.searchsorted(ys, top), np.searchsorted(xs, right), np.searchsorted(ys, bottom)))
        def color(value): return [value >> 16 & 255, value >> 8 & 255, value & 255, 255]
        def fill(layer, left, top, right, bottom, rgb):
            x0, y0, x1, y1 = area(left, top, right, bottom)
            layers[layer][y0:y1, x0:x1] = color(rgb)
        def sprite(layer, index, left, top, rectangle=None):
            source = sprites.get((layer, index))
            if source is None: return
            h, w = source.shape[:2]
            bounds = rectangle or (left, top, left + w, top + h)
            x0, y0, x1, y1 = area(*bounds)
            if x0 >= x1 or y0 >= y1: return
            sx, sy = (xs[x0:x1] - left) % w, (ys[y0:y1] - top) % h
            pixels = source[sy[:, None], sx]
            target = layers[layer][y0:y1, x0:x1]
            opaque = pixels[:, :, 3] != 0
            target[opaque] = pixels[opaque]
        def triangle(layer, vertices, rgb):
            left, top = min(p[0] for p in vertices), min(p[1] for p in vertices)
            right, bottom = max(p[0] for p in vertices) + 1, max(p[1] for p in vertices) + 1
            x0, y0, x1, y1 = area(left, top, right, bottom)
            if x0 >= x1 or y0 >= y1: return
            assert (right - left) * (bottom - top) < 16777216
            mask = Image.new('L', (right - left, bottom - top))
            ImageDraw.Draw(mask).polygon([(x - left, y - top) for x, y in vertices], fill=255)
            covered = np.asarray(mask)[(ys[y0:y1] - top)[:, None], xs[x0:x1] - left] != 0
            layers[layer][y0:y1, x0:x1][covered] = color(rgb)
            px, py = xs[x0:x1][None, :], ys[y0:y1][:, None]
            for a, b in zip(vertices, vertices[1:] + vertices[:1]):
                cross = (px - a[0]) * (b[1] - a[1]) - (py - a[1]) * (b[0] - a[0])
                edge_mask[y0:y1, x0:x1] |= abs(cross) <= abs(b[0] - a[0]) + abs(b[1] - a[1])
        for layer in range(5):
            if not expected['enabledLayers'][layer] or layer == 3: continue
            scale = expected['scales'][layer + 1]
            project_x = lambda x: native_width // 2 + div(x * 256, projection * scale['x'] >> 8)
            project_y = lambda y: native_height // 2 + div(y * 256, projection * scale['y'] >> 8)
            if environment['displayLayer'] == layer:
                patterns = {pattern['typeId']: pattern for pattern in environment['patterns']}
                for placement in level['placements']:
                    if placement['layer'] != environment['sourceLayer']: continue
                    definition = types[placement['layer'], placement['typeId']]
                    pattern = patterns.get(placement['typeId'])
                    if not definition['flags'] & 1 or pattern is None: continue
                    left, top = project_x(placement['x']), project_y(placement['y'])
                    right, bottom = project_x(placement['x'] + placement['width']), project_y(placement['y'] + placement['height'])
                    period = pattern['periodFraction'] * native_width >> 8
                    angle = definition['angle']
                    tangent = div(sin(angle) << 10, cos(angle)) if definition['flags'] & 2 and -90 < angle < 90 and angle % 90 else 0
                    slope_start = max(0, right - left + div((bottom - top) << 10, tangent)) if tangent else 0
                    for origin in range(left, right, period):
                        for part in pattern['parts']:
                            source = sprites.get((layer, part['imageId']))
                            if source is None: continue
                            x = origin + (part['xFraction'] * period >> 8)
                            if x >= right: continue
                            y = top + (part['yFraction'] * period >> 8)
                            if x - left > slope_start: y -= (x - left - slope_start) * tangent >> 10
                            sprite(layer, part['imageId'], x - source.shape[1] // 2, y - source.shape[0] // 2)
            for placement in level['placements']:
                if placement['layer'] != layer: continue
                index = placement['typeId']; definition = types[layer, index]; flags = definition['flags']
                source = sprites.get((layer, index))
                left, top = project_x(placement['x']), project_y(placement['y'])
                if not flags & 1:
                    if source is not None: sprite(layer, index, left - source.shape[1] // 2, top - source.shape[0] + 1)
                    continue
                right, bottom = project_x(placement['x'] + placement['width']), project_y(placement['y'] + placement['height'])
                if flags & 2:
                    angle = definition['angle']; rgb = definition['color']
                    tangent = 37837 if abs(angle) == 30 else abs(div(sin(angle) << 16, cos(angle)))
                    w, h = right + 1 - left, bottom + 1 - top
                    dx, dy = min(w, div(h << 16, tangent)), min(h, w * tangent >> 16)
                    ox, oy = (0 if angle > 0 else w - dx), (0 if -90 < angle < 90 else h - dy)
                    a, b = left + ox, top + oy
                    assert -90 < angle < 90
                    if cell:
                        assert source is not None
                        sh, sw = source.shape[:2]
                        for i in range((dx + sw - 1) // sw):
                            tile_x = a + i * sw
                            tile_y = b + ((i * sw * tangent >> 16) if cos(angle) * sin(angle) < 0
                                          else dy - ((i + 1) * sw * tangent >> 16) + 1)
                            sprite(layer, index, tile_x, tile_y,
                                   (max(tile_x, a), max(tile_y, b), min(tile_x + sw, a + dx), min(tile_y + sh, b + dy)))
                            fill_top, fill_bottom = (tile_y + sh, bottom) if -90 < angle < 90 else (top, tile_y)
                            fill(layer, max(tile_x, a), max(fill_top, b), min(tile_x + sw, a + dx), min(fill_bottom, b + dy), rgb)
                    else:
                        points = [(a, b + dy), (a + dx, b), (a + dx, b + dy)] if angle > 0 else [(a, b), (a, b + dy), (a + dx, b + dy)]
                        triangle(layer, points, rgb)
                    if dx != w: fill(layer, left + dx if angle > 0 else left, top, right + 1 if angle > 0 else left + w - dx, top + dy, rgb)
                    elif dy != h: fill(layer, left, top + dy, left + dx, bottom + 1, rgb)
                elif source is None: fill(layer, left, top, right, bottom, definition['color'])
                elif flags & 4:
                    left_cap, right_cap = sprites.get((layer, index + 1)), sprites.get((layer, index + 2))
                    lw, rw = (left_cap.shape[1] if left_cap is not None else 0), (right_cap.shape[1] if right_cap is not None else 0)
                    sprite(layer, index + 1, left, top)
                    for x in range(left + lw, right - rw, source.shape[1]):
                        y = top + div((x - left) * definition['capRise'], definition['capRun'])
                        sprite(layer, index, x, y, (x, y, min(x + source.shape[1], right - rw), y + source.shape[0]))
                    sprite(layer, index + 2, right - rw, top + div((right - rw - left) * definition['capRise'], definition['capRun']))
                else: sprite(layer, index, left, top, (left, top, right, bottom))
        backdrop = np.empty((height, width, 4), np.uint8)
        backdrop[:] = color(environment['lowerColor'])
        backdrop[ys < native_height // 2] = color(environment['upperColor'])
        composite = backdrop.copy()
        for layer in layers:
            opaque = layer[:, :, 3] != 0; composite[opaque] = layer[opaque]
        for name, reference_pixels in [('backdrop.png', backdrop), *[(f'layer_{i:02d}.png', layer) for i, layer in enumerate(layers)], ('scene.png', composite)]:
            exported = np.asarray(Image.open(manifest.parent / name).convert('RGBA'))
            difference = np.any(exported != reference_pixels, axis=2)
            allowed = edge_mask if name in ('layer_02.png', 'scene.png') else np.zeros_like(edge_mask)
            assert not np.any(difference & ~allowed), (manifest.parent.name, name, int(np.count_nonzero(difference & ~allowed)))
            results.append(dict(level=level['index'], image=name, sha256=hashlib.sha256(exported.tobytes()).hexdigest(),
                                differingTriangleEdgePixels=int(np.count_nonzero(difference))))
    print(json.dumps(dict(levels=manifests, images=len(results), logicalImagesVerified=logical_verified,
                          generatedImagesVerified=len(generated_metadata), results=results), indent=2))


if __name__ == '__main__':
    main(sys.argv[1], sys.argv[2], *map(int, sys.argv[3:6]))

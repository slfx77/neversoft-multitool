"""Read-only census of the 21 reduced P8 layouts; never executes game code.

Run from the repository root. JSON goes to stdout. This records source-class
identity, resource routing, fully typed scene hashes and procedural slope tiles.
Opcode-shape hashes are an audit aid, not proof of bytecode equivalence.
"""
import collections
import hashlib
import json
import pathlib
import struct
import zipfile
from p8_canvas_audit import class_file
from p8_scene_reference import canonical_hash, reference
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402


def ints(data): return struct.unpack('>' + 'i' * (len(data) // 4), data)
def sha(data): return hashlib.sha256(data).hexdigest()
def div(a, b): return abs(a) // abs(b) * (-1 if (a < 0) != (b < 0) else 1)


# The native integer approximation, a.(I)I sine/cosine methods, not host floats.
def sine(angle):
    angle = (angle + 180) % 360 - 180
    if angle > 135: return sine(180 - angle)
    if angle > 45: return cosine(angle - 90)
    if angle < -135: return -sine(angle + 180)
    if angle < -45: return -cosine(angle + 90)
    x = angle * 143 >> 3
    t = div((x * x >> 11) * x, 3) >> 10
    return x - t + (div((t * x >> 12) * x, 5) >> 10)


def cosine(angle):
    angle = (angle + 180) % 360 - 180
    if angle > 135: return -cosine(180 - angle)
    if angle > 45: return sine(90 - angle)
    if angle < -135: return -cosine(angle + 180)
    if angle < -45: return sine(90 + angle)
    x = angle * 143 >> 3
    t = x * x >> 11
    return 1024 - t + (((div(t * x, 3) >> 10) * x) >> 12)


def slope_tile(definition, cell, include_pixels=False):
    angle, rgb = definition['angle'], definition['color']
    c, s = abs(cosine(angle)), abs(sine(angle))
    width, height = (cell, cell * s // c) if c > s else (cell * c // s, cell)
    assert width > 0 and height > 0
    rgba = bytearray()
    for y in range(height):
        oriented_y = y if -90 < angle < 90 else height - 1 - y
        for x in range(width):
            oriented_x = x if angle > 0 else width - 1 - x
            covered = oriented_x * height + oriented_y * width + ((width + height) >> 1) >= width * height
            rgba.extend((rgb >> 16, (rgb >> 8) & 255, rgb & 255, 255) if covered else (255, 0, 255, 0))
    result = dict(layer=definition['layer'], imageId=definition['id'], angle=angle,
                  width=width, height=height, rgbaSha256=sha(rgba))
    if include_pixels: result['rgba'] = bytes(rgba)
    return result


def main():
    root = pathlib.Path('Sample/Builds')
    catalog = json.loads((root / 'mobile-catalog.json').read_text(encoding='utf-8-sig'))
    rows, totals, profiles = [], collections.Counter(), {}
    for variant in catalog['variants']:
        if variant['status'] != 'imported' or variant['title']['id'] != 'thp8-j2me': continue
        package = package_in(root / variant['outputPath'])
        resources, locations = {}, {}
        with zipfile.ZipFile(package) as jar:
            for name in jar.namelist():
                if not name.startswith('res') or not name.endswith('.raw') or not name[3:-4].isdigit() and name != 'res.raw': continue
                data = jar.read(name)
                assert int.from_bytes(data[:4], 'big') == len(data) - 4
                payload = 5 + 10 * data[4]
                expected_offset = 0
                for row in range(data[4]):
                    rid, kind, start, length = struct.unpack_from('>BBII', data, 5 + 10 * row)
                    assert rid not in resources and start == expected_offset and payload + start + length <= len(data)
                    resources[rid] = data[payload + start:payload + start + length]
                    locations[rid] = dict(bundle=name, type=kind, offset=payload + start, length=length, sha256=sha(resources[rid]))
                    expected_offset += length
                assert payload + expected_offset == len(data)
            candidates = [ints(data)[0] for rid, data in resources.items() if len(data) == 20
                          and ints(data) == tuple(range(ints(data)[0], ints(data)[0] + 5))
                          and rid == ints(data)[0] + 11 and len(resources.get(rid - 1, b'')) == 100]
            if not candidates: continue
            assert len(candidates) == 1
            base = candidates[0]
            source = jar.read('a.class')
            methods = class_file(source)
        scene = reference(package)
        assert scene['resourceBase'] == base
        individual = len(resources.get(base + 106, b'')) == 40
        map_relative = 106 if individual else 23
        map_ids = ints(resources[base + map_relative])
        assert len(map_ids) == 10
        assert ints(resources[base + 10]) == tuple(value for level in range(5) for value in (-1, -1, base + 5 + level, -1, -1))
        builder = [method for method in methods if method[1] == '(IIIIIBBB)V']
        assert len(builder) <= 1
        cached = bool(builder)
        profile = ('individual' if individual else 'packed') + ('-cached-slope' if cached else '-direct-triangle')
        assert not individual or cached
        render = [method for method in methods if method[1] == '(Ljavax/microedition/lcdui/Graphics;IIII)V']
        assert len(render) == 1
        code = render[0][2]
        fills = [i for i, item in enumerate(code) if item['ref'] == ('javax/microedition/lcdui/Graphics', 'fillRect', '(IIII)V')]
        first, second = fills[:2]
        width, height = code[first - 5]['literal'], code[second - 3]['literal']
        assert width == code[second - 4]['literal'] and width > 0 and height > 0
        projection = [code[i - 8]['literal'] for i in range(8, first) if code[i]['op'] == 108
                      and [item['op'] for item in code[i - 7:i]] == [42, 180, 4, 53, 104, 16, 122]]
        assert len(projection) == 1
        cell, shape, generated = None, None, []
        if cached:
            code = builder[0][2]
            constants = [(item['offset'], item['literal']) for i, item in enumerate(code[:-1])
                         if item['literal'] is not None and item['literal'] > 2 and code[i + 1]['op'] == 181]
            assert len(constants) == 2 and constants[0][1] == constants[1][1]
            cell = constants[0][1]
            shape = sha(bytes(item['op'] for item in code))
            for definition in scene['objectTypes']:
                if not definition['flags'] & 2: continue
                records = [item for item in scene['images'] if item['slot'] == definition['layer'] and item['id'] == definition['id']]
                assert len(records) == 1
                # The native builder returns early when this slot already holds an image.
                if records[0]['missing']: generated.append(slope_tile(definition, cell))
            assert len(generated) == 3
        else:
            triangles = [method for method in methods if method[1] == '(Ljavax/microedition/lcdui/Graphics;IIIIII)V']
            assert len(triangles) == 1
            assert sum(item['ref'] == ('javax/microedition/lcdui/Graphics', 'fillTriangle', '(IIIIII)V') for item in triangles[0][2]) == 4
        missing = collections.Counter()
        for item in scene['images']:
            if not item['missing']: continue
            missing['negativeResourceId' if item['resourceId'] == -1 else 'zeroLengthResource' if individual else 'equalOffsets'] += 1
            if individual and item['resourceId'] >= 0: assert resources[item['resourceId']] == b'\0\0'
        levels = scene['levels']
        counts = dict(packages=1, levels=len(levels), placements=sum(len(level['placements']) for level in levels),
                      strips=sum(len(level['strips']) for level in levels),
                      segments=sum(len(strip['segments']) for level in levels for strip in level['strips']),
                      events=sum(len(strip['events']) for level in levels for strip in level['strips']),
                      intervals=sum(len(strip['intervals']) for level in levels for strip in level['strips']),
                      logicalImages=len(scene['images']), images=sum(not image['missing'] for image in scene['images']),
                      pixels=sum(image['width'] * image['height'] for image in scene['images']), proceduralTiles=len(generated))
        totals.update(counts)
        profiles.setdefault(profile, collections.Counter()).update(counts)
        rows.append(dict(package=package.parent.name, path=package.as_posix(), classSha256=sha(source), profile=profile,
                         resourceBase=base, width=width, height=height, projection=projection[0], slopeCell=cell,
                         slopeBuilderOpcodeShapeSha256=shape, counts=counts, missingImages=dict(missing),
                         typedSha256=canonical_hash(scene), proceduralTiles=generated,
                         resources={str(rid): location for rid, location in sorted(locations.items())}))
    rows.sort(key=lambda row: row['package'])
    assert len(rows) == 21
    aggregate = sha('\n'.join(row['package'] + '\t' + row['typedSha256'] for row in rows).encode())
    direct = [row for row in rows if row['profile'] == 'packed-direct-triangle']
    direct_aggregate = sha('\n'.join(row['package'] + '\t' + row['typedSha256'] for row in direct).encode())
    print(json.dumps(dict(totals=dict(totals), profiles={key: dict(value) for key, value in sorted(profiles.items())},
                          typedAggregateSha256=aggregate, directTriangleTypedAggregateSha256=direct_aggregate, variants=rows), indent=2))


if __name__ == '__main__': main()

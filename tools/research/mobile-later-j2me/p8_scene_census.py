"""Independent, read-only P8 five-level resource census. Never executes Java.

Run from the repository root; JSON is written to stdout. Uses only the Python
standard library and the sibling independently implemented packed image codec.
"""
import collections
import hashlib
import json
import pathlib
import struct
import zipfile
from packed_image_census import image
from p8_scene_reference import reference, canonical_hash
from p8_canvas_audit import class_file
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402


def u16(data, offset):
    return struct.unpack_from('>H', data, offset)[0]


def ints(data):
    return struct.unpack('>' + 'i' * (len(data) // 4), data)


def main():
    root = pathlib.Path('Sample/Builds')
    catalog = json.loads((root / 'mobile-catalog.json').read_text(encoding='utf-8-sig'))
    totals, angles = collections.Counter(), collections.Counter()
    rows, deferred = [], []
    for variant in catalog['variants']:
        if variant['status'] != 'imported' or variant['title']['id'] != 'thp8-j2me':
            continue
        package = package_in(root / variant['outputPath'])
        resources = {}
        with zipfile.ZipFile(package) as jar:
            for name in jar.namelist():
                if not name.startswith('res') or not name.endswith('.raw'):
                    continue
                data = jar.read(name)
                assert struct.unpack_from('>I', data)[0] == len(data) - 4
                payload = 5 + 10 * data[4]
                for row in range(data[4]):
                    rid, _, start, length = struct.unpack_from('>BBII', data, 5 + 10 * row)
                    assert rid not in resources and payload + start + length <= len(data)
                    resources[rid] = data[payload + start:payload + start + length]
            source = jar.read('a.class')
            methods = class_file(source)
            direct = [method for method in methods if method[1] == '(Ljavax/microedition/lcdui/Graphics;IIIIII)V']
            cached = any(method[1] == '(IIIIIBBB)V' for method in methods)
            reduced = not cached and len(direct) == 1 and sum(
                item['ref'] == ('javax/microedition/lcdui/Graphics', 'fillTriangle', '(IIIIII)V') for item in direct[0][2]) == 4
            bases = [(ints(data)[0], rid - ints(data)[0]) for rid, data in resources.items() if len(data) == 20
                     and ints(data) == tuple(range(ints(data)[0], ints(data)[0] + 5))
                     and (rid == ints(data)[0] + 16 or (reduced or cached) and rid == ints(data)[0] + 11
                          and (len(resources.get(ints(data)[0] + 106, b'')) == 40 or
                               len(resources.get(ints(data)[0] + 23, b'')) == 40 and len(resources.get(ints(data)[0] + 24, b'')) == 40))
                     and len(resources.get(rid - 1, b'')) == 100
                     and len(resources.get(rid + 1, b'')) == 24]
            if len(bases) != 1:
                totals['unsupported'] += 1
                deferred.append(package.parent.name)
                continue
            base, layout = bases[0]
            individual = layout == 11 and len(resources.get(base + 106, b'')) == 40
            relative = {15: 10, 19: 14, 30: 106 if individual else 23, 31: 24} if layout == 11 else {}
            def required(offset): return resources[base + relative.get(offset, offset)]
            result = dict(package=package.parent.name, resourceBase=base,
                          resources=len(resources), bytes=sum(map(len, resources.values())),
                          classSha256=hashlib.sha256(source).hexdigest(), resourceLayout=layout)
        types, image_counts = [], []
        definitions = required(19)
        for layer in range(5):
            group = u16(definitions, layer * 2)
            entries = []
            for index in range(definitions[group]):
                offset = u16(definitions, group + 1 + index * 2)
                flags = definitions[offset] if offset else None
                entries.append((offset, flags))
                if flags and flags & 2:
                    angles[struct.unpack_from('b', definitions, offset + 4)[0] * 5] += 1
            types.append(entries)
        logical = physical = pixels = 0
        table_ids = [-1] * 10 if individual else ints(required(31))
        for bank_id, table_id in zip(ints(required(30)), table_ids):
            if bank_id == -1:
                image_counts.append(None)
                continue
            if individual:
                ids = ints(resources[bank_id])
                records = [resources[rid] if rid != -1 else b'' for rid in ids]
            else:
                bank, table = resources[bank_id], resources[table_id]
                offsets = [u16(table, offset) for offset in range(0, len(table), 2)] + [len(bank)]
                records = [bank[start:end] for start, end in zip(offsets, offsets[1:])]
            image_counts.append(len(records))
            for record in records:
                logical += 1
                if not record:
                    continue
                assert u16(record, 0) == len(record) - 2
                if individual and record == b'\0\0': continue
                decoded = image(record[2:])
                physical += 1
                pixels += decoded['width'] * decoded['height']
        placements = strips = segments = events = intervals = 0
        layer_ids = ints(required(15))
        for level in range(5):
            data = resources[base + level]
            strips += data[2]
            for strip in range(data[2]):
                begin, interval_begin, event_begin, end = struct.unpack_from('>4H', data, 4 + 8 * strip)
                intervals += (event_begin - interval_begin) // 5
                cursor = begin
                while cursor < interval_begin:
                    opcode, flags = data[cursor:cursor + 2]
                    cursor += 2 + bool(flags & 32) + (0 if flags & 1 else 2) + (0 if flags & 2 else 4)
                    for bit in (8, 16):
                        if flags & bit:
                            cursor += 2 if data[cursor] & 1 else 1
                    cursor += 3 if opcode == 2 else 0
                    segments += 1
                assert cursor == interval_begin
                cursor = event_begin
                while cursor < end:
                    kind = data[cursor]
                    cursor += 5 + data[cursor + 4] if kind in (0, 1, 4) else 5 if kind in (2, 3) else 6 if kind == 5 else 4
                    events += 1
                assert cursor == end
            for layer, rid in enumerate(layer_ids[level * 5:level * 5 + 5]):
                if rid == -1:
                    continue
                data, cursor = resources[rid], 0
                while cursor < len(data):
                    identifier = data[cursor]
                    type_id = identifier & 127
                    offset, flags = types[layer][type_id]
                    assert offset and (image_counts[layer] is None or type_id < image_counts[layer])
                    cursor += 5 + (2 * ((identifier >> 7) + 1) if flags & 1 else 0)
                    placements += 1
                assert cursor == len(data)
        result.update(levels=5, strips=strips, segments=segments, events=events, intervals=intervals,
                      placements=placements, logicalImages=logical, physicalImages=physical, pixels=pixels)
        result['typedSha256'] = canonical_hash(reference(package))
        rows.append(result)
        totals['supported'] += 1
        for key in ('levels', 'strips', 'segments', 'events', 'intervals', 'placements', 'logicalImages', 'physicalImages', 'pixels'):
            totals[key] += result[key]
    print(json.dumps(dict(totals=dict(totals), angles=dict(angles), variants=rows, deferred=deferred), indent=2))


if __name__ == '__main__':
    main()

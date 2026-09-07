"""Independent typed-data reference for P8 static scenes.

Usage: python p8_scene_reference.py ORIGINAL.jar [EXPORTED_DIRECTORY]
Prints a canonical typed-data SHA-256. If an export directory is supplied,
compares all exported levels, definitions, images, scales and environments.
Source data is only read. Java is never executed.
"""
import hashlib
import json
import pathlib
import struct
import sys
import zipfile
from packed_image_census import image


def reference(package):
    def u(data, offset): return struct.unpack_from('>H', data, offset)[0]
    def s(data, offset): return struct.unpack_from('>h', data, offset)[0]
    def signed(value): return value if value < 128 else value - 256
    def ints(data): return list(struct.unpack('>' + 'i' * (len(data) // 4), data))
    def rgb(data, offset): return int.from_bytes(data[offset:offset + 3], 'big')
    resources = {}
    with zipfile.ZipFile(package) as jar:
        for name in jar.namelist():
            if name.startswith('res') and name.endswith('.raw'):
                data = jar.read(name)
                payload = 5 + 10 * data[4]
                for row in range(data[4]):
                    rid, _, start, length = struct.unpack_from('>BBII', data, 5 + 10 * row)
                    assert rid not in resources
                    resources[rid] = data[payload + start:payload + start + length]
    bases = [(ints(data)[0], rid - ints(data)[0]) for rid, data in resources.items() if len(data) == 20
             and ints(data) == list(range(ints(data)[0], ints(data)[0] + 5))
             and rid - ints(data)[0] in (11, 16) and len(resources.get(rid - 1, b'')) == 100]
    assert len(bases) == 1
    base, layout = bases[0]
    individual = layout == 11 and len(resources.get(base + 106, b'')) == 40
    relative = {15: 10, 17: 12, 18: 13, 19: 14,
                30: 106 if individual else 23, 31: 24,
                32: 107 if individual else 25, 33: 108 if individual else 26} if layout == 11 else {}
    def resource(offset): return resources[base + relative.get(offset, offset)]
    types = []
    data = resource(19)
    for layer in range(5):
        group = u(data, layer * 2)
        for index in range(data[group]):
            offset = u(data, group + 1 + index * 2)
            flags = data[offset] if offset else 0
            types.append(dict(layer=layer, id=index, offset=offset, missing=offset == 0, flags=flags,
                              color=rgb(data, offset + 1) if flags & 1 else 0,
                              angle=signed(data[offset + 4]) * 5 if flags & 2 else 0,
                              capRun=max(1, data[offset + 4]) if flags & 4 else 1,
                              capRise=signed(data[offset + 5]) if flags & 4 else 0))
    type_map = {(item['layer'], item['id']): item for item in types}
    images = []
    bank_ids = ints(resource(30))
    table_ids = [-1] * 10 if individual else ints(resource(31))
    for slot, (bank_id, table_id) in enumerate(zip(bank_ids, table_ids)):
        if bank_id == -1: continue
        if individual:
            records = [(rid, 0, len(resources[rid])) if rid >= 0 else (-1, 0, 0) for rid in ints(resources[bank_id])]
        else:
            bank, table = resources[bank_id], resources[table_id]
            offsets = [u(table, p) for p in range(0, len(table), 2)] + [len(bank)]
            records = [(bank_id, start, end) for start, end in zip(offsets, offsets[1:])]
        for index, (rid, start, end) in enumerate(records):
            payload = resources[rid][start:end] if end != start else b''
            if individual and payload == b'\0\0': payload = b''
            if payload: assert u(payload, 0) == len(payload) - 2
            decoded = image(payload[2:]) if payload else None
            images.append(dict(slot=slot, id=index, resourceId=rid, offset=start,
                               encodedLength=end - start - 2 if decoded else 0,
                               width=decoded['width'] if decoded else 0, height=decoded['height'] if decoded else 0,
                               missing=decoded is None,
                               fileName=f'images/bank_{slot:02d}/image_{index:03d}.png' if decoded else None,
                               rgbaSha256=decoded['rgbaSha256'] if decoded else None))
    environments = []
    data, colors = resource(33), resource(18)
    for index in range(len(colors) // 6):
        header = u(data, index * 2)
        display, source = data[header:header + 2]
        patterns = []
        for type_id in range(sum(item['layer'] == source for item in types)):
            offset = u(data, header + 2 + type_id * 2)
            if not offset: continue
            parts = [dict(imageId=data[p], xFraction=data[p + 1], yFraction=signed(data[p + 2]))
                     for p in range(offset + 3, offset + 3 + data[offset + 2] * 3, 3)]
            patterns.append(dict(typeId=type_id, offset=offset, periodFraction=u(data, offset), parts=parts))
        environments.append(dict(id=index, upperColor=rgb(colors, index * 6), lowerColor=rgb(colors, index * 6 + 3),
                                 displayLayer=display, sourceLayer=source, patterns=patterns))
    levels = []
    references = ints(resource(15))
    for level in range(5):
        data, strips = resources[base + level], []
        for strip in range(data[2]):
            boundaries = list(struct.unpack_from('>4H', data, 4 + 8 * strip))
            cursor, segment_end, event_begin, end = boundaries
            segments, intervals, events = [], [], []
            distance = last_x = last_y = 0
            def byte():
                nonlocal cursor
                value = data[cursor]; cursor += 1; return value
            def word(): return byte() * 256 + byte()
            def delta():
                first = signed(byte())
                if first % 2 == 0: return first >> 1
                value = (first & 254) * 128 + byte()
                return value - 32768 if value & 16384 else value
            while cursor < segment_end:
                offset = cursor
                shape, flags = byte(), byte()
                repeat = (flags >> 6) + 1
                template = u(resources[base - 3], (shape - 3) * 2) if shape >= 3 else None
                shapes = resources[base - 2]
                length = byte() * 50 if flags & 32 else shapes[template + 2] * 50 * repeat if template is not None else 0
                start_distance = distance if flags & 1 else word() * 50
                x = last_x if flags & 2 else word() * 10
                y = last_y if flags & 2 else word() * 10
                end_x, end_y = x, y
                if template is not None:
                    x_bytes, y_bytes = (shapes[template] >> 4) & 3, shapes[template] >> 6
                    point = template + 3
                    dx = int.from_bytes(shapes[point:point + x_bytes], 'big', signed=True) if x_bytes else 0
                    point += x_bytes
                    dy = int.from_bytes(shapes[point:point + y_bytes], 'big', signed=True) if y_bytes else 0
                    end_x += dx * 10 * repeat * (-1 if flags & 4 else 1)
                    end_y += dy * 10 * repeat
                if flags & 8: end_x += delta() * 10
                if flags & 16: end_y += delta() * 10
                angle = signed(byte()) * 5 if shape == 2 else None
                extra = word() if shape == 2 else None
                if extra is not None: extra = (extra - 65536 if extra >= 32768 else extra) * 10
                segments.append(dict(offset=offset, byteLength=cursor - offset, shape=shape, flags=flags, repetitions=repeat,
                                     startDistance=start_distance, endDistance=start_distance + length,
                                     startX=x, startY=y, endX=end_x, endY=end_y, extraAngle=angle, extraOffset=extra))
                distance, last_x, last_y = start_distance + length, end_x, end_y
            assert cursor == segment_end
            for offset in range(segment_end, event_begin, 5):
                intervals.append(dict(offset=offset, flags=data[offset], startDistance=u(data, offset + 1) * 50, length=u(data, offset + 3) * 50))
            cursor = event_begin
            while cursor < end:
                kind = data[cursor]
                length = 5 + data[cursor + 4] if kind in (0, 1, 4) else 5 if kind in (2, 3) else 6 if kind == 5 else 4
                events.append(dict(offset=cursor, kind=kind, startDistance=u(data, cursor + 1) * 50,
                                   length=data[cursor + 3] * 50, payloadHex=data[cursor + 4:cursor + length].hex()))
                cursor += length
            assert cursor == end
            strips.append(dict(index=strip, sectionOffsets=boundaries, segments=segments, intervals=intervals, events=events))
        placements = []
        for layer, rid in enumerate(references[level * 5:level * 5 + 5]):
            if rid == -1: continue
            payload, cursor = resources[rid], 0
            while cursor < len(payload):
                identifier = payload[cursor]
                type_id = identifier & 127
                extra = (identifier >> 7) + 1 if type_map[layer, type_id]['flags'] & 1 else 0
                width = int.from_bytes(payload[cursor + 5:cursor + 5 + extra], 'big') * 10
                height = int.from_bytes(payload[cursor + 5 + extra:cursor + 5 + 2 * extra], 'big') * 10
                placements.append(dict(layer=layer, resourceId=rid, offset=cursor, typeId=type_id, identifier=identifier,
                                       x=u(payload, cursor + 1) * 10, y=u(payload, cursor + 3) * 10, width=width, height=height))
                cursor += 5 + 2 * extra
            assert cursor == len(payload)
        levels.append(dict(index=level, resourceId=base + level, travelLength=u(data, 0) * 50, environment=data[3], strips=strips, placements=placements))
    scales = [dict(x=s(resource(17), index * 4), y=s(resource(17), index * 4 + 2)) for index in range(6)]
    return dict(resourceBase=base, scales=scales, enabledLayers=[value == 1 for value in resource(32)[1:]],
                objectTypes=types, images=images, environments=environments, levels=levels)


def canonical_hash(data):
    return hashlib.sha256(json.dumps(data, sort_keys=True, separators=(',', ':'), ensure_ascii=True).encode()).hexdigest()


def verify_export(expected, directory):
    count = 0
    for manifest in sorted(pathlib.Path(directory).glob('level_*/scene.json')):
        actual = json.loads(manifest.read_text(encoding='utf-8-sig'))
        for key in ('resourceBase', 'scales', 'enabledLayers', 'objectTypes', 'images'):
            assert actual[key] == expected[key], (manifest, key)
        assert actual['level'] == expected['levels'][actual['level']['index']], (manifest, 'level')
        assert actual['environment'] == expected['environments'][actual['level']['environment']], (manifest, 'environment')
        count += 1
    assert count
    return count


if __name__ == '__main__':
    expected = reference(sys.argv[1])
    result = dict(typedSha256=canonical_hash(expected))
    if len(sys.argv) > 2: result['verifiedLevelManifests'] = verify_export(expected, sys.argv[2])
    print(json.dumps(result))

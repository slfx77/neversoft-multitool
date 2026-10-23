"""Independent PG scene-resource census; reads originals and never executes Java.

The six-layer matrix and record grammar are traced from 06fc12bb p.p(int),
its Graphics renderer and z's resource helpers. Candidate bindings for other
classes are retained for a subsequent complete bytecode equivalence audit.
This is research data, not a production source profile or rendering claim.
"""
import argparse
import collections
import hashlib
import io
import json
import pathlib
import struct
import zipfile

from PIL import Image

from p8_canvas_audit import class_file
from packed_image_census import bank, image
from resource_census import read_bundle
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402


def digest(data):
    return hashlib.sha256(data).hexdigest()


def u16(data, offset):
    return struct.unpack_from('>H', data, offset)[0]


def int_table(data):
    assert len(data) % 4 == 0
    return list(struct.unpack('>' + 'i' * (len(data) // 4), data))


def definitions(data):
    groups = list(struct.unpack_from('>6H', data))
    assert groups[0] == 12 and groups == sorted(set(groups))
    result = []
    for layer, start in enumerate(groups):
        end = groups[layer + 1] if layer < 5 else len(data)
        count = data[start]
        offsets = list(struct.unpack_from('>' + 'H' * count, data, start + 1))
        actual_offsets = [offset for offset in offsets if offset]
        assert actual_offsets == sorted(set(actual_offsets))
        cursor = start + 1 + 2 * count
        records = []
        for index, offset in enumerate(offsets):
            if offset == 0:
                # Native lookup retains literal zero. End caps of three-cell
                # repeat groups use these slots; do not invent definitions.
                records.append(dict(index=index, offset=0, rawFlagsAtOffset=data[0], placeholder=True))
                continue
            assert offset == cursor, (layer, index, offset, cursor)
            flags = data[offset]
            assert flags in (0, 1, 5, 8, 16), (layer, index, flags)
            size = 1 if flags in (0, 16) else 4 if flags == 1 else 6 if flags == 5 else 5 + 4 * data[offset + 4]
            assert offset + size <= end
            record = dict(index=index, offset=offset, flags=flags, bytesHex=data[offset:offset + size].hex())
            if flags in (1, 5, 8):
                record['color'] = list(data[offset + 1:offset + 4])
            if flags == 5:
                record['slope'] = [data[offset + 4], struct.unpack_from('b', data, offset + 5)[0]]
            if flags == 8:
                record['points'] = [list(struct.unpack_from('>hh', data, offset + 5 + i * 4)) for i in range(data[offset + 4])]
            records.append(record)
            cursor += size
        assert cursor == end, (layer, cursor, end)
        result.append(dict(layer=layer, offset=start, end=end, indices=offsets, records=records))
    return result


def placements(data, group):
    result = []
    cursor = 0
    while cursor < len(data):
        flags = data[cursor]
        index = flags & 63
        assert index < len(group['records'])
        definition = group['records'][index]
        native_flags = definition.get('flags', definition.get('rawFlagsAtOffset'))
        size = 7 + (native_flags & 1) * (2 + ((flags & 128) >> 5))
        assert cursor + size <= len(data)
        x = int.from_bytes(data[cursor + 1:cursor + 4], 'big')
        y = int.from_bytes(data[cursor + 4:cursor + 7], 'big')
        record = dict(index=len(result), offset=cursor, end=cursor + size, flags=flags,
                      definition=index, definitionOffset=definition['offset'],
                      hidden=bool(flags & 64), x24=x, y24=y,
                      bytesHex=data[cursor:cursor + size].hex())
        if native_flags & 1:
            width = 3 if flags & 128 else 1
            record['extentX'] = int.from_bytes(data[cursor + 7:cursor + 7 + width], 'big')
            record['extentY'] = int.from_bytes(data[cursor + 7 + width:cursor + 7 + 2 * width], 'big')
        result.append(record)
        cursor += size
    assert cursor == len(data)
    return result


def indexed_images(data, offsets_data):
    assert len(offsets_data) % 2 == 0
    offsets = list(struct.unpack('>' + 'H' * (len(offsets_data) // 2), offsets_data))
    assert offsets == sorted(offsets)
    cursor = 0
    result = []
    for index, offset in enumerate(offsets):
        end = offsets[index + 1] if index + 1 < len(offsets) else len(data)
        assert offset == cursor and offset <= end <= len(data)
        record = dict(index=index, offset=offset, end=end)
        if end > offset:
            length = u16(data, offset)
            assert length + 2 == end - offset
            record['encodedLength'] = length
            if length:
                record.update(image(data[offset + 2:end]))
                record['encodedSha256'] = digest(data[offset + 2:end])
        result.append(record)
        cursor = end
    assert cursor == len(data)
    return result


def inspect(builds, variant):
    package = package_in(builds / variant['outputPath'])
    assert digest(package.read_bytes()) == variant['sha256']
    resources, sources, classes = {}, {}, {}
    with zipfile.ZipFile(package) as archive:
        for member in archive.infolist():
            data = archive.read(member)  # Python verifies every original ZIP CRC.
            if member.filename.endswith('.class'):
                classes[member.filename] = data
            if not member.filename.startswith('res') or not member.filename.endswith('.raw'):
                continue
            for entry in read_bundle(data):
                rid, start, length = entry['id'], entry['offset'], entry['length']
                assert rid not in resources
                resources[rid] = data[start:start + length]
                sources[rid] = dict(member=member.filename, offset=start, length=length,
                                    type=entry['type'], sha256=digest(resources[rid]))
    candidates = []
    for rid, data in resources.items():
        if len(data) not in (216, 288):
            continue
        values = int_table(data)
        if all(value == -1 or value in resources for value in values) and len(resources.get(rid + 1, b'')) == len(values) // 6 and len(resources.get(rid + 2, b'')) == 28:
            candidates.append(rid)
    assert len(candidates) == 1, (variant['sha256'], candidates)
    base = candidates[0]
    matrix = int_table(resources[base])
    selectors = list(resources[base + 1])
    scales = list(struct.unpack('>14h', resources[base + 2]))
    colors = resources[base + 3]
    assert len(colors) % 6 == 0 and max(selectors) < len(colors) // 6
    groups = definitions(resources[base + 4])
    levels = []
    for index, theme in enumerate(selectors):
        layers = []
        for layer, rid in enumerate(matrix[index * 6:index * 6 + 6]):
            records = [] if rid == -1 else placements(resources[rid], groups[layer])
            layers.append(dict(index=layer, resourceId=rid, placements=records))
        levels.append(dict(index=index, backdrop=theme, layers=layers))
    calls = []
    methods = {}
    for name, data in classes.items():
        for method, descriptor, code in class_file(data):
            methods[name, method, descriptor] = code
            for i, item in enumerate(code):
                if i == 0 or item['op'] not in (182, 184) or not item['ref']:
                    continue
                literal = code[i - 1]['literal']
                if literal in range(base, base + 6) and item['ref'][2] in ('(I)[B', '(I)[S', '(I)[I'):
                    calls.append(dict(sourceClass=name, sourceSha256=digest(data), method=method,
                                      descriptor=descriptor, offset=item['offset'], resourceId=literal,
                                      target=list(item['ref'])))
    # Every package has explicit bytecode call sites for these five bindings;
    # low-memory builds omit the empty backdrop-image resource entirely.
    # Full methods must still be audited before these become production gates.
    expected_calls = set(range(base, base + (6 if resources[base + 5] else 5)))
    assert expected_calls <= {call['resourceId'] for call in calls}, (variant['sha256'], calls)
    matrix_call = next(call for call in calls if call['resourceId'] == base)
    code = methods[matrix_call['sourceClass'], matrix_call['method'], matrix_call['descriptor']]
    integer_calls = [dict(resourceId=code[i - 1]['literal'], offset=item['offset'], target=item['ref'])
                     for i, item in enumerate(code) if i and item['op'] in (182, 184)
                     and item['ref'] == tuple(matrix_call['target']) and code[i - 1]['literal'] is not None]
    assert len(integer_calls) == 4 and integer_calls[1]['resourceId'] == base, (variant['sha256'], integer_calls)
    atlas_rid, offsets_rid = [call['resourceId'] for call in integer_calls[2:]]
    atlas_ids, offset_ids = int_table(resources[atlas_rid]), int_table(resources[offsets_rid])
    assert len(atlas_ids) == len(offset_ids) == 12
    banks = []
    for slot, (atlas_id, offset_id) in enumerate(zip(atlas_ids, offset_ids)):
        assert (atlas_id == -1) == (offset_id == -1)
        if atlas_id == -1:
            banks.append(dict(slot=slot, atlasResource=-1, offsetsResource=-1, images=[]))
            continue
        images = indexed_images(resources[atlas_id], resources[offset_id])
        assert len(images) == len(groups[slot % 6]['records'])
        banks.append(dict(slot=slot, atlasResource=atlas_id, offsetsResource=offset_id, images=images))
    overrides = collectible_overrides(methods, code, classes, resources)
    background = bank(resources[base + 5]) if resources[base + 5] else []
    assert not background or len(background) == len(colors) // 6
    used = sorted(set(range(base, base + 6)) | {rid for rid in matrix + atlas_ids + offset_ids if rid != -1}
                  | {atlas_rid, offsets_rid} | {item['resourceId'] for item in overrides['images']})
    return dict(package=variant['sha256'], outputPath=variant['outputPath'], matrixResource=base,
                levels=levels, definitions=groups, scales=scales,
                backdropColors=[list(colors[i:i + 6]) for i in range(0, len(colors), 6)],
                backdropImages=background, sourceCalls=calls, imageBankCalls=integer_calls[2:], imageBanks=banks,
                collectibleOverrides=overrides,
                sources={str(rid): sources[rid] for rid in used})


def collectible_overrides(methods, loader, classes, resources):
    expected = [0, 16, 1, 18, 2, 20, 3, 22, 4, 24, 7, 47, 6, 49, 5, 51, 8, 53]
    candidates = []
    for (source_class, name, descriptor), code in methods.items():
        if name != '<init>':
            continue
        for index in range(1, len(code) - 74):
            if code[index]['op'] != 188 or code[index]['operandHex'] != '0a' or code[index - 1]['literal'] != 18:
                continue
            values = []
            for slot in range(18):
                item = code[index + 1 + slot * 4:index + 5 + slot * 4]
                if [x['op'] for x in (item[0], item[3])] != [89, 79] or item[1]['literal'] != slot or item[2]['literal'] is None:
                    break
                values.append(item[2]['literal'])
            field = code[index + 73]
            if values == expected and field['op'] == 181 and any(item['ref'] == field['ref'] for item in loader):
                candidates.append(dict(sourceClass=source_class, sourceSha256=digest(classes[source_class]),
                                       method=name, descriptor=descriptor, offset=code[index]['offset'],
                                       field=field['ref'], values=values))
    assert len(candidates) == 1, candidates
    fields = {item['ref'] for item in loader if item['op'] == 178 and item['ref'][2] == '[Ljavax/microedition/lcdui/Image;'}
    assert len(fields) == 1, fields
    field = fields.pop()
    bindings = collections.defaultdict(list)
    for (source_class, method, descriptor), code in methods.items():
        for index, item in enumerate(code[:-4]):
            if item['op'] != 178 or item['ref'] != field:
                continue
            slot, resource, call, store = code[index + 1:index + 5]
            if slot['literal'] is None or resource['literal'] is None or call['op'] != 184 or call['ref'][2] != '(I)Ljavax/microedition/lcdui/Image;' or store['op'] != 83:
                continue
            bindings[slot['literal']].append(dict(sourceClass=source_class, sourceSha256=digest(classes[source_class]),
                                                 method=method, descriptor=descriptor, offset=item['offset'],
                                                 resourceId=resource['literal'], target=call['ref']))
    images = []
    for slot, global_slot in zip(expected[::2], expected[1::2]):
        calls = bindings[global_slot]
        assert len({item['resourceId'] for item in calls}) == 1, (slot, global_slot, calls)
        rid = calls[0]['resourceId']
        data = resources[rid]
        assert data.startswith(b'\x89PNG\r\n\x1a\n')
        with Image.open(io.BytesIO(data)) as encoded:
            pixels = encoded.convert('RGBA')
            images.append(dict(slot=slot, globalSlot=global_slot, resourceId=rid, calls=calls,
                               width=pixels.width, height=pixels.height, rgbaSha256=digest(pixels.tobytes())))
    return dict(table=candidates[0], globalImageField=field, images=images)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--output', type=pathlib.Path, default=pathlib.Path('output/mobile-pg-scene-census.json'))
    args = parser.parse_args()
    builds = pathlib.Path('Sample/Builds')
    catalog = json.loads((builds / 'mobile-catalog.json').read_text(encoding='utf-8-sig'))
    variants = []
    for variant in catalog['variants']:
        if variant['status'] == 'imported' and variant['title']['id'] == 'thpg-j2me':
            variants.append(inspect(builds, variant))
    summary = dict(packages=len(variants), levelCountProfiles=dict(collections.Counter(len(v['levels']) for v in variants)),
                   levels=sum(len(v['levels']) for v in variants),
                   placements=sum(len(layer['placements']) for v in variants for level in v['levels'] for layer in level['layers']),
                   definitions=sum(len(group['records']) for v in variants for group in v['definitions']),
                   sceneImages=sum('rgbaSha256' in item for v in variants for b in v['imageBanks'] for item in b['images']),
                   collectibleImages=sum(len(v['collectibleOverrides']['images']) for v in variants),
                   sourceCalls=sum(len(v['sourceCalls']) for v in variants))
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(dict(summary=summary, variants=variants), indent=2), encoding='utf-8')
    print(json.dumps(summary, indent=2))


if __name__ == '__main__':
    main()

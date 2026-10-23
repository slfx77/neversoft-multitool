"""Compact independent complete-data digests for the production PG scene reader.

Canonical records are ASCII fields joined by |, LF terminated; numbers are
decimal, booleans are 0/1, null extents are -, and original bytes are lowercase
hex. Record order is original area/layer/placement and physical definition/image
order. This reference consumes the independent census plus original resources.
"""
import hashlib
import json
import pathlib
import zipfile

from pg_scene_render_reference import coordinate
from resource_census import read_bundle
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402


def digest(raw): return hashlib.sha256(raw).hexdigest()


def main():
    census = json.loads(pathlib.Path('output/mobile-pg-scene-census.json').read_text())
    result = []
    for row in census['variants']:
        resources = {}
        path = package_in(pathlib.Path('Sample/Builds') / row['outputPath'])
        assert digest(path.read_bytes()) == row['package']
        with zipfile.ZipFile(path) as jar:
            assert jar.testzip() is None
            for name in jar.namelist():
                if not (name.startswith('res') and name.endswith('.raw')): continue
                raw = jar.read(name)
                for entry in read_bundle(raw):
                    assert entry['id'] not in resources
                    resources[entry['id']] = raw[entry['offset']:entry['offset'] + entry['length']]
        lines = []
        def add(*fields): lines.append('|'.join('-' if field is None else str(field) for field in fields) + '\n')
        visibility_id = row['imageBankCalls'][1]['resourceId'] + 1
        visibility = resources[visibility_id]
        assert len(visibility) == 7 and all(v in (0, 1) for v in visibility)
        add('bindings', row['matrixResource'], row['imageBankCalls'][0]['resourceId'], row['imageBankCalls'][1]['resourceId'], visibility_id)
        add('scales', *row['scales']); add('visibility', *visibility)
        for group in row['definitions']:
            add('group', group['layer'], group['offset'], group['end'], len(group['records']))
            for record in group['records']:
                placeholder = record.get('placeholder', False)
                flags = record.get('flags', record.get('rawFlagsAtOffset'))
                points = record.get('points', [])
                add('definition', record['index'], record['offset'], flags, int(placeholder),
                    '00' if placeholder else record['bytesHex'], bytes(record.get('color', [])).hex(),
                    *record.get('slope', [0, 0]), len(points))
                for point in points: add('point', *point)
        for area in row['levels']:
            add('area', area['index'], area['backdrop'])
            for layer in area['layers']:
                add('layer', layer['index'], layer['resourceId'], len(layer['placements']))
                for p in layer['placements']:
                    add('placement', p['index'], p['offset'], p['end'], p['flags'], p['definition'], p['definitionOffset'],
                        p['x24'], p['y24'], coordinate(p['x24']), coordinate(p['y24']), p.get('extentX'), p.get('extentY'), p['bytesHex'])
        def image_record(index, rid, offset, size, encoded_size, width, height, encoded_hash, pixels_hash):
            add('image', index, rid, offset, size, encoded_size, width, height, encoded_hash, pixels_hash)
        for index, colors in enumerate(row['backdropColors']):
            add('backdrop', index, bytes(colors[:3]).hex(), bytes(colors[3:]).hex(), int(bool(row['backdropImages'])))
            if row['backdropImages']:
                record = row['backdropImages'][index]
                start = record['offset']; encoded = record['encodedLength']
                raw = resources[row['matrixResource'] + 5][start + 2:start + 2 + encoded]
                image_record(index, row['matrixResource'] + 5, start, encoded + 2, encoded,
                             record['width'], record['height'], digest(raw), record['rgbaSha256'])
        for bank in row['imageBanks']:
            add('bank', bank['slot'], bank['atlasResource'], bank['offsetsResource'], len(bank['images']))
            for record in bank['images']:
                image_record(record['index'], bank['atlasResource'], record['offset'], record['end'] - record['offset'],
                             record.get('encodedLength', 0), record.get('width', 0), record.get('height', 0),
                             record.get('encodedSha256', ''), record.get('rgbaSha256', ''))
        for record in row['collectibleOverrides']['images']:
            add('collectible', record['slot'], record['globalSlot'])
            raw = resources[record['resourceId']]
            image_record(record['slot'], record['resourceId'], 0, len(raw), len(raw), record['width'], record['height'], digest(raw), record['rgbaSha256'])
        selected_resources = sorted(set(map(int, row['sources'])) | {visibility_id})
        for rid in selected_resources: add('resource', rid, len(resources[rid]), digest(resources[rid]))
        result.append(dict(package=row['package'], outputPath=row['outputPath'],
            matrixResource=row['matrixResource'], imageBanksResource=row['imageBankCalls'][0]['resourceId'],
            imageOffsetsResource=row['imageBankCalls'][1]['resourceId'], visibilityResource=visibility_id,
            collectibles=[{key: value for key, value in image.items() if key in ('slot', 'globalSlot', 'resourceId')}
                          for image in row['collectibleOverrides']['images']],
            completeDataSha256=digest(''.join(lines).encode('ascii')), records=len(lines),
            areas=len(row['levels']), placements=sum(len(layer['placements']) for area in row['levels'] for layer in area['layers']),
            sources=len(selected_resources)))
    destination = pathlib.Path('output/mobile-pg-scene-stage/MobilePgScenes.json')
    destination.parent.mkdir(parents=True, exist_ok=True)
    destination.write_text(json.dumps(dict(packages=len(result), variants=result), indent=2))
    print(json.dumps(dict(packages=len(result), records=sum(r['records'] for r in result),
                         placements=sum(r['placements'] for r in result))))


if __name__ == '__main__': main()

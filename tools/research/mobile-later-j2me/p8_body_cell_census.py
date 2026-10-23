"""Read-only census of the P8 body-part atlas loader; never executes Java.

Uses the already independently identified scene resource bases. The native
loader reads body lookup/metrics/atlas at base-6/base-5/base-1. This script
checks every record and hashes the exact cropped cells without gameplay pose
selection or introducing timing. Run from the repository root.
"""
import collections
import hashlib
import json
import pathlib
import struct
import zipfile
from packed_image_census import image
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402


def word(data, offset):
    return struct.unpack_from('>H', data, offset)[0]


def read(package, base, include_pixels=False):
    resources = {}
    with zipfile.ZipFile(package) as jar:
        for name in jar.namelist():
            if not name.startswith('res') or not name.endswith('.raw'):
                continue
            raw = jar.read(name)
            assert int.from_bytes(raw[:4], 'big') == len(raw) - 4
            start = 5 + raw[4] * 10
            for index in range(raw[4]):
                rid, kind, offset, length = struct.unpack_from('>BBII', raw, 5 + index * 10)
                assert rid not in resources and start + offset + length <= len(raw)
                resources[rid] = raw[start + offset:start + offset + length]
    lookup, metrics, data = (resources[base + delta] for delta in (-6, -5, -1))
    assert len(lookup) >= 60
    components, lookup_cursor = [], 60
    for index in range(26):
        offset = lookup_cursor
        part, flags = lookup[lookup_cursor:lookup_cursor + 2]
        assert part < 15 and flags < 4
        lookup_cursor += 2
        def pair():
            nonlocal lookup_cursor
            first, second = lookup[lookup_cursor:lookup_cursor + 2]
            assert first < 25 and second < 25
            lookup_cursor += 2
            return dict(first=first, second=second)
        components.append(dict(index=index, offset=offset, part=part, flags=flags,
                               direction=pair(), bend=pair() if flags & 1 else None,
                               extent=pair() if flags & 2 else None))
    assert lookup_cursor == len(lookup)
    cursor, records, groups, counts = 0, [], [], collections.Counter()
    for plane in range(2):
        for part in range(15):
            group = word(lookup, part * 4 + plane * 2)
            count = metrics[group]
            assert count < 128 and group + 1 + count * 6 <= len(metrics)
            groups.append(dict(plane=plane, part=part, lookupOffset=part * 4 + plane * 2,
                               metricsOffset=group, variantCount=count))
            for variant in range(count):
                metric_offset = group + 1 + variant * 6
                rotations, cells, length, bend, extent = struct.unpack_from('>BBHbB', metrics, metric_offset)
                assert rotations < 128 and cells < 128
                record_offset = cursor
                bounds = [list(data[p:p + 4]) for p in range(cursor, cursor + 4 * cells, 4)]
                cursor += cells * 4
                encoded_length = word(data, cursor)
                cursor += 2
                assert cursor + encoded_length <= len(data)
                item = dict(plane=plane, part=part, variant=variant,
                            metricOffset=metric_offset, rotations=rotations,
                            cells=cells, length=length, bend=bend, extent=extent,
                            resourceId=base - 1, recordOffset=record_offset,
                            imageOffset=cursor, encodedLength=encoded_length,
                            rectangles=bounds, cropped=[])
                if encoded_length:
                    decoded = image(data[cursor:cursor + encoded_length], include_pixels=True)
                    width, height = decoded['width'], decoded['height']
                    assert cells > 0 and width >= cells
                    cell_width = width // cells
                    item.update(width=width, height=height, cellWidth=cell_width,
                                rgbaSha256=decoded['rgbaSha256'])
                    for index, (left, top, right, bottom) in enumerate(bounds):
                        assert 0 <= left <= right < cell_width and 0 <= top <= bottom < height
                        rgba = b''.join(decoded['rgba'][((y * width + index * cell_width + left) * 4):
                                                      ((y * width + index * cell_width + right + 1) * 4)]
                                        for y in range(top, bottom + 1))
                        cropped = dict(id=index, width=right + 1 - left,
                                       height=bottom + 1 - top, rgbaSha256=hashlib.sha256(rgba).hexdigest())
                        if include_pixels: cropped['rgba'] = rgba
                        item['cropped'].append(cropped)
                        counts['croppedPixels'] += len(rgba) // 4
                    counts['atlases'] += 1
                    counts['cells'] += cells
                    counts['atlasPixels'] += width * height
                    item['transparent'] = decoded['transparent']
                    item['paletteZeroColor'] = int.from_bytes(data[cursor + 5:cursor + 8], 'big')
                    if include_pixels: item['rgba'] = decoded['rgba']
                else:
                    counts['emptyRecords'] += 1
                cursor += encoded_length
                counts['records'] += 1
                records.append(item)
    assert cursor == len(data), (cursor, len(data))
    typed = metadata(base, groups, components, records)
    canonical = json.dumps(typed, sort_keys=True, separators=(',', ':')).encode()
    return dict(counts=dict(counts), typedSha256=hashlib.sha256(canonical).hexdigest(), data=typed,
                resources=[dict(id=base + delta, bytes=len(resources[base + delta]),
                                sha256=hashlib.sha256(resources[base + delta]).hexdigest())
                           for delta in (-6, -5, -1)], records=records)


def metadata(base, groups, components, records):
    atlases = []
    for source in records:
        prefix = f"plane_{source['plane']}/part_{source['part']:02d}/variant_{source['variant']:02d}"
        rectangles = [dict(offset=source['recordOffset'] + index * 4, left=left, top=top, right=right, bottom=bottom)
                      for index, (left, top, right, bottom) in enumerate(source['rectangles'])]
        cells = []
        for image in source['cropped']:
            index = image['id']
            left, top, right, bottom = source['rectangles'][index]
            width, height = source['cellWidth'], source['height']
            offsets = [(left, top), (height - bottom - 1, left),
                       (width - right - 1, height - bottom - 1), (top, width - right - 1)]
            orientations = [dict(index=index + turn * source['cells'], clockwiseDegrees=turn * 90,
                                 width=image['height'] if turn % 2 else image['width'],
                                 height=image['width'] if turn % 2 else image['height'],
                                 offsetX=x - width // 2, offsetY=y - height // 2,
                                 logicalWidth=height if turn % 2 else width, logicalHeight=width if turn % 2 else height)
                            for turn, (x, y) in enumerate(offsets)]
            cells.append(dict(index=index, width=image['width'], height=image['height'],
                              fileName=f'{prefix}/cell_{index:02d}.png', rgbaSha256=image['rgbaSha256'],
                              orientations=orientations))
        atlas = {key: source[key] for key in ('plane', 'part', 'variant', 'metricOffset', 'length', 'bend', 'extent',
                                             'resourceId', 'recordOffset', 'imageOffset', 'encodedLength')}
        atlas.update(rotationCount=source['rotations'], cellCount=source['cells'], width=source.get('width', 0),
                     height=source.get('height', 0), cellWidth=source.get('cellWidth', 0),
                     paletteZeroColor=source.get('paletteZeroColor', 0), paletteZeroTransparent=source.get('transparent', False),
                     fileName=f'{prefix}/atlas.png' if source['encodedLength'] else None,
                     rgbaSha256=source.get('rgbaSha256'), rectangles=rectangles, cells=cells)
        atlases.append(atlas)
    return dict(resourceBase=base, groups=groups, components=components, atlases=atlases)


def main():
    census = json.loads(pathlib.Path('output/mobile-p8-scene-census.json').read_text())
    root = pathlib.Path('Sample/Builds')
    catalog = json.loads((root / 'mobile-catalog.json').read_text(encoding='utf-8-sig'))
    paths = {row['sha256']: package_in(root / row['outputPath'])
             for row in catalog['variants'] if row['status'] == 'imported' and row['title']['id'] == 'thp8-j2me'}
    rows, totals = [], collections.Counter()
    for source in census['variants']:
        row = read(paths[source['package']], source['resourceBase'])
        row.update(package=source['package'], classSha256=source['classSha256'],
                   base=source['resourceBase'], path=str(paths[source['package']]))
        totals.update(row['counts'])
        rows.append(row)
    aggregate = '\n'.join(sorted(row['package'] + '\t' + row['typedSha256'] for row in rows))
    print(json.dumps(dict(packages=len(rows), totals=dict(totals),
                         typedAggregate=hashlib.sha256(aggregate.encode()).hexdigest(), variants=rows), indent=2))


if __name__ == '__main__':
    main()

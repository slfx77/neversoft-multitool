"""Read-only census of InfoSpace packed indexed images; never executes Java code."""
import collections
import hashlib
import json
import pathlib
import struct
import zipfile
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402


def image(data, include_pixels=False):
    if len(data) < 8:
        raise ValueError('image header')
    width, height, minus_one = struct.unpack_from('>HHB', data)
    colors = minus_one + 1
    count = width * height
    if not (0 < width <= 2048 and 0 < height <= 2048 and count <= 1048576):
        raise ValueError('image dimensions')
    position = 5 + 3 * colors
    if position > len(data):
        raise ValueError('palette bounds')
    palette = data[5:position]
    indices = bytearray()

    def take():
        nonlocal position
        if position >= len(data):
            raise ValueError('pixel bounds')
        value = data[position]
        position += 1
        return value

    def run(index, length):
        if index >= colors or len(indices) + length > count:
            raise ValueError('palette index or run overflow')
        indices.extend(bytes([index]) * length)

    if colors == 2:
        mode = 'two-color-nibble-runs'
        while len(indices) < count:
            value = take()
            run(1, value >> 4)
            run(0, value & 15)
    else:
        bits = 1 if colors <= 2 else 2 if colors <= 4 else 4 if colors <= 16 else 8
        flag = take()
        if flag == 0:
            mode = f'indexed-rle-{bits}'
            while len(indices) < count:
                value = take()
                if bits == 8:
                    run(value, take() + 1)
                else:
                    run(value >> (8 - bits), (value & ((1 << (8 - bits)) - 1)) + 1)
        else:
            mode = f'packed-lsb-{bits}'
            length = (count * bits + 7) // 8
            if position + length > len(data):
                raise ValueError('packed pixel bounds')
            for i in range(count):
                index = (data[position + (i * bits // 8)] >> (i * bits % 8)) & ((1 << bits) - 1)
                run(index, 1)
            position += length
    if position != len(data):
        raise ValueError(f'image trailing bytes {len(data)-position}')
    rgba = bytearray()
    transparent = palette[:3] == b'\xff\0\xff'
    for index in indices:
        rgba.extend(palette[index * 3:index * 3 + 3])
        rgba.append(0 if transparent and index == 0 else 255)
    result = dict(width=width, height=height, colors=colors, mode=mode,
                  transparent=transparent, rgbaSha256=hashlib.sha256(rgba).hexdigest())
    if include_pixels:
        result['rgba'] = bytes(rgba)
    return result


def bank(data):
    position = 0
    images = []
    if not data:
        raise ValueError('empty bank')
    while position < len(data):
        if position + 2 > len(data):
            raise ValueError('record length')
        length = struct.unpack_from('>H', data, position)[0]
        if length == 0 or position + 2 + length > len(data):
            raise ValueError('record bounds')
        record = image(data[position + 2:position + 2 + length])
        record.update(offset=position, encodedLength=length)
        images.append(record)
        position += 2 + length
    return images


def main():
    root = pathlib.Path('Sample/Builds')
    catalog = json.loads((root / 'mobile-catalog.json').read_text(encoding='utf-8-sig'))
    result = []
    totals = collections.Counter()
    pixel_hashes = {}
    for variant in catalog['variants']:
        if variant['status'] != 'imported' or variant['title']['id'] not in ('thp8-j2me', 'thpg-j2me'):
            continue
        package = package_in(root / variant['outputPath'])
        resources = []
        with zipfile.ZipFile(package) as jar:
            for name in jar.namelist():
                if not name.endswith('.raw') or name == 'table.raw':
                    continue
                data = jar.read(name)
                if len(data) < 5 or struct.unpack_from('>I', data)[0] != len(data) - 4:
                    continue
                base = 5 + 10 * data[4]
                for i in range(data[4]):
                    rid, kind, offset, length = struct.unpack_from('>BBII', data, 5 + 10 * i)
                    if kind != 0 or length < 10:
                        continue
                    payload = data[base + offset:base + offset + length]
                    try:
                        images = bank(payload)
                    except (ValueError, IndexError, struct.error):
                        continue
                    resources.append(dict(bundle=name, resourceId=rid, byteLength=length,
                                          sha256=hashlib.sha256(payload).hexdigest(), images=images))
                    totals['banks'] += 1
                    totals['images'] += len(images)
                    totals.update(record['mode'] for record in images)
                    for record in images:
                        key = f"{package.parent.name}/{name}/{rid:03d}/{record['offset']:06d}"
                        pixel_hashes[key] = record['rgbaSha256']
        totals['packages'] += 1
        totals['packagesWithBanks' if resources else 'packagesWithoutBanks'] += 1
        result.append(dict(title=variant['title']['id'], package=str(package), banks=resources))
    hash_manifest = '\n'.join(key + '\t' + pixel_hashes[key] for key in sorted(pixel_hashes))
    print(json.dumps(dict(totals=dict(totals),
                          rgbaManifestSha256=hashlib.sha256(hash_manifest.encode('utf-8')).hexdigest(),
                          variants=result), indent=2))


if __name__ == '__main__':
    main()

"""Read-only feasibility census of native P8 packed joint poses and clips.

Uses resource bases already verified independently for every imported P8 JAR.
No Java execution and no host-side gameplay or animation approximation.
"""
import collections
import hashlib
import json
import pathlib
import struct
import zipfile
from p8_canvas_audit import class_file


def resources(package):
    result = {}
    with zipfile.ZipFile(package) as jar:
        for name in jar.namelist():
            if not name.startswith('res') or not name.endswith('.raw'): continue
            raw = jar.read(name)
            start = 5 + 10 * raw[4]
            for index in range(raw[4]):
                rid, _, offset, length = struct.unpack_from('>BBII', raw, 5 + 10 * index)
                assert rid not in result and start + offset + length <= len(raw)
                result[rid] = raw[start + offset:start + offset + length]
    return result


def inspect(package, base):
    blobs = resources(package)
    hierarchy, lengths, poses, offsets, clips = (blobs[base + delta] for delta in (-8, -7, -4, -3, -2))
    with zipfile.ZipFile(package) as jar: methods = class_file(jar.read('a.class'))
    strides = []
    for _, descriptor, code in methods:
        if descriptor != '(IIZ)V': continue
        values = [code[i]['literal'] for i in range(1, len(code) - 1)
                  if code[i - 1]['op'] == 96 and code[i + 1]['op'] == 104 and code[i]['literal'] is not None]
        if len(values) == 2 and values[0] == values[1] and 20 <= values[0] <= 64: strides.append(values[0])
    assert len(strides) == 1, (package, strides)
    stride = strides[0]
    assert len(hierarchy) == 50 and len(poses) % stride == 0 and len(offsets) % 2 == 0
    joint_table, cursor, angles, radial = [], 0, 0, 0
    for index in range(25):
        parent, mirror = struct.unpack_from('>bb', hierarchy, index * 2)
        assert -1 <= parent < index and -1 <= mirror < index
        length = int.from_bytes(lengths[cursor:cursor + (2 if parent == -1 else 1)], 'big')
        cursor += 2 if parent == -1 else 1
        bits = length.bit_length() - 1 if mirror == -1 else 0
        assert mirror != -1 or bits > 0
        joint_table.append(dict(index=index, parent=parent, mirror=mirror, length=length, bits=bits))
        if mirror == -1: angles += 5; radial += bits
    assert cursor == len(lengths) and angles <= 120 and radial <= 104
    possible = [bits for bits in range(1, 9) if ((angles // 5 * bits + 7) // 8) + ((radial + 7) // 8) == stride]
    assert len(possible) == 1, (package, stride, angles, radial)
    angle_bits = possible[0]
    pose_count = len(poses) // stride
    references = list(struct.unpack('>' + 'H' * (len(offsets) // 2), offsets))
    decoded_clips = []
    for offset in sorted(set(references)):
        flags, count, duration_units = clips[offset:offset + 3]
        mode = flags & 15
        assert mode in (0, 1, 2) and count > 0
        x_width, y_width = (flags >> 4) & 3, (flags >> 6) & 3
        assert x_width <= 2 and y_width <= 2 and duration_units > 0
        header = 3 + x_width + y_width
        x = int.from_bytes(clips[offset + 3:offset + 3 + x_width], 'big', signed=True) if x_width else 0
        y = int.from_bytes(clips[offset + 3 + x_width:offset + header], 'big', signed=True) if y_width else 0
        end = offset + header + count * 16 - (12 if mode != 0 else 0)
        assert end <= len(clips)
        records = []
        for index in range(count):
            start = offset + header + index * 16
            pose, phase = struct.unpack_from('>HH', clips, start)
            assert pose < pose_count
            records.append(dict(offset=start, pose=pose, phase=phase,
                                easingHex=clips[start + 4:min(start + 16, end)].hex()))
        decoded_clips.append(dict(offset=offset, flags=flags, mode=mode, count=count,
                                  durationUnits50Ms=duration_units, defaultDurationMilliseconds=duration_units * 50,
                                  displacementXUnits10=x, displacementYUnits10=y,
                                  displacementXBytes=x_width, displacementYBytes=y_width,
                                  headerHex=clips[offset + 3:offset + header].hex(),
                                  headerBytes=header, end=end, keys=records,
                                  nonmonotonic=any(a['phase'] >= b['phase'] for a, b in zip(records, records[1:]))))
    assert decoded_clips[0]['offset'] == 0
    assert all(a['end'] == b['offset'] for a, b in zip(decoded_clips, decoded_clips[1:])), str(package)
    assert decoded_clips[-1]['end'] == len(clips)
    return dict(poseCount=pose_count, frameBytes=stride, angleBitWidth=angle_bits,
                clipIds=len(references), uniqueClips=len(decoded_clips),
                keys=sum(row['count'] for row in decoded_clips), angleBits=angles // 5 * angle_bits, lengthBits=radial,
                jointTable=joint_table, references=references, clips=decoded_clips,
                resourceHashes={str(base + delta): hashlib.sha256(blobs[base + delta]).hexdigest()
                                for delta in (-8, -7, -4, -3, -2)})


def main():
    body = json.loads(pathlib.Path('output/mobile-p8-body-cell-census.json').read_text())
    rows, totals = [], collections.Counter()
    for source in body['variants']:
        row = inspect(source['path'], source['base'])
        row.update(package=source['package'], resourceBase=source['base'], classSha256=source['classSha256'])
        rows.append(row)
        totals.update({key: row[key] for key in ('poseCount', 'clipIds', 'uniqueClips', 'keys')})
    print(json.dumps(dict(packages=len(rows), totals=dict(totals), variants=rows), indent=2))


if __name__ == '__main__': main()

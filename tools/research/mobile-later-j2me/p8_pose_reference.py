"""Independent complete typed-data reference for p8-poses; original bytes only.

Uses the prior, independently checked scene-path reader for time/coordinate
values and the source census for clip closure. Packed fields use whole-frame
integer shifts, separate from the production bit-loop implementation.
"""
import argparse
import collections
import hashlib
import json
import pathlib
import struct
import zipfile
from p8_scene_reference import reference as scene_reference

DELTAS = (-8, -7, -4, -3, -2, 0, 1, 2, 3, 4)


def digest(raw): return hashlib.sha256(raw).hexdigest()
def canonical(data): return json.dumps(data, sort_keys=True, separators=(',', ':')).encode()


def reference(package, info):
    base, width, stride = info['resourceBase'], info['angleBitWidth'], info['frameBytes']
    blobs, sources = {}, {}
    with zipfile.ZipFile(package) as jar:
        assert digest(jar.read('a.class')) == info['classSha256']
        for name in jar.namelist():
            if not name.startswith('res') or not name.endswith('.raw'): continue
            raw = jar.read(name)
            assert int.from_bytes(raw[:4], 'big') == len(raw) - 4
            payload = 5 + raw[4] * 10
            for index in range(raw[4]):
                rid, _, offset, length = struct.unpack_from('>BBII', raw, 5 + index * 10)
                assert rid not in blobs and payload + offset + length <= len(raw)
                blobs[rid] = raw[payload + offset:payload + offset + length]
                sources[rid] = (name, payload + offset)
    resources = []
    for delta in DELTAS:
        rid = base + delta
        kind = {-8: 'hierarchy', -7: 'lengths', -4: 'poses', -3: 'clip_offsets', -2: 'clips'}.get(delta, f'level_{delta:02}')
        resources.append(dict(id=rid, kind=kind, archive=sources[rid][0], archiveOffset=sources[rid][1],
                              encodedLength=len(blobs[rid]), sha256=digest(blobs[rid]),
                              fileName=f'resources/resource_{rid:03}_{kind}.bin'))
    definitions, angle_offset, radial_offset, length_offset = [], 0, 0, 0
    angle_bytes = (23 * width + 7) // 8
    for joint in info['jointTable']:
        explicit = joint['mirror'] == -1
        definitions.append(dict(index=joint['index'], hierarchyOffset=joint['index'] * 2,
                                parent=joint['parent'], mirror=joint['mirror'], lengthOffset=length_offset,
                                maximumLength=joint['length'], angleBitOffset=angle_offset if explicit else None,
                                angleBitWidth=width if explicit else 0,
                                radialBitOffset=angle_bytes * 8 + radial_offset if explicit else None,
                                radialBitWidth=joint['bits']))
        angle_offset += width if explicit else 0; radial_offset += joint['bits']
        length_offset += 2 if joint['parent'] == -1 else 1
    poses = []
    for index in range(info['poseCount']):
        raw = blobs[base - 4][index * stride:(index + 1) * stride]
        packed = int.from_bytes(raw, 'big')
        def bits(offset, count): return (packed >> (stride * 8 - offset - count)) & ((1 << count) - 1)
        joints = []
        for joint in definitions:
            if joint['mirror'] != -1:
                joints.append(dict(joint=joint['index'], angleCode=None, angleDegrees=None, radialCode=None, radialNormalized256=None))
                continue
            angle = bits(joint['angleBitOffset'], width); radial = bits(joint['radialBitOffset'], joint['radialBitWidth'])
            joints.append(dict(joint=joint['index'], angleCode=angle, angleDegrees=(angle * (1 << (8 - width)) * 360) // 256,
                               radialCode=radial, radialNormalized256=radial * 256 // ((1 << joint['radialBitWidth']) - 1)))
        angle_padding = angle_bytes * 8 - angle_offset
        radial_padding = stride * 8 - angle_bytes * 8 - radial_offset
        poses.append(dict(index=index, offset=index * stride, encodedLength=stride, sha256=digest(raw),
                          anglePaddingBits=angle_padding, anglePaddingCode=bits(angle_offset, angle_padding),
                          radialPaddingBits=radial_padding, radialPaddingCode=bits(angle_bytes * 8 + radial_offset, radial_padding), joints=joints))
    references = [dict(id=index + 3, tableOffset=index * 2, clipOffset=offset) for index, offset in enumerate(info['references'])]
    clips = []
    for clip in info['clips']:
        keys = []
        for index, key in enumerate(clip['keys']):
            selectors = []
            if key['easingHex']:
                for joint, value in zip((item for item in definitions if item['mirror'] == -1), key['easingHex']):
                    nibble = int(value, 16)
                    selectors.append(dict(joint=joint['index'], raw=nibble, interpolationMode=nibble & 7, longAngleWrap=bool(nibble & 8)))
            keys.append(dict(index=index, offset=key['offset'], pose=key['pose'], phase=key['phase'], selectorsHex=key['easingHex'], selectors=selectors))
        clips.append(dict(offset=clip['offset'], encodedLength=clip['end'] - clip['offset'],
                          sha256=digest(blobs[base - 2][clip['offset']:clip['end']]), flags=clip['flags'], mode=clip['mode'],
                          keyCount=clip['count'], durationUnits50Ms=clip['durationUnits50Ms'],
                          defaultDurationMilliseconds=clip['defaultDurationMilliseconds'], displacementXBytes=clip['displacementXBytes'],
                          displacementYBytes=clip['displacementYBytes'], displacementXUnits10=clip['displacementXUnits10'],
                          displacementYUnits10=clip['displacementYUnits10'], headerBytes=clip['headerBytes'], headerHex=clip['headerHex'],
                          nonmonotonicPhases=clip['nonmonotonic'], unverifiedPhaseMode=clip['mode'] == 1, keys=keys))
    levels = []
    for level in scene_reference(package)['levels']:
        raw = blobs[base + level['index']]; strips = []
        for strip in level['strips']:
            segments = []
            for segment in strip['segments']:
                offset, flags = segment['offset'], segment['flags']
                cursor = offset + 2
                def number(count, present):
                    nonlocal cursor
                    if not present: return None
                    value = int.from_bytes(raw[cursor:cursor + count], 'big'); cursor += count; return value
                duration = number(1, flags & 32); start = number(2, not flags & 1)
                x = number(2, not flags & 2); y = number(2, not flags & 2)
                def delta(present):
                    first = number(1, present)
                    if first is None: return None
                    first = first if first < 128 else first - 256
                    if first % 2 == 0: return first // 2
                    value = (first & 254) * 128 + number(1, True)
                    return value - 32768 if value & 16384 else value
                extra_x, extra_y = delta(flags & 8), delta(flags & 16)
                segments.append(dict(offset=offset, byteLength=segment['byteLength'], kind=segment['shape'],
                                     clipOffset=info['references'][segment['shape'] - 3] if segment['shape'] >= 3 else None,
                                     flags=flags, repetitions=segment['repetitions'], mirrorX=bool(flags & 4),
                                     durationOverrideUnits50Ms=duration, startOverrideUnits50Ms=start,
                                     positionOverrideXUnits10=x, positionOverrideYUnits10=y,
                                     extraDisplacementXUnits10=extra_x, extraDisplacementYUnits10=extra_y,
                                     durationMilliseconds=segment['endDistance'] - segment['startDistance'],
                                     startMilliseconds=segment['startDistance'], endMilliseconds=segment['endDistance'],
                                     startX=segment['startX'], startY=segment['startY'], endX=segment['endX'], endY=segment['endY'],
                                     extraAngle=segment['extraAngle'], extraOffset=segment['extraOffset'],
                                     rawHex=raw[offset:offset + segment['byteLength']].hex()))
            intervals = [dict(offset=item['offset'], flags=item['flags'], startMilliseconds=item['startDistance'],
                              durationMilliseconds=item['length'], rawHex=raw[item['offset']:item['offset'] + 5].hex()) for item in strip['intervals']]
            events = [dict(offset=item['offset'], kind=item['kind'], startMilliseconds=item['startDistance'],
                           durationMilliseconds=item['length'], payloadHex=item['payloadHex'],
                           rawHex=raw[item['offset']:item['offset'] + 4 + len(item['payloadHex']) // 2].hex()) for item in strip['events']]
            strips.append(dict(index=strip['index'], sectionOffsets=strip['sectionOffsets'], segments=segments, intervals=intervals, events=events))
        levels.append(dict(index=level['index'], resourceId=level['resourceId'], durationMilliseconds=level['travelLength'],
                           environment=level['environment'], strips=strips))
    return dict(resourceBase=base, angleBitWidth=width, frameBytes=stride, resources=resources, jointDefinitions=definitions,
                poses=poses, clipReferences=references, clips=clips, levels=levels)


def main():
    parser = argparse.ArgumentParser(); parser.add_argument('--all', action='store_true'); args = parser.parse_args()
    body = json.loads(pathlib.Path('output/mobile-p8-body-cell-census.json').read_text())['variants']
    poses = {row['package']: row for row in json.loads(pathlib.Path('output/mobile-p8-pose-census.json').read_text())['variants']}
    output = pathlib.Path('output/mobile-p8-pose-reference'); output.mkdir(exist_ok=True)
    rows, counts = [], collections.Counter()
    for row in body if args.all else body[:1]:
        assert digest(pathlib.Path(row['path']).read_bytes()) == row['package']
        data = reference(row['path'], poses[row['package']]); encoded = canonical(data)
        (output / (row['package'] + '.json')).write_bytes(encoded)
        item = dict(package=row['package'], typedSha256=digest(encoded), jsonBytes=len(encoded))
        rows.append(item)
        counts.update(poses=len(data['poses']), clips=len(data['clips']), keys=sum(len(c['keys']) for c in data['clips']),
                      levels=len(data['levels']), segments=sum(len(s['segments']) for l in data['levels'] for s in l['strips']),
                      events=sum(len(s['events']) for l in data['levels'] for s in l['strips']))
        print(row['package'][:12], item['typedSha256'], flush=True)
    aggregate = digest('\n'.join(r['package'] + '\t' + r['typedSha256'] for r in sorted(rows, key=lambda r: r['package'])).encode())
    pathlib.Path('output/mobile-p8-pose-reference.json').write_text(json.dumps(dict(packages=len(rows), counts=dict(counts), aggregate=aggregate, variants=rows), indent=2))
    print(dict(counts), aggregate, flush=True)


if __name__ == '__main__': main()

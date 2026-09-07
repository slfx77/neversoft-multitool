#!/usr/bin/env python3
"""Independently verify actual Zodiac update-state and static-pose CLI exports.

Reads original PRC/THSL bytes; runs only the multitool with --run, never game
code. Covers all nonempty clips, every clock mode, reversed/turning selections,
fractional steps, literal signed counter transitions, alternate rider parts,
and a deliberately unavailable late frame. Every saved corner, UV, generated
facet normal, selected face, raw header, and full mutable clock state is checked.
"""
import argparse
import base64
import io
import json
from pathlib import Path
import re
import struct
import subprocess

import numpy as np
from PIL import Image

from inspect_zodiac_lvc import zodiac_contents, lvc_members, decode_lvc, decode_gba_lz
from inspect_zodiac_model_poses import model_payloads, native_matrix, Q, BANK_SHA, ARM_SHA
from inspect_zodiac_native import arm_resource
from validate_zodiac_outfit_export import check_part
from validate_zodiac_pose_export import glb, sha, hawk_rgba
from zodiac_animation_timeline_reference import select, update, frame


def jobs_for(models):
    jobs = []

    def add(name, model=0, clip=146, updates=(0, 1, 2, 73, 74, 75), **options):
        jobs.append(dict(name=name, model=model, clip=clip, updates=list(updates),
                         mode=1, step=128, start=0, end=-1, turn=-1,
                         target=None, origin=None, counters=None, outfit=None,
                         board=None) | options)

    animated = []
    for model, data in enumerate(models):
        words = struct.unpack_from('<19I', data)
        nonempty = [(clip, struct.unpack_from('<hh', data, words[7] + clip * 4)[1])
                    for clip in range(words[3])]
        nonempty = [(clip, count) for clip, count in nonempty if count]
        if not nonempty:
            continue
        animated.append((model, nonempty[0][1]))
        for clip, count in nonempty:
            last = (count - 1) * 2
            points = sorted({0, 1, 2, last // 2, max(0, last - 1), last, last + 1})
            add(f'model_{model:02}_clip_{clip:03}', model, clip, [0] + points)
    for model, count in animated:
        for mode in range(4):
            for reverse in (False, True):
                start, end = (count - 1, 0) if reverse else (0, count - 1)
                limit = min(4096, count * 8 + 8)
                add(f'model_{model:02}_mode_{mode}_reverse_{int(reverse)}', model, 0,
                    sorted({0, 1, 2, 3, limit // 4, limit // 2, limit - 1, limit}),
                    mode=mode, start=start, end=end, step=157)
        for turn in (0, 1, count - 1):
            add(f'model_{model:02}_turn_{turn:03}', model, 0,
                sorted({0, 1, 2, 3, count, count * 2, count * 4}),
                end=count // 2, turn=turn, step=513)
    for step in (64, 157, 256, 513):
        last = (37 * 256 + step - 1) // step
        add(f'rider_fractional_{step}', updates=sorted({0, 1, 2, last // 2, last - 1, last, last + 1}), step=step)
    for outfit in (28, 29):
        add(f'rider_alternate_{outfit}', outfit=outfit, board=189)
    counters = [100, 100, 101, 102, 119, 120, 121, 139, 140, 141, 142, 160]
    add('rider_counter_increasing', updates=range(len(counters)), target=10, origin=100, counters=counters)
    add('rider_counter_decreasing', updates=range(len(counters)), start=10, target=0, origin=100,
        counters=counters, outfit=29, board=189)
    add('rider_counter_wrapping', updates=(0, 1, 2, 3, 4, 5), target=10, origin=2147483646,
        counters=[2147483646, 2147483647, -2147483648, -2147483647, -1, 0], step=157)
    add('rider_counter_sparse_repeated', updates=(0, 0, 1, 1, 100, 65536), target=10, origin=100,
        counters=[100, 100, 102, 102, 120, 160])
    add('unavailable_late_frame', clip=0, updates=(0, 1), mode=2, start=1, end=0, step=65536)
    assert len({job['name'] for job in jobs}) == len(jobs)
    return jobs


def expected_timeline(data, job):
    words = struct.unpack_from('<19I', data)
    first, count = struct.unpack_from('<hh', data, words[7] + job['clip'] * 4)
    state = select(count, job['mode'], job['start'], job['end'], job['turn'], job['step'])
    if job['target'] is not None:
        state.update(mode=4, counterStart=state['start'], counterEnd=job['target'],
                     counterOrigin=job['origin'], counterDivisor=256 // job['step'])
    samples, current = [], 0
    frame_count = (words[6] - words[9]) // words[1]
    for index, at in enumerate(job['updates']):
        counter = None if job['counters'] is None else job['counters'][index]
        if state['mode'] == 4:
            if at > current:
                state = update(state, counter)
            current = at
        else:
            while current < at:
                state = update(state)
                current += 1
        resolved = frame(data, words, job['clip'], state)
        physical = resolved['frame']
        if physical is not None and not 0 <= physical < frame_count:
            physical = None
        full_state = dict(state)
        for key in ('counterStart', 'counterEnd', 'counterOrigin', 'counterDivisor'):
            full_state.setdefault(key, None)
        samples.append(dict(update=at, globalCounter=counter, state=full_state,
                            tick=resolved['tick'], absoluteTick=resolved['absoluteTick'],
                            physicalFrame=physical, withinSelectedClip=0 <= resolved['tick'] < count,
                            status='selected' if physical is not None else 'unavailable-native-frame'))
    return samples


def pose(data, physical, table, alternate_part):
    """Original Q30 row operations, anchor subtraction, then explicit GLB axes."""
    words = struct.unpack_from('<19I', data)
    at = words[9] + physical * words[1]
    anchor = np.array(struct.unpack_from('<3b', data, at), dtype=np.int64)
    parts = []
    for part, count in enumerate(data[16:20]):
        if not count:
            continue
        static = words[10 + part]
        start = words[18] if part == alternate_part else static if static else at + words[14 + part]
        vertices = np.frombuffer(data, dtype=np.int8, count=count * 3, offset=start).astype(np.int64).reshape(-1, 3)
        if static:
            tx, ty, tz, _, angles = struct.unpack_from('<3bBI', data, at + words[14 + part])
            points = vertices @ native_matrix(angles, table).T + (np.array([tx, ty, tz]) - anchor) * Q
        else:
            points = (vertices - anchor) * Q
        parts.append(points)
    points = np.concatenate(parts).astype(np.float64) / Q
    return (points[:, [0, 2, 1]] * [2, 2, -2]).astype(np.float32)


def faces(data, outfit):
    metadata, groups = [], {}
    at, vertex_base = 0x4c, 0
    for part, count in enumerate(data[20:24]):
        alternate = outfit is not None and outfit['alternate_part'] == part
        start = 0xb80 if alternate else at
        for index in range(count):
            offset = start + index * 12
            raw = data[offset:offset + 12]
            if outfit is not None and not outfit['face_mask'] & (1 << raw[11]):
                continue
            source = dict(part=part, v0=raw[0], v1=raw[1], v2=raw[2],
                          t0=dict(u=raw[4], v=raw[5]), t1=dict(u=raw[6], v=raw[7]),
                          t2=dict(u=raw[8], v=raw[9]), material=raw[10], flag=raw[11])
            assert raw[3] == 0
            metadata.append(dict(part=part, partFaceIndex=index, sourceOffset=offset,
                                 alternate=alternate, face=source))
            groups.setdefault(raw[10], []).append((len(metadata) - 1,
                np.frombuffer(raw[:3], dtype=np.uint8).astype(int) + vertex_base,
                np.frombuffer(raw[4:10], dtype=np.uint8).reshape(3, 2).astype(np.float32) / 256))
        at += count * 12
        vertex_base += data[16 + part]
    return metadata, groups


def degenerates(points):
    edges = [points[:, 1] - points[:, 0], points[:, 2] - points[:, 0], points[:, 2] - points[:, 1]]
    lengths = np.stack([np.sum(edge * edge, axis=1, dtype=np.float32) for edge in edges])
    cross = np.cross(edges[0], edges[1])
    areas = np.sum(cross * cross, axis=1, dtype=np.float32)
    longest = np.max(lengths, axis=0)
    threshold = np.float32(1e-8) * np.minimum(np.float32(1), longest * longest)
    return (np.min(lengths, axis=0) <= np.float32(1e-8)) | (areas <= threshold), cross


def validate_glb(path, data, points, groups, texture, expected):
    raw = path.read_bytes()
    assert sha(raw) == expected['glbSha256']
    size = struct.unpack_from('<I', raw, 12)[0]
    if 20 + size == len(raw):
        document, binary, accessor = json.loads(raw[20:]), b'', None
    else:
        document, binary, accessor = glb(path)
    assert not document.get('animations') and not document.get('skins')
    for node in document.get('nodes', []):
        assert 'matrix' not in node and 'translation' not in node and 'rotation' not in node and 'scale' not in node
    triangles, corners, omitted = 0, 0, []
    max_position, max_normal = 0., 0.
    primitives = {}
    for mesh in document.get('meshes', []):
        for primitive in mesh['primitives']:
            material = document['materials'][primitive['material']]['name']
            group = int(re.search(r'_m(\d+)', material)[1])
            assert group not in primitives and primitive.get('mode', 4) == 4
            primitives[group] = primitive
    for material, authored in groups.items():
        face_indices = np.array([item[0] for item in authored])
        ids = np.stack([item[1] for item in authored])
        uv = np.stack([item[2] for item in authored])
        dropped, normal = degenerates(points[ids])
        omitted.extend(face_indices[dropped].tolist())
        ids, uv, normal = ids[~dropped], uv[~dropped], normal[~dropped]
        if not len(ids):
            assert material not in primitives
            continue
        primitive = primitives.pop(material)
        indices = accessor(primitive['indices']).ravel().astype(int).reshape(-1, 3)
        actual = accessor(primitive['attributes']['POSITION'])[indices]
        actual_uv = accessor(primitive['attributes']['TEXCOORD_0'])[indices]
        actual_normal = accessor(primitive['attributes']['NORMAL'])[indices]
        assert actual.shape == points[ids].shape and np.array_equal(actual_uv, uv), (path, material, 'UV/order')
        difference = float(np.max(np.abs(actual - points[ids])))
        assert difference < 4e-5, (path, material, 'position', difference)
        normal /= np.sqrt(np.sum(normal * normal, axis=1))[:, None]
        normal_difference = float(np.max(np.abs(actual_normal - normal[:, None, :])))
        assert normal_difference < 2e-5, (path, material, 'facet normal', normal_difference)
        max_position = max(max_position, difference)
        max_normal = max(max_normal, normal_difference)
        triangles += len(indices)
        corners += len(indices) * 3
    assert not primitives
    assert sorted(omitted) == expected['omittedSelectedFaceIndices']
    assert expected['exportedTriangles'] == triangles
    assert expected['submittedFaces'] == triangles + len(omitted)
    images = 0
    for image in document.get('images', []):
        view = document['bufferViews'][image['bufferView']]
        at = view.get('byteOffset', 0)
        decoded = Image.open(io.BytesIO(binary[at:at + view['byteLength']])).convert('RGBA')
        assert texture is not None and decoded.size == (64, 64) and decoded.tobytes() == texture
        images += 1
    assert images == (1 if texture is not None and triangles else 0)
    return dict(physical_frame=expected['physicalFrame'], triangles=triangles, corners=corners,
                omitted_faces=len(omitted), maximum_position_error=max_position,
                maximum_facet_normal_error=max_normal, images=images, glb_sha256=sha(raw))


def validate_job(folder, job, source, models, members, arm, table, audit):
    data = models[job['model']][2]
    manifest = json.loads((folder / 'zodiac-animation-manifest.json').read_text())
    assert manifest['schemaVersion'] == 1 and manifest['modelIndex'] == job['model']
    for name in ('prc', 'archive'):
        assert manifest[name] == source[name]
    assert manifest['modelBank'] == members['modldata.lvc'][0]
    assert manifest['modelSha256'] == sha(data)
    bank = members['modldata.lvc'][1]
    index, offset, _ = models[job['model']]
    end = models[index + 1][1] if index < 5 else len(bank)
    encoded = decode_gba_lz(bank[offset:end])[1] if bank[offset] == 0x10 else end - offset
    assert (manifest['modelOffset'], manifest['modelStoredBytes'], manifest['modelEncodedBytes']) == (offset, end - offset, encoded)
    assert (folder / f'model_{index:02}.s3d').read_bytes() == data
    timeline = manifest['timeline']
    assert timeline['armSha256'] == ARM_SHA and timeline['modelSha256'] == sha(data)
    assert 'no inferred FPS' in timeline['timingPolicy']
    expected_selection = dict(clip=job['clip'], mode=job['mode'], startTick=job['start'],
                              endTick=job['end'], turnTick=job['turn'], step=job['step'],
                              counter=None if job['target'] is None else dict(targetTick=job['target'], origin=job['origin']))
    assert timeline['selection'] == expected_selection
    expected_samples = expected_timeline(data, job)
    assert timeline['samples'] == expected_samples, (job['name'], 'full native clock states')
    words = struct.unpack_from('<19I', data)
    clip_at = words[7] + job['clip'] * 4
    assert timeline['clipOffset'] == clip_at and base64.b64decode(timeline['clipBytes']) == data[clip_at:clip_at + 4]
    assert timeline['remapOffset'] == words[6] and base64.b64decode(timeline['remapBytes']) == data[words[6]:words[6] + words[2] * 2]
    outfit, texture = None, None
    if index == 0:
        outfit_index, board_index = job['outfit'] or 0, job['board'] or 0
        outfit, board = audit['groups'][8]['records'][outfit_index], audit['boards'][board_index]
        assert manifest['textureBank'] == members['textures.lvc'][0]
        actual_outfit = manifest['outfit']
        assert actual_outfit['index'] == outfit_index and actual_outfit['recordOffset'] == outfit['offset']
        assert actual_outfit['rawWords'] == outfit['raw_words'] == list(struct.unpack_from('<9I', arm, outfit['offset']))
        assert actual_outfit['faceMask'] == outfit['face_mask'] and actual_outfit['alternatePart'] == outfit['alternate_part']
        assert len(actual_outfit['parts']) == len(outfit['base_parts'])
        for actual, expected in zip(actual_outfit['parts'], outfit['base_parts']):
            check_part(actual, expected, arm)
        actual_board = manifest['board']
        assert (actual_board['index'], actual_board['ownerIndex'], actual_board['localIndex']) == (board_index, board_index // 10, board_index % 10)
        check_part(actual_board['part'], board, arm)
        selection = [(part['part'], part['name']) for part in outfit['base_parts']] + [(5, board['name'])]
        texture = hawk_rgba(members['textures.lvc'][1], selection)
        assert Image.open(folder / 'texture.png').convert('RGBA').tobytes() == texture
    else:
        assert manifest['outfit'] is None and manifest['board'] is None and manifest['textureBank'] is None
        assert not (folder / 'texture.png').exists()
    face_metadata, groups = faces(data, outfit)
    assert manifest['selectedFaces'] == face_metadata
    physical_frames = sorted({row['physicalFrame'] for row in expected_samples})
    assert [row['physicalFrame'] for row in manifest['frames']] == physical_frames
    frame_names, records = {}, []
    for row in manifest['frames']:
        physical = row['physicalFrame']
        assert row['outputName'] == f'model_{index:02}_frame_{physical:05}.glb'
        at = words[9] + physical * words[1]
        assert row['frameOffset'] == at and base64.b64decode(row['frameHeader']) == data[at:at + 4]
        points = pose(data, physical, table, None if outfit is None else outfit['alternate_part'])
        records.append(validate_glb(folder / row['outputName'], data, points, groups, texture, row))
        frame_names[physical] = row['outputName']
    for index, (actual, expected) in enumerate(zip(manifest['samples'], expected_samples)):
        assert actual == dict(sampleIndex=index, update=expected['update'], globalCounter=expected['globalCounter'],
                              physicalFrame=expected['physicalFrame'], outputName=frame_names[expected['physicalFrame']])
    assert len(manifest['samples']) == len(expected_samples)
    assert len(list(folder.glob('*.glb'))) == len(physical_frames)
    return dict(name=job['name'], model=job['model'], clip=job['clip'], samples=len(expected_samples),
                outside_selected_clip=sum(not row['withinSelectedClip'] for row in expected_samples),
                distinct_frames=len(records), frames=records)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--catalog', type=Path, default=Path('Sample/Builds/mobile-catalog.json'))
    parser.add_argument('--audit', type=Path, default=Path('output/mobile-zodiac-outfits.json'))
    parser.add_argument('--output', type=Path, default=Path('output/mobile-zodiac-animation-smoke'))
    parser.add_argument('--dll', type=Path)
    parser.add_argument('--run', action='store_true')
    parser.add_argument('--plan', action='store_true', help='Write independent jobs/states without needing any CLI output')
    args = parser.parse_args()
    contents = zodiac_contents(args.catalog)
    prc, archive = next(contents.rglob('*.prc')), next(contents.rglob('THSL.dat'))
    originals = sorted({path for carrier in (prc, archive) for path in carrier.parent.iterdir() if path.is_file()})
    original_hashes = {path: sha(path.read_bytes()) for path in originals}
    source = {role: dict(name=path.name, sha256=original_hashes[path], bytes=path.stat().st_size)
              for role, path in (('prc', prc), ('archive', archive))}
    arm, _, _ = arm_resource(prc.read_bytes())
    assert sha(arm) == ARM_SHA
    table = struct.unpack_from('<1025i', arm, 0x91194)
    members = {}
    for name, at, encoded in lvc_members(contents):
        if name not in ('modldata.lvc', 'textures.lvc'):
            continue
        decoded = decode_lvc(encoded)[0]
        members[name] = (dict(name=name, offset=at, storedBytes=len(encoded), decodedSha256=sha(decoded)), decoded)
    assert members['modldata.lvc'][0]['decodedSha256'] == BANK_SHA
    models = list(model_payloads(members['modldata.lvc'][1]))
    audit = json.loads(args.audit.read_text())
    assert audit['arm_sha256'] == ARM_SHA and audit['texture_bank_sha256'] == members['textures.lvc'][0]['decodedSha256']
    jobs = jobs_for([row[2] for row in models])
    states = {job['name']: expected_timeline(models[job['model']][2], job) for job in jobs}
    rejected = {name for name, rows in states.items() if any(row['physicalFrame'] is None for row in rows)}
    args.output.mkdir(parents=True, exist_ok=True)
    plan = dict(source=source, jobs=jobs, states=states, rejected=sorted(rejected))
    (args.output / 'independent-plan.json').write_text(json.dumps(plan, indent=2) + '\n')
    if args.plan:
        print(json.dumps(dict(jobs=len(jobs), successful=len(jobs) - len(rejected), rejected=sorted(rejected),
                              samples=sum(map(len, states.values())),
                              distinct_frames=sum(len({s['physicalFrame'] for s in rows}) for name, rows in states.items() if name not in rejected)), indent=2))
        return
    if args.run:
        assert args.dll and args.dll.is_file()
        for job in jobs:
            command = ['dotnet', str(args.dll), 'zodiac-animation', str(prc), str(archive),
                       '--index', str(job['model']), '--clip', str(job['clip']),
                       '--updates', ','.join(map(str, job['updates'])), '-o', str(args.output / job['name'])]
            for option in ('mode', 'step', 'start', 'end', 'turn', 'outfit', 'board'):
                if job[option] is not None:
                    command += ['--' + option, str(job[option])]
            if job['target'] is not None:
                command += ['--counter-target', str(job['target']), '--counter-origin', str(job['origin']),
                            '--counters', ','.join(map(str, job['counters']))]
            completed = subprocess.run(command, capture_output=True, text=True)
            (args.output / (job['name'] + '.log')).write_text(completed.stdout + completed.stderr)
            if job['name'] in rejected:
                assert completed.returncode != 0 and not (args.output / job['name']).exists(), (job['name'], completed.stdout, completed.stderr)
            else:
                assert completed.returncode == 0, (job['name'], completed.stdout, completed.stderr)
            print('rejected' if job['name'] in rejected else 'exported', job['name'], flush=True)
    records = []
    for job in jobs:
        if job['name'] in rejected:
            assert not (args.output / job['name']).exists()
            continue
        result = validate_job(args.output / job['name'], job, source, models, members, arm, table, audit)
        records.append(result)
        print('verified', job['name'], result['samples'], result['distinct_frames'], flush=True)
    assert all(sha(path.read_bytes()) == expected for path, expected in original_hashes.items())
    frames = [frame for row in records for frame in row['frames']]
    report = dict(invocations=len(jobs), successful_exports=len(records), rejected_plans=sorted(rejected),
                  nonempty_clips=205, full_clock_samples=sum(row['samples'] for row in records),
                  outside_selected_clip=sum(row['outside_selected_clip'] for row in records),
                  distinct_frame_glbs=len(frames), saved_triangle_corners=sum(row['corners'] for row in frames),
                  saved_triangles=sum(row['triangles'] for row in frames), omitted_faces=sum(row['omitted_faces'] for row in frames),
                  empty_glbs=sum(row['triangles'] == 0 for row in frames), embedded_images=sum(row['images'] for row in frames),
                  maximum_position_error=max(row['maximum_position_error'] for row in frames),
                  maximum_facet_normal_error=max(row['maximum_facet_normal_error'] for row in frames),
                  originals_unchanged=True, original_files=len(originals), arm_sha256=ARM_SHA, records=records)
    (args.output / 'validation.json').write_text(json.dumps(report, indent=2) + '\n')
    print(json.dumps({key: value for key, value in report.items() if key != 'records'}, indent=2))


if __name__ == '__main__':
    main()

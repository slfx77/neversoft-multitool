#!/usr/bin/env python3
"""Independent Zodiac actor projection/occlusion reference. Never executes game code.

Native integer corners, draw order and mask decisions are exact. Triangle pixels
use an explicitly named affine, pixel-centre, inclusive-edge preview policy and
the authored 64px texture page; native RGB565 enhancement is not emulated.
"""
import argparse
import hashlib
import json
from pathlib import Path
import struct

import capstone
import numpy as np
from PIL import Image
from inspect_zodiac_lvc import zodiac_contents, lvc_members, decode_lvc
from inspect_zodiac_native import arm_resource, occlusion, NAMES
from inspect_zodiac_model_poses import model_payloads, native_matrix, sincos, Q
from inspect_zodiac_projection import native_project
from validate_zodiac_pose_export import hawk_rgba


def sha(data): return hashlib.sha256(data).hexdigest()
def i32(value): return ((int(value) + 0x80000000) & 0xffffffff) - 0x80000000
def s8(value): return ((int(value) + 128) & 255) - 128
def trunc(value, divisor): return abs(int(value)) // divisor * (-1 if value < 0 else 1)


def pose_bytes(pose):
    out = bytearray()
    def ints(values):
        for value in values: out.extend(struct.pack('<i', i32(value)))
    ints([pose['frame'], pose['frameOffset']]); out.extend(bytes.fromhex(pose['rawFrameHeader']))
    for field in ('orientationQ30', 'rasterMatrix', 'rasterOrigin'): ints(pose[field])
    ints([len(pose['parts'])])
    for part in pose['parts']:
        rigid = part['rigid']
        ints([part['part'], part['sourceOffset'], part['alternate'], rigid['offset'] if rigid else -1])
        ints(rigid['translation'] if rigid else [0, 0, 0]); ints([rigid['opaque'] if rigid else 0, rigid['packedRotation'] if rigid else 0])
        ints(part['rasterMatrix']); ints(part['rasterOrigin']); ints([len(part['vertices'])])
        for vertex in part['vertices']: ints(vertex)
    ints([len(pose['faces'])])
    for face in pose['faces']:
        ints([face['part'], face['partFaceIndex'], face['sourceOffset']]); out.extend(bytes.fromhex(face['rawHex']))
        for corner in face['corners']: ints(corner)
        ints([face['area'], face['depth'], face['culled']])
    ints([len(pose['drawOrder'])]); ints(pose['drawOrder'])
    return bytes(out)


def starts(arm, level):
    header = struct.unpack_from('<I', arm, 0xA39D0 + level * 60 + 52)[0]
    at = struct.unpack_from('<I', arm, header + 44)[0]
    rows = []
    while struct.unpack_from('<I', arm, at)[0]:
        flags, heading = struct.unpack_from('<IB', arm, at)
        xyz = struct.unpack_from('<3h', arm, at + 8)
        rows.append(dict(index=len(rows), offset=at, flags=flags, heading=heading,
                         rawPosition=[value << 8 for value in xyz], rawHex=arm[at:at + 16].hex()))
        at += 16
        assert len(rows) < 65536
    return rows


def raster(data, table, heading, frame, outfit):
    words = struct.unpack_from('<19I', data)
    at = words[9] + frame * words[1]
    header = list(struct.unpack_from('<3bB', data, at))
    sine, cosine = sincos(heading * 16, table)
    orientation = np.array([[cosine, sine, 0], [-sine, cosine, 0], [0, 0, Q]], dtype=np.int64)
    camera = np.array([[-Q, Q, 0], [Q // 2, Q // 2, -Q], [-Q, -Q, 0]], dtype=np.int64)
    matrix = ((camera @ orientation) >> 30) >> 8
    project = lambda vertices, m: (vertices @ m.T).astype(np.int32).astype(np.int64) >> 24
    origin = np.array([s8(32 - value) for value in project(np.array(header[:3]), matrix)])
    parts, faces, face_at = [], [], words[8]
    for part, count in enumerate(data[16:20]):
        if not count:
            assert data[20 + part] == 0
            continue
        alternate = outfit['alternate_part'] == part
        static = words[10 + part]
        source = words[18] if alternate else static if static else at + words[14 + part]
        vertices = np.frombuffer(data[source:source + count * 3], dtype=np.int8).astype(np.int64).reshape(-1, 3)
        part_matrix, part_origin = matrix, origin
        rigid = None
        if static:
            rigid_at = at + words[14 + part]
            dx, dy, dz, opaque, packed = struct.unpack_from('<3bBI', data, rigid_at)
            part_matrix = (matrix @ native_matrix(packed, table)) >> 30
            part_origin = np.array([s8(value) for value in origin + project(np.array([dx, dy, dz]), matrix)])
            rigid = dict(offset=rigid_at, translation=[dx, dy, dz], opaque=opaque, packedRotation=packed)
        pixels = (project(vertices, part_matrix) + part_origin).astype(np.int8).astype(int)
        parts.append(dict(part=part, sourceOffset=source, alternate=alternate, rigid=rigid,
                          rasterMatrix=part_matrix.flatten().tolist(), rasterOrigin=part_origin.tolist(), vertices=pixels.tolist()))
        for index in range(data[20 + part]):
            offset = 0xB80 + index * 12 if alternate else face_at + index * 12
            raw = data[offset:offset + 12]
            if not outfit['face_mask'] & (1 << raw[11]): continue
            points = pixels[list(raw[:3])]
            a, b, c = points
            area = int(a[0] * (b[1] - c[1]) + b[0] * (c[1] - a[1]) + c[0] * (a[1] - b[1]))
            depth = min(255, max(0, trunc(sum(points[:, 2]), 3)))
            faces.append(dict(part=part, partFaceIndex=index, sourceOffset=offset, rawHex=raw.hex(),
                              corners=points.tolist(), area=area, depth=depth, culled=area > 0))
        face_at += data[20 + part] * 12
    draw = sorted((i for i, face in enumerate(faces) if not face['culled']),
                  key=lambda index: (-faces[index]['depth'], -index))
    return dict(frame=frame, frameOffset=at, rawFrameHeader=data[at:at + 4].hex(),
                header=header, orientationQ30=orientation.flatten().tolist(), rasterMatrix=matrix.flatten().tolist(),
                rasterOrigin=origin.tolist(), parts=parts, faces=faces, drawOrder=draw)


def preview(pose, texture):
    """Integer doubled pixel-centre edge tests; affine raw UV/4 nearest lookup."""
    image = np.zeros((64, 64, 4), dtype=np.uint8)
    texture = np.frombuffer(texture, dtype=np.uint8).reshape(64, 64, 4)
    for index in pose['drawOrder']:
        face = pose['faces'][index]
        corners = np.array(face['corners'])[:, :2] * 2
        uv = np.frombuffer(bytes.fromhex(face['rawHex'])[4:10], dtype=np.uint8).astype(np.int64).reshape(3, 2)
        edge = lambda a, b, p: int((b[0] - a[0]) * (p[1] - a[1]) - (b[1] - a[1]) * (p[0] - a[0]))
        denominator = edge(corners[0], corners[1], corners[2])
        if not denominator: continue
        for y in range(max(0, min(corners[:, 1]) // 2), min(63, max(corners[:, 1]) // 2) + 1):
            for x in range(max(0, min(corners[:, 0]) // 2), min(63, max(corners[:, 0]) // 2) + 1):
                p = [2 * x + 1, 2 * y + 1]
                weights = np.array([edge(corners[1], corners[2], p), edge(corners[2], corners[0], p), edge(corners[0], corners[1], p)])
                if denominator < 0: weights = -weights
                if min(weights) < 0: continue
                texel = (weights @ uv) // (abs(denominator) * 4)
                tx, ty = np.clip(texel, 0, 63)
                if texture[ty, tx, 3]: image[y, x] = texture[ty, tx]
    return image


def mask_for_actor(mask, top_left, u, depth, gates, read_lookahead=False):
    left, top = top_left
    aligned = [left & ~15, top & ~15]
    cell = [trunc(value + 8, 64) for value in aligned]
    result = dict(status='empty-cell', topLeft=list(top_left), alignedTopLeft=aligned, lookupSize=80,
                  phase=[left & 15, top & 15], cell=cell, u=u, depth=depth, visited=[], selectedObject=None)
    pixels = np.zeros((64, 64), dtype=np.uint8)
    if not mask:
        result['status'] = 'no-mask'; return result, pixels
    width, height = [value // 64 for value in mask['size']]
    if not 0 <= cell[0] < width or not 0 <= cell[1] < height:
        result['status'] = 'outside-map'; return result, pixels
    mp, objects, grids, metas, elements = [block['data'] for block in mask['blocks']]
    first = struct.unpack_from('<h', mp, (cell[1] * width + cell[0]) * 2)[0]
    if first < 0: return result, pixels
    profiles = {row['relative_offset']: row for row in mask['profiles']}
    index = first
    while True:
        rec = objects[index * 12:index * 12 + 12]
        gate = rec[6]; relative = struct.unpack_from('<H', rec, 10)[0] & ~1
        decision = dict(index=index, rawHex=rec.hex(), gateIndex=gate, enabled=bool(gates[gate]), profileRelativeOffset=relative,
                        predicate='disabled', lookahead=None)
        result['visited'].append(decision)
        if gates[gate]:
            profile = profiles[relative]
            cu, cv = profile['start_u'], profile['start_v']
            decision['predicate'] = 'false'
            if u >= cu:
                steps = profile['steps'].copy()
                if read_lookahead:
                    at = relative + 2 + profile['point_count'] * 4
                    pool = mask['depth_table']['data']
                    if at <= len(pool) - 4:
                        steps.append(struct.unpack_from('<2h', pool, at))
                for step_index, (du, dv) in enumerate(steps):
                    if step_index == len(profile['steps']):
                        decision['lookahead'] = dict(offset=mask['depth_table']['offset'] + at,
                                                     rawHex=pool[at:at + 4].hex(), deltaU=du, deltaV=dv)
                    if u < i32(cu + du):
                        decision['predicate'] = 'true' if i32(dv * i32(u - cu)) <= i32(du * i32(depth - cv)) else 'false'
                        break
                    cu, cv = i32(cu + du), i32(cv + dv)
                else:
                    if len(steps) == profile['point_count']:
                        decision['predicate'] = 'false'
                    else:
                        decision['predicate'] = 'unavailable-final-lookahead'
                        result['status'] = decision['predicate']; return result, pixels
            if decision['predicate'] == 'true':
                result['status'] = 'selected'; result['selectedObject'] = index
                base = struct.unpack_from('<H', rec, 8)[0] // 2
                for y in range(64):
                    ly = top + y - cell[1] * 64 - rec[1]
                    if not 0 <= ly < rec[3] - rec[1]: continue
                    for x in range(64):
                        lx = left + x - cell[0] * 64 - rec[0]
                        if not 0 <= lx < rec[2] - rec[0]: continue
                        meta = struct.unpack_from('<H', grids, (base + (ly // 32) * rec[4] + lx // 32) * 2)[0]
                        element = struct.unpack_from('<H', metas, meta * 8 + ((ly // 16) % 2 * 2 + (lx // 16) % 2) * 2)[0]
                        if element and struct.unpack_from('<H', elements, element * 32 + (ly % 16) * 2)[0] & (1 << (lx % 16)):
                            pixels[y, x] = 255
                return result, pixels
        if rec[5]:
            result['status'] = 'no-passing-object'; return result, pixels
        index += 1


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, default=Path('output/mobile-zodiac-actor-reference'))
    parser.add_argument('--render', action='store_true')
    parser.add_argument('--native-lookahead', action='store_true', help='Read the exact extra pair only within the preserved original depth pool')
    parser.add_argument('--golden-output', type=Path)
    args = parser.parse_args(); args.output.mkdir(parents=True, exist_ok=True)
    contents = zodiac_contents(Path('Sample/Builds/mobile-catalog.json'))
    arm, _, _ = arm_resource(next(contents.rglob('*.prc')).read_bytes())
    table = struct.unpack_from('<1025i', arm, 0x91194)
    resources = {name: decode_lvc(raw)[0] for name, _, raw in lvc_members(contents)}
    data = next(data for index, _, data in model_payloads(resources['modldata.lvc']) if index == 0)
    outfits = json.loads(Path('output/mobile-zodiac-outfits.json').read_text())
    outfit = outfits['groups'][8]['records'][0]
    texture = hawk_rgba(resources['textures.lvc'])
    gates = [int(index == 0 or index >= 3 and index % 2 == 1) for index in range(32)]
    assert all(struct.unpack_from('<I', arm, at)[0] == 0x1CEF40 for at in (0x5A3A0, 0x84090, 0x840FC))
    code = []
    for name, lo, hi, thumb in [('mask_initial_gates', 0x83FF0, 0x84088, True), ('mask_paired_gate_setter', 0x840B4, 0x840FC, True),
        ('mask_rectangle_and_sampling', 0x60DC0, 0x61048, False), ('mask_record_selection', 0x5A1B0, 0x5A3C8, False),
        ('mask_single_object_blit', 0x59E80, 0x5A1A4, False), ('native_painter_order', 0x7F478, 0x7F628, False)]:
        decoder = capstone.Cs(capstone.CS_ARCH_ARM, capstone.CS_MODE_THUMB if thumb else capstone.CS_MODE_ARM)
        decoder.skipdata = True
        (args.output / (name + '.txt')).write_text('\n'.join(f'{i.address:08x} {i.mnemonic} {i.op_str}' for i in decoder.disasm(arm[lo:hi], lo)) + '\n')
        code.append(dict(name=name, offset=lo, end=hi, sha256=sha(arm[lo:hi])))
    rows, statuses = [], {}
    for level, name in enumerate(NAMES):
        if level == 7: continue
        mask = occlusion(arm, 0xA39D0 + level * 60)
        origin = struct.unpack_from('<2i', arm, 0xF8C2C + level * 0x1624 + 0x161C)
        for start in starts(arm, level):
            pose = raster(data, table, start['heading'], 0, outfit)
            visual = start['rawPosition'].copy(); visual[2] += 0x600
            projection = native_project(visual, origin)
            top_left = [projection['image_x'] - pose['rasterOrigin'][0], projection['image_y'] - pose['rasterOrigin'][1]]
            decision, coverage = mask_for_actor(mask, top_left, projection['image_x'], projection['occlusion_depth'], gates, args.native_lookahead)
            actor = preview(pose, texture); occluded = actor.copy(); occluded[coverage != 0] = 0
            row = dict(level=level, name=name, start=start, pose=pose, visualPosition=visual, projection=projection,
                       occlusion=decision, actorRgbaSha256=sha(actor.tobytes()), maskSha256=sha(coverage.tobytes()),
                       visibleActorRgbaSha256=sha(occluded.tobytes()), coveredActorPixels=int(np.count_nonzero((coverage != 0) & (actor[:, :, 3] != 0))))
            row['poseSha256'] = sha(pose_bytes(pose))
            row['options'] = dict(level=level, startIndex=start['index'], frame=0, outfit=0, board=0, actorState=0)
            rows.append(row); statuses[decision['status']] = statuses.get(decision['status'], 0) + 1
            if args.render and start['index'] in {next((r['index'] for r in starts(arm, level) if r['flags'] & m), None) for m in (1, 2)}:
                folder = args.output / f'{name}_start_{start["index"]:02}'; folder.mkdir(exist_ok=True)
                Image.fromarray(actor).save(folder / 'actor.png'); Image.fromarray(occluded).save(folder / 'actor-visible.png')
                Image.fromarray(coverage).save(folder / 'mask.png')
            print(name, start['index'], decision['status'], decision['selectedObject'], row['coveredActorPixels'], flush=True)
    extras = []
    for frame, outfit_index, state, heading in [(327, 28, 3, 37), (2027, 29, 4, 213), (5843, 28, 5, 89)]:
        chosen = outfits['groups'][8]['records'][outfit_index]
        texture = hawk_rgba(resources['textures.lvc'], [(p['part'], p['name']) for p in chosen['base_parts']] + [(5, outfits['boards'][189]['name'])])
        pose = raster(data, table, heading, frame, chosen)
        position = [181371, 91327, 785]
        orientation = np.array(pose['orientationQ30']).reshape(3, 3)
        column = orientation[:, 0 if state == 4 else 2]
        if state == 4 and column[2] < 0: column = -column
        visual = [i32(value + (i32((int(component) >> 15) * 0x600) >> 15)) for value, component in zip(position, column)]
        origin = struct.unpack_from('<2i', arm, 0xF8C2C + 0x161C)
        projection = native_project(visual, origin)
        top_left = [projection['image_x'] - pose['rasterOrigin'][0], projection['image_y'] - pose['rasterOrigin'][1]]
        selected_gates = gates.copy(); selected_gates[4] = 1; selected_gates[5] = 0
        decision, coverage = mask_for_actor(occlusion(arm, 0xA39D0), top_left, projection['image_x'], projection['occlusion_depth'] - (3 if state == 3 else 9 if state == 5 else 0), selected_gates, args.native_lookahead)
        actor = preview(pose, texture); visible = actor.copy(); visible[coverage != 0] = 0
        extras.append(dict(name=f'explicit_{frame}_{outfit_index}', level=0,
            options=dict(level=0, rawPosition=position, heading=heading, frame=frame, outfit=outfit_index, board=189, actorState=state, gateOverrides={'4': 1, '5': 0}),
            pose=pose, poseSha256=sha(pose_bytes(pose)), visualPosition=visual, projection=projection, occlusion=decision,
            actorRgbaSha256=sha(actor.tobytes()), maskSha256=sha(coverage.tobytes()), visibleActorRgbaSha256=sha(visible.tobytes()),
            textureRgbaSha256=sha(texture), coveredActorPixels=int(np.count_nonzero((coverage != 0) & (actor[:, :, 3] != 0)))))
    result = dict(armSha256=sha(arm), modelSha256=sha(data), textureBankSha256=sha(resources['textures.lvc']),
                  initializerGates=gates, code=code, recordCount=len(rows), statusCounts=statuses, rows=rows, extras=extras,
                  nativeBoundedLookahead=args.native_lookahead,
                  rasterPolicy='64px-authored-texture-affine-pixel-centre-inclusive-edge-v1',
                  scope='Every authored gameplay start, explicit source frame0, heading-only adjusted orientation, ordinary visual offset/state0; no cadence inferred')
    (args.output / 'reference.json').write_text(json.dumps(result, indent=2) + '\n')
    if args.golden_output:
        compact = {key: value for key, value in result.items() if key not in ('rows', 'extras')}
        for key in ('rows', 'extras'):
            compact[key] = [{name: value for name, value in row.items() if name != 'pose'} for row in result[key]]
        args.golden_output.parent.mkdir(parents=True, exist_ok=True)
        args.golden_output.write_text(json.dumps(compact, indent=2) + '\n')
    print(json.dumps(dict(records=len(rows), statusCounts=statuses), indent=2))


if __name__ == '__main__': main()

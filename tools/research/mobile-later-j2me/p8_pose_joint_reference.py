"""Read-only native integer joint-evaluation reference for future pose rendering.

Consumes independently decoded pose JSON. Evaluates only source-proven mode
0/2 clips, records undefined selected intervals, and never executes a game.
No body-part selection or framebuffer rendering is claimed here.
"""
import collections
import hashlib
import json
import pathlib


def i32(value): return (value + (1 << 31)) % (1 << 32) - (1 << 31)
def mul(a, b): return i32(a * b)
def div(a, b):
    assert b != 0
    return i32((abs(a) // abs(b)) * (-1 if (a < 0) != (b < 0) else 1))


def sin(angle):
    while angle > 180: angle -= 360
    while angle < -180: angle += 360
    if angle > 135: return sin(180 - angle)
    if angle > 45: return cos(angle - 90)
    if angle < -135: return -sin(angle + 180)
    if angle < -45: return -cos(angle + 90)
    x = mul(angle, 143) >> 3
    t = div(mul(mul(x, x) >> 11, x), 3) >> 10
    return i32(x - t + (div(mul(mul(t, x) >> 12, x), 5) >> 10))


def cos(angle):
    while angle > 180: angle -= 360
    while angle < -180: angle += 360
    if angle > 135: return -cos(180 - angle)
    if angle > 45: return sin(90 - angle)
    if angle < -135: return -cos(angle + 180)
    if angle < -45: return sin(90 + angle)
    x = mul(angle, 143) >> 3
    t = mul(x, x) >> 11
    return i32(1024 - t + (mul(div(mul(t, x), 3) >> 10, x) >> 12))


def sample(data, clip, requested_phase, mirror=False):
    mode = clip['mode']
    if mode not in (0, 2): raise ValueError('Unverified native phase mode')
    phase = requested_phase % 65536 if mode == 0 else max(0, min(65535, requested_phase))
    keys = clip['keys']; logical_count = len(keys) + (mode == 0)
    selected, search = 0, 1
    while search < logical_count - 1:
        if phase >= keys[search]['phase']: selected = search; search += 1
        else: search = logical_count * 2; break
    wrap = mode == 0 and search == logical_count - 1
    next_index = 0 if wrap else selected + 1
    first, second = keys[selected], keys[next_index]
    end_phase = 65535 if wrap else second['phase']
    if end_phase == first['phase']: raise ValueError('Undefined native interpolation denominator')
    fraction = div(i32(phase - first['phase']) << 8, end_phase - first['phase'])
    source = data['poses'][first['pose']]['joints']; target = data['poses'][second['pose']]['joints']
    selectors = {item['joint']: item['raw'] for item in first['selectors']}
    positions = []
    for joint in data['jointDefinitions']:
        parent = positions[joint['parent']] if joint['parent'] != -1 else [0, 0]
        if joint['mirror'] != -1:
            prior = positions[joint['mirror']]
            positions.append([i32(parent[axis] * 2 - prior[axis]) for axis in (0, 1)]); continue
        index = joint['index']; maximum = joint['maximumLength']; selector = selectors[index]
        a, b = source[index]['angleDegrees'], target[index]['angleDegrees']
        r, s = source[index]['radialNormalized256'], target[index]['radialNormalized256']
        interpolation, t = selector & 7, fraction
        if interpolation in (1, 6): t = mul(t, t) >> 8
        elif interpolation in (2, 7): t = 256 - (mul(256 - t, 256 - t) >> 8)
        elif interpolation == 3: t = 0
        elif interpolation == 4: t = 256
        if interpolation <= 4:
            delta = b - a
            if selector & 8:
                while -180 < delta < 0 or delta < -360: delta += 360
                while 0 < delta < 180 or delta > 360: delta -= 360
            else:
                while delta < -180: delta += 360
                while delta > 180: delta -= 360
            angle = i32(a + (mul(delta, t) >> 8))
            radius = mul(maximum, r + (mul(s - r, t) >> 8)) >> 8
            offset = [mul(trig(angle), radius) >> 2 for trig in (sin, cos)]
        else:
            first_xy = [mul(mul(trig(a), r), maximum) >> 10 for trig in (sin, cos)]
            second_xy = [mul(mul(trig(b), s), maximum) >> 10 for trig in (sin, cos)]
            # Native shifts the signed endpoint difference before multiplying by t.
            offset = [i32(first_xy[axis] + mul(i32(second_xy[axis] - first_xy[axis]) >> 8, t)) for axis in (0, 1)]
        positions.append([i32(parent[axis] + offset[axis]) for axis in (0, 1)])
    if mirror: positions = [[i32(-x), y] for x, y in positions]
    return dict(phase=phase, firstKeyIndex=selected, nextKeyIndex=next_index, fraction256=fraction, positionsQ8=positions)


def main():
    catalog = json.loads(pathlib.Path('output/mobile-p8-pose-reference.json').read_text())['variants']
    outputs = pathlib.Path('output/mobile-p8-joint-reference'); outputs.mkdir(exist_ok=True)
    streams, summary = {}, []
    for row in catalog:
        data = json.loads((pathlib.Path('output/mobile-p8-pose-reference') / (row['package'] + '.json')).read_text())
        source_hash = next(item['sha256'] for item in data['resources'] if item['kind'] == 'poses')
        if source_hash in streams: continue
        samples, undefined = [], []
        for reference in data['clipReferences']:
            clip = next(item for item in data['clips'] if item['offset'] == reference['clipOffset'])
            phases = {0, 65535} | {key['phase'] for key in clip['keys']}
            phases |= {(a['phase'] + b['phase']) // 2 for a, b in zip(clip['keys'], clip['keys'][1:]) if b['phase'] > a['phase']}
            for phase in sorted(phases):
                try: samples.append(dict(clipId=reference['id'], requestedPhase=phase, **sample(data, clip, phase)))
                except ValueError as error: undefined.append(dict(clipId=reference['id'], requestedPhase=phase, reason=str(error)))
        assert undefined == [dict(clipId=28, requestedPhase=65535, reason='Undefined native interpolation denominator')]
        encoded = json.dumps(samples, sort_keys=True, separators=(',', ':')).encode()
        item = dict(package=row['package'], sourcePoseSha256=source_hash, angleBitWidth=data['angleBitWidth'],
                    samples=len(samples), undefined=undefined, sampleSha256=hashlib.sha256(encoded).hexdigest(),
                    maximumAbsCoordinate=max(abs(value) for sample_row in samples for pair in sample_row['positionsQ8'] for value in pair))
        (outputs / (source_hash + '.json')).write_bytes(encoded)
        streams[source_hash] = item; summary.append(item)
    pathlib.Path('output/mobile-p8-joint-reference.json').write_text(json.dumps(summary, indent=2))
    print(json.dumps(summary, indent=2))


if __name__ == '__main__': main()

"""Static all-corpus P8 pose-loader and evaluator source census.

Retains full bytecode proof. Own-class names/constant-pool slots and equivalent
integer pushes are normalized; branch targets, arithmetic and field aliases are
preserved. This is research evidence, not an untrusted-input profile detector.
"""
import collections
import hashlib
import json
import pathlib
import struct
import zipfile
from p8_canvas_audit import class_file


def normalize(method, pool):
    names = {}
    code = method[2]
    indices = {item['offset']: index for index, item in enumerate(code)}
    result = []
    for item in code:
        op, operand, literal, ref = item['op'], item['operandHex'], item['literal'], item['ref']
        if literal is not None:
            op, operand = 'INTEGER', None
        if ref:
            operand = None
            if ref[0] == 'a':
                key = tuple(ref)
                if key not in names:
                    names[key] = sum(k[2] == key[2] for k in names)
                ref = ('a', str(names[key]), ref[2])
        if op in (187, 189, 192, 193, 197):
            raw = bytes.fromhex(operand)
            constant = pool[int.from_bytes(raw[:2], 'big')]
            assert constant[0] == 7
            operand = ['class', pool[constant[1]][1], raw[2:].hex()]
        if item['branchTarget'] is not None:
            operand = ['instruction', indices[item['branchTarget']]]
        if op in (170, 171):
            raw = bytes.fromhex(item['operandHex'])
            padding = (-(item['offset'] + 1)) % 4
            values = struct.unpack('>' + 'i' * ((len(raw) - padding) // 4), raw[padding:])
            target = lambda offset: indices[item['offset'] + offset]
            if op == 170:
                operand = ['switch', target(values[0]), values[1], values[2], *map(target, values[3:])]
            else:
                operand = ['switch', target(values[0]), values[1],
                           *[(values[i], target(values[i + 1])) for i in range(2, len(values), 2)]]
        result.append((op, literal, ref, operand))
    return result


def main():
    body = json.loads(pathlib.Path('output/mobile-p8-body-cell-census.json').read_text())['variants']
    poses = {row['package']: row for row in
             json.loads(pathlib.Path('output/mobile-p8-pose-census.json').read_text())['variants']}
    result, shapes, controller_shapes, proof = [], collections.Counter(), collections.Counter(), {}
    for row in body:
        with zipfile.ZipFile(row['path']) as jar:
            source = jar.read('a.class')
        assert hashlib.sha256(source).hexdigest() == row['classSha256']
        methods, pool = class_file(source, include_pool=True)
        routes = {}
        for delta in (-8, -7, -4, -3, -2):
            descriptor = '(I)[S' if delta == -3 else '(I)[B'
            found = [(m, i) for m in methods for i in range(len(m[2]) - 2)
                     if m[2][i]['literal'] == row['base'] + delta
                     and m[2][i + 1]['ref'] and m[2][i + 1]['ref'][2] == descriptor
                     and m[2][i + 2]['op'] == 181]
            assert len(found) == 1, (row['package'], delta, len(found))
            method, index = found[0]
            destination = method[2][index + 2]['ref']
            assert destination[0] == 'a' and destination[2] == descriptor[3:]
            routes[delta] = dict(resourceId=row['base'] + delta, loader=method[:2],
                                 bytecodeOffset=method[2][index]['offset'], destination=destination)
        assert len({tuple(route['loader']) for route in routes.values()}) == 1
        candidates = [m for m in methods if m[1] == '(IIZ)V'
                      and all(any(i['ref'] == route['destination'] for i in m[2])
                              for route in routes.values())]
        assert len(candidates) == 1, (row['package'], len(candidates))
        evaluator = candidates[0]
        controllers = [m for m in methods if m[1] == '(IIII)V'
                       and all(any(i['ref'] == routes[delta]['destination'] for i in m[2])
                               for delta in (-3, -2))]
        assert len(controllers) == 1, (row['package'], len(controllers))
        controller = controllers[0]
        controller_code = normalize(controller, pool)
        controller_hash = hashlib.sha256(json.dumps(controller_code, separators=(',', ':')).encode()).hexdigest()
        controller_shapes[controller_hash] += 1
        proof.setdefault('controller-' + controller_hash, controller_code)
        normalized = normalize(evaluator, pool)
        digest = hashlib.sha256(json.dumps(normalized, separators=(',', ':')).encode()).hexdigest()
        shapes[digest] += 1
        proof.setdefault(digest, normalized)
        pose = poses[row['package']]
        result.append(dict(package=row['package'], classSha256=row['classSha256'],
                           evaluator=evaluator[:2], routes=routes, timingMotionController=controller[:2],
                           timingMotionControllerSha256=controller_hash,
                           frameBytes=pose['frameBytes'], angleBitWidth=pose['angleBitWidth'],
                           evaluatorSha256=digest))
    assert len(result) == 88
    assert shapes == {
        '3c3c0521ae327787fd0b452a929fc4b781d5e330878710e5a52b578f5dd5c1e0': 3,
        '52770d84819c4473044f08bd78c7aa73927b264760dcc554337a182a41ac1c18': 2,
        '65689af2ba03de2a978e2c440b7d6cb3864ea6f3c4076893a7f5b6d6b1c254e6': 79,
        '918847cbdfea44c68faeb1e66794d5f6ede5ab8dd2a3d7fcd99ef9a8dd0cd0a3': 4,
    }, dict(shapes)
    assert controller_shapes == {
        'e7073dd5e47d00d5a681cb13525c0d0efacabbc4c9528d064b9b067c0db92ebc': 14,
        '611dd4bdcb23d434610ec55da4406e2db4678672126235c0e163aa1bf7c0634b': 74,
    }, dict(controller_shapes)
    print(json.dumps(dict(packages=len(result), normalizedShapes=dict(shapes),
                         timingMotionShapes=dict(controller_shapes), variants=result, proof=proof), indent=2))


if __name__ == '__main__':
    main()

"""Statically audit P8 body-cell routing/cropping across the imported corpus.

No Java execution. References preserve field alias relationships while only
obfuscated own-class member names and constant-pool indices are normalized.
Crop/control-flow operands and resolved public API calls remain explicit.
"""
import collections
import hashlib
import json
import pathlib
import struct
import zipfile
from p8_canvas_audit import class_file


def main():
    corpus = json.loads(pathlib.Path('output/mobile-p8-body-cell-census.json').read_text())
    result, shapes, draw_shapes, proof = [], collections.Counter(), collections.Counter(), {}
    crop_descriptors = ('(IIIII[[[I)V', '(IIIIII[[[I)V')
    for row in corpus['variants']:
        with zipfile.ZipFile(row['path']) as jar:
            methods, pool = class_file(jar.read('a.class'), include_pool=True)
        crops = [m for m in methods if m[1] in crop_descriptors]
        assert len(crops) == 1, (row['package'], [(m[0], m[1]) for m in methods if '[[[' in m[1]])
        crop = crops[0]
        initializers = [i['ref'] for i in crop[2] if i['ref'] and i['ref'][0] == 'a' and i['ref'][2] == '(IIIII)V']
        assert len(initializers) == 1
        initializer = next(m for m in methods if m[:2] == initializers[0][1:])
        loaders = [m for m in methods if any(i['ref'] == ('a', crop[0], crop[1]) for i in m[2])]
        assert len(loaders) == 1
        loader = loaders[0]
        routes = {}
        for delta in (-6, -5, -1):
            candidates = [(index, code) for index, code in enumerate(loader[2][:-1])
                          if code['literal'] == row['base'] + delta
                          and loader[2][index + 1]['ref']
                          and loader[2][index + 1]['ref'][2] == '(I)[B']
            assert len(candidates) == 1
            index, instruction = candidates[0]
            routes[delta] = dict(resourceId=row['base'] + delta, bytecodeOffset=instruction['offset'],
                                 getter=loader[2][index + 1]['ref'], destination=loader[2][index + 2]['ref'])
        assert routes[-6]['destination'][2] == '[B' and routes[-5]['destination'][2] == '[B'
        assert routes[-6]['destination'] != routes[-5]['destination']

        names = {}
        def normalize(method):
            code = method[2]
            indices = {item['offset']: index for index, item in enumerate(code)}
            normalized = []
            for item in code:
                opcode, operand, literal, ref = item['op'], item['operandHex'], item['literal'], item['ref']
                if literal is not None:
                    opcode, operand = 'INTEGER', None
                if ref:
                    operand = None
                    if ref[0] == 'a':
                        key = tuple(ref)
                        if key not in names:
                            names[key] = sum(k[2] == key[2] for k in names)
                        ref = ('a', str(names[key]), ref[2])
                if opcode in (187, 189, 192, 193, 197):
                    raw = bytes.fromhex(operand)
                    constant = pool[int.from_bytes(raw[:2], 'big')]
                    assert constant[0] == 7
                    operand = ['class', pool[constant[1]][1], raw[2:].hex()]
                if item['branchTarget'] is not None:
                    operand = ['instruction', indices[item['branchTarget']]]
                if opcode in (170, 171):
                    raw = bytes.fromhex(item['operandHex'])
                    padding = (-(item['offset'] + 1)) % 4
                    values = struct.unpack('>' + 'i' * ((len(raw) - padding) // 4), raw[padding:])
                    target = lambda offset: indices[item['offset'] + offset]
                    if opcode == 170:
                        operand = ['switch', target(values[0]), values[1], values[2], *map(target, values[3:])]
                    else:
                        operand = ['switch', target(values[0]), values[1],
                                   *[(values[i], target(values[i + 1])) for i in range(2, len(values), 2)]]
                normalized.append((opcode, literal, ref, operand))
            return normalized
        normalized = [normalize(crop), normalize(initializer)]
        digest = hashlib.sha256(json.dumps(normalized, separators=(',', ':')).encode()).hexdigest()
        shapes[digest] += 1
        proof.setdefault(digest, normalized)
        drawers = [method for method in methods if method[1] == '(Ljavax/microedition/lcdui/Graphics;IIIII[[[II)V']
        assert len(drawers) == 1
        normalized_draw = normalize(drawers[0])
        draw_hash = hashlib.sha256(json.dumps(normalized_draw, separators=(',', ':')).encode()).hexdigest()
        draw_shapes[draw_hash] += 1
        proof.setdefault('draw-' + draw_hash, normalized_draw)
        result.append(dict(package=row['package'], classSha256=row['classSha256'],
                           loader=loader[:2], cropDescriptor=crop[1], routes=routes, cropAndStrideSha256=digest,
                           drawSha256=draw_hash))
    assert len(result) == 88 and shapes == {
        'c01970a21b27b8ad8bdeecba21d2b078de40c361911529fb213be5e9cecff28f': 54,
        '7f253a366a21940807de0184241a794883a3a000b66a74de983b2992e0dc4704': 30,
        '2b5b479cc1ff4bfb79002748b8c75d9411d216d3a0b0511d6316a95cc1925463': 4,
    }, dict(shapes)
    assert draw_shapes == {
        'ac19280f30d0d89fa8b0c2578a9a63649d9ab843487cb7eaa40bb879247473f4': 45,
        'c7171aab71fa7ce89d2088a7e88dfcd6b0bf50da437707966792f0ed864e8246': 9,
        'fca9452126b03b38d9360d4f230ec0621ab624729ae9da09173170025191f2ff': 30,
        '35e1e4e0b86d1407644f9d391223c902f25c35ccd30b6f42e2117abb9c5c0efc': 4,
    }, dict(draw_shapes)
    print(json.dumps(dict(packages=len(result), normalizedShapes=dict(shapes), drawShapes=dict(draw_shapes),
                         variants=result, proof=proof), indent=2))


if __name__ == '__main__':
    main()

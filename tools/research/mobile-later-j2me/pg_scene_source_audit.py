"""Retain complete PG selected-area loader bytecode shapes for manual review.

Only own-member names, pool indices and explicit resource-call IDs are
normalized. Arithmetic, public calls, branches and local slots stay intact.
Matching shapes identify shared code; they do not prove unreviewed helper bodies.
"""
import collections
import hashlib
import json
import pathlib
import struct
import zipfile

from p8_canvas_audit import class_file
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402


def normalize(method, pool, owner, resource_owner, resource_calls):
    code = method[2]
    names = {}
    indices = {item['offset']: i for i, item in enumerate(code)}
    substitutions = {}
    for role, call in resource_calls.items():
        match = [i for i, item in enumerate(code) if item['offset'] == call['offset']]
        assert len(match) == 1 and match[0] > 0
        i = match[0]
        assert code[i - 1]['literal'] == call['resourceId']
        substitutions[i - 1] = role
    result = []
    for index, item in enumerate(code):
        op, operand, literal, ref = item['op'], item['operandHex'], item['literal'], item['ref']
        if literal is not None:
            op, operand = 'INTEGER', None
        if index in substitutions:
            literal = ['RESOURCE', substitutions[index]]
        if ref:
            operand = None
            if ref[0] in (owner, resource_owner):
                key = tuple(ref)
                if key not in names:
                    names[key] = sum(k[0] == key[0] and k[2] == key[2] for k in names)
                ref = ('self' if ref[0] == owner else 'resources', str(names[key]), ref[2])
        if op in (18, 19):
            raw = bytes.fromhex(operand)
            constant = pool[int.from_bytes(raw, 'big')]
            if constant[0] == 8:
                operand = ['string', pool[constant[1]][1]]
            else:
                operand = ['constant', constant]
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
    aliases = [dict(original=list(ref), normalized=number) for ref, number in names.items()]
    return result, aliases


def main():
    root = pathlib.Path('Sample/Builds')
    census = json.loads(pathlib.Path('output/mobile-pg-scene-census.json').read_text())
    result, shapes, proof, parsed = [], collections.Counter(), {}, {}
    for row in census['variants']:
        base = row['matrixResource']
        matrix = next(call for call in row['sourceCalls'] if call['resourceId'] == base)
        cls = matrix['sourceClass']; sha = matrix['sourceSha256']
        if sha not in parsed:
            with zipfile.ZipFile(package_in(root / row['outputPath'])) as jar:
                raw = jar.read(cls)
            assert hashlib.sha256(raw).hexdigest() == sha
            parsed[sha] = class_file(raw, include_pool=True)
        methods, pool = parsed[sha]
        method = next(method for method in methods if method[:2] == (matrix['method'], matrix['descriptor']))
        calls = dict(matrix=matrix, image_banks=row['imageBankCalls'][0], image_offsets=row['imageBankCalls'][1])
        background = [call for call in row['sourceCalls'] if call['resourceId'] == base + 5]
        if background:
            assert len(background) == 1 and background[0]['sourceClass'] == cls
            calls['backdrop_images'] = background[0]
        integers = [(i, item) for i, item in enumerate(method[2]) if item['ref'] == tuple(matrix['target'])
                    and i > 0 and method[2][i - 1]['literal'] is not None]
        assert len(integers) == 4
        i, first = integers[0]
        calls['auxiliary_table'] = dict(offset=first['offset'], resourceId=method[2][i - 1]['literal'])
        body, aliases = normalize(method, pool, cls[:-6], matrix['target'][0], calls)
        digest = hashlib.sha256(json.dumps(body, separators=(',', ':')).encode()).hexdigest()
        proof.setdefault(digest, body); shapes[digest] += 1
        result.append(dict(package=row['package'], sourceClass=cls, sourceSha256=sha,
                           loader=method[:2], instructionCount=len(body), normalizedSha256=digest,
                           resourceCalls=calls, aliases=aliases))
    output = dict(packages=len(result), shapes=dict(shapes), variants=result, proof=proof)
    pathlib.Path('output/mobile-pg-scene-source-audit.json').write_text(json.dumps(output, indent=2), encoding='utf-8')
    print(json.dumps(dict(packages=len(result), shapes=dict(shapes), representatives=[
        dict(package=next(row['package'] for row in result if row['normalizedSha256'] == digest),
             shape=digest, packages=count, instructions=len(proof[digest])) for digest, count in shapes.items()]), indent=2))


if __name__ == '__main__':
    main()

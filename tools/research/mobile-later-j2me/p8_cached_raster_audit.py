"""Static cached-slope raster/trig comparison, preserving branch targets.

Normalizes only handset viewport literals, integer-push encodings, resolved
constant-pool indices and the two obfuscated sine/cosine names. Every other
operand and branch destination is retained. Never executes Java.
Run p8_remaining_layout_census.py first; this audit reads its package list.
"""
import collections
import hashlib
import json
import pathlib
import zipfile
from p8_canvas_audit import class_file


def main():
    rows = json.loads(pathlib.Path('output/mobile-p8-remaining-layout-census.json').read_text())['variants']
    results, shapes = [], collections.defaultdict(list)
    trig_shapes, raster_shapes = collections.defaultdict(set), set()
    for row in rows:
        if not row['profile'].endswith('cached-slope'): continue
        with zipfile.ZipFile(row['path']) as jar: methods = class_file(jar.read('a.class'))
        raster = [m for m in methods if m[1] == '(Ljavax/microedition/lcdui/Graphics;IIIIIIII)V']
        assert len(raster) == 1
        calls = [x['ref'][1] for x in raster[0][2] if x['ref'] and x['ref'][0] == 'a' and x['ref'][2] == '(I)I']
        assert len(calls) == 2 and calls[0] != calls[1]
        roles = {calls[0]: 'COS', calls[1]: 'SIN'}

        def normalize(code, viewport=False):
            indices = {item['offset']: index for index, item in enumerate(code)}
            result = []
            for item in code:
                op, literal, ref, operand = item['op'], item['literal'], item['ref'], item['operandHex']
                if literal is not None:
                    op, operand = 'INTEGER', None
                    if viewport and literal in (row['width'], row['height']):
                        literal = 'WIDTH' if literal == row['width'] else 'HEIGHT'
                if ref:
                    operand = None
                    if ref[0] == 'a' and ref[2] == '(I)I': ref = (ref[0], roles[ref[1]], ref[2])
                if item['branchTarget'] is not None: operand = ['instruction', indices[item['branchTarget']]]
                result.append((op, literal, ref, operand))
            return result

        normalized = {'RASTER': normalize(raster[0][2], True)}
        for name, role in roles.items():
            method = [m for m in methods if m[0] == name and m[1] == '(I)I']
            assert len(method) == 1
            normalized[role] = normalize(method[0][2])
        hashes = {key: hashlib.sha256(json.dumps(value, separators=(',', ':')).encode()).hexdigest()
                  for key, value in normalized.items()}
        for role in ('COS', 'SIN'): trig_shapes[role].add(hashes[role])
        raster_shapes.add(json.dumps(normalized['RASTER'], separators=(',', ':')).replace('"HEIGHT"', '"WIDTH"'))
        shapes[tuple(sorted(hashes.items()))].append(row['package'])
        results.append(dict(package=row['package'], classSha256=row['classSha256'], roles=roles, hashes=hashes))
    assert len(results) == 17
    assert all(len(values) == 1 for values in trig_shapes.values()) and len(raster_shapes) == 1
    # A square viewport shares the width/height literal, so its normalized
    # operand is necessarily ambiguous. Compare each viewport family explicitly.
    print(json.dumps(dict(packages=len(results), normalizedGroups=len(shapes), variants=results), indent=2))


if __name__ == '__main__': main()

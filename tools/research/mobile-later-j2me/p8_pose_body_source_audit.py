"""Static P8 component-selection/projection census for future body rendering."""
import collections
import hashlib
import json
import pathlib
import zipfile
from p8_canvas_audit import class_file
from p8_pose_source_audit import normalize


def front_body(body, viewport):
    """Match complete known projection forms, then compare the remaining code.

    These are source-audit substitutions, never a runtime bytecode evaluator.
    Every omitted instruction is matched exactly; all retained branch targets
    are remapped and still participate in the complete canonical comparison.
    """
    body = [list(item) for item in body]
    integer = lambda n: ['INTEGER', n, None, None]
    op = lambda n, operand='': [n, None, None, operand]
    load = lambda n: op(21, f'{n:02x}')
    store = lambda n: op(54, f'{n:02x}')
    dynamic = len(body) in (739, 774)
    conditional = len(body) in (768, 774)
    assert len(body) in (733, 739, 768, 774)
    # Normalize the serializable lists produced by normalize().
    body = json.loads(json.dumps(body))
    if conditional:
        numerator = body[10][1]
        flag = [180, None, ['a', '0', 'Z'], None]
        prelude = []
        for start, first, second, target in [(0, 0, 1, 5), (7, numerator, 0, 6), (14, 600, 0, 7)]:
            prelude += [op(42), flag, [153, None, None, ['instruction', start + 5]],
                        integer(first), [167, None, None, ['instruction', start + 6]],
                        integer(second), store(target)]
        assert body[:21] == prelude
        projection_start = 367
    else:
        numerator = body[351 if dynamic else 348][1]
        projection_start = 346
    assert numerator in (64, 128, 176, 240, 352)

    def center(axis):
        if dynamic:
            method = 'getWidth' if axis == 0 else 'getHeight'
            return [op(42), [183, None, ['javax/microedition/lcdui/Displayable', method, '()I'], None],
                    integer(1), op(122)]
        index = projection_start + (14 if conditional else 10) * axis
        value = body[index][1]
        assert value == (viewport['width'] if axis == 0 else viewport['height']) // 2
        return [integer(value)]

    projection = []
    for axis in (0, 1):
        projection += center(axis) + [load(13 + axis)]
        projection += ([load(6), op(104), load(7), integer(5), op(104), op(96),
                        load(7), integer(10), op(104)] if conditional else
                       [integer(numerator), op(104), integer(3000), op(96), integer(6000)])
        projection += [op(108), op(96 if axis == 0 else 100), store(16 + axis)]
    assert body[projection_start:projection_start + len(projection)] == projection

    replacements = {projection_start: (len(projection), [['FRONT_PROJECTION', None, None, None]])}
    if conditional:
        replacements[0] = (21, [])
        for start in range(21, len(body) - 2):
            if body[start:start + 3] in ([load(5), integer(1), op(120)], [load(5), integer(15), op(104)]):
                replacements[start] = (3, [integer(0)])
        assert len(replacements) == 5
    remap, result, index = {}, [], 0
    while index < len(body):
        remap[index] = len(result)
        if index in replacements:
            count, substituted = replacements[index]
            result.extend(substituted); index += count
        else:
            result.append(body[index]); index += 1
    for item in result:
        operand = item[3]
        if isinstance(operand, list) and operand[0] == 'instruction':
            assert operand[1] in remap
            item[3] = ['instruction', remap[operand[1]]]
    return dict(numerator=numerator, denominator=6000, roundingBias=3000,
                centerSource='display-size' if dynamic else 'literal',
                centerX=viewport['width'] // 2, centerY=viewport['height'] // 2,
                hasUnusedAlternateBranch=conditional), result


def main():
    corpus = json.loads(pathlib.Path('output/mobile-p8-body-cell-census.json').read_text())['variants']
    audit = {row['package']: row for row in json.loads(pathlib.Path('output/mobile-p8-body-source-audit.json').read_text())['variants']}
    viewports = {row['package']: row for row in json.loads(pathlib.Path('output/mobile-p8-canvas-audit.json').read_text())['variants']}
    rows, shapes, proof, classes = [], collections.Counter(), {}, {}
    front_proof, front_shapes = {}, collections.Counter()
    for row in corpus:
        source = audit[row['package']]
        if row['classSha256'] not in classes:
            with zipfile.ZipFile(row['path']) as jar: raw = jar.read('a.class')
            assert hashlib.sha256(raw).hexdigest() == row['classSha256']
            methods, pool = class_file(raw, include_pool=True)
            fields = [tuple(source['routes'][str(delta)]['destination']) for delta in (-6, -5)]
            drawers = [method for method in methods if method[1] == '(Ljavax/microedition/lcdui/Graphics;)V'
                       and all(any(item['ref'] == field for item in method[2]) for field in fields)]
            assert len(drawers) == 1, (row['package'], len(drawers))
            body = normalize(drawers[0], pool)
            digest = hashlib.sha256(json.dumps(body, separators=(',', ':')).encode()).hexdigest()
            proof.setdefault(digest, body)
            classes[row['classSha256']] = dict(method=drawers[0][:2], componentDrawSha256=digest)
        item = classes[row['classSha256']]
        projection, front = front_body(proof[item['componentDrawSha256']], viewports[row['package']])
        front_hash = hashlib.sha256(json.dumps(front, separators=(',', ':')).encode()).hexdigest()
        front_proof.setdefault(front_hash, front)
        front_shapes[front_hash] += 1
        assert all(group['variantCount'] == 0 for group in row['data']['groups'] if group['plane'] == 1)
        shapes[item['componentDrawSha256']] += 1
        rows.append(dict(package=row['package'], classSha256=row['classSha256'], projection=projection,
                         frontSelectionSha256=front_hash, **item))
    assert len(rows) == 88 and len(classes) == 46
    assert len(front_shapes) == 1, dict(front_shapes)
    print(json.dumps(dict(packages=len(rows), classes=len(classes), shapes=dict(shapes),
                         frontSelectionShapes=dict(front_shapes), variants=rows, proof=proof, frontProof=front_proof), indent=2))


if __name__ == '__main__': main()

"""Static inventory of every helper called by the P8 joint evaluator."""
import collections
import hashlib
import json
import pathlib
import zipfile
from p8_canvas_audit import class_file
from p8_pose_source_audit import normalize


def main():
    corpus = json.loads(pathlib.Path('output/mobile-p8-body-cell-census.json').read_text())['variants']
    audit = {row['package']: row for row in json.loads(pathlib.Path('output/mobile-p8-pose-source-audit.json').read_text())['variants']}
    classes, proof, shapes, rows = {}, {}, collections.Counter(), []
    for row in corpus:
        profile = audit[row['package']]
        if row['classSha256'] not in classes:
            with zipfile.ZipFile(row['path']) as jar: source = jar.read('a.class')
            assert hashlib.sha256(source).hexdigest() == row['classSha256']
            methods, pool = class_file(source, include_pool=True)
            evaluator = next(method for method in methods if list(method[:2]) == profile['evaluator'])
            calls = sorted({tuple(item['ref']) for item in evaluator[2] if item['op'] == 184 and item['ref'] and item['ref'][0] == 'a'})
            assert len(calls) in (0, 2) and all(call[2] == '(I)I' for call in calls)
            helpers = []
            for call in calls:
                helper = next(method for method in methods if tuple(method[:2]) == call[1:])
                normalized = normalize(helper, pool)
                digest = hashlib.sha256(json.dumps(normalized, separators=(',', ':')).encode()).hexdigest()
                proof.setdefault(digest, normalized)
                helpers.append(dict(method=helper[:2], sourceSha256=digest))
            classes[row['classSha256']] = helpers
        helpers = classes[row['classSha256']]
        for helper in helpers: shapes[helper['sourceSha256']] += 1
        rows.append(dict(package=row['package'], classSha256=row['classSha256'], helpers=helpers,
                         evaluatorSha256=profile['evaluatorSha256']))
    assert len(rows) == 88
    assert shapes == {
        '0f93df09d566c11d7c569a5e19ebd293b424029142fcc385153039aff6a09ee0': 3,
        '64f2d2e2f66fba5701396b4f8b97d8212ed7d8b98cbd0f3b62c3a3db7f0efb15': 3,
        'e602bbab33a0ee95296aa1a93289281b90112f73fec9ce9febfc0f68403eb2b4': 85,
        '420681d0534089485ae3e8cf2859063dfb3e4fdb236c67b4108a06e7ee2c2030': 85,
    }, dict(shapes)
    print(json.dumps(dict(packages=len(rows), helperShapes=dict(shapes), variants=rows, proof=proof), indent=2))


if __name__ == '__main__': main()

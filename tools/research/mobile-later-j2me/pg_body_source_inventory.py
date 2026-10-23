"""Static PG rider-loader and layer-four source inventory; no Java execution."""
import collections
import hashlib
import json
from pathlib import Path
import struct
import zipfile

from p8_canvas_audit import class_file
from pg_scene_source_audit import normalize
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402


def sha(raw): return hashlib.sha256(raw).hexdigest()
def digest(value): return sha(json.dumps(value, separators=(',', ':')).encode())


def main():
    census = json.loads(Path('output/mobile-pg-scene-census.json').read_text())['variants']
    bindings = {row['package']: row for row in json.loads(Path('output/mobile-pg-scene-render-bindings.json').read_text())['variants']}
    loop = {row['package']: row for row in json.loads(Path('output/mobile-pg-scene-loop-audit.json').read_text())['variants']}
    rows, proof, parsed = [], {}, {}
    for row in census:
        profile = bindings[row['package']]
        path = package_in(Path('Sample/Builds') / row['outputPath'])
        assert sha(path.read_bytes()) == row['package']
        candidates, original_classes = [], {}
        with zipfile.ZipFile(path) as jar:
            for source in profile['sourceClasses']:
                raw = jar.read(source['entry']); assert sha(raw) == source['sha256']
                if source['sha256'] not in parsed: parsed[source['sha256']] = class_file(raw, include_pool=True)
                methods, pool = parsed[source['sha256']]
                original_classes[source['entry']] = (methods, pool)
                for method in methods:
                    calls = [dict(offset=op['offset'], resourceId=method[2][i-1]['literal'], target=op['ref'])
                        for i, op in enumerate(method[2]) if i > 0 and method[2][i-1]['literal'] is not None
                        and op['ref'] and op['ref'][2] in ('(I)[B', '(I)[I', '(I)[S')]
                    if len(calls) < 8: continue
                    normalized, aliases = normalize(method, pool, source['entry'][:-6], calls[0]['target'][0],
                        {str(i): call for i, call in enumerate(calls)})
                    key = digest(normalized)
                    proof.setdefault(key, dict(original=method, normalized=normalized, aliases=aliases))
                    candidates.append(dict(sourceClass=source['entry'], sourceSha256=source['sha256'],
                        method=method[:2], instructions=len(method[2]), calls=calls, normalizedSha256=key))
            renderer = profile['sceneRenderer']
            methods, pool = original_classes[renderer['sourceClass']]
            method = next(item for item in methods if list(item[:2]) == renderer['method'])
            code = method[2]
            start = next(i for i, op in enumerate(code) if op['offset'] == loop[row['package']]['start'])
            switch = code[start + 6]; assert switch['op'] == 171
            raw = bytes.fromhex(switch['operandHex']); padding = (-(switch['offset'] + 1)) % 4
            default, count, case, rider = struct.unpack('>iiii', raw[padding:]); assert (count, case) == (1, 4)
            first = next(i for i, op in enumerate(code) if op['offset'] == switch['offset'] + rider)
            last = next(i for i, op in enumerate(code) if op['offset'] == switch['offset'] + default)
            body = code[first:last]
            offsets = {op['offset'] for op in body}
            targets = sorted({op['branchTarget'] for op in body if op['branchTarget'] is not None and op['branchTarget'] not in offsets})
            sentinels = [dict(op=177, literal=None, ref=None, offset=target, operandHex='', branchTarget=None) for target in targets]
            sliced = (method[0], method[1], body + sentinels)
            normalized, aliases = normalize(sliced, pool, renderer['sourceClass'][:-6], 'z', {})
            key = digest(normalized)
            proof.setdefault(key, dict(original=sliced, normalized=normalized, aliases=aliases))
            evaluator_calls = [op['ref'] for op in body if op['ref'] and op['ref'][2] == '(IIZ)V']
            assert len(evaluator_calls) <= 1
            if evaluator_calls:
                target = evaluator_calls[0]
                evaluator_methods, evaluator_pool = original_classes[target[0] + '.class']
                evaluator = next(item for item in evaluator_methods if item[:2] == tuple(target[1:]))
            else:
                evaluator, evaluator_pool, target = sliced, pool, [renderer['sourceClass'][:-6], *method[:2]]
            stride_indices = [i for i, op in enumerate(evaluator[2]) if op['literal'] in (28, 31, 36)
                and i >= 4 and i + 1 < len(evaluator[2]) and evaluator[2][i+1]['op'] == 104
                and [item['op'] for item in evaluator[2][i-4:i]] == [51,17,126,96]]
            assert len(stride_indices) == 2, (row['package'], target)
            strides = [evaluator[2][i]['literal'] for i in stride_indices]; assert strides[0] == strides[1]
            angle_width = {28: 5, 31: 6, 36: 8}[strides[0]]
            angle_indices = [i for i,op in enumerate(evaluator[2]) if op['literal'] == 360 and evaluator[2][i+1]['op'] == 104]
            assert len(angle_indices) == 2
            for i in angle_indices:
                if angle_width != 8:
                    assert evaluator[2][i-1]['op'] == 120 and evaluator[2][i-2]['literal'] == 8-angle_width
                else:
                    assert [item['op'] for item in evaluator[2][i-3:i]] == [51,17,126]
            evaluator_normalized, evaluator_aliases = normalize(evaluator, evaluator_pool, target[0], 'z', {})
            evaluator_key = digest(evaluator_normalized)
            proof.setdefault(evaluator_key, dict(original=evaluator, normalized=evaluator_normalized, aliases=evaluator_aliases))
            rows.append(dict(package=row['package'], path=str(path), loaderCandidates=candidates,
                evaluator=dict(sourceClass=target[0]+'.class', method=list(evaluator[:2]), frameBytes=strides[0], angleBits=angle_width,
                    normalizedSha256=evaluator_key, strideProof=[evaluator[2][i-4:i+3] for i in stride_indices],
                    angleProof=[evaluator[2][i-3:i+2] for i in angle_indices]),
                rider=dict(sourceClass=renderer['sourceClass'], sourceSha256=renderer['classSha256'], method=renderer['method'],
                    start=code[first]['offset'], end=code[last]['offset'], instructions=len(body), normalizedSha256=key)))
    output = dict(packages=len(rows), loaderCandidateCounts=dict(collections.Counter(len(row['loaderCandidates']) for row in rows)),
        riderShapes=dict(collections.Counter(row['rider']['normalizedSha256'] for row in rows)), variants=rows, proof=proof)
    Path('output/mobile-pg-body-source-inventory.json').write_text(json.dumps(output, indent=2) + '\n')
    print(json.dumps({key: value for key, value in output.items() if key not in ('variants', 'proof')}, indent=2))


if __name__ == '__main__': main()

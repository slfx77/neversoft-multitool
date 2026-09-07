"""All-88 original-JAR P8 path-clock/phase source audit; never executes Java.

The exact phase block is retained with field aliases and branch identities.
Only obfuscated own-field names, equivalent integer pushes and the single local
phase slot are normalized. Full controller, resolver, update and run methods are
also retained by normalized body hash; their differences are not erased.
"""
import collections
import hashlib
import json
from pathlib import Path
import sys
import zipfile

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / 'tools/research/mobile-later-j2me'))
from p8_canvas_audit import class_file
from p8_pose_source_audit import normalize


def sha(raw): return hashlib.sha256(raw).hexdigest()
def encoded(value): return json.dumps(value, separators=(',', ':')).encode()


def phase_proof(code):
    indices = {item['offset']: index for index, item in enumerate(code)}
    fields, locals_, external, output = {}, {}, {}, []
    for item in code:
        op, operand, literal, ref = item['op'], item['operandHex'], item['literal'], item['ref']
        if literal is not None: op, operand = 'INTEGER', None
        if ref:
            ref = tuple(ref)
            assert ref[0] == 'a'
            fields.setdefault(ref, len(fields))
            ref, operand = ('a', fields[ref], ref[2]), None
        if item['branchTarget'] is not None:
            target = item['branchTarget']
            external.setdefault(target, len(external))
            operand = ['inside', indices[target]] if target in indices else ['outside', external[target]]
        if isinstance(op, int) and 26 <= op <= 29: op, operand = 21, f'{op - 26:02x}'
        if isinstance(op, int) and 59 <= op <= 62: op, operand = 54, f'{op - 59:02x}'
        if op in (21, 54):
            locals_.setdefault(operand, len(locals_)); operand = ['local', locals_[operand]]
        output.append([op, literal, ref, operand])
    assert len(locals_) == 1
    return output


def main():
    source = json.loads((ROOT / 'output/mobile-p8-body-cell-census.json').read_text())['variants']
    poses = {row['package']: row for row in json.loads((ROOT / 'output/mobile-p8-pose-source-audit.json').read_text())['variants']}
    shapes = collections.defaultdict(collections.Counter)
    proofs, variants = {}, []
    for row in source:
        path = ROOT / row['path']
        assert sha(path.read_bytes()) == row['package']
        with zipfile.ZipFile(path) as jar: original = jar.read('a.class')
        assert sha(original) == row['classSha256']
        methods, pool = class_file(original, include_pool=True)
        prior = poses[row['package']]
        evaluator = ('a', *prior['evaluator'])
        calls = [(method, index) for method in methods for index, item in enumerate(method[2])
                 if item['ref'] and tuple(item['ref']) == evaluator]
        assert len(calls) == 1
        caller, index = calls[0]
        assert caller[1] == '(Ljavax/microedition/lcdui/Graphics;IIII)V'
        code = caller[2][index - 53:index + 4]
        proof = phase_proof(code); phase_hash = sha(encoded(proof))
        assert len(code) == 57 and phase_hash == '609a5a2f1e987d9111cb18cd0bea04f06f7b2b0904f5749cbe596f025ebc8896'
        roles = {name: caller[2][index + relative]['ref'] for name, relative in {
            'selectedPathOffset': -52, 'playerVisible': -48, 'kind': -45,
            'clockMilliseconds': -38, 'startMilliseconds': -36, 'repetitions': -31,
            'endMilliseconds': -28, 'pathFlags': -7}.items()}
        assert len({tuple(ref) for ref in roles.values()}) == len(roles)
        assert all(ref[0] == 'a' and ref[2] == ('Z' if name == 'playerVisible' else 'I') for name, ref in roles.items())
        controller = next(method for method in methods if list(method[:2]) == prior['timingMotionController'])
        assert all(any(item['op'] == 181 and item['ref'] == roles[name] for item in controller[2])
                   for name in ('kind', 'startMilliseconds', 'endMilliseconds', 'repetitions', 'pathFlags'))
        clock = roles['clockMilliseconds']
        resolver = [method for method in methods if method[1] == '(IIIIIIZZ)I']
        updater = [method for method in methods if method[1] == '(JI)V' and any(item['ref'] == clock for item in method[2])]
        run = [method for method in methods if method[:2] == ('run', '()V')]
        assert len(resolver) == len(updater) == len(run) == 1
        selected = {'controller': controller, 'pathResolver': resolver[0], 'clockUpdater': updater[0], 'run': run[0]}
        axis_ops = [42, 42, 180, 42, 180, 42, 180, 100, 21, 104, 42, 180, 108, 96, 181]
        interpolations = []
        for method in methods:
            ops = [21 if 26 <= item['op'] <= 29 else item['op'] for item in method[2]]
            for at in range(len(ops) - 29):
                if ops[at:at + 30] == axis_ops * 2: interpolations.append((method, at))
        assert len(interpolations) == 1
        interpolation, at = interpolations[0]
        movement = interpolation[2][at:at + 30]
        assert movement[2]['ref'] == movement[6]['ref'] and movement[17]['ref'] == movement[21]['ref']
        assert movement[11]['ref'] == movement[26]['ref']
        duration = movement[11]['ref']
        assert any(item['op'] == 181 and item['ref'] == duration for item in controller[2])
        interpolation_proof = phase_proof(movement)
        interpolation_hash = sha(encoded(interpolation_proof))
        proofs.setdefault(interpolation_hash, interpolation_proof); shapes['placement'][interpolation_hash] += 1
        selected['placementContainingMethod'] = interpolation
        retained = {}
        for kind, method in selected.items():
            body = normalize(method, pool); digest = sha(encoded(body))
            proofs.setdefault(digest, body); shapes[kind][digest] += 1
            retained[kind] = dict(method=method[:2], instructionCount=len(body), normalizedSha256=digest)
        assert retained['controller']['normalizedSha256'] == prior['timingMotionControllerSha256']
        proofs.setdefault(phase_hash, proof); shapes['phase'][phase_hash] += 1
        writes = [dict(method=method[:2], bytecodeOffset=item['offset'], instructions=method[2][max(0, i - 20):i + 1])
                  for method in methods for i, item in enumerate(method[2]) if item['op'] == 181 and item['ref'] == clock]
        variants.append(dict(packageSha256=row['package'], path=row['path'], classSha256=row['classSha256'],
            evaluator=prior['evaluator'], phaseCaller=caller[:2], phaseBytecodeStart=code[0]['offset'],
            phaseCallOffset=caller[2][index]['offset'], phaseBytecodeEnd=code[-1]['offset'],
            phaseSha256=phase_hash, roles=roles, methods=retained, clockWrites=writes,
            placement=dict(method=interpolation[:2], bytecodeStart=movement[0]['offset'],
                bytecodeEnd=movement[-1]['offset'], normalizedSha256=interpolation_hash,
                duration=duration, startX=movement[2]['ref'], endX=movement[4]['ref'],
                startY=movement[17]['ref'], endY=movement[19]['ref'],
                playerX=movement[14]['ref'], playerY=movement[29]['ref'])))
    assert len(variants) == 88
    output = dict(packages=88, classRevisions=len({row['classSha256'] for row in variants}),
        formula='Java int32: (((clock-start)<<8)*repetitions/(end-start))<<8; repetitions!=1 then phase&=65535',
        phaseGuard='selected path exists; player-visible flag; kind neither0 nor1; kind2 remains runtime ragdoll',
        methodsAreStaticEvidenceOnly=True, normalizedShapes={kind: dict(values) for kind, values in shapes.items()},
        variants=variants, proof=proofs)
    target = ROOT / 'output/mobile-p8-animation-source-audit.json'
    target.write_text(json.dumps(output, indent=2) + '\n', encoding='utf-8', newline='\n')
    print(json.dumps(dict(packages=88, classRevisions=output['classRevisions'],
        uniqueMethodBodies={kind: len(values) for kind, values in shapes.items()},
        clockWrites=sum(len(row['clockWrites']) for row in variants), outputBytes=target.stat().st_size), indent=2))


if __name__ == '__main__': main()

"""Assert the original run() clock transport for all 76 PG packages.

Static class parsing only. These assertions close the wall-clock dispatcher,
not the downstream gameplay holds/scaling already retained by the action audit.
"""
import collections
import json
from pathlib import Path
import sys
import zipfile

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / 'tools/research/mobile-later-j2me'))
from p8_canvas_audit import class_file
from pg_animation_graph_reference import sha, canonical


def long_constant(op, pool):
    assert op['op'] == 20
    tag, raw = pool[int(op['operandHex'], 16)]
    assert tag == 5
    return int.from_bytes(raw, 'big', signed=True)


def main():
    graphs = {r['package']: r for r in json.loads((ROOT / 'output/mobile-pg-animation-graph-census.json').read_text())['variants']}
    profiles = json.loads((ROOT / 'output/mobile-pg-scene-render-bindings.json').read_text())['variants']
    rows, proofs = [], {}
    for row in profiles:
        path = ROOT / graphs[row['package']]['path']
        assert sha(path.read_bytes()) == row['package']
        candidates = []
        with zipfile.ZipFile(path) as jar:
            for source in row['sourceClasses']:
                raw = jar.read(source['entry']); assert sha(raw) == source['sha256']
                methods, pool = class_file(raw, include_pool=True)
                for method in methods:
                    if method[:2] == ('run', '()V') and any(o['ref'] and o['ref'][2] == '(JIJJ)V' for o in method[2]):
                        candidates.append((source, method, methods, pool))
        assert len(candidates) == 1
        source, method, methods, pool = candidates[0]; code = method[2]
        clocks = [i for i, o in enumerate(code) if o['ref'] == ('java/lang/System', 'currentTimeMillis', '()J')]
        assert len(clocks) == 2
        start = clocks[1]; delta = code[start:start + 12]
        pattern = [o['op'] for o in delta]
        assert pattern in ([184, 92, 64, 42, 180, 101, 136, 133, 66, 42, 31, 181],
                           [184, 92, 55, 42, 180, 101, 136, 133, 66, 42, 22, 181])
        if pattern[2] == 55: assert delta[2]['operandHex'] == delta[10]['operandHex']
        assert delta[4]['ref'] == delta[11]['ref']
        assert sum(o['op'] == 66 for o in code) == 1
        upper = [i for i, o in enumerate(code) if o['literal'] == 500 or o['op'] == 20 and long_constant(o, pool) == 500]
        assert len(upper) == 1; upper = upper[0]
        if code[upper]['op'] == 20:
            gate = code[upper - 5:upper + 3]
            assert [o['op'] for o in gate] == [33, 9, 148, 155, 33, 20, 148, 156]
        else:
            gate = code[upper - 5:upper + 4]
            assert [o['op'] for o in gate] == [33, 9, 148, 155, 33, 17, 133, 148, 156]
        assert gate[3]['branchTarget'] == gate[-1]['branchTarget']
        dispatch = [i for i, o in enumerate(code) if o['ref'] and o['ref'][2] == '(JIJJ)V']
        assert len(dispatch) == 1; dispatch = dispatch[0]
        args = code[dispatch - 6:dispatch + 1]
        assert [o['op'] for o in args[:4]] == [42, 33, 42, 180]
        assert args[-1]['op'] in (182, 183)
        assert gate[-1]['offset'] < args[0]['offset'] < gate[-1]['branchTarget']
        assert all(o['op'] != 66 for o in code[start + 9:dispatch])
        thresholds = [i for i, o in enumerate(code) if o['literal'] in (800, 1000, 3000)]
        assert len(thresholds) <= 1; gap = None
        if thresholds:
            index = thresholds[0]; gap = code[index - 1:index + 7]
            assert [o['op'] for o in gap] == [33, 17, 133, 148, 155, 42, 4, 181]
        sleeps = [i for i, o in enumerate(code) if o['ref'] and o['ref'][2] == '(J)V']
        assert len(sleeps) <= 1; sleep = []; helper = None
        if sleeps:
            index = sleeps[0]; ref = code[index]['ref']
            if ref == ('java/lang/Thread', 'sleep', '(J)V'):
                if code[index - 3]['op'] == 20:
                    sleep = code[index - 3:index + 1]
                    assert [o['op'] for o in sleep] == [20, 55, 22, 184]
                    milliseconds = long_constant(sleep[0], pool)
                else:
                    sleep = code[index - 4:index + 1]
                    assert sleep[0]['op'] in (8, 16, 17) and [o['op'] for o in sleep[1:]] == [133, 55, 22, 184], (row['package'],sleep)
                    milliseconds = sleep[0]['literal']
                assert sleep[-3]['operandHex'] == sleep[-2]['operandHex']
            else:
                assert ref[0] == source['entry'][:-6]
                helper = next(m for m in methods if m[:2] == tuple(ref[1:]))
                assert [o['op'] for o in helper[2]] == [30, 184, 177, 87, 177]
                assert helper[2][1]['ref'] == ('java/lang/Thread', 'sleep', '(J)V')
                sleep = code[index - 2:index + 1]
                assert sleep[0]['op'] in (8, 16, 17) and [o['op'] for o in sleep[1:]] == [133, 184]
                milliseconds = sleep[0]['literal']
            assert milliseconds in (5, 10, 30, 100), (row['package'], milliseconds)
            pacing = f'sleep({milliseconds})'
        else:
            pacing = 'yield' if any(o['ref'] == ('java/lang/Thread', 'yield', '()V') for o in code) else 'none'
        digest = sha(canonical(method)); proofs.setdefault(digest, dict(method=method, sleepHelper=helper))
        rows.append(dict(package=row['package'], sourceClass=source['entry'], classSha256=source['sha256'],
            runSha256=digest, delta=delta, gate=gate, dispatch=args,
            gapFlagThreshold=gap[1]['literal'] if gap else None, gapFlag=gap, pacing=pacing, sleep=sleep))
    assert len(rows) == 76
    output = dict(packages=len(rows), runShapes=len(proofs),
        delta='long delta=(long)(int)(now-previous); previous=now before filtering',
        admittedUpdate='0 <= delta < 500; delta unchanged as first long argument of (JIJJ)V',
        caveat='State/input/pause can skip admission; the downstream action clock has gameplay-specific holds and scaling. Export uses explicit path milliseconds.',
        pacing=dict(collections.Counter(r['pacing'] for r in rows)),
        gapThresholds=dict(collections.Counter(str(r['gapFlagThreshold']) for r in rows)), variants=rows, proof=proofs)
    (ROOT / 'output/mobile-pg-run-clock-audit.json').write_text(json.dumps(output, indent=2) + '\n')
    print(json.dumps({k: v for k, v in output.items() if k not in ('variants', 'proof')}, indent=2))


if __name__ == '__main__': main()

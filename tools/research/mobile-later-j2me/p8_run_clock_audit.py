"""Independent run() clock check over all 88 source-gated P8 originals.

Only parses original class bytes; never executes Java. Retains the exact clock
and scheduling slices, including nonuniform sleep/yield and long-gap state.
"""
import collections
import hashlib
import json
from pathlib import Path
import zipfile

from p8_canvas_audit import class_file
from p8_pose_source_audit import normalize


def sha(raw): return hashlib.sha256(raw).hexdigest()


def main():
    original = json.loads(Path('output/mobile-p8-animation-source-audit.json').read_text())
    rows = []
    for row in original['variants']:
        path = Path(row['path'])
        assert sha(path.read_bytes()) == row['packageSha256']
        with zipfile.ZipFile(path) as jar: raw = jar.read('a.class')
        assert sha(raw) == row['classSha256']
        methods, pool = class_file(raw, include_pool=True)
        method = next(item for item in methods if item[:2] == ('run', '()V'))
        proof = normalize(method, pool)
        digest = sha(json.dumps(proof, separators=(',', ':')).encode())
        assert digest == row['methods']['run']['normalizedSha256']
        code = method[2]
        clocks = [i for i, item in enumerate(code) if item['ref'] == ('java/lang/System', 'currentTimeMillis', '()J')]
        assert len(clocks) in (2, 3)
        start = clocks[1]
        delta = code[start:start + 12]
        # now is preserved in local 1, long subtraction is narrowed to signed int,
        # then widened to long local 3. Previous time is updated before filtering.
        assert [item['op'] for item in delta] == [184, 92, 64, 42, 180, 101, 136, 133, 66, 42, 31, 181]
        assert delta[4]['ref'] == delta[-1]['ref']
        assert sum(item['op'] == 66 for item in code) == 1
        upper = [i for i, item in enumerate(code) if item['literal'] == 500]
        assert len(upper) == 1
        upper = upper[0]
        gate = code[upper - 5:upper + 4]
        assert [item['op'] for item in gate] == [33, 9, 148, 155, 33, 17, 133, 148, 156]
        assert gate[3]['branchTarget'] == gate[-1]['branchTarget']
        dispatch = [i for i, item in enumerate(code) if item['ref'] and item['ref'][2] == '(JIJJ)V']
        assert len(dispatch) == 1
        dispatch = dispatch[0]
        args = code[dispatch - 6:dispatch + 1]
        assert [item['op'] for item in args[:4]] == [42, 33, 42, 180]
        assert args[-1]['op'] == 183
        assert gate[-1]['offset'] < args[0]['offset'] < gate[-1]['branchTarget']
        assert all(item['op'] != 66 for item in code[start + 9:dispatch])
        thresholds = [i for i, item in enumerate(code) if item['literal'] in (800, 1000, 3000)]
        assert len(thresholds) <= 1
        gap = None
        if thresholds:
            index = thresholds[0]
            gap = code[index - 1:index + 7]
            assert [item['op'] for item in gap] == [33, 17, 133, 148, 155, 42, 4, 181]
        sleeps = [i for i, item in enumerate(code) if item['ref'] and item['ref'][0] == 'a' and item['ref'][2] == '(J)V']
        assert len(sleeps) <= 1
        sleep = []
        if sleeps:
            index = sleeps[0]
            ref = code[index]['ref']
            helper = next(item for item in methods if item[:2] == tuple(ref[1:]))[2]
            assert [item['op'] for item in helper] == [30, 184, 177, 87, 177]
            assert helper[1]['ref'] == ('java/lang/Thread', 'sleep', '(J)V')
            if len(clocks) == 3:
                sleep = code[index - 9:index + 1]
                assert [item['op'] for item in sleep] == [8, 133, 16, 133, 184, 31, 101, 101, 184, 184]
                assert sleep[2]['literal'] == 125 and sleep[-2]['ref'] == ('java/lang/Math', 'max', '(JJ)J')
                pacing = 'sleep(max(5,125-(currentTimeMillis-now)))'
            else:
                sleep = code[index - 2:index + 1]
                assert sleep[1]['op'] == 133 and sleep[0]['literal'] in (5, 30, 100)
                pacing = 'sleep(' + str(sleep[0]['literal']) + ')'
        else:
            pacing = 'yield' if any(item['ref'] == ('java/lang/Thread', 'yield', '()V') for item in code) else 'none'
        rows.append(dict(package=row['packageSha256'], classSha256=row['classSha256'], runSha256=digest,
            delta=delta, gate=gate, dispatch=args, gapFlagThreshold=gap[1]['literal'] if gap else None,
            gapFlag=gap, pacing=pacing, sleep=sleep))
    assert len(rows) == 88
    output = dict(packages=88, runShapes=len({row['runSha256'] for row in rows}),
        delta='long delta=(long)(int)(now-previous); previous=now before filtering',
        acceptedUpdateMilliseconds='0 <= delta < 500; forwarded unchanged as first long argument of (JIJJ)V',
        caveat='Gap/paused/input state may skip an otherwise admitted update; wall-clock time is not rescaled.',
        pacing=dict(collections.Counter(row['pacing'] for row in rows)),
        gapThresholds=dict(collections.Counter(str(row['gapFlagThreshold']) for row in rows)), variants=rows)
    Path('output/mobile-p8-run-clock-audit.json').write_text(json.dumps(output, indent=2) + '\n')
    print(json.dumps({key: value for key, value in output.items() if key != 'variants'}, indent=2))


if __name__ == '__main__': main()

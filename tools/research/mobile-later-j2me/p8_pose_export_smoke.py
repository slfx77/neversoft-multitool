"""Run the real p8-poses CLI and compare every typed field and original blob."""
import argparse
import hashlib
import json
import pathlib
import subprocess
import time


def digest(data): return hashlib.sha256(data).hexdigest()


def verify(package, directory, source, audit):
    directory = pathlib.Path(directory)
    expected = json.loads((pathlib.Path('output/mobile-p8-pose-reference') / (package + '.json')).read_text())
    actual = json.loads((directory / 'poses.json').read_text(encoding='utf-8-sig'))
    assert actual['data'] == expected, (package, 'complete typed metadata')
    assert actual['sourceSha256'] == package == digest(pathlib.Path(source).read_bytes())
    assert pathlib.Path(actual['source']).resolve() == pathlib.Path(source).resolve()
    profile = actual['profile']
    assert profile == dict(classSha256=audit['classSha256'], resourceBase=expected['resourceBase'],
                           frameBytes=audit['frameBytes'], angleBitWidth=audit['angleBitWidth'],
                           evaluatorSha256=audit['evaluatorSha256'],
                           timingMotionControllerSha256=audit['timingMotionControllerSha256'])
    for resource in expected['resources']:
        raw = (directory / resource['fileName']).read_bytes()
        assert len(raw) == resource['encodedLength'] and digest(raw) == resource['sha256']
    assert {p.relative_to(directory).as_posix() for p in directory.rglob('*') if p.is_file()} == \
        {'poses.json'} | {r['fileName'] for r in expected['resources']}
    return dict(poses=len(expected['poses']), clips=len(expected['clips']),
                keys=sum(len(c['keys']) for c in expected['clips']), levels=len(expected['levels']),
                resources=len(expected['resources']))


def main():
    parser = argparse.ArgumentParser(); parser.add_argument('--dll', required=True)
    parser.add_argument('--all', action='store_true'); parser.add_argument('--resume', action='store_true')
    parser.add_argument('--pause-file', default='output/mobile-p8-pose-smoke.pause'); args = parser.parse_args()
    corpus = json.loads(pathlib.Path('output/mobile-p8-body-cell-census.json').read_text())['variants']
    audit = {r['package']: r for r in json.loads(pathlib.Path('output/mobile-p8-pose-source-audit.json').read_text())['variants']}
    selected = {}
    for row in corpus:
        key = row['package'] if args.all else (audit[row['package']]['evaluatorSha256'], audit[row['package']]['timingMotionControllerSha256'])
        selected.setdefault(key, row)
    report = pathlib.Path('output/mobile-p8-pose-export-smoke.json')
    previous = {r['package']: r for r in json.loads(report.read_text())} if args.resume and report.exists() else {}
    result = []
    for row in selected.values():
        if pathlib.Path(args.pause_file).exists(): print('Paused before the next CLI launch.', flush=True); break
        package = row['package']; output = 'TestOutput/mobile-p8-poses-' + package[:12]
        if package in previous:
            assert verify(package, output, row['path'], audit[package]) == previous[package]['reference']
            result.append(previous[package]); print(package[:12], 'previous export reverified', flush=True); continue
        started = time.monotonic()
        process = subprocess.run(['dotnet', args.dll, 'p8-poses', row['path'], '-o', output], capture_output=True, text=True)
        assert process.returncode == 0, (package, process.stdout, process.stderr)
        checked = verify(package, output, row['path'], audit[package])
        result.append(dict(package=package, output=output, seconds=round(time.monotonic() - started, 3), reference=checked))
        report.write_text(json.dumps(result, indent=2))
        print(package[:12], 'complete metadata and ten original resources match', flush=True)


if __name__ == '__main__': main()

"""Run this tool's p8-sprites command and independently verify real exports.

Usage: python p8_body_export_smoke.py --dll PATH [--all]
Default representatives cover every crop-cache and atlas/cell-count family,
plus the 96x65 source. --all exports all 88 original JARs. Games never execute.
"""
import argparse
import json
import pathlib
import subprocess
import time
from p8_body_export_reference import verify
from p8_body_generate_profiles import MODES


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--dll', required=True)
    parser.add_argument('--all', action='store_true')
    parser.add_argument('--resume', action='store_true', help='Recheck and retain already completed exports')
    parser.add_argument('--pause-file', default='output/mobile-p8-body-smoke.pause',
                        help='If this file exists, exit before starting the next CLI invocation')
    args = parser.parse_args()
    corpus = json.loads(pathlib.Path('output/mobile-p8-body-cell-census.json').read_text())
    audit = json.loads(pathlib.Path('output/mobile-p8-body-source-audit.json').read_text())
    modes = {row['package']: MODES[row['cropAndStrideSha256']] for row in audit['variants']}
    selected = {}
    for row in corpus['variants']:
        key = row['package'] if args.all else (modes[row['package']], row['counts']['atlases'], row['counts']['cells'])
        selected.setdefault(key, row)
    report = pathlib.Path('output/mobile-p8-body-export-smoke.json')
    previous = {row['package']: row for row in json.loads(report.read_text())} if args.resume and report.exists() else {}
    result = []
    for row in selected.values():
        if pathlib.Path(args.pause_file).exists():
            print('Paused before next CLI invocation; resume with --resume.', flush=True)
            break
        output = 'TestOutput/mobile-p8-body-' + row['package'][:12]
        if row['package'] in previous:
            checked = verify(row['path'], output)
            assert checked == previous[row['package']]['reference']
            result.append(previous[row['package']])
            print(row['package'][:12], 'previous export reverified', flush=True)
            continue
        started = time.monotonic()
        process = subprocess.run(['dotnet', args.dll, 'p8-sprites', row['path'], '-o', output], capture_output=True, text=True)
        assert process.returncode == 0, (row['package'], process.stdout, process.stderr)
        elapsed = round(time.monotonic() - started, 3)
        checked = verify(row['path'], output)
        result.append(dict(package=row['package'], output=output, seconds=elapsed, reference=checked))
        report.write_text(json.dumps(result, indent=2))
        print(row['package'][:12], checked['cacheMode'], checked['pngCount'], 'PNGs and complete metadata match exactly', flush=True)


if __name__ == '__main__':
    main()

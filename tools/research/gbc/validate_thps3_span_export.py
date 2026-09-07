"""Verify actual optional THPS3 span-position JSON against original ROM calls."""
from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import subprocess
import time

from thps3_span_position import ROOT, ROM, SHA, sha, original, original_anchor
from validate_thps3_vertical_export import validate as validate_vertical


def validate(rom, path, case):
    checked = validate_vertical(rom, path, case)
    actual = json.loads(path.read_text())
    span = actual['spanPosition']
    assert '5926' in span['coordinatePolicy'] and '58F2' in span['resultPolicy']
    assert len(span['sources']) == 3
    for role, bank, address, offset, length in (
        ('math', 0, 0x12BA, 0x12BA, 158),
        ('spanPosition', 2, 0x58D8, 0x98D8, 141),
        ('lookupTable', 4, 0x4000, 0x10000, 16384)):
        assert next(source for source in span['sources'] if source['role'] == role) == dict(role=role, bank=bank, address=address, romOffset=offset,
                                  bytes=length, sha256=sha(rom[offset:offset+length]))
    if actual['anchor'] is None:
        assert span['status'] == 'noLargerClassAnchor' and span['result'] is None
        checked['spanInstructions'] = 0
        return checked
    search = actual['search']
    anchor, _ = original_anchor(rom, search['a'], search['bc'], search['de'])
    values = (case['x'], case['y'], int.from_bytes(anchor[3:5], 'little'),
              int.from_bytes(anchor[5:7], 'little'), anchor[1], anchor[2])
    expected, count = original(rom, values)
    result = span['result']
    assert span['status'] == 'evaluated'
    for key, value in zip(('worldX', 'worldY', 'anchorX', 'anchorY', 'span', 'orientation'), values):
        assert result[key] == value
    for key in ('magnitudeX', 'magnitudeY', 'negativeX', 'rawAngle', 'orientedAngle', 'tableValue'):
        assert result[key] == expected[key], (key, result[key], expected[key])
    assert result['positionD7C0'] == expected['position']
    assert result['deltaX'] == (values[0] - values[2]) & 65535
    assert result['deltaY'] == (values[1] - 13 - values[3]) & 65535
    if expected['lookupAddress'] is None:
        assert result['lookupSource'] is None
    else:
        address = expected['lookupAddress']
        offset = 0x10000 + address - 0x4000
        assert result['lookupSource'] == dict(role='angleSample', bank=4, address=address,
            romOffset=offset, bytes=1, sha256=sha(rom[offset:offset+1]))
    checked['originalInstructions'] += count
    checked['spanInstructions'] = count
    return checked


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--rom', type=Path, default=ROM)
    parser.add_argument('--cli', type=Path)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--report', type=Path, required=True)
    args = parser.parse_args()
    rom = args.rom.read_bytes(); stamp = args.rom.stat().st_mtime_ns
    assert sha(rom) == SHA
    output = args.output.resolve(); report = args.report.resolve()
    assert output.is_relative_to(ROOT/'TestOutput') and report.is_relative_to(ROOT/'TestOutput')
    assert not report.is_relative_to(output) and not report.exists()
    golden = json.loads((ROOT/'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps3SpanPosition.json').read_text())
    cases = [dict(row['searchInput'], name=f'level-{row["searchInput"]["level"]}-span') for row in golden['verticalCases']]
    vertical = json.loads((ROOT/'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps3VerticalCollision.json').read_text())
    cases.append(dict(vertical['native'][0], name='natural-no-span'))
    binary = args.cli.resolve() if args.cli else None
    identity = dict(sha256=sha(binary.read_bytes()), mtimeNs=binary.stat().st_mtime_ns) if binary else None
    runs = []; checks = []
    for case in cases:
        path = output/(case['name']+'.json')
        if binary:
            assert not path.exists()
            command = ['dotnet', str(binary), 'gbc-collision', str(args.rom.resolve()), '--vertical', '--span-position', '-o', str(path)]
            for key, value in dict(level=case['level'], x=case['x'], y=case['y'],
                **{'active-plane': case['plane'], 'height-reduction': case['heightReduction'], 'max-steps': case['limit']}).items():
                command.extend(['--'+key, str(value)])
            started = time.time()
            completed = subprocess.run(command, cwd=ROOT, capture_output=True, text=True, encoding='utf-8', errors='replace',
                timeout=60, creationflags=subprocess.CREATE_NO_WINDOW if os.name == 'nt' else 0)
            runs.append(dict(command=command, exitCode=completed.returncode, seconds=time.time()-started,
                             stdout=completed.stdout, stderr=completed.stderr))
            assert completed.returncode == 0, (case['name'], completed.stdout, completed.stderr)
        checks.append(validate(rom, path, case))
    assert {path.name for path in output.iterdir()} == {case['name']+'.json' for case in cases}
    assert args.rom.read_bytes() == rom and args.rom.stat().st_mtime_ns == stamp
    if binary:
        assert identity == dict(sha256=sha(binary.read_bytes()), mtimeNs=binary.stat().st_mtime_ns)
    result = dict(passed=True, sourceSha256=SHA, originalsUnchanged=True, application=identity,
        runs=runs, artifacts=checks, totals=dict(files=len(checks), bytes=sum(row['bytes'] for row in checks),
            lookups=sum(row['lookups'] for row in checks), masks=sum(row['masks'] for row in checks),
            originalInstructions=sum(row['originalInstructions'] for row in checks),
            spanInstructions=sum(row['spanInstructions'] for row in checks)))
    report.parent.mkdir(parents=True, exist_ok=True)
    report.write_text(json.dumps(result, indent=2)+'\n', encoding='utf-8')
    print(json.dumps(result['totals']))


if __name__ == '__main__':
    main()

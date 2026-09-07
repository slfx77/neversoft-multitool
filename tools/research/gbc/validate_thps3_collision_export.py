#!/usr/bin/env python3
"""Compare actual gbc-collision JSON exports with direct native capture goldens.

Optional --cli runs the already-built CLI serially for all30 controlled inputs.
No build is performed; expectations come from native TSV/WRAM-derived fixtures.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess

ROOT = Path(__file__).resolve().parents[3]
SHA = '1320a14ccfcd0e36a578620ea943da13655f85ed2a99f31eb96bd43b7bde57ec'


def guard(value, message):
    if not value:
        raise ValueError(message)


def digest(data):
    return hashlib.sha256(data).hexdigest()


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument('rom', type=Path)
    ap.add_argument('--export-root', type=Path, required=True)
    ap.add_argument('--cli', type=Path, help='Already-built CLI executable or managed .dll; requires fresh output files')
    ap.add_argument('--report', type=Path, default=ROOT/'TestOutput/gbc-thps3/collision/production-export-verification.json')
    args = ap.parse_args()
    source = args.rom.resolve(strict=True)
    rom = source.read_bytes()
    guard(digest(rom) == SHA, 'Unverified cartridge')
    export = args.export_root.resolve()
    output = args.report.resolve()
    for path in (export, output):
        guard(path.is_relative_to(ROOT/'TestOutput') and path != ROOT/'TestOutput', 'Artifacts must stay under repository TestOutput')
    guard(not output.is_relative_to(export), 'Verification report must be separate from exports')
    golden = json.loads((ROOT/'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps3CollisionNative.json').read_text())
    samples = golden['controlled']
    if args.cli:
        binary = args.cli.resolve(strict=True)
        prefix = ['dotnet', str(binary)] if binary.suffix.lower() == '.dll' else [str(binary)]
        guard(all(not (export/(sample['id']+'.json')).exists() for sample in samples), 'CLI run requires fresh output files')
        for sample in samples:
            flags = sample['inputFlags']
            values = {'level': sample['level'], 'x': sample['input']['BC'], 'y': sample['input']['DE'],
                'height-reduction': sample['heightReductionD812'], 'active-plane': sample['activePlane'],
                'flag-cc': flags['D7CC'], 'flag-cd': flags['D7CD'], 'flag-ce': flags['D7CE'], 'flag-d1': flags['D7D1']}
            command = prefix + ['gbc-collision', str(source)]
            for name, value in values.items():
                command += ['--'+name, str(value)]
            command += ['-o', str(export/(sample['id']+'.json'))]
            result = subprocess.run(command, cwd=ROOT, capture_output=True, text=True, timeout=60,
                creationflags=subprocess.CREATE_NO_WINDOW if os.name == 'nt' else 0)
            guard(result.returncode == 0, f'CLI failed for {sample["id"]}: {result.stdout} {result.stderr}')
    checks = []
    for sample in samples:
        path = export/(sample['id']+'.json')
        data = path.read_bytes()
        actual = json.loads(data)
        guard(actual['sourceSha256'] == SHA and actual['schemaVersion'] == 1, 'Source identity/schema differs')
        options, query, classified = actual['inputs'], actual['query'], actual['classification']
        guard(options['defaultedOptions'] == [], 'Explicit native state was defaulted')
        for key, expected in {'level': sample['level'], 'mapX': sample['input']['BC'], 'mapY': sample['input']['DE'],
                             'heightReductionD812': sample['heightReductionD812'], 'activePlaneD7D0': sample['activePlane']}.items():
            guard(options[key] == expected, f'Input differs: {key}')
        for name, value in sample['inputFlags'].items():
            guard(options['flags'][name[0].lower()+name[1:]] == value, 'Input flags differ')
        guard(query['bc'] == sample['input']['BC'] and query['de'] == sample['input']['DE']
              and query['lookupX'] == query['bc'] and query['lookupY'] == query['de'], 'Source-owned point or preserved coordinates differ')
        guard(query['maximumLookupX'] == sample['maximumX'] and query['maximumLookupY'] == sample['maximumY'], 'Native lookup caps differ')
        cell = sample['sourceCell']
        for key in ('cellIndex','metatileIndex','quadrant','shape','plane'):
            guard(query[key] == cell[key], f'Source cell differs: {key}')
        raw_source = query['dictionaryWordSource']
        for key, reference in (('romOffset','sourceOffset'), ('bank','sourceBank'), ('address','sourceAddress')):
            guard(raw_source[key] == cell[reference], 'Dictionary source differs')
        guard(raw_source['bytes'] == 2 and raw_source['sha256'] == digest(rom[cell['sourceOffset']:cell['sourceOffset']+2]),
              'Dictionary word extent/hash differs')
        guard(query['mapSource']['descriptorOffset'] == cell['mapDescriptorOffset']
              and query['mapDecodedOffset'] == cell['mapDecodedOffset'], 'Map-stream source differs')
        if sample['kind'] != 'mask':
            guard(query['hl'] == sample['rawReturn']['HL'], 'Native raw HL differs')
            for name in ('A','F','HL'):
                guard(classified[name.lower()] == sample['classified'][name], f'Native classifier {name} differs')
            for name, value in sample['classifiedFlags'].items():
                guard(classified['flags'][name[0].lower()+name[1:]] == value, 'Native classifier sticky state differs')
        else:
            guard(query['hl'] == int.from_bytes(rom[cell['sourceOffset']:cell['sourceOffset']+2], 'little'), 'Direct mask case source word differs')
        if sample['kind'] == 'span':
            for name in ('A','F','BC','DE','HL'):
                guard(actual['anchor'][name.lower()] == sample['returned'][name], f'Native anchor {name} differs')
            guard(actual['anchor']['nativeAnchorBytesHex'] == sample['nativeAnchorBytesHex'], 'Native anchor bytes differ')
        else:
            guard(actual['anchor'] is None, 'Unexpected anchor for filtered/non-span class')
        checks.append(dict(id=sample['id'], path=str(path), bytes=len(data), sha256=digest(data)))
    guard(digest(source.read_bytes()) == SHA, 'Source changed during CLI verification')
    result = dict(validationPassed=True, sourceSha256=SHA, files=len(checks), nativeRawQueries=29,
        nativeClassifierReturns=29, nativeAnchorReturns=12, directMaskCaseSourceQueries=1, artifacts=checks)
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(result, indent=2)+'\n')
    print(json.dumps({key: value for key, value in result.items() if key != 'artifacts'}))


if __name__ == '__main__':
    main()

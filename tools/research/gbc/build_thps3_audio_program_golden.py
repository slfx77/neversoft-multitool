"""Portable wrapper expectations from retained original CPU output and raw native pairs.

No arithmetic model or production implementation generates expected values.
"""
from __future__ import annotations

import argparse
from collections import Counter
import csv
import io
import json
from pathlib import Path

from thps3_audio import ROOT, SHA, require, sha
from validate_audio_events_export import write_report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, default=ROOT/'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps3AudioProgram.json')
    args = parser.parse_args()
    protected = {}

    def read(path):
        path = path.resolve(strict=True)
        raw = path.read_bytes()
        require(len(raw) <= 32 * 1024 * 1024, 'Fixture input bound exceeded')
        stat = path.stat()
        protected[path] = (stat.st_size, stat.st_mtime_ns, sha(raw))
        return raw

    report = json.loads(read(ROOT/'TestOutput/gbc-thps3-sequences-3d/wrapper-model-validation.json'))
    require(report['matched'] and report['romSha256'] == SHA, 'Original/arithmetic comparison not established')
    supported = {0x2196, 0x21B8, 0x21C6, 0x21EA, 0x2227, 0x223B, 0x224A, 0x2259, 0x22B2}
    source = []
    for row in report['cases']:
        if row['entry'] not in supported:
            continue
        case = {key: row[key] for key in ('label', 'entry', 'bank', 'beforeHex', 'hardware', 'inputRegisters',
                                          'afterHex', 'afterBank', 'hardwareAfter', 'writes', 'interruptActions',
                                          'originalInstructions')}
        calls = row['driverCalls']
        case['driverCalls'] = [dict(bank=call['bank'], entry=call['entry'], beforeHex=call['beforeHex'],
                                   selector=call['selector'] if call['entry'] in (0x4000, 0x4003) else None,
                                   afterHex=calls[index + 1]['beforeHex'] if index + 1 < len(calls) else row['afterHex'][:222])
                               for index, call in enumerate(calls)]
        source.append(case)
    native = []
    timers = []
    exclusions = []
    rejected = []
    native_scope_counts = {}
    for name in ('thps3-audio-wrapper-01', 'thps3-audio-wrapper-02', 'thps3-audio-wrapper-03'):
        directory = ROOT/'TestOutput/gbc-bizhawk'/name
        manifest = json.loads(read(directory/'run.json'))
        comparison = json.loads(read(directory/'wrapper-source-comparison.json'))
        require(manifest['probeCompleted'] and manifest['originalsUnchanged'] and manifest['allOperationsPaired']
                and manifest['intervention'] is None and comparison['matched'], 'Native comparison is incomplete')
        def table(filename):
            return list(csv.DictReader(io.StringIO(read(directory/filename).decode()), delimiter='\t'))
        states, writes, inputs = table('states.tsv'), table('writes.tsv'), table('inputs.tsv')
        before = {int(row['operation']): row for row in states if row['kind'] == 'before'}
        after = {int(row['operation']): row for row in states if row['kind'] == 'after'}
        native_scope_counts[name] = len(before)
        for excluded in comparison['excludedOperations']:
            exclusions.append(dict(directory=name, **excluded))
            first = before[excluded['operation']]
            if 'targetAddress' in excluded and first['phase'] in ('Drain', 'Switch'):
                raw = bytes.fromhex(first['AFBCDEHL_hex'])
                rejected.append(dict(directory=name, operation=excluded['operation'], entry=int(first['PC'], 16),
                                     beforeHex=first['state_hex'] + first['context_hex'], bank=int(first['bank'], 16),
                                     hardware=[int(first[key], 16) for key in ('nr51_hex', 'ie_hex', 'if_hex')],
                                     inputRegisters=[raw[2], raw[3], raw[4], raw[5], raw[6], raw[7], 0, raw[0]],
                                     sourcePc=excluded['sourcePc'], targetAddress=excluded['targetAddress'],
                                     sourceWriteValue=excluded['sourceWriteValue']))
        for result in comparison['results']:
            require(result['matched'], 'Native result contains a mismatch')
            first, last = before[result['operation']], after[result['operation']]
            start, end = int(first['event']), int(last['event'])
            phase = first['phase']
            events = [row for row in writes if start < int(row['event']) < end]
            native_writes = [[int(row['PC'], 16), int(row['register'], 16), int(row['A_before_write'], 16)] for row in events]
            common = dict(directory=name, operation=result['operation'], phase=phase, frame=int(first['frame']),
                          beforeHex=first['state_hex'] + first['context_hex'], afterHex=last['state_hex'] + last['context_hex'],
                          bank=int(first['bank'], 16), afterBank=int(last['bank'], 16))
            if phase == 'Timer' and bytes.fromhex(first['context_hex'])[3] != 0:
                timers.append(dict(**common, writes=[row for row in native_writes if 0xFF10 <= row[1] <= 0xFF26 or 0xFF30 <= row[1] <= 0xFF3F]))
            if phase not in ('Select', 'Append', 'Drain', 'Switch'):
                continue
            raw = bytes.fromhex(first['AFBCDEHL_hex'])
            row = dict(**common, entry=int(first['PC'], 16),
                       inputRegisters=[raw[2], raw[3], raw[4], raw[5], raw[6], raw[7], 0, raw[0]],
                       hardware=[int(first[key], 16) for key in ('nr51_hex', 'ie_hex', 'if_hex')],
                       hardwareAfter=[int(last[key], 16) for key in ('nr51_hex', 'ie_hex', 'if_hex')],
                       writes=native_writes,
                       interruptActions=[dict(pc=int(item['PC'], 16), kind=item['kind'],
                                              afterWrites=sum(int(write['event']) < int(item['event']) for write in events))
                                         for item in inputs if start < int(item['event']) < end and item['kind'] in ('DI', 'EI')])
            native.append(row)
    require(len(source) == 2488 and len(native) == 737 and len(exclusions) == 26 and len(rejected) == 8,
            'Portable source/native census differs')
    for path, expected in protected.items():
        stat = path.stat()
        require((stat.st_size, stat.st_mtime_ns, sha(path.read_bytes())) == expected, 'Input changed during fixture build')
    golden = dict(schemaVersion=1, romSha256=SHA,
                  scope='Explicit original wrapper operations over all154 bytes and current hardware. '
                        'Source cases are original SM83 outputs; native cases are uninterrupted raw pairs. '
                        'DI/EI remain untimed actions. Native startup zero-pointer MBC writes and interrupted parents are excluded.',
                  sourceCases=source, nativeCases=native, nativeStreamTimers=timers,
                  excludedNativeScopes=exclusions, rejectedNativeBoundaries=rejected,
                  nativeScopeCounts=native_scope_counts,
                  sourcePhaseCounts=dict(Counter(row['label'].split('/')[0] for row in source)),
                  inputHashes={str(path.relative_to(ROOT)): identity[2] for path, identity in protected.items()})
    write_report(args.output, golden, protected)
    raw = args.output.read_bytes()
    print(json.dumps(dict(bytes=len(raw), sha256=sha(raw), sourceCases=len(source), nativeCases=len(native),
                          nativeStreamTimers=len(timers), exclusions=len(exclusions), rejected=len(rejected))))


if __name__ == '__main__':
    main()

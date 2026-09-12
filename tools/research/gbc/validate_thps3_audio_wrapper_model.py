"""Original-source wrapper boundaries against independently expressed arithmetic.

Source cases supply explicit retained native inputs. They are branch/ordering
checks, not an invented cold state, hardware clock, or native gameplay reachability.
"""
from __future__ import annotations

import argparse
from collections import Counter
import csv
import io
import itertools
import json
from pathlib import Path

from thps3_audio import DEFAULT_ROM, ROOT, SHA, require, sha
from thps3_audio_wrapper import source_case
from thps3_audio_wrapper_model import Model
from validate_audio_events_export import write_report


def registers(a=0, b=0, c=0):
    return [b, c, 0x32, 0x76, 0xC9, 0x7F, 0, a]


def queue_state(state, count=0, ready=1, paused=0, selector=255, enables=(1, 1), records=()):
    state = bytearray(state)
    context = bytearray((index * 37 + 19) & 255 for index in range(43))
    context[:3] = bytes((*enables, selector))
    context[3] = state[114]
    context[4] = paused
    context[7] = ready
    context[8] = count
    context[9:11] = (0xC97F + 2 * count).to_bytes(2, 'little')
    for index, (command, value) in enumerate(records):
        context[11 + 2 * index:13 + 2 * index] = bytes((value, command))
    state[111:] = context
    return bytes(state)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--rom', type=Path, default=DEFAULT_ROM)
    parser.add_argument('--native', type=Path, action='append')
    parser.add_argument('--output', type=Path, default=ROOT/'TestOutput/gbc-thps3-sequences-3d/wrapper-model-validation.json')
    args = parser.parse_args()
    protected = {}

    def read(path):
        path = path.resolve(strict=True)
        raw = path.read_bytes()
        require(len(raw) <= 32 * 1024 * 1024, 'Research input bound exceeded')
        stat = path.stat()
        protected[path] = (stat.st_size, stat.st_mtime_ns, sha(raw))
        return raw

    rom = read(args.rom)
    require(len(rom) == 1048576 and sha(rom) == SHA, 'Unverified cartridge')
    native_dirs = args.native or [ROOT/'TestOutput/gbc-bizhawk/thps3-audio-wrapper-01',
                                 ROOT/'TestOutput/gbc-bizhawk/thps3-audio-wrapper-02',
                                 ROOT/'TestOutput/gbc-bizhawk/thps3-audio-wrapper-03']
    native = []
    seeds = {}
    for directory in native_dirs:
        manifest = json.loads(read(directory/'run.json'))
        require(manifest['probeCompleted'] and manifest['originalsUnchanged'] and manifest['allOperationsPaired']
                and manifest['intervention'] is None, 'Native input was not completed and paired')
        parsed = {}
        comparison = json.loads(read(directory/'wrapper-source-comparison.json'))
        require(comparison['matched'], 'Native original-source comparison contains mismatches')
        parsed['sourceExclusions'] = {str(r['operation']): r for r in comparison['excludedOperations']}
        for name in ('states.tsv', 'writes.tsv', 'inputs.tsv'):
            parsed[name] = list(csv.DictReader(io.StringIO(read(directory/name).decode()), delimiter='\t'))
        native.append((directory, parsed))
        for row in parsed['states.tsv']:
            if row['kind'] == 'before' and row['phase'] == 'Drain':
                mode = int(row['context_hex'][6:8], 16)
                seeds.setdefault(mode, bytes.fromhex(row['state_hex'] + row['context_hex']))
    require(set(seeds) == {0, 128}, 'Both driver seed profiles are required')
    cases = []
    counts = Counter()

    def check(label, state, entry, bank, regs=None, hardware=(0xBB, 1, 0xE0)):
        expected, _ = source_case(rom, label, state, entry, bank, regs, hardware)
        actual = Model(rom, state, bank, hardware)
        disposition = actual.run(entry, regs)
        require(actual.s.hex() == expected['afterHex'], f'{label}: full154 state differs')
        require(actual.writes == expected['writes'], f'{label}: source write order differs')
        require(actual.bank == expected['afterBank'], f'{label}: mapper result differs')
        require(actual.hardware == expected['hardwareAfter'], f'{label}: hardware result differs')
        require(actual.actions == expected['interruptActions'], f'{label}: untimed DI/EI write ordering differs')
        # E is only an input to primary/secondary; an update retains arbitrary CPU E.
        def calls(rows):
            return [(row['bank'], row['entry'], row['beforeHex'],
                     row['selector'] if row['entry'] in (0x4000, 0x4003) else None) for row in rows]
        require(calls(actual.driver_calls) == calls(expected['driverCalls']), f'{label}: nested driver boundary differs')
        expected['modelDisposition'] = disposition
        expected['modelInterruptActions'] = actual.actions
        cases.append(expected)
        counts[label.split('/')[0]] += 1

    for mode, seed in seeds.items():
        bank = 0x3D if mode else 0x3F
        for selector, enables, same, count in itertools.product(range(43), ((0, 0), (0, 1), (1, 0), (1, 1)), (False, True), (0, 15, 16)):
            state = queue_state(seed, count=count, enables=enables, selector=selector if same else 255)
            check(f'select/{mode}/{selector}/{enables}/{same}/{count}', state, 0x21EA, bank, registers(a=selector))
        for count, command in itertools.product((0, 15, 16), (0, 1, 2, 3, 4, 128, 129)):
            check(f'append/{mode}/{count}/{command}', queue_state(seed, count=count),
                  0x21C6, bank, registers(b=command, c=0xA7))
        for entry, count in itertools.product((0x2227, 0x223B, 0x224A), (0, 15, 16)):
            check(f'control/{mode}/{entry}/{count}', queue_state(seed, count=count, selector=7), entry, bank)
        check(f'initialize/{mode}', queue_state(seed, count=15, paused=1), 0x2196, bank)
        check(f'reset/{mode}', queue_state(seed, count=16, ready=0xFF, paused=1), 0x21B8, bank)
        for command, nr51, ie, interrupt_flags in itertools.product((0, 128), (0, 0xBB, 255), (0, 1, 5, 255), (0, 0xE0, 0xE4, 255)):
            check(f'switch/{mode}/{command}/{nr51}/{ie}/{interrupt_flags}', queue_state(seed),
                  0x22B2, bank, registers(b=command), (nr51, ie, interrupt_flags))
        for entry, paused in itertools.product((0x22FA, 0x2309, 0x232B), (0, 1, 255)):
            check(f'dispatch/{mode}/{entry}/{paused}', queue_state(seed, paused=paused), entry, bank)
        requests = [[], [(3, 0)], [(4, 0)], [(2, 0)], [(3, 0), (2, 0)], [(3, 0), (4, 0)],
                    [(0, 1)], [(1, 2)], [(128, 1)], [(129, 0)], [(129, 31)],
                    [(128, 1), (129, 0), (3, 0), (0, 1), (1, 2), (3, 0), (4, 0)],
                    [(0, 1), (128, 1), (0, 2), (128, 13)], [(3, 0), (4, 0)] * 8]
        for index, records in enumerate(requests):
            for ready, paused in itertools.product((0, 1, 255), (0, 1)):
                state = queue_state(seed, count=len(records), records=records, ready=ready, paused=paused)
                # A drain owns mapping even when the caller enters from a game bank.
                check(f'drain/{mode}/{index}/{ready}/{paused}', state, 0x2259, 2)
    for ie, interrupt_flags in itertools.product((0, 1, 5, 255), (0, 0xE0, 0xE4, 255)):
        check(f'disable/{ie}/{interrupt_flags}', seeds[128], 0x22A5, 0x3D, hardware=(0xBB, ie, interrupt_flags))

    native_results = []
    exclusions = []
    native_phases = {'Select', 'Append', 'Drain', 'Switch'}
    for directory, parsed in native:
        before = {r['operation']: r for r in parsed['states.tsv'] if r['kind'] == 'before'}
        after = {r['operation']: r for r in parsed['states.tsv'] if r['kind'] == 'after'}
        for identifier, first in before.items():
            if first['phase'] not in native_phases:
                continue
            if identifier in parsed['sourceExclusions']:
                exclusions.append(dict(directory=directory.name, operation=identifier,
                                       sourceExclusion=parsed['sourceExclusions'][identifier]))
                continue
            last = after[identifier]
            start, end = int(first['event']), int(last['event'])
            nested = [r for r in parsed['inputs.tsv'] if start < int(r['event']) < end]
            interrupts = [r for r in nested if r['kind'] == 'InterruptVector']
            if interrupts:
                exclusions.append(dict(directory=directory.name, operation=identifier, interrupts=interrupts))
                continue
            raw = bytes.fromhex(first['AFBCDEHL_hex'])
            regs = [raw[2], raw[3], raw[4], raw[5], raw[6], raw[7], 0, raw[0]]
            hardware = [int(first[name], 16) for name in ('nr51_hex', 'ie_hex', 'if_hex')]
            state = bytes.fromhex(first['state_hex'] + first['context_hex'])
            model = Model(rom, state, int(first['bank'], 16), hardware)
            model.run(int(first['PC'], 16), regs)
            expected = [(int(r['PC'], 16), int(r['register'], 16), int(r['A_before_write'], 16))
                        for r in parsed['writes.tsv'] if start < int(r['event']) < end]
            label = f'{directory.name}/{identifier}/{first["phase"]}'
            require(model.s.hex() == last['state_hex'] + last['context_hex'], f'{label}: native full154 differs')
            require(model.writes == expected, f'{label}: native hardware write sequence differs')
            actions = [dict(pc=int(r['PC'], 16), kind=r['kind'],
                            afterWrites=sum(start < int(w['event']) < int(r['event']) for w in parsed['writes.tsv']))
                       for r in nested if r['kind'] in ('DI', 'EI')]
            require(model.actions == actions, f'{label}: native untimed DI/EI write ordering differs')
            require(model.bank == int(last['bank'], 16), f'{label}: native bank differs')
            require(model.hardware == [int(last[name], 16) for name in ('nr51_hex', 'ie_hex', 'if_hex')],
                    f'{label}: native hardware result differs')
            native_results.append(dict(directory=directory.name, operation=int(identifier), phase=first['phase'],
                                       full154BytesMatched=True, registerWrites=len(expected),
                                       modeBefore=state[114], modeAfter=model.s[114]))
    for path, expected in protected.items():
        stat = path.stat()
        require((stat.st_size, stat.st_mtime_ns, sha(path.read_bytes())) == expected, 'Input changed during validation')
    report = dict(schemaVersion=1, romSha256=SHA, matched=True, originalsUnchanged=True, sourceCaseCounts=dict(counts),
                  sourceCases=len(cases), sourceInstructions=sum(c['originalInstructions'] for c in cases),
                  sourceWrites=sum(len(c['writes']) for c in cases), nativeCases=len(native_results),
                  nativePhaseCounts=dict(Counter(r['phase'] for r in native_results)),
                  nativeModeChanges=[r for r in native_results if r['modeBefore'] != r['modeAfter']],
                  scope='Full154 arithmetic, ordered hardware/mapper writes and explicit nested driver state boundaries. '
                        'Original-source outputs provide expectations; explicit retained native seeds and branch inputs '
                        'are not startup defaults, a clock, APU output or gameplay reachability claims.',
                  cases=cases, nativeResults=native_results, nativeExclusions=exclusions,
                  inputHashes={str(p.relative_to(ROOT)): identity[2] for p, identity in protected.items()})
    write_report(args.output, report, protected)
    print(json.dumps({k: report[k] for k in ('matched', 'sourceCaseCounts', 'sourceCases', 'sourceInstructions', 'sourceWrites',
                                          'nativeCases', 'nativePhaseCounts', 'nativeModeChanges')}))


if __name__ == '__main__':
    main()

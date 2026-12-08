"""Materialize portable full timer cases from retained native/source evidence."""
from __future__ import annotations

import argparse
from bisect import bisect_left, bisect_right
import csv
import io
import json
from pathlib import Path

from thps3_audio import DEFAULT_ROM, ROOT, SHA, require, sha
from thps3_audio_program_observer import hardware
from thps3_audio_timer_observer import observer
from validate_audio_events_export import write_report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--golden', type=Path, default=ROOT / 'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps3AudioTimer.json')
    args = parser.parse_args()
    protected = {}

    def read(path):
        path = path.resolve(strict=True)
        stat = path.stat()
        require(stat.st_size < 32 * 1024 * 1024, 'Golden input bound exceeded')
        raw = path.read_bytes()
        protected[path] = (stat.st_size, stat.st_mtime_ns, sha(raw))
        return raw

    rom = read(DEFAULT_ROM)
    require(sha(rom) == SHA, 'Unverified cartridge')
    evidence = ROOT / 'TestOutput/gbc-thps3-timer-bus-01'
    proof_raw = read(evidence / 'timer-full-bus-proof.json')
    proof = json.loads(proof_raw)
    require(proof['matched'] and proof['native']['cases'] == 1413, 'Full timer proof incomplete')
    candidates_raw = read(evidence / 'timer-contract-candidates.json')
    require(sha(candidates_raw) == proof['fixture']['sha256'], 'Portable candidate identity differs')
    candidates = json.loads(candidates_raw)
    cases = []
    instructions = writes = stat_reads = 0

    def append(name, kind, state, bank, ordinal, request, native_after=None):
        nonlocal instructions, writes, stat_reads
        cpu = observer(rom, state, bank, ordinal, request)
        expected = cpu.operation(0)
        if native_after is not None:
            require(cpu.state().hex() == native_after, 'Native full state differs while materializing')
        cases.append(dict(name=name, kind=kind, initialStateHex=state.hex(), mappedBank=bank,
                          writeOrdinal=ordinal, request=request, expected=expected))
        instructions += cpu.executed
        writes += len(cpu.events)
        stat_reads += len(request['statReadValues'])

    for capture in ('thps3-audio-wrapper-01', 'thps3-audio-wrapper-02', 'thps3-audio-wrapper-03'):
        directory = ROOT / 'TestOutput/gbc-bizhawk' / capture

        def rows(name):
            raw = read(directory / name)
            key = str((directory / name).relative_to(ROOT))
            require(sha(raw) == proof['immutableInputHashes'][key], 'Native proof input identity changed')
            return list(csv.DictReader(io.StringIO(raw.decode()), delimiter='\t'))

        states, inputs = rows('states.tsv'), rows('inputs.tsv')
        before = {int(row['operation']): row for row in states if row['kind'] == 'before'}
        after = {int(row['operation']): row for row in states if row['kind'] == 'after'}
        events = [int(row['event']) for row in inputs]
        for selected in (row for row in proof['nativeResults'] if row['capture'] == capture):
            identifier = selected['operation']
            first, last = before[identifier], after[identifier]
            observed = inputs[bisect_right(events, int(first['event'])):bisect_left(events, int(last['event']))]
            require(all(row['kind'] == 'ReadValue' and row['register'] == 'FF41' for row in observed),
                    'Selected timer includes unowned hardware/interleaving')
            request = dict(operation='timer', bankShadow=int(first['bank'], 16),
                           statReadValues=[int(row['A_hex'], 16) for row in observed],
                           hardware=hardware([int(first[field], 16) for field in ('nr51_hex', 'ie_hex', 'if_hex')]))
            append(f'{capture}-Timer-{identifier}', 'native', bytes.fromhex(first['state_hex'] + first['context_hex']),
                   int(first['bank'], 16), int(first['write_ordinal']), request, last['state_hex'] + last['context_hex'])
    native_cases = len(cases)
    for case in candidates['cases']:
        if 'nativeEvidence' in case:
            continue
        request = dict(operation='timer', bankShadow=case['bankShadow'], statReadValues=case['statReadValues'],
                       hardware=hardware([case['nr51'], 0xA5, 0xE1]))
        append(case['name'], 'source', bytes.fromhex(case['beforeStateHex']), case['mappedBank'],
               case['writeOrdinal'], request)

    startup = json.loads(read(ROOT / 'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps3AudioStartup.json'))
    sequence = startup['continuousProgram']
    state = bytes.fromhex(sequence[0]['beforeHex'])
    bank, ordinal = sequence[0]['bank'], 200
    initial = state
    requests = []
    for row in sequence:
        request = dict(operation='drain' if row['entry'] == 0x2259 else 'append', hardware=hardware(row['hardware']))
        if request['operation'] == 'append':
            request.update(command=row['inputRegisters'][0], value=row['inputRegisters'][1])
        requests.append(request)
    results = []
    for index in range(6):
        if index == 3:
            requests.append(dict(operation='timer', bankShadow=bank, statReadValues=[0, 3, 2, 1], hardware=current_hardware))
        elif index == 4:
            requests.append(dict(operation='append', command=129, value=5, hardware=current_hardware))
        elif index == 5:
            requests.append(dict(operation='drain', hardware=current_hardware))
        request = requests[index]
        cpu = observer(rom, state, bank, ordinal, request)
        result = cpu.operation(index)
        results.append(result)
        state, bank, ordinal = cpu.state(), cpu.bank, result['after']['writeOrdinal']
        current_hardware = result['hardwareAfter']
    require(sum(len(row['cartridgeControlWrites']) for row in results) >= 2
            and len(results[3]['writes']) == 27 and len(results[5]['interruptActions']) == 2,
            'Continuous cartridge/timer/later-action coverage changed: '
            + str([(len(row['writes']), len(row['cartridgeControlWrites']), len(row['interruptActions'])) for row in results]))
    output = args.output.resolve()
    golden = args.golden.resolve()
    require(output.is_relative_to((ROOT / 'TestOutput').resolve()) and not output.exists()
            and golden.parent == (ROOT / 'tests/NeversoftMultitool.Tests/GoldenFiles').resolve()
            and not golden.exists(), 'Use fresh owned golden and evidence destinations')
    output.mkdir(parents=True)
    (output / '.keep').write_text('Retain timer golden provenance and continuous original bus proof.\n')
    fixture = dict(schemaVersion=1, romSha256=SHA,
                   nativeMappingPolicy='Native bank column observes FF8B. Actual entry mapping is declared equal to it for replay, not independently native-captured; divergent source cases are separate.',
                   interruptPolicy='EI0998 is untimed original-source evidence. Native captures stop before RETI0A0C; no IME, completion or nested schedule is inferred.',
                   sourceProofSha256=sha(proof_raw), nativeCases=native_cases, sourceCases=len(cases) - native_cases,
                   cases=cases, continuousProgram=dict(initialStateHex=initial.hex(), mappedBank=sequence[0]['bank'],
                                                       writeOrdinal=200, operations=requests, expected=results))
    for path, expected in protected.items():
        stat = path.stat()
        require((stat.st_size, stat.st_mtime_ns, sha(path.read_bytes())) == expected, 'Golden source input changed')
    write_report(golden, fixture, protected)
    report = dict(matched=True, nativeCases=native_cases, sourceCases=len(cases) - native_cases,
                  originalInstructions=instructions, busWrites=writes, statReads=stat_reads,
                  continuousOperations=len(results), continuousFinalOrdinal=ordinal,
                  continuousInterruptActions=[action for row in results for action in row['interruptActions']],
                  goldenBytes=golden.stat().st_size, goldenSha256=sha(golden.read_bytes()),
                  originalsUnchanged=True, sourceHashes={str(path): value[2] for path, value in protected.items()})
    write_report(output / 'timer-golden-proof.json', report, protected)
    print(json.dumps({key: value for key, value in report.items() if key != 'sourceHashes'}))


if __name__ == '__main__':
    main()

"""Actual timer CLI verification against original instructions and retained inputs."""
from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import subprocess

from thps3_audio import DEFAULT_ROM, ROOT, SHA, require, sha
from thps3_audio_timer_observer import observer, requests
from validate_audio_events_export import write_report
from validate_thps3_audio_program_export import validate


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dll', type=Path, required=True)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--rom', type=Path, default=DEFAULT_ROM)
    args = parser.parse_args()
    root = args.output.resolve()
    require(root.is_relative_to((ROOT / 'TestOutput').resolve()) and not root.exists(), 'Use a fresh retained output root')
    root.mkdir(parents=True)
    (root / '.keep').write_text('Retain complete timer CLI original/native verification and immutable prepared inputs.\n')
    prepared = root / 'inputs'
    prepared.mkdir()
    tracked = {}

    def identity(path):
        stat = path.stat()
        return stat.st_size, stat.st_mtime_ns, sha(path.read_bytes())

    def read(path):
        path = path.resolve(strict=True)
        tracked[path] = identity(path)
        require(tracked[path][0] < 32 * 1024 * 1024, 'Actual verifier input exceeded bound')
        return path.read_bytes()

    dll = args.dll.resolve(strict=True)
    rom_path = args.rom.resolve(strict=True)
    read(dll)
    rom = read(rom_path)
    require(len(rom) == 1048576 and sha(rom) == SHA, 'Unverified cartridge')
    golden = json.loads(read(ROOT / 'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps3AudioTimer.json'))
    plans = []

    def prepare(name, state, bank, calls, ordinal=0, expected_exit=0, native=False):
        state_path = prepared / (name + '-state.bin')
        calls_path = prepared / (name + '-operations.json')
        state_path.write_bytes(state)
        calls_path.write_text(json.dumps(dict(schemaVersion=1, operations=calls), separators=(',', ':')) + '\n')
        read(state_path)
        read(calls_path)
        plans.append(dict(name=name, state=state_path, bank=bank, operations=calls_path,
                          ordinal=ordinal, expectedExit=expected_exit, native=native))

    for disposition in ('Transfer', 'FinalTransfer', 'Exhausted'):
        sample = next(row for row in golden['cases'] if row['kind'] == 'native'
                      and row['expected']['timer']['disposition'] == disposition)
        prepare('native-' + disposition.lower(), bytes.fromhex(sample['initialStateHex']), sample['mappedBank'],
                [sample['request']], sample['writeOrdinal'], native=True)
    for name, label in (('stream-0-block-0', 'source-divergent-mapping'),
                        ('disabled-unread-invalid-source-map-63', 'source-disabled-unread-fields'),
                        ('maximum-256-explicit-stat-reads', 'source-maximum-stat-reads'),
                        ('maximum-final-bus-ordinal', 'source-maximum-ordinal')):
        sample = next(row for row in golden['cases'] if row['name'] == name)
        prepare(label, bytes.fromhex(sample['initialStateHex']), sample['mappedBank'], [sample['request']], sample['writeOrdinal'])
    continuous = golden['continuousProgram']
    prepare('startup-timer-later-driver', bytes.fromhex(continuous['initialStateHex']), continuous['mappedBank'],
            continuous['operations'], continuous['writeOrdinal'])
    previous = ROOT / 'TestOutput/gbc-audio-program-cli-01/inputs'
    for name, bank, ordinal in (('warm-both-drivers', 0x3D, 200), ('native-forward-switch', 0x3F, 100)):
        state = read(previous / (name + '-state.bin'))
        calls = requests(read(previous / (name + '-operations.json')))
        prepare('previous-' + name, state, bank, calls, ordinal)

    final = next(row for row in golden['cases'] if row['name'] == 'stream-0-block-0')
    state, bank = bytes.fromhex(final['initialStateHex']), final['mappedBank']
    call = final['request']
    prepare('missing-stat-rejected', state, bank, [{key: value for key, value in call.items() if key != 'statReadValues'}], expected_exit=1)
    prepare('active-shadow-rejected', state, bank, [dict(call, bankShadow=255)], expected_exit=1)
    prepare('late-polling-rejected', state, bank,
            [dict(operation='resetQueue', hardware=call['hardware']), dict(call, statReadValues=[3, 2])], expected_exit=1)
    prepare('unused-stat-rejected', state, bank, [dict(call, statReadValues=[1, 0, 1])], expected_exit=1)
    prepare('ordinal-rejected', state, bank, [call], (1 << 64) - 28, expected_exit=1)

    # Generate a complete valid original prefix crossing the output cap. Timer
    # requests stay explicit; a finished stream is re-requested and drained by
    # literal operations rather than replaced through a fabricated state merge.
    state = bytes.fromhex(continuous['initialStateHex'])
    bank, ordinal = continuous['mappedBank'], 0
    bounded = []
    pending = list(continuous['operations'][:3])
    instructions = cartridge_count = timer_count = 0
    current_hardware = pending[0]['hardware']
    for index in range(3600):
        if pending:
            request = pending.pop(0)
        elif state[103] | state[104] << 8:
            request = dict(operation='timer', bankShadow=bank, statReadValues=[1, 0], hardware=current_hardware)
        else:
            request = dict(operation='append', command=129, value=6, hardware=current_hardware)
            pending.append(dict(operation='drain', hardware=current_hardware))
        cpu = observer(rom, state, bank, ordinal, request)
        result = cpu.operation(index)
        bounded.append(request)
        state, bank, ordinal = cpu.state(), cpu.bank, result['after']['writeOrdinal']
        current_hardware = result['hardwareAfter']
        instructions += cpu.executed
        cartridge_count += len(result['cartridgeControlWrites'])
        timer_count += request['operation'] == 'timer'
        if ordinal > 65536:
            break
    require(ordinal > 65536 and len(bounded) <= 3600 and timer_count > 2000, 'Original cumulative timer proof did not reach its bound')
    bound_proof = dict(operations=len(bounded), originalInstructions=instructions, busWrites=ordinal,
                      cartridgeControlWrites=cartridge_count, explicitTimerOperations=timer_count)
    prepare('cumulative-bus-bound-rejected', bytes.fromhex(continuous['initialStateHex']), continuous['mappedBank'],
            bounded, expected_exit=1)
    write_report(root / 'original-cumulative-bound-proof.json', bound_proof, tracked)

    results = []

    def invoke(plan, destination):
        command = ['dotnet', str(dll), 'gbc-audio-program', str(rom_path), '--state', str(plan['state']),
                   '--mapped-bank', str(plan['bank']), '--operations', str(plan['operations']),
                   '--write-ordinal', str(plan['ordinal']), '--output', str(destination)]
        actual = subprocess.run(command, capture_output=True, text=True, timeout=120,
                                creationflags=subprocess.CREATE_NO_WINDOW if os.name == 'nt' else 0)
        return command, actual

    for plan in plans:
        output = root / plan['name']
        command, actual = invoke(plan, output)
        (root / (plan['name'] + '-stdout.txt')).write_text(actual.stdout)
        (root / (plan['name'] + '-stderr.txt')).write_text(actual.stderr)
        require(actual.returncode == plan['expectedExit'],
                f'{plan["name"]}: actual CLI exit {actual.returncode}: {actual.stdout} {actual.stderr}')
        result = dict(name=plan['name'], command=command, exitCode=actual.returncode)
        if actual.returncode == 0:
            checked, protected = validate(output, rom_path, plan['state'], plan['operations'], plan['bank'], plan['ordinal'],
                                          observer_type=observer, request_reader=requests)
            write_report(root / (plan['name'] + '-source-validation.json'), checked, protected)
            events = json.loads((output / 'gbc-audio-program.json').read_bytes())['operations']
            result.update(verification={key: checked[key] for key in ('matched', 'artifacts', 'outputBytes', 'operations', 'writes', 'originalInstructions')},
                          cartridgeControlWrites=[row for operation in events for row in operation['cartridgeControlWrites']],
                          interruptActions=[row for operation in events for row in operation['interruptActions']],
                          timerOperations=sum('timer' in operation for operation in events),
                          exactStatReads=sum(len(operation['timer']['statReads']) for operation in events if 'timer' in operation))
            if plan['native']:
                result['nativeMappingPolicy'] = golden['nativeMappingPolicy']
                result['interruptPolicy'] = golden['interruptPolicy']
        else:
            require(not output.exists(), 'Rejected timer program published partial artifacts')
            result['noPartialExport'] = True
            if plan['name'] == 'cumulative-bus-bound-rejected':
                require('bound' in actual.stdout.lower(), 'Cumulative timer program failed for a different reason')
                result['originalValidPrefix'] = bound_proof
        results.append(result)

    plan = plans[0]
    destination = root / 'alias-rejected'
    destination.mkdir()
    alias = destination / 'final-state.bin'
    alias.write_bytes(plan['state'].read_bytes())
    prior = identity(alias)
    command, actual = invoke(plan, destination)
    (root / 'alias-rejected-stdout.txt').write_text(actual.stdout)
    require(actual.returncode == 1 and list(destination.iterdir()) == [alias] and identity(alias) == prior,
            'Alias rejection changed an existing destination')
    results.append(dict(name='alias-rejected', command=command, exitCode=1, preexistingDestinationUnchanged=True))
    for path, expected in tracked.items():
        require(identity(path) == expected, 'An input, prior prepared source or immutable executable changed')
    report = dict(schemaVersion=1, matched=True, originalsUnchanged=True, executable=str(dll), executableSha256=tracked[dll][2],
                  nativeMappingPolicy=golden['nativeMappingPolicy'], interruptPolicy=golden['interruptPolicy'],
                  runs=results, inputHashes={str(path): value[2] for path, value in tracked.items()})
    write_report(root / 'actual-cli-validation.json', report, tracked)
    print(json.dumps(dict(matched=True, successfulExports=sum(row['exitCode'] == 0 for row in results),
                         preservedRejections=sum(row['exitCode'] != 0 for row in results),
                         interruptActions=sum(len(row.get('interruptActions', [])) for row in results),
                         timerOperations=sum(row.get('timerOperations', 0) for row in results),
                         exactStatReads=sum(row.get('exactStatReads', 0) for row in results))))


if __name__ == '__main__':
    main()

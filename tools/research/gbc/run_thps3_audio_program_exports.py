"""Run the actual audio-program CLI and independently verify bounded native/source inputs."""
from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import subprocess

from thps3_audio import DEFAULT_ROM, ROOT, require, sha
from thps3_audio_program_observer import ObservedProgramCpu, hardware
from validate_thps3_audio_program_export import validate
from validate_audio_events_export import write_report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dll', type=Path, required=True)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--rom', type=Path, default=DEFAULT_ROM)
    args = parser.parse_args()
    root = args.output.resolve()
    require(root.is_relative_to((ROOT/'TestOutput').resolve()) and not root.exists(), 'Use a fresh TestOutput run root')
    root.mkdir(parents=True)
    (root/'.keep').write_text('Retain original-instruction verification of actual restored audio-program exports.\n')
    inputs = root/'inputs'
    inputs.mkdir()
    dll = args.dll.resolve(strict=True)
    rom_path = args.rom.resolve(strict=True)
    tracked = {}

    def identity(path):
        stat = path.stat()
        return stat.st_size, stat.st_mtime_ns, sha(path.read_bytes())

    for path in (dll, rom_path):
        tracked[path] = identity(path)
    rom = rom_path.read_bytes()
    golden_path = ROOT/'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps3AudioProgram.json'
    tracked[golden_path] = identity(golden_path)
    golden = json.loads(golden_path.read_bytes())
    native = next(row for row in golden['nativeCases'] if row['phase'] == 'Switch' and row['frame'] == 2494)
    reverse = next(row for row in golden['rejectedNativeBoundaries'] if row['entry'] == 0x22B2)
    plans = []

    def prepare(name, state, bank, requests, ordinal=0, expected_exit=0):
        state_path = inputs/(name + '-state.bin')
        operations_path = inputs/(name + '-operations.json')
        state_path.write_bytes(state)
        operations_path.write_text(json.dumps(dict(schemaVersion=1, operations=requests), indent=2) + '\n')
        tracked[state_path] = identity(state_path)
        tracked[operations_path] = identity(operations_path)
        plans.append(dict(name=name, state=state_path, bank=bank, requests=operations_path,
                          ordinal=ordinal, expectedExit=expected_exit))

    prepare('native-forward-switch', bytes.fromhex(native['beforeHex']), native['bank'],
            [dict(operation='switch', mode='3d', hardware=hardware(native['hardware']))], 100)
    initial = bytes.fromhex(native['afterHex'])
    current, bank, ordinal = initial, native['afterBank'], 200
    current_hw = hardware(native['hardwareAfter'])
    declared = []
    operations = [dict(operation='resetQueue'), dict(operation='append', command=128, value=31), dict(operation='drain'),
        dict(operation='append', command=129, value=6), dict(operation='drain'), dict(operation='pause'), dict(operation='drain'),
        dict(operation='resume'), dict(operation='drain'), dict(operation='stop'), dict(operation='drain'),
        dict(operation='switch', mode='3f'), dict(operation='select', selector=1), dict(operation='drain'),
        dict(operation='pause'), dict(operation='drain'), dict(operation='resume'), dict(operation='drain'),
        dict(operation='append', command=0, value=2), dict(operation='drain'), dict(operation='switch', mode='3d'),
        dict(operation='append', command=129, value=31), dict(operation='drain'),
        dict(operation='append', command=128, value=13), dict(operation='drain')]
    operations += [dict(operation='drain') for _ in range(120)]
    prepared_actions = []
    for index, operation in enumerate(operations):
        row = dict(**operation, hardware=dict(current_hw))
        cpu = ObservedProgramCpu(rom, current, bank, ordinal, row)
        original = cpu.operation(index)
        declared.append(row)
        prepared_actions.extend(original['interruptActions'])
        current, bank, ordinal = cpu.state(), cpu.bank, ordinal + len(cpu.events)
        current_hw = original['hardwareAfter']
    require(prepared_actions and {row['kind'] for row in prepared_actions} == {'Disable', 'Enable'},
            'Warm input program did not exercise original DI/EI actions')
    prepare('warm-both-drivers', initial, native['afterBank'], declared, 200)
    prepare('startup-rejected', bytes.fromhex(reverse['beforeHex']), reverse['bank'],
            [dict(operation='switch', mode='3f', hardware=hardware(reverse['hardware']))], expected_exit=1)
    prepare('late-dispatch-rejected', initial, native['afterBank'],
            [dict(**row, hardware=hardware(native['hardwareAfter'])) for row in
             (dict(operation='resetQueue'), dict(operation='append', command=5, value=0), dict(operation='drain'))], expected_exit=1)
    results = []
    for plan in plans:
        output = root/plan['name']
        command = ['dotnet', str(dll), 'gbc-audio-program', str(rom_path), '--state', str(plan['state']),
                   '--mapped-bank', str(plan['bank']), '--operations', str(plan['requests']),
                   '--write-ordinal', str(plan['ordinal']), '--output', str(output)]
        result = subprocess.run(command, capture_output=True, text=True, timeout=120,
                                creationflags=subprocess.CREATE_NO_WINDOW if os.name == 'nt' else 0)
        (root/(plan['name'] + '-stdout.txt')).write_text(result.stdout)
        (root/(plan['name'] + '-stderr.txt')).write_text(result.stderr)
        require(result.returncode == plan['expectedExit'], f'{plan["name"]}: actual CLI exit {result.returncode}: {result.stdout} {result.stderr}')
        record = dict(name=plan['name'], command=command, exitCode=result.returncode)
        if result.returncode == 0:
            verification, protected = validate(output, rom_path, plan['state'], plan['requests'], plan['bank'], plan['ordinal'])
            write_report(root/(plan['name'] + '-source-validation.json'), verification, protected)
            events = json.loads((output/'gbc-audio-program.json').read_bytes())
            actions = [action for operation in events['operations'] for action in operation['interruptActions']]
            record.update(verification={key: verification[key] for key in ('matched', 'artifacts', 'outputBytes', 'operations', 'writes', 'originalInstructions')},
                          interruptActions=actions)
            if plan['name'] == 'native-forward-switch':
                require((output/'final-state.bin').read_bytes().hex() == native['afterHex'], 'Actual exported native switch state differs')
                actual = events['operations'][0]
                require([[row['instructionAddress'], row['register'], row['value']] for row in actual['writes']] == native['writes'],
                        'Actual exported native switch writes differ')
                record['rawNativePairMatched'] = True
        else:
            require(not output.exists(), 'Rejected operation published an output directory')
            record['noPartialExport'] = True
        results.append(record)
    # A preexisting byte-identical destination must not replace any protected input.
    plan = plans[0]
    output = root/'alias-rejected'
    output.mkdir()
    protected_destination = output/'final-state.bin'
    protected_destination.write_bytes(plan['state'].read_bytes())
    before_destination = identity(protected_destination)
    command = ['dotnet', str(dll), 'gbc-audio-program', str(rom_path), '--state', str(plan['state']),
               '--mapped-bank', str(plan['bank']), '--operations', str(plan['requests']), '--output', str(output)]
    result = subprocess.run(command, capture_output=True, text=True, timeout=120,
                            creationflags=subprocess.CREATE_NO_WINDOW if os.name == 'nt' else 0)
    (root/'alias-rejected-stdout.txt').write_text(result.stdout)
    require(result.returncode == 1 and list(output.iterdir()) == [protected_destination]
            and identity(protected_destination) == before_destination, 'Actual alias rejection altered protected output/input')
    results.append(dict(name='alias-rejected', command=command, exitCode=result.returncode, preexistingDestinationUnchanged=True))
    for path, before in tracked.items():
        require(identity(path) == before, 'An original input or executable changed during actual export verification')
    report = dict(schemaVersion=1, matched=True, originalsUnchanged=True, executable=str(dll), executableSha256=tracked[dll][2],
                  runs=results, inputHashes={str(path): value[2] for path, value in tracked.items()})
    write_report(root/'actual-cli-validation.json', report, tracked)
    print(json.dumps(dict(matched=True, runs=len(results), successfulExports=2, preservedRejections=3,
                          interruptActions=sum(len(row.get('interruptActions', [])) for row in results))))


if __name__ == '__main__':
    main()

"""Actual CLI checks for native startup, prior warm inputs and cumulative bus bounds."""
from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import subprocess

from thps3_audio import DEFAULT_ROM, ROOT, require, sha
from thps3_audio_program_observer import hardware
from thps3_audio_startup_observer import StartupObservedProgramCpu
from validate_audio_events_export import write_report
from validate_thps3_audio_program_export import requests as parse_requests, validate


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dll', type=Path, required=True)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--rom', type=Path, default=DEFAULT_ROM)
    args = parser.parse_args()
    root = args.output.resolve()
    require(root.is_relative_to((ROOT / 'TestOutput').resolve()) and not root.exists(),
            'Use a fresh TestOutput root')
    root.mkdir(parents=True)
    (root / '.keep').write_text('Retain native/source verification of cartridge-control CLI exports.\n')
    inputs = root / 'inputs'
    inputs.mkdir()
    tracked = {}

    def identity(path):
        stat = path.stat()
        return stat.st_size, stat.st_mtime_ns, sha(path.read_bytes())

    def read(path):
        path = path.resolve(strict=True)
        tracked[path] = identity(path)
        return path.read_bytes()

    dll, rom_path = args.dll.resolve(strict=True), args.rom.resolve(strict=True)
    read(dll)
    rom = read(rom_path)
    golden = json.loads(read(ROOT / 'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps3AudioStartup.json'))
    reverse = next(row for row in golden['nativeCases'] if row['phase'] == 'Switch')
    plans = []

    def prepare(name, state, bank, operations, ordinal=0, expected_exit=0):
        state_path, calls_path = inputs / (name + '-state.bin'), inputs / (name + '-operations.json')
        state_path.write_bytes(state)
        calls_path.write_text(json.dumps(dict(schemaVersion=1, operations=operations), indent=2) + '\n')
        read(state_path)
        read(calls_path)
        plans.append(dict(name=name, state=state_path, bank=bank, operations=calls_path,
                          ordinal=ordinal, expectedExit=expected_exit))

    prepare('native-startup-reverse-switch', bytes.fromhex(reverse['beforeHex']), reverse['bank'],
            [dict(operation='switch', mode='3f', hardware=hardware(reverse['hardware']))], 100)
    program = golden['continuousProgram']
    continuous = []
    for row in program:
        call = dict(operation='drain' if row['entry'] == 0x2259 else 'append', hardware=hardware(row['hardware']))
        if call['operation'] == 'append':
            call.update(command=row['inputRegisters'][0], value=row['inputRegisters'][1])
        continuous.append(call)
    prepare('startup-followed-by-stream', bytes.fromhex(program[0]['beforeHex']), program[0]['bank'], continuous, 200)
    # These prior inputs are immutable sources. No expected data is taken from
    # the earlier export directories, and those outputs are never rewritten.
    previous_inputs = ROOT / 'TestOutput/gbc-audio-program-cli-01/inputs'
    for name, bank, ordinal in (('native-forward-switch', 0x3F, 100), ('warm-both-drivers', 0x3D, 200)):
        state = read(previous_inputs / (name + '-state.bin'))
        calls = parse_requests(read(previous_inputs / (name + '-operations.json')))
        prepare('previous-' + name, state, bank, calls, ordinal)
    bad_pointer = bytearray.fromhex(reverse['beforeHex'])
    bad_pointer[0x5F] = 1
    prepare('pointer0001-rejected', bad_pointer, reverse['bank'],
            [dict(operation='switch', mode='3f', hardware=hardware(reverse['hardware']))], expected_exit=1)
    prepare('ordinal-rejected', bytes.fromhex(reverse['beforeHex']), reverse['bank'],
            [dict(operation='switch', mode='3f', hardware=hardware(reverse['hardware']))],
            0xFFFFFFFFFFFFFFFF - 38, expected_exit=1)
    prepare('late-dispatch-rejected', bytes.fromhex(reverse['afterHex']), reverse['afterBank'],
            [dict(**row, hardware=hardware(reverse['hardwareAfter'])) for row in
             (dict(operation='resetQueue'), dict(operation='append', command=5, value=0), dict(operation='drain'))],
            expected_exit=1)
    # Independently execute every full operation until the first prefix over
    # 65,536 bus writes. This proves the rejection is a cumulative output bound,
    # not a malformed selector, pointer, operation or invented hardware schedule.
    current, bank = bytes.fromhex(reverse['beforeHex']), reverse['bank']
    current_hardware = hardware(reverse['hardware'])
    ordinal = instructions = cartridge_count = 0
    bounded = []
    for index in range(3600):
        request = dict(operation='switch', mode='3f' if index % 2 == 0 else '3d', hardware=current_hardware)
        cpu = StartupObservedProgramCpu(rom, current, bank, ordinal, request)
        original = cpu.operation(index)
        bounded.append(request)
        current, bank, current_hardware = cpu.state(), cpu.bank, original['hardwareAfter']
        ordinal += len(cpu.events)
        instructions += cpu.executed
        cartridge_count += len(cpu.observed_cartridge_writes)
        if ordinal > 65536:
            break
    require(len(bounded) == 1725 and ordinal == 65551 and cartridge_count == 1,
            'Original cumulative-bound prefix changed')
    prepare('cumulative-bound-rejected', bytes.fromhex(reverse['beforeHex']), reverse['bank'], bounded, expected_exit=1)
    bound_proof = dict(operations=len(bounded), originalBusWrites=ordinal,
                      originalCartridgeWrites=cartridge_count, originalInstructions=instructions)
    results = []
    for plan in plans:
        output = root / plan['name']
        command = ['dotnet', str(dll), 'gbc-audio-program', str(rom_path), '--state', str(plan['state']),
                   '--mapped-bank', str(plan['bank']), '--operations', str(plan['operations']),
                   '--write-ordinal', str(plan['ordinal']), '--output', str(output)]
        actual = subprocess.run(command, capture_output=True, text=True, timeout=120,
                                creationflags=subprocess.CREATE_NO_WINDOW if os.name == 'nt' else 0)
        (root / (plan['name'] + '-stdout.txt')).write_text(actual.stdout)
        (root / (plan['name'] + '-stderr.txt')).write_text(actual.stderr)
        require(actual.returncode == plan['expectedExit'],
                f'{plan["name"]}: actual CLI returned {actual.returncode}: {actual.stdout} {actual.stderr}')
        record = dict(name=plan['name'], command=command, exitCode=actual.returncode)
        if actual.returncode == 0:
            verification, protected = validate(output, rom_path, plan['state'], plan['operations'],
                plan['bank'], plan['ordinal'], observer_type=StartupObservedProgramCpu)
            write_report(root / (plan['name'] + '-source-validation.json'), verification, protected)
            events = json.loads((output / 'gbc-audio-program.json').read_bytes())['operations']
            controls = [row for event in events for row in event['cartridgeControlWrites']]
            actions = [row for event in events for row in event['interruptActions']]
            record.update(verification={key: verification[key] for key in
                ('matched', 'artifacts', 'outputBytes', 'operations', 'writes', 'originalInstructions')},
                cartridgeControlWrites=controls, interruptActions=actions)
            if plan['name'] == 'native-startup-reverse-switch':
                require((output / 'final-state.bin').read_bytes().hex() == reverse['afterHex'],
                        'Actual reverse-switch final154 differs from raw native pair')
                bus = [dict(ordinal=row['ordinal'], pc=row['instructionAddress'], address=row['register'], value=row['value'])
                       for row in events[0]['writes']]
                bus += [dict(ordinal=row['ordinal'], pc=row['instructionAddress'], address=row['address'], value=row['value'])
                        for row in controls]
                expected = [dict(ordinal=100 + row['ordinal'], pc=row['pc'], address=row['address'], value=row['value'])
                            for row in reverse['writes']]
                require(sorted(bus, key=lambda row: row['ordinal']) == expected,
                        'Actual reverse-switch mixed bus writes differ')
                record['rawNativeStateLdWritesAndCartridgeAddressOrderMatched'] = True
                record['cartridgeValuePolicy'] = 'E0 is original-instruction/read-derived; the native callback supplies no raw value.'
        else:
            require(not output.exists(), 'Rejected program published a partial output directory')
            record['noPartialExport'] = True
            if plan['name'] == 'cumulative-bound-rejected':
                require('bound' in actual.stdout.lower(), 'Actual rejection was not an output bound')
                record['originalValidPrefix'] = bound_proof
        results.append(record)
    plan = plans[0]
    output = root / 'alias-rejected'
    output.mkdir()
    destination = output / 'final-state.bin'
    destination.write_bytes(plan['state'].read_bytes())
    initial_identity = identity(destination)
    command = ['dotnet', str(dll), 'gbc-audio-program', str(rom_path), '--state', str(plan['state']),
               '--mapped-bank', str(plan['bank']), '--operations', str(plan['operations']), '--output', str(output)]
    actual = subprocess.run(command, capture_output=True, text=True, timeout=120,
                            creationflags=subprocess.CREATE_NO_WINDOW if os.name == 'nt' else 0)
    (root / 'alias-rejected-stdout.txt').write_text(actual.stdout)
    require(actual.returncode == 1 and list(output.iterdir()) == [destination]
            and identity(destination) == initial_identity, 'Alias rejection modified the existing destination')
    results.append(dict(name='alias-rejected', command=command, exitCode=1, preexistingDestinationUnchanged=True))
    for path, expected in tracked.items():
        require(identity(path) == expected, 'An original input, prior prepared source or executable changed')
    report = dict(schemaVersion=1, matched=True, originalsUnchanged=True, executable=str(dll), executableSha256=tracked[dll][2],
        valuePolicy='Cartridge effects are separate bus events. E0 is instruction/read-derived, not a raw native callback value.',
        runs=results, inputHashes={str(path): value[2] for path, value in tracked.items()})
    write_report(root / 'actual-cli-validation.json', report, tracked)
    print(json.dumps(dict(matched=True, successfulExports=4, preservedRejections=5,
        cartridgeWrites=sum(len(row.get('cartridgeControlWrites', [])) for row in results),
        interruptActions=sum(len(row.get('interruptActions', [])) for row in results))))


if __name__ == '__main__':
    main()

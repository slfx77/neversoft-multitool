"""Portable startup expectations from exact native pairs and original SM83 calls."""
from __future__ import annotations

import csv
import io
import json
from pathlib import Path

from prove_thps3_audio_startup_control import StartupControlCpu
from thps3_audio import DEFAULT_ROM, ROOT, SHA, require, sha
from validate_audio_events_export import write_report


def main():
    directory = ROOT / 'TestOutput/gbc-bizhawk/thps3-audio-startup-01'
    protected = {}

    def read(path):
        path = path.resolve(strict=True)
        stat = path.stat()
        data = path.read_bytes()
        require(len(data) <= 4 * 1024 * 1024, 'Startup fixture input exceeds bound')
        protected[path] = (stat.st_size, stat.st_mtime_ns, sha(data))
        return data

    rom = read(DEFAULT_ROM)
    require(sha(rom) == SHA, 'Unverified THPS3 ROM')
    proof = json.loads(read(directory / 'startup-native-comparison.json'))
    require(proof['matched'] and proof['uniqueDecPairs'] == 8 and proof['comparedOperations'] == 55,
            'Native startup proof is incomplete')

    def rows(name):
        return list(csv.DictReader(io.StringIO(read(directory / name).decode()), delimiter='\t'))

    states, writes, inputs = rows('states.tsv'), rows('writes.tsv'), rows('inputs.tsv')
    before = {int(row['operation']): row for row in states if row['kind'] == 'before'}
    after = {int(row['operation']): row for row in states if row['kind'] == 'after'}
    native = []
    for result in proof['results']:
        if result['cartridgeWriteInstances'] == 0:
            continue
        first, last = before[result['operation']], after[result['operation']]
        start, end = int(first['event']), int(last['event'])
        bus = []
        for row in writes:
            if start < int(row['event']) < end:
                bus.append(dict(event=int(row['event']), kind='Register', pc=int(row['PC'], 16),
                    codeBank=int(row['bank'], 16) if int(row['PC'], 16) >= 0x4000 else 0,
                    address=int(row['register'], 16), value=int(row['A_before_write'], 16)))
        for pair in proof['decPairs']:
            if start < pair['writeEvent'] < end:
                bus.append(dict(event=pair['writeEvent'], kind='CartridgeControl', pc=0x4541,
                    codeBank=0x3D, address=0, value=pair['instructionDerivedWriteValue']))
        bus.sort(key=lambda row: row['event'])
        actions = [dict(pc=int(row['PC'], 16), kind=row['kind'],
                       afterWrites=sum(write['event'] < int(row['event']) for write in bus))
                   for row in inputs if start < int(row['event']) < end and row['kind'] in ('DI', 'EI')]
        for ordinal, row in enumerate(bus, 1):
            row['ordinal'] = ordinal
            del row['event']
        entry_hardware = [int(first[key], 16) for key in ('nr51_hex', 'ie_hex', 'if_hex')]
        call_hardware = list(entry_hardware)
        observed_reads = [row for row in inputs if start < int(row['event']) < end and row['kind'] == 'ReadValue']
        flag_reads = [int(row['A_hex'], 16) for row in observed_reads if row['register'] == 'FF0F']
        if flag_reads:
            require(len(flag_reads) == 1, 'Expected one explicit IF read for this startup scope')
            call_hardware[2] = flag_reads[0]
        native.append(dict(label=f"native/{result['operation']}/{first['phase']}",
            operation=result['operation'], phase=first['phase'], frame=int(first['frame']),
            entry=int(first['PC'], 16), bank=int(first['bank'], 16), afterBank=int(last['bank'], 16),
            beforeHex=first['state_hex'] + first['context_hex'], afterHex=last['state_hex'] + last['context_hex'],
            hardware=call_hardware, nativeEntryHardware=entry_hardware,
            nativeHardwareReadObservations=observed_reads,
            hardwarePolicy='Operation hardware contains explicit source read inputs. Native entry hardware is retained separately; '
                'Drain50 and Switch51 observe IFE1 at entry and IFE0 at the sole22AB read. No transition or interrupt schedule is inferred.',
            hardwareAfter=[int(last[key], 16) for key in ('nr51_hex', 'ie_hex', 'if_hex')],
            writes=bus, interruptActions=actions, originalInstructions=result['originalInstructions']))
    require(len(native) == 15, 'Expected fifteen complete startup cartridge-bearing scopes')

    for sample in native:
        first = before[sample['operation']]
        cpu = StartupControlCpu(rom, sample['bank'], [])
        cpu.restore_state(bytes.fromhex(sample['beforeHex']))
        cpu.mem[0xFF25], cpu.mem[0xFFFF], cpu.mem[0xFF0F] = sample['hardware']
        raw = bytes.fromhex(first['AFBCDEHL_hex'])
        cpu.r = [raw[2], raw[3], raw[4], raw[5], raw[6], raw[7], 0, raw[0]]
        cpu.f = raw[1]
        cpu.call(sample['entry'], 65536)
        require(cpu.state().hex() == sample['afterHex'] and cpu.bank == sample['afterBank']
                and [cpu.mem[address] for address in (0xFF25, 0xFFFF, 0xFF0F)] == sample['hardwareAfter'],
                'Explicit read-input original replay differs from native final state/hardware')
        require([(row['ordinal'], row['instructionAddress'], row['address'], row['value']) for row in cpu.bus_writes]
                == [(row['ordinal'], row['pc'], row['address'], row['value']) for row in sample['writes']],
                'Explicit read-input original replay differs from native bus order/source-derived value')
        sample['readInputOriginalInstructions'] = cpu.executed

    def original(label, state, entry, bank, hardware, registers=None):
        cpu = StartupControlCpu(rom, bank, [])
        cpu.restore_state(state)
        cpu.mem[0xFF25], cpu.mem[0xFFFF], cpu.mem[0xFF0F] = hardware
        if registers is not None:
            cpu.r = list(registers)
        cpu.call(entry, 65536)
        bus = [dict(kind='CartridgeControl' if row['kind'] == 'CartridgeControl' else 'Register',
            ordinal=row['ordinal'], pc=row['instructionAddress'], address=row['address'], value=row['value'])
            for row in cpu.bus_writes]
        result = dict(label=label, entry=entry, bank=bank, afterBank=cpu.bank,
            beforeHex=state.hex(), afterHex=cpu.state().hex(), hardware=list(hardware),
            hardwareAfter=[cpu.mem[address] for address in (0xFF25, 0xFFFF, 0xFF0F)],
            inputRegisters=registers, writes=bus,
            interruptActions=[dict(pc=row['pc'], kind=row['kind'], afterWrites=row['afterBusWrites'])
                              for row in cpu.bus_actions], originalInstructions=cpu.executed)
        return result

    first_update = next(row for row in native if row['phase'] == 'Update')
    source = []
    for stop in (0, 255):
        state = bytearray.fromhex(first_update['beforeHex'])
        state[0x61] = stop
        source.append(original(f'zero-pointer-tail/{stop}', state, 0x4006, 0x3D, first_update['hardware']))
    initial = next(row for row in native if row['phase'] == 'Drain')
    state, bank, hardware = bytes.fromhex(initial['beforeHex']), initial['bank'], initial['hardware']
    program = []
    for label, entry, registers in (
            ('drain-with-cartridge-write', 0x2259, None),
            ('append-stream6', 0x21C6, [0x81, 6, 0, 0, 0, 0, 0, 0]),
            ('drain-with-later-interrupt-actions', 0x2259, None)):
        row = original(label, state, entry, bank, hardware, registers)
        program.append(row)
        state, bank, hardware = bytes.fromhex(row['afterHex']), row['afterBank'], row['hardwareAfter']
    require(any(row['interruptActions'] for row in program[1:]), 'Continuous source program misses later DI/EI')
    for path, expected in protected.items():
        stat = path.stat()
        require((stat.st_size, stat.st_mtime_ns, sha(path.read_bytes())) == expected,
                'Startup fixture source changed')
    golden = dict(schemaVersion=1, romSha256=SHA, nativeCases=native, sourceCases=source,
        continuousProgram=program, decPairs=proof['decPairs'], excludedNativeScopes=proof['excludedOperations'],
        policy='Native callback proves address0000/write order and has no data arguments. E0 is instruction/read-derived; '
            'operation hardware supplies source read values, with native entry hardware retained separately. '
            'full native state and original continuation match. Original-only cases explicitly exercise the common tail '
            'and later DI/EI with shared bus ordinals. No cold default, ROM mutation or clock.',
        inputHashes={str(path.relative_to(ROOT)): value[2] for path, value in protected.items()})
    output = ROOT / 'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps3AudioStartup.json'
    write_report(output, golden, protected)
    print(json.dumps(dict(bytes=output.stat().st_size, sha256=sha(output.read_bytes()),
                         nativeCases=len(native), sourceCases=len(source), programCalls=len(program))))


if __name__ == '__main__':
    main()

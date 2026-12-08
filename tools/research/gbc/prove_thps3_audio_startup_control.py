"""Continue retained startup scopes with one explicit original cartridge write.

This records 3D:4541 DEC [0000] as a bus event, never a mutation of ROM.
The old native probe observed LD writes only, so matching its state and LD
trace does not turn the separately source-proven DEC into a native bus sample.
"""
from __future__ import annotations

import argparse
from collections import Counter
import csv
import io
import json
from pathlib import Path

from compare_thps3_sequences_native import registers_hex
from thps3_audio import DEFAULT_ROM, ROOT, SHA, require, sha
from thps3_audio_wrapper import WrapperCpu


class StartupControlCpu(WrapperCpu):
    def __init__(self, rom, bank, inputs):
        super().__init__(rom, bank, inputs)
        self.cartridge_writes = []
        self.bus_writes = []
        self.bus_actions = []
        self.boundary_steps = []

    def write_mem(self, address, value):
        if self.observing and address == 0:
            require(self.bank == 0x3D and self.instruction == 0x4541,
                    'Unexpected cartridge-control instruction')
            require(self.pair(2) == 0 and self.mem[0xC45F] == 0 and self.mem[0xC460] == 0,
                    'Unexpected underlying pointer at startup boundary')
            require(self.rom[0] == self.mem[0] == 0xE1 and value == 0xE0,
                    'Unexpected immutable byte or DEC result')
            row = dict(kind='CartridgeControl', ordinal=len(self.bus_writes) + 1,
                       afterLdWrites=len(self.events), sourceBank=0x3D,
                       instructionAddress=0x4541, address=0, value=value,
                       immutableReadByte=self.rom[0])
            self.cartridge_writes.append(row)
            self.bus_writes.append(row)
            return
        before = len(self.events)
        super().write_mem(address, value)
        if len(self.events) != before:
            self.bus_writes.append(dict(kind='ObservedLd', ordinal=len(self.bus_writes) + 1,
                instructionAddress=self.instruction, address=address, value=value & 255))

    def step(self):
        pc = self.pc
        if self.bank == 0x3D and pc in (0x4541, 0x4542, 0x4544, 0x45E3):
            self.boundary_steps.append(dict(pc=pc, flags=self.f, hl=self.pair(2),
                                           immutableByte=self.rom[0]))
        opcode = bytearray.__getitem__(self.mem, pc)
        if opcode in (0xF3, 0xFB):
            self.bus_actions.append(dict(pc=pc, kind='DI' if opcode == 0xF3 else 'EI',
                                         afterBusWrites=len(self.bus_writes)))
        super().step()


def prove(directory, rom_path):
    protected = {}

    def read(path, bound=4 * 1024 * 1024):
        path = path.resolve(strict=True)
        stat = path.stat()
        require(stat.st_size <= bound, 'Startup evidence input exceeds bound')
        data = path.read_bytes()
        protected[path] = (stat.st_size, stat.st_mtime_ns, sha(data))
        return data

    rom = read(rom_path, 1048576)
    require(len(rom) == 1048576 and sha(rom) == SHA and rom[0x147] == 0x1B,
            'Unverified THPS3 cartridge')
    run = json.loads(read(directory / 'run.json'))
    require(run['probeCompleted'] and run['originalsUnchanged'] and run['allOperationsPaired']
            and run['intervention'] is None, 'Retained startup capture did not complete read-only')
    prior = json.loads(read(directory / 'wrapper-source-comparison.json'))
    require(prior['matched'], 'Prior supported native comparison failed')

    def rows(name):
        return list(csv.DictReader(io.StringIO(read(directory / name).decode()), delimiter='\t'))

    states, writes, inputs = rows('states.tsv'), rows('writes.tsv'), rows('inputs.tsv')
    before = {int(row['operation']): row for row in states if row['kind'] == 'before'}
    after = {int(row['operation']): row for row in states if row['kind'] == 'after'}
    cases = [row for row in prior['excludedOperations'] if row.get('sourcePc') == 0x4541]
    require(len(cases) == 15, 'Retained startup exclusion census changed')
    results = []
    for exclusion in cases:
        identifier = exclusion['operation']
        first, last = before[identifier], after[identifier]
        start, end = int(first['event']), int(last['event'])
        observations = [row for row in inputs if start < int(row['event']) < end]
        require(not any(row['kind'] == 'InterruptVector' for row in observations),
                'Startup parent contains an interrupt; retain its exclusion')
        require(first['SP'] == last['SP'] and first['return_PC'] == last['return_PC'],
                'Native stack/return boundary changed')
        cpu = StartupControlCpu(rom, int(first['bank'], 16),
            [row for row in observations if row['kind'] == 'ReadValue'])
        cpu.restore_state(bytes.fromhex(first['state_hex'] + first['context_hex']))
        cpu.mem[0xFF25] = int(first['nr51_hex'], 16)
        cpu.mem[0xFFFF] = int(first['ie_hex'], 16)
        cpu.mem[0xFF0F] = int(first['if_hex'], 16)
        raw = bytes.fromhex(first['AFBCDEHL_hex'])
        cpu.r = [raw[2], raw[3], raw[4], raw[5], raw[6], raw[7], 0, raw[0]]
        cpu.f = raw[1]
        cpu.pc = int(first['PC'], 16)
        finish, start_sp = int(last['PC'], 16), cpu.sp
        while cpu.pc != finish or cpu.sp != start_sp:
            cpu.step()
        expected_writes = [(int(row['PC'], 16), int(row['register'], 16),
                            int(row['A_before_write'], 16))
                           for row in writes if start < int(row['event']) < end]
        expected_actions = [dict(pc=int(row['PC'], 16), kind=row['kind'],
            afterWrites=sum(start < int(write['event']) < int(row['event']) for write in writes))
            for row in observations if row['kind'] in ('DI', 'EI')]
        expected_hardware = [int(last[key], 16) for key in ('nr51_hex', 'ie_hex', 'if_hex')]
        matches = dict(full154=cpu.state().hex() == last['state_hex'] + last['context_hex'],
            gprs=registers_hex(cpu) == last['AFBCDEHL_hex'],
            ldWrites=cpu.events == expected_writes,
            ldRelativeInterruptActions=cpu.actions == expected_actions,
            hardware=[cpu.mem[a] for a in (0xFF25, 0xFFFF, 0xFF0F)] == expected_hardware,
            mapping=cpu.bank == int(last['bank'], 16) and cpu.mem[0xFF8B] == int(last['bank'], 16),
            consumedHardwareInputs=cpu.hardware_read_index == len(cpu.hardware_reads),
            immutableFixedRom=bytes(cpu.mem[:16384]) == rom[:16384])
        require(all(matches.values()), f'Original continuation differs in {identifier}: {matches}')
        require(len(cpu.cartridge_writes) == 1, 'Expected one DEC cartridge write in this scope')
        require([row['pc'] for row in cpu.boundary_steps] == [0x4541, 0x4542, 0x4544, 0x45E3],
                'Zero-pointer DEC did not take the expected nonzero skip path')
        first_step, second_step = cpu.boundary_steps[:2]
        require(second_step['flags'] == (first_step['flags'] & 0x10) | 0x40,
                'DEC flags differ from E1 to E0 with retained carry')
        require(not any(bank == 0x3D and 0x4547 <= pc < 0x45E3
                        for bank, pc in cpu.executed_pcs), 'Skipped underlying decoder executed')
        results.append(dict(operation=identifier, phase=first['phase'], parent=int(first['parent']),
            frame=int(first['frame']), beforeEvent=start, afterEvent=end, matches=matches,
            originalInstructions=cpu.executed, comparedNativeLdWrites=len(expected_writes),
            cartridgeWrites=cpu.cartridge_writes, originalBusWrites=len(cpu.bus_writes),
            originalBusInterruptActions=cpu.bus_actions, boundarySteps=cpu.boundary_steps,
            beforeHex=first['state_hex'] + first['context_hex'], afterHex=cpu.state().hex()))
    for path, expected in protected.items():
        stat = path.stat()
        require((stat.st_size, stat.st_mtime_ns, sha(path.read_bytes())) == expected,
                'Retained source evidence changed')
    return dict(schemaVersion=1, matched=True, originalsUnchanged=True, romSha256=SHA,
        sourceDirectory=str(directory), scopes=len(results),
        phaseCounts=dict(Counter(row['phase'] for row in results)),
        originalInstructions=sum(row['originalInstructions'] for row in results),
        comparedNativeLdWrites=sum(row['comparedNativeLdWrites'] for row in results),
        originalCartridgeWriteInstances=sum(len(row['cartridgeWrites']) for row in results),
        evidencePolicy='Full154/GPR/mapping/hardware and existing LD writes match retained native boundaries. '
            'The 4541 DEC cartridge write and its position are original-instruction evidence only; the old native '
            'probe did not observe it. Parent/child scopes overlap. No ROM mutation or inferred clock.',
        remainingNativeExclusions=[row for row in prior['excludedOperations'] if row.get('sourcePc') != 0x4541],
        sourceBytes=dict(rom0000=rom[0], cartridgeType=rom[0x147],
            bank3d4535to4547=rom[0x3D * 16384 + 0x535:0x3D * 16384 + 0x547].hex(),
            bank3d45e3to45ee=rom[0x3D * 16384 + 0x5E3:0x3D * 16384 + 0x5EE].hex()),
        protectedInputs={str(path): dict(bytes=value[0], mtimeNs=value[1], sha256=value[2])
                         for path, value in protected.items()}, results=results)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--capture', type=Path,
                        default=ROOT / 'TestOutput/gbc-bizhawk/thps3-audio-wrapper-03')
    parser.add_argument('--rom', type=Path, default=DEFAULT_ROM)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    output = args.output.resolve()
    require(output.is_relative_to((ROOT / 'TestOutput').resolve()) and not output.exists(),
            'Output must be a fresh TestOutput research directory')
    result = prove(args.capture.resolve(strict=True), args.rom)
    output.mkdir(parents=True)
    (output / '.keep').write_text('Unpromoted THPS3 startup cartridge-control evidence; retain.\n')
    (output / 'startup-control-source-proof.json').write_text(json.dumps(result, indent=2) + '\n')
    print(json.dumps({key: result[key] for key in ('matched', 'scopes', 'phaseCounts',
        'originalInstructions', 'comparedNativeLdWrites', 'originalCartridgeWriteInstances')}))


if __name__ == '__main__':
    main()

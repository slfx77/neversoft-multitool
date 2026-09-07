"""Independent THPS2 sprite-script fixtures from native captures and original SM83 execution.

Expected states never come from the translated Python or C# timeline models.
The full original-call memory comparison remains separate from the bounded
39-byte object / four-byte artwork contract carried into production tests.
"""
from __future__ import annotations
import argparse
import json
from pathlib import Path

from thps2_sprites import ROM_SHA256, TimelineCpu, script_census, sha


ART = (0x3FE, 0x3FF, 0x400, 0x629)
BASE = 0x911


class ObservedCpu(TimelineCpu):
    def __init__(self, rom):
        super().__init__(rom)
        assert rom[0x2981:0x2987] == bytes.fromhex('d11a13cd9a3f')
        self.sound_requests = []

    def step(self):
        if self.pc == 0x2984:
            self.sound_requests.append(dict(address=self.command_visits[-1]['address'], selector=self.r[7]))
        super().step()


def instruction_call(rom, registers, wram, io):
    cpu = ObservedCpu(rom)
    cpu.pc, cpu.sp = registers[:2]
    cpu.r = [registers[3], registers[4], registers[5], registers[6], registers[8], registers[9], 0, registers[2]]
    cpu.f = registers[7]
    cpu.mem[0xC000:0xD000] = wram
    cpu.mem[0xFF00:] = io
    cpu.write_mem(0x2000, wram[0x21])
    while cpu.pc != 0x275A:
        assert cpu.executed < 10000
        cpu.step()
    return cpu


def contract(memory):
    return memory[BASE:BASE+39] + bytes(memory[address] for address in ART)


def inputs(line):
    fields = line.split('\t')
    return fields, [int(value, 16) for value in fields[3:13]], bytes.fromhex(fields[13]), bytes.fromhex(fields[14])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('rom', type=Path)
    parser.add_argument('--capture', type=Path, action='append', required=True)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    rom = args.rom.read_bytes()
    assert len(rom) == 2097152 and sha(rom) == ROM_SHA256
    protected = {args.rom.resolve(): sha(rom)}
    native = []
    groups = []
    base = registers = io = None
    for directory in args.capture:
        manifest_path, trace_path = directory/'run.json', directory/'timeline.tsv'
        manifest = json.loads(manifest_path.read_text())
        assert manifest['probeCompleted'] and manifest['originalsUnchanged']
        lines = trace_path.read_text().splitlines()
        assert len(lines) % 2 == 0
        protected[manifest_path.resolve()] = sha(manifest_path.read_bytes())
        protected[trace_path.resolve()] = sha(trace_path.read_bytes())
        group = dict(name=directory.name, traceSha256=sha(trace_path.read_bytes()),
                     intervention=manifest['intervention'], calls=len(lines)//2,
                     vmControlRestorations=len(manifest.get('vmControlRestorations', [])))
        groups.append(group)
        for index in range(0, len(lines), 2):
            before, state_regs, before_wram, before_io = inputs(lines[index])
            after, _, after_wram, _ = inputs(lines[index+1])
            assert before[0] == after[0] and before[2] == 'before' and after[2] == 'after'
            cpu = instruction_call(rom, state_regs, before_wram, before_io)
            assert cpu.mem[0xC000:0xD000] == after_wram
            native.append(dict(capture=directory.name, index=int(before[0]), frame=int(before[1]),
                beforeHex=contract(before_wram).hex(), afterHex=contract(after_wram).hex(),
                commands=cpu.command_visits, soundRequests=cpu.sound_requests, sourceInstructions=cpu.executed))
            if base is None:
                base, registers, io = before_wram, state_regs, before_io
    assert base is not None and registers is not None and io is not None
    census = script_census(rom)
    cases = [dict(name=f"source-{row['address']:04X}", pc=row['address'], busy=0, oldFrame=255, timer=0)
             for row in census['commands']]
    for busy in (0, 1, 2, 3, 4):
        for same in (False, True):
            cases.append(dict(name=f'art-busy-{busy}-same-{same}', pc=0x5020,
                              busy=busy, oldFrame=0 if same else 1, timer=0))
        cases.append(dict(name=f'mode-busy-{busy}', pc=0x501E, busy=busy, oldFrame=0, timer=0))
    for timer in (0, 1, 2, 31, 32, 255):
        cases.append(dict(name=f'wait-counter-{timer}', pc=0x4E2F, busy=0, oldFrame=0, timer=timer))
    for root in census['roots']:
        if root['address']:
            cases.append(dict(name=f"selector-{root['index']}", selector=root['index'],
                              busy=0, oldFrame=255, timer=0))
    source = []
    for case in cases:
        before = bytearray(base)
        state_regs = list(registers)
        phase = 1 if 'selector' in case else 2
        state_regs[2] = phase
        before[BASE+18] = phase
        pc = case.get('selector', case.get('pc'))
        before[BASE+19:BASE+21] = pc.to_bytes(2, 'little')
        before[BASE+21] = case['timer']
        for address, value in zip(ART, (case['busy'], case['oldFrame'], 0, 0)):
            before[address] = value
        cpu = instruction_call(rom, state_regs, before, io)
        source.append(dict(name=case['name'], beforeHex=contract(before).hex(),
            afterHex=contract(cpu.mem[0xC000:0xD000]).hex(), commands=cpu.command_visits,
            soundRequests=cpu.sound_requests, sourceInstructions=cpu.executed))
    assert len(native) == 644 and len(source) == 2451
    report = dict(schemaVersion=1, romSha256=ROM_SHA256,
        evidence='Expected native rows are retained BizHawk returns, independently compared across all4096 fixed WRAM bytes with original SM83 execution. Source rows come only from original SM83 execution; no translated timeline supplies expected states. Art completion, physics, sound queues and controller scheduling are external.',
        nativeGroups=groups, native=native, source=source,
        sourceCommands=census['commands'], scriptRoots=census['roots'],
        nativeCalls=len(native), sourceCases=len(source),
        sourceInstructions=sum(row['sourceInstructions'] for row in native+source))
    output = args.output.resolve()
    assert output not in protected and output != args.rom.resolve()
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(report, indent=2)+'\n')
    for path, digest in protected.items():
        assert sha(path.read_bytes()) == digest, f'Input changed: {path}'
    print(json.dumps(dict(nativeCalls=len(native), sourceCases=len(source),
                         sourceInstructions=report['sourceInstructions'], bytes=output.stat().st_size,
                         sha256=sha(output.read_bytes()), originalsUnchanged=True)))


if __name__ == '__main__':
    main()

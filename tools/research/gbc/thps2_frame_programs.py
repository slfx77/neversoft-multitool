"""Original-code/native proof of THPS2's eight short frame programs at bank4:4000.

This second object sequencer controls frame/visibility/art requests, not physics.
No scheduler, art completion or hardware clock is inferred.
"""
import argparse
from collections import Counter
import csv
import json
from pathlib import Path

from thps2_art_service import ArtCpu, ROOT, ROM, ROM_SHA256
from thps2_levels import sha, word

GLOBALS = (0xC3FE, 0xC3FF, 0xC400, 0xC629)
ROOTS = (0x4010, 0x4015, 0x401E, 0x4023, 0x4026, 0x402B, 0x4030, 0x4035)


def contract(memory, obj):
    return bytes(memory[obj:obj+39]) + bytes(memory[a] for a in GLOBALS)


def catalog(rom):
    assert tuple(word(rom, 0x10000+i*2) for i in range(8)) == ROOTS
    result = []
    for index, root in enumerate(ROOTS):
        cursor = root
        records = []
        while True:
            duration, value = rom[0xC000+cursor:0xC000+cursor+2]
            records.append(dict(address=cursor, offset=cursor-root, duration=duration,
                value=value, readHex=rom[0xC000+cursor:0xC000+cursor+2].hex()))
            if duration >= 254:
                assert duration == 254
                cursor += 1
                break
            cursor += 2
        assert cursor == (ROOTS[index+1] if index<7 else 0x4038)
        result.append(dict(index=index, root=root, bytes=cursor-root,
            sourceHex=rom[0xC000+root:0xC000+cursor].hex(), records=records))
    return result


def model(rom, before):
    state = bytearray(before)
    visits = []
    if state[28] == 1:
        assert state[27] < 8
        state[28:33] = bytes((2, 1, ROOTS[state[27]] & 255, ROOTS[state[27]] >> 8, 0))
    while True:
        state[29] = (state[29]-1) & 255
        if state[29]:
            return bytes(state), visits
        pointer = word(state, 30) + state[32]
        state[32] = (state[32]+2) & 255
        duration, value = rom[0xC000+pointer:0xC000+pointer+2]
        visits.append(dict(address=pointer, duration=duration, value=value))
        assert len(visits) < 8
        if duration == 254:
            state[29], state[32] = 1, 0
            continue
        if duration == 255:
            state[28] = 0
            return bytes(state), visits
        state[29] = duration
        if value == 255:
            state[0] ^= 64
        elif value & 240 == 240:
            frame = ((value & 15) + state[33]) & 255
            if frame != state[40] and not state[39] & 1:
                state[40], state[39], state[42] = frame, 1, 0
        else:
            state[4] = value
        return bytes(state), visits


class Original(ArtCpu):
    def __init__(self, rom, fixed, io, registers, obj, bank):
        super().__init__(rom, fixed + bytes(28672))
        self.mem[0xFF00:] = io
        self.wram_bank = (io[0x70] & 7) or 1
        self.vram_bank = io[0x4F] & 1
        self.write_mem(0x2000, bank)
        self.r = [registers[2], registers[3], registers[4], registers[5], registers[6], registers[7], 0, registers[0]]
        self.f = registers[1]
        self.obj = obj
        self.visits = []

    def step(self):
        if self.pc == 0x2ADD:
            pointer = self.pair(2)
            self.visits.append(dict(address=pointer, duration=self.mem[pointer], value=self.mem[pointer+1]))
        super().step()


def call(rom, fixed, io, registers, obj, bank, sp=0xFFDA):
    cpu = Original(rom, fixed, io, registers, obj, bank)
    cpu.pc, cpu.sp = 0x2AA6, sp
    cpu.mem[sp:sp+2] = (0x2769).to_bytes(2, 'little')
    before = contract(cpu.mem, obj)
    modeled, visits = model(rom, before)
    while cpu.pc != 0x2769:
        assert cpu.executed < 2000
        cpu.step()
    assert cpu.sp == sp+2
    assert contract(cpu.mem, obj) == modeled
    assert cpu.visits == visits
    assert cpu.bank == cpu.mem[0xC021] == 4
    expected = bytearray(fixed)
    expected[obj-0xC000:obj-0xC000+39] = modeled[:39]
    for a, value in zip(GLOBALS, modeled[39:]):
        expected[a-0xC000] = value
    expected[0x21] = 4
    assert cpu.mem[0xC000:0xD000] == expected
    assert not cpu.events and not cpu.transfers
    return cpu, before


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--rom', type=Path, default=ROM)
    parser.add_argument('--capture', type=Path, default=ROOT/'TestOutput/gbc-bizhawk/thps2-frame-programs-01')
    parser.add_argument('--output', type=Path, default=ROOT/'TestOutput/gbc-thps2-frame-programs')
    parser.add_argument('--golden', type=Path)
    args = parser.parse_args()
    rom = args.rom.read_bytes()
    assert sha(rom) == ROM_SHA256
    programs = catalog(rom)
    cases = []
    instructions = 0
    seed = bytearray(4096)
    seed[0x02B] = 0x11
    io = bytearray(256)
    io[0x70] = 1
    for program in programs:
        for phase in (1, 2):
            for countdown in (0, 1, 2, 255):
                for record in program['records']:
                    for busy in (0, 1, 2, 3):
                        for same in (False, True):
                            for base in (0, 254):
                                state = bytearray((i*37+11) & 255 for i in range(43))
                                state[27:34] = bytes((program['index'], phase, countdown,
                                    program['root'] & 255, program['root'] >> 8, record['offset'], base))
                                state[39:43] = bytes((busy, (base+(record['value']&15))&255 if same else 0xA5, 1, 3))
                                fixed = bytearray(seed)
                                fixed[0x911:0x938] = state[:39]
                                for a, value in zip(GLOBALS, state[39:]): fixed[a-0xC000] = value
                                fixed[0x21] = (len(cases)*37+5) & 127
                                registers = [phase, 0xB0, 0x13, 0x57, 0xC9, 0x11, 0xC9, 0x2E]
                                bank = (len(cases)*13+71) & 127
                                cpu, before = call(rom, bytes(fixed), bytes(io), registers, 0xC911, bank)
                                instructions += cpu.executed
                                cases.append(dict(name=f'source-{len(cases)}', beforeHex=before.hex(),
                                    afterHex=contract(cpu.mem, 0xC911).hex(), visits=cpu.visits,
                                    inputBankShadow=fixed[0x21], inputRomBank=bank,
                                    originalInstructions=cpu.executed))
    with (args.capture/'frame-programs.tsv').open(newline='') as stream:
        native = list(csv.DictReader(stream, delimiter='\t'))
    native_cases = []
    objects = Counter()
    for at in range(0, len(native), 2):
        before, after = native[at:at+2]
        assert before['kind'] == 'before' and after['kind'] == 'after' and before['index'] == after['index']
        fixed, native_io = bytes.fromhex(before['fixed_hex']), bytes.fromhex(before['io_hex'])
        regs = list(bytes.fromhex(before['AFBCDEHL']))
        obj, sp = int(before['object'], 16), int(before['SP'], 16)
        prefix = bytes.fromhex(before['mapped_bank_prefix'])
        bank_candidates = [b for b in range(128) if rom[b*16384:b*16384+32] == prefix]
        assert len(bank_candidates) == 1
        cpu, state = call(rom, fixed, native_io, regs, obj, bank_candidates[0], sp)
        assert cpu.mem[0xC000:0xD000].hex() == after['fixed_hex']
        assert int(after['PC'], 16) == cpu.pc and int(after['SP'], 16) == cpu.sp
        assert after['mapped_bank_prefix'] == rom[0x10000:0x10020].hex()
        expected_regs = bytes((cpu.r[7], cpu.f, *cpu.r[:6]))
        assert expected_regs.hex().upper() == after['AFBCDEHL']
        after_io = bytes.fromhex(after['io_hex'])
        # Stack and live hardware registers are separate; source does not write scratch or mapper controls.
        assert cpu.mem[0xFFFA:] == after_io[0xFA:]
        assert cpu.wram_bank == ((after_io[0x70] & 7) or 1) and cpu.vram_bank == after_io[0x4F] & 1
        instructions += cpu.executed
        objects[before['object']] += 1
        native_cases.append(dict(index=int(before['index']), frame=int(before['frame']), objectAddress=obj,
            beforeHex=state.hex(), afterHex=contract(cpu.mem, obj).hex(), visits=cpu.visits,
            inputBankShadow=fixed[0x21], inputRomBank=bank_candidates[0], originalInstructions=cpu.executed))
    report = dict(romSha256=ROM_SHA256, programs=programs,
        policy='Original2AA6 calls; separate source model; no art completion, scheduler, physics or clock. FE reads the following byte before ignoring it.',
        sourceCases=cases, nativeCases=native_cases, originalInstructions=instructions,
        nativeObjects=dict(objects), nativeTraceSha256=sha((args.capture/'frame-programs.tsv').read_bytes()))
    args.output.mkdir(parents=True, exist_ok=True)
    (args.output/'.keep').write_text('Unfinished THPS2 frame-program proof.\n')
    (args.output/'frame-program-proof.json').write_text(json.dumps(report, indent=2)+'\n')
    if args.golden:
        args.golden.write_text(json.dumps(report, separators=(',', ':'))+'\n')
    print(json.dumps(dict(passed=True, programs=len(programs), sourceCases=len(cases), nativeCases=len(native_cases),
        originalInstructions=instructions, nativeObjects=dict(objects))))


if __name__ == '__main__':
    main()

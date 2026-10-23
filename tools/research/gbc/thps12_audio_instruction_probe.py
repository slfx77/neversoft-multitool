"""Bounded instruction execution of hash-gated native audio subroutines.

The small SM83 subset runner has no clock, interrupts, mapper or APU. It checks
native source state transitions for research and cannot replace the BizHawk
cycle/register oracle. Unsupported instructions fail explicitly.
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path
from gbc_sample_paths import build_dir
import struct

from inspect_thps12_audio_tables import PROFILES, ROOT, sha
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import gbc_rom  # noqa: E402


class Cpu:
    def __init__(self, rom: bytes):
        self.mem = bytearray(65536)
        self.mem[:32768] = rom[:32768]
        self.r = [0] * 8
        self.f = 0
        self.sp = 0xC7FE
        self.pc = 0
        self.writes = []
        self.executed = 0
        self.watch = {}

    def pair(self, i: int) -> int:
        return self.sp if i == 3 else self.r[i*2] * 256 + self.r[i*2+1]

    def set_pair(self, i: int, value: int) -> None:
        value &= 65535
        if i == 3:
            self.sp = value
        else:
            self.r[i*2], self.r[i*2+1] = value >> 8, value & 255

    def read(self, i: int) -> int:
        return self.mem[self.pair(2)] if i == 6 else self.r[i]

    def write_mem(self, address: int, value: int) -> None:
        assert 0x8000 <= address <= 0xFFFF, f"Unexpected ROM/mapper write {address:04X}"
        self.mem[address] = value & 255
        self.writes.append((address, value & 255))

    def write(self, i: int, value: int) -> None:
        if i == 6:
            self.write_mem(self.pair(2), value)
        else:
            self.r[i] = value & 255

    def byte(self) -> int:
        value = self.mem[self.pc]
        self.pc = (self.pc + 1) & 65535
        return value

    def word(self) -> int:
        lo = self.byte()
        return lo | self.byte() << 8

    def push(self, value: int) -> None:
        self.sp -= 1
        self.write_mem(self.sp, value >> 8)
        self.sp -= 1
        self.write_mem(self.sp, value)

    def pop(self) -> int:
        value = self.mem[self.sp] | self.mem[self.sp + 1] << 8
        self.sp += 2
        return value

    def condition(self, i: int) -> bool:
        flag = self.f & (0x80 if i < 2 else 0x10)
        return bool(flag) == bool(i & 1)

    def alu(self, operation: int, value: int) -> None:
        a = self.r[7]
        carry = int(bool(self.f & 0x10)) if operation in (1, 3) else 0
        if operation <= 1:
            total = a + value + carry
            out = total & 255
            self.f = (0x80 if out == 0 else 0) | (0x20 if (a & 15)+(value & 15)+carry > 15 else 0) | (0x10 if total > 255 else 0)
        elif operation in (2, 3, 7):
            total = a - value - carry
            out = total & 255
            self.f = (0x80 if out == 0 else 0) | 0x40 | (0x20 if (a & 15) < (value & 15)+carry else 0) | (0x10 if total < 0 else 0)
        else:
            out = (a & value) if operation == 4 else (a ^ value) if operation == 5 else (a | value)
            self.f = (0x80 if out == 0 else 0) | (0x20 if operation == 4 else 0)
        if operation != 7:
            self.r[7] = out

    def step(self) -> None:
        before = self.pc
        if before in self.watch:
            self.watch[before] += 1
        op = self.byte()
        self.executed += 1
        if 0x40 <= op < 0x80 and op != 0x76:
            self.write((op >> 3) & 7, self.read(op & 7))
        elif 0x80 <= op < 0xC0:
            self.alu((op >> 3) & 7, self.read(op & 7))
        elif op & 0xC7 == 0x06:
            self.write((op >> 3) & 7, self.byte())
        elif op & 0xC7 in (0x04, 0x05):
            reg = (op >> 3) & 7
            old = self.read(reg)
            decrement = bool(op & 1)
            value = (old + (-1 if decrement else 1)) & 255
            half = (old & 15) == (0 if decrement else 15)
            self.f = (self.f & 0x10) | (0x80 if value == 0 else 0) | (0x40 if decrement else 0) | (0x20 if half else 0)
            self.write(reg, value)
        elif op & 0xCF == 0x01:
            self.set_pair((op >> 4) & 3, self.word())
        elif op & 0xCF in (0x03, 0x0B):
            i = (op >> 4) & 3
            self.set_pair(i, self.pair(i) + (-1 if op & 8 else 1))
        elif op & 0xCF == 0x09:
            a, b = self.pair(2), self.pair((op >> 4) & 3)
            self.f = (self.f & 0x80) | (0x20 if (a & 4095)+(b & 4095) > 4095 else 0) | (0x10 if a+b > 65535 else 0)
            self.set_pair(2, a+b)
        elif op in (0x02, 0x12, 0x0A, 0x1A):
            at = self.pair((op >> 4) & 1)
            if op & 8:
                self.r[7] = self.mem[at]
            else:
                self.write_mem(at, self.r[7])
        elif op in (0x22, 0x2A, 0x32, 0x3A):
            at = self.pair(2)
            if op & 8:
                self.r[7] = self.mem[at]
            else:
                self.write_mem(at, self.r[7])
            self.set_pair(2, at + (-1 if op & 0x10 else 1))
        elif op in (0xC6, 0xCE, 0xD6, 0xDE, 0xE6, 0xEE, 0xF6, 0xFE):
            self.alu((op >> 3) & 7, self.byte())
        elif op in (0x18, 0x20, 0x28, 0x30, 0x38):
            relative = self.byte()
            if op == 0x18 or self.condition((op >> 3) & 3):
                self.pc = (self.pc + (relative if relative < 128 else relative-256)) & 65535
        elif op in (0xC3, 0xC2, 0xCA, 0xD2, 0xDA):
            target = self.word()
            if op == 0xC3 or self.condition((op >> 3) & 3):
                self.pc = target
        elif op == 0xE9:
            self.pc = self.pair(2)
        elif op in (0xCD, 0xC4, 0xCC, 0xD4, 0xDC):
            target = self.word()
            if op == 0xCD or self.condition((op >> 3) & 3):
                self.push(self.pc)
                self.pc = target
        elif op in (0xC9, 0xD9, 0xC0, 0xC8, 0xD0, 0xD8):
            if op in (0xC9, 0xD9) or self.condition((op >> 3) & 3):
                self.pc = self.pop()
        elif op & 0xCF in (0xC1, 0xC5):
            i = (op >> 4) & 3
            if op & 4:
                self.push((self.r[7] << 8 | self.f) if i == 3 else self.pair(i))
            else:
                value = self.pop()
                if i == 3:
                    self.r[7], self.f = value >> 8, value & 0xF0
                else:
                    self.set_pair(i, value)
        elif op in (0xEA, 0xFA, 0xE0, 0xF0, 0xE2, 0xF2):
            at = self.word() if op in (0xEA, 0xFA) else 0xFF00 | (self.r[1] if op & 2 else self.byte())
            if op & 0x10:
                self.r[7] = self.mem[at]
            else:
                self.write_mem(at, self.r[7])
        elif op in (0x07, 0x0F, 0x17, 0x1F):
            old, carry = self.r[7], int(bool(self.f & 0x10))
            if op in (0x07, 0x17):
                self.r[7] = ((old << 1) | ((old >> 7) if op == 7 else carry)) & 255
                self.f = 0x10 if old & 0x80 else 0
            else:
                self.r[7] = (old >> 1) | (((old & 1) if op == 15 else carry) << 7)
                self.f = 0x10 if old & 1 else 0
        elif op == 0xCB:
            cb = self.byte()
            reg, operation, group = cb & 7, (cb >> 3) & 7, cb >> 6
            old = self.read(reg)
            if group == 1:
                self.f = (self.f & 0x10) | 0x20 | (0x80 if old & (1 << operation) == 0 else 0)
            elif group == 2:
                self.write(reg, old & ~(1 << operation))
            elif group == 3:
                self.write(reg, old | (1 << operation))
            else:
                carry = int(bool(self.f & 0x10))
                values = [(old << 1) | (old >> 7), (old >> 1) | (old << 7),
                          (old << 1) | carry, (old >> 1) | (carry << 7), old << 1,
                          (old >> 1) | (old & 0x80), (old << 4) | (old >> 4), old >> 1]
                value = values[operation] & 255
                out_carry = 0 if operation == 6 else (old >> 7) if operation in (0, 2, 4) else old & 1
                self.f = (0x80 if value == 0 else 0) | (0x10 if out_carry else 0)
                self.write(reg, value)
        elif op == 0x37:
            self.f = (self.f & 0x80) | 0x10
        elif op == 0x3F:
            self.f = (self.f & 0x80) | (0 if self.f & 0x10 else 0x10)
        elif op == 0x2F:
            self.r[7] ^= 255
            self.f |= 0x60
        elif op in (0x00, 0xF3, 0xFB):
            pass
        else:
            raise ValueError(f"Unsupported instruction {op:02X} at {before:04X}")

    def call(self, address: int, limit: int = 500000) -> int:
        stack = self.sp
        self.push(0xFFFE)
        self.pc = address
        start = self.executed
        while self.pc != 0xFFFE:
            if self.executed - start >= limit:
                raise ValueError(f"Instruction bound at {self.pc:04X}")
            self.step()
        assert self.sp == stack
        return self.executed - start


def checks(profile: dict) -> dict:
    path = gbc_rom(profile["title"])
    rom = path.read_bytes()
    assert sha(rom) == profile["sha256"]
    base, delta = profile["state"], profile["driver_delta"]
    cpu = Cpu(rom)
    cpu.mem[base:base + 0x120] = bytes([0x5A]) * 0x120
    cpu.call(0x4000)
    cleared = sum(value == 0 for value in cpu.mem[base+4:base+0x120])
    assert cleared == (3 if delta == 0 else 277)  # THPS2 has six identity bytes and routing FF.
    # Test exact locations to keep the result legible rather than relying on a
    # total alone. THPS1's DEC BC retains XOR A's Z flag and exits immediately.
    assert cpu.mem[base+4] == 0
    assert cpu.mem[base+5] == (0x5A if delta == 0 else 0)
    assert cpu.mem[base+0x11F] == (0x5A if delta == 0 else 0)
    assert cpu.mem[base+0x12:base+0x14] == b"\0\0"
    assert cpu.mem[base:base+4] == bytes([0x80])*4
    initialization = dict(zeroBytesInClearSpan=cleared,
                          retainedByte5=cpu.mem[base+5], retainedLastByte=cpu.mem[base+0x11F])
    # Compare actual ROM rate instructions with the arithmetic model over all
    # inputs. Reuse the CPU but reset HL and the two input bytes each call.
    from inspect_thps12_audio_state import native_rate
    for rate in range(256):
        for accumulator in range(256):
            cpu.mem[0xC100:0xC102] = bytes([rate, accumulator])
            cpu.set_pair(2, 0xC100)
            cpu.call(0x4216 + delta, 32)
            assert (cpu.mem[0xC101], bool(cpu.f & 0x10)) == native_rate(rate, accumulator)
    cpu.writes.clear()
    from inspect_thps12_audio_state import native_pitch
    periods = struct.unpack_from("<192H", rom, 0x4A40 + delta)
    pitch_values = sorted({q*192+r for q in (0, 1, 7, 15, 16, 255, 256, 257, 341)
                           for r in range(192) if q*192+r <= 65535})
    channel = base + 0x18
    for pitch in pitch_values:
        cpu.mem[channel+0x13:channel+0x1B] = struct.pack("<4H", 0, pitch, 0, 0)
        cpu.r[0], cpu.r[1] = 8, 0x13
        cpu.set_pair(2, channel + 0x13)
        cpu.call(0x465A + delta, 10000)
        value = cpu.mem[0xFF13] | cpu.mem[0xFF14] << 8
        assert value == native_pitch(pitch, periods)[0], (pitch, value)
        assert cpu.mem[channel+0x1B] == value >> 8
    arbitration = []
    for context in (0, 1):
        for music_flags, restored in [(0, 0), (0x80, 0x9B), (0xA0, 0xAB), (0xC0, 0xC1)]:
            cpu.mem[base] = 0xC0
            cpu.mem[base+0x16] = context
            cpu.mem[channel:channel+0x21] = bytes([0xFF])*0x21
            cpu.mem[channel+0x84] = music_flags
            cpu.set_pair(1, channel)
            cpu.call(0x488C + delta, 100)
            assert cpu.mem[channel] == 0x10
            assert [cpu.mem[channel+x] for x in (9, 0xD, 0x1C, 0x1D)] == [0]*4
            assert cpu.mem[base] == (0x80 if context == 0 else 0xC0)
            assert cpu.mem[channel+0x84] == (restored if context == 0 else music_flags)
            arbitration.append(dict(context=context, originalMusicFlags=music_flags,
                                    restoredMusicFlags=cpu.mem[channel+0x84]))
    envelope_cases = envelope_checks(rom, profile)
    hardware_cases = hardware_envelope_checks(rom, profile)
    modulation_cases = modulation_checks(rom, profile)
    schedule = []
    for queued_frames in (1, 2, 8):
        native = Cpu(rom)
        native.call(0x4000)
        native.mem[base+1] = 2 if delta == 0 else 1
        native.mem[base+2] = 1
        native.watch = {0x4067+delta: 0, 0x41AF+delta: 0}
        for _ in range(queued_frames):
            native.call(0x3F90)
        native.call(0x4002)
        assert native.mem[base+0x12:base+0x14] == b"\0\0"
        assert native.watch[0x4067+delta] == queued_frames
        assert native.watch[0x41AF+delta] == queued_frames*3
        schedule.append(dict(queuedFrames=queued_frames, passes=native.watch,
                             finalStateSha256=sha(native.mem[base:base+0x120]),
                             ioWrites=sum(0xFF10 <= address <= 0xFF3F for address,_ in native.writes)))
    return dict(id=profile["id"], romSha256=profile["sha256"], initialization=initialization,
                rateInstructionCases=65536, pitchInstructionCases=len(pitch_values),
                effectArbitration=arbitration, softwareEnvelopeCases=envelope_cases,
                hardwareEnvelopeCases=hardware_cases, modulationStateCases=modulation_cases,
                scheduleCases=schedule,
                instructions=cpu.executed)


def modulation_model(state: bytearray, rom: bytes) -> None:
    phase = state[0xD] & 0x7F
    if phase == 0:
        return
    if phase not in (2, 3):
        state[0xD] = 0x82
        delay = state[0xE]
        if delay:
            state[0xF] = delay-1
            state[0x10] = 0
            state[0x13:0x15] = b"\0\0"
            state[0] |= 8
            if delay != 1:
                return
        state[0xD] += 1
    elif phase == 2:
        state[0xF] = (state[0xF]-1) & 255
        if state[0xF]:
            return
        state[0xD] += 1
    pointer = struct.unpack_from("<H", state, 0x11)[0]
    for _ in range(256):
        position = state[0x10]
        at = pointer + (position if position < 128 else position-256)
        op = rom[at]
        if op in (1, 3):
            state[0xF] = (state[0xF]+1) & 255
            if state[0xF] == rom[at+1]:
                state[0xF] = 0
                state[0x10] = (state[0x10]+(3 if op == 1 else 2)) & 255
            if op == 1:
                delta = rom[at+2]
                pitch = struct.unpack_from("<H", state, 0x13)[0]
                struct.pack_into("<H", state, 0x13, (pitch+(delta if delta < 128 else delta-256)) & 65535)
                state[0] |= 8
            return
        if op == 2:
            state[0x10] = (state[0x10]+rom[at+1]) & 255
        else:
            state[0xD] = 0x80
            return
    raise ValueError("Immediate modulation-jump bound")


def modulation_checks(rom: bytes, profile: dict) -> int:
    base, delta = profile["state"]+0x18, profile["driver_delta"]
    report = json.loads((ROOT / "TestOutput/gbc-thps12-audio-state/state-evidence.json").read_text())
    game = next(row for row in report["games"] if row["id"] == profile["id"])
    assert game["romSha256"] == profile["sha256"]
    pointers = sorted({row["pointer"] for row in game["referencedSettings"]["modulationScripts"]})
    cpu, count = Cpu(rom), 0
    for pointer in pointers:
        for phase in (0x81, 0x82, 0x83):
            for delay in (0, 1, 2, 8, 30):
                for position, prior_pitch in ((0, 0), (3, 0x1234)):
                    state = bytearray(0x21)
                    state[0] = 0x80
                    state[0xD:0x11] = bytes([phase, delay, 1, position])
                    struct.pack_into("<HH", state, 0x11, pointer, prior_pitch)
                    for _ in range(96):
                        cpu.mem[base:base+0x21] = state
                        modulation_model(state, rom)
                        cpu.set_pair(2, base+0xD)
                        cpu.call(0x4226+delta, 300)
                        assert cpu.mem[base:base+0x21] == state, (profile["id"], pointer, phase, delay, position)
                        count += 1
    # Native phase81 with delay zero retains prior offset and pitch; delay one
    # clears both before its first step. This differs despite both being ready
    # to execute a step on the current call.
    for delay, expected_pitch in [(0, 0x1233), (1, 1)]:
        state = bytearray(0x21)
        state[0], state[0xD], state[0xE], state[0x10] = 0x80, 0x81, delay, 3
        struct.pack_into("<HH", state, 0x11, pointers[0], 0x1234)
        cpu.mem[base:base+0x21] = state
        cpu.set_pair(2, base+0xD)
        cpu.call(0x4226+delta, 300)
        assert struct.unpack_from("<H", cpu.mem, base+0x13)[0] == expected_pitch
        count += 1
    return count


def envelope_model(state: bytearray, rom: bytes, delta: int) -> None:
    if state[0] & 0xE0 != 0x80 or state[0x1D] == 0:
        return
    phase, target, volume = state[0x1D], state[0x1C] & 15, state[0x1C] >> 4
    if phase & 0x80:
        state[0x1F] = (state[0x1F]-1) & 255
        if state[0x1F]:
            return
        state[0x1D], volume = 0, 0
    else:
        at = 0x4BCF + delta + ((state[0x1E]+phase) & 255)
        data = rom[at]
        state[0x1F] = (state[0x1F] + 16) & 255
        if state[0x1F] != data & 0xF0:
            return
        state[0x1F] = 0
        step = data & 15
        if phase == 1:
            volume += step
            if volume >= target:
                volume, state[0x1D] = target, 2
        elif phase in (2, 4):
            volume -= step
            if volume <= 0:
                tail = state[0x20]
                if tail:
                    state[0x1F], state[0x1D], volume = tail & 0xFC, 0x80, (tail & 3)+1
                else:
                    state[0x1D], volume = 0, 0
            elif phase == 2 and volume <= max(target-rom[at+1], 0):
                volume, state[0x1D] = max(target-rom[at+1], 0), 3
        else:
            return
    state[0x1C] = (volume << 4) | target
    state[0] |= 0x10


def envelope_checks(rom: bytes, profile: dict) -> int:
    base, delta = profile["state"]+0x18, profile["driver_delta"]
    cpu = Cpu(rom)
    count = 0
    for preset in (4, 12, 16, 24, 32, 36, 40, 56):
        for phase in (1, 2, 3, 4, 0x80):
            for current in (0, 1, 7, 15):
                for target in (0, 1, 7, 15):
                    for counter in (0, 1, 0x10, 0xF0, 0xFF):
                        for tail in (0, 1, 0x24):
                            state = bytearray(0x21)
                            state[0] = 0x80
                            state[0x1C:0x21] = bytes([(current << 4)|target, phase, preset, counter, tail])
                            cpu.mem[base:base+0x21] = state
                            expected = state.copy()
                            envelope_model(expected, rom, delta)
                            cpu.set_pair(2, base+0x1D)
                            cpu.call(0x42B5+delta, 200)
                            assert cpu.mem[base:base+0x21] == expected, (profile["id"], preset, phase, current, target, counter, tail)
                            count += 1
    return count


def hardware_envelope_checks(rom: bytes, profile: dict) -> int:
    state, delta = profile["state"], profile["driver_delta"]
    base, cpu, count = state+0x18, Cpu(rom), 0
    for flags in (0, 0x10, 0x30, 0x34):
        for volume in (0, 1, 0x15, 0x71, 0xEF, 0xFF):
            for attenuation in (0, 0x10, 0x80, 0xF0):
                for hardware in (0, 3, 5, 0xF8):
                    cpu.mem[state+7] = attenuation
                    cpu.mem[base+0x1B:base+0x1F] = bytes([3, volume, 0, hardware])
                    cpu.r[0], cpu.r[1] = flags, 0x12
                    cpu.set_pair(2, base+0x1C)
                    cpu.writes.clear()
                    cpu.call(0x46B3+delta, 100)
                    io = [(address, value) for address,value in cpu.writes if address >= 0xFF00]
                    if flags & 0x10:
                        if flags & 0x24 == 0x24:
                            value = max(((volume & 15) << 4)-attenuation, 0) | hardware
                        else:
                            value = max((volume & 0xF0)-attenuation, 0) | 8
                        assert io == [(0xFF12, value), (0xFF14, 0x83)], (flags, volume, attenuation, hardware, io)
                    else:
                        assert io == []
                    count += 1
    return count


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=ROOT / "TestOutput/gbc-thps12-audio-state")
    args = parser.parse_args()
    args.output.mkdir(parents=True, exist_ok=True)
    results = [checks(profile) for profile in PROFILES]
    report = dict(scope="Bounded SM83 subset execution; no clock, interrupt, mapper, or APU oracle", games=results)
    (args.output / "instruction-checks.json").write_text(json.dumps(report, indent=2) + "\n")
    print(json.dumps(report))


if __name__ == "__main__":
    main()

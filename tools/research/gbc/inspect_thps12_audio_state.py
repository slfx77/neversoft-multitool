"""Retain native THPS1/2 audio state evidence and bounded arithmetic checks.

This is research, not a sound renderer. Arithmetic comparisons check translations
of small routines; no emulator timing or PCM equivalence is claimed.
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path
from gbc_sample_paths import build_dir
import struct

from inspect_thps12_audio_tables import PROFILES, ROOT, excerpt, offset, sha
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import gbc_rom  # noqa: E402


def native_rate(rate: int, accumulator: int) -> tuple[int, bool]:
    """Literal SUB/zero/borrow branches from THPS1 4216..4225."""
    carry = accumulator < rate
    value = (accumulator - rate) & 255
    if value != 0 and not carry:
        return value, False
    return (value + 225) & 255, rate != 0


def native_pitch(pitch: int, table: tuple[int, ...]) -> tuple[int, int, int]:
    """Literal repeated ADD FF40, byte octave counter, and SRL/RR loop."""
    hl, a = pitch, 0
    while True:
        total = hl + 0xFF40
        hl = total & 65535
        if total <= 65535:
            break
        a = (a + 1) & 255
    hl = (hl + 0xC0) & 65535
    octave = a
    value = table[hl]
    while a:
        value >>= 1
        a -= 1
    return (2048 - value) & 2047, hl, octave


def arithmetic_checks(table: tuple[int, ...]) -> dict:
    for rate in range(256):
        for accumulator in range(256):
            boundary = accumulator <= rate
            expected = ((accumulator - rate + (225 if boundary else 0)) & 255,
                        boundary and rate != 0)
            assert native_rate(rate, accumulator) == expected
    for pitch in range(65536):
        octave, remainder = divmod(pitch, 192)
        octave &= 255
        expected = ((2048 - (table[remainder] >> octave)) & 2047, remainder, octave)
        assert native_pitch(pitch, table) == expected
    # Rate zero never advances the rate pass, including the accumulator-zero
    # case that still adds E1. Rate zero effects advance in the frame pass.
    assert native_rate(0, 0) == (225, False)
    assert native_rate(225, 0) == (0, True)
    assert native_rate(255, 0) == (226, True)
    assert native_pitch(49152, table) == native_pitch(0, table)
    return dict(rateInputs=65536, pitchInputs=65536,
                rateRule="accumulator=(old-rate+(225 if old<=rate else 0))&255; advance=rate!=0 and old<=rate",
                pitchRule="sum four u16 channel words modulo65536; q,r=divmod(sum,192); register=(2048-(table[r]>>(q&255)))&2047",
                note="These exhaustive arithmetic checks compare literal source translations with closed forms, not with an emulator oracle.")


def modulation_walk(rom: bytes, bank: int, pointer: int) -> dict:
    """Start at native post-delay script state; retain reads until state repeats."""
    position, counter, pitch = 0, 0, 0
    states, reads, events = set(), set(), []
    updates = 0
    status = "state-bound"
    while len(states) < 250000:
        state = (position, counter, pitch)
        if state in states:
            status = "repeated-modulation-state"
            break
        states.add(state)
        address = pointer + (position if position < 128 else position - 256)
        if not 0x4000 <= address < 0x8000:
            status = "outside-selected-ROM-bank"
            break
        at = offset(bank, address)
        opcode = rom[at]
        size = 3 if opcode == 1 else 2 if opcode in (2, 3) else 1
        if address + size > 0x8000:
            status = "command-crosses-bank"
            break
        reads.update(range(address, address + size))
        raw = rom[at:at + size]
        if opcode in (1, 3):
            counter = (counter + 1) & 255
            if counter == raw[1]:
                counter = 0
                position = (position + size) & 255
            if opcode == 1:
                delta = raw[2] if raw[2] < 128 else raw[2] - 256
                pitch = (pitch + delta) & 65535
            updates += 1
        elif opcode == 2:
            position = (position + raw[1]) & 255
        else:
            status = "armed-inactive"
        if len(events) < 128:
            events.append(dict(address=address, sourceHex=raw.hex(), position=position,
                               counter=counter, pitch=pitch, updates=updates))
        if opcode not in (1, 2, 3):
            break
    intervals = []
    for address in sorted(reads):
        if intervals and intervals[-1][0] + intervals[-1][1] == address:
            intervals[-1][1] += 1
        else:
            intervals.append([address, 1])
    return dict(bank=bank, pointer=pointer, status=status, states=len(states),
                updateCalls=updates, events=events,
                ranges=[dict(address=address, sourceOffset=offset(bank, address), bytes=size,
                             sourceHex=rom[offset(bank, address):offset(bank, address)+size].hex(),
                             sha256=sha(rom[offset(bank, address):offset(bank, address)+size]))
                        for address, size in intervals])


def referenced_settings(rom: bytes, profile: dict) -> dict:
    path = ROOT / "TestOutput/gbc-thps12-audio-control/control-flow.json"
    report = json.loads(path.read_text())
    title = next(row for row in report["titles"] if row["id"] == profile["id"])
    assert title["romSha256"] == profile["sha256"]
    operands = {}
    for sequence in title["sequences"]:
        for command in sequence["commands"]:
            raw = bytes.fromhex(command["sourceHex"])
            at = offset(sequence["bank"], command["address"])
            assert rom[at:at + len(raw)] == raw
            if (raw[0] & 0xFE) not in (0xD6, 0xDC, 0xE0, 0xF2, 0xF4):
                continue
            key = (sequence["bank"], command["address"])
            operands[key] = dict(bank=key[0], address=key[1], sourceOffset=at,
                                 sourceHex=raw.hex())
    modulation = []
    for bank, operand in sorted({(row["bank"], bytes.fromhex(row["sourceHex"])[2])
                               for row in operands.values()
                               if (bytes.fromhex(row["sourceHex"])[0] & 0xFE) == 0xD6}):
        address = 0x4CCF + profile["driver_delta"] + operand
        at = offset(bank, address)
        pointer = struct.unpack_from("<H", rom, at)[0]
        row = modulation_walk(rom, bank, pointer)
        row["tableByteOffset"] = operand
        row["pointerSource"] = dict(address=address, sourceOffset=at,
                                     sourceHex=rom[at:at + 2].hex(), sha256=sha(rom[at:at + 2]))
        modulation.append(row)
    envelope = []
    for bank, operand in sorted({(row["bank"], bytes.fromhex(row["sourceHex"])[1])
                               for row in operands.values()
                               if (bytes.fromhex(row["sourceHex"])[0] & 0xFE) == 0xDC}):
        # Observed presets stay within byte addition and comprise phase1,
        # phase2, phase2's extra target byte, and phase4.
        assert operand <= 251
        address = 0x4BD0 + profile["driver_delta"] + operand
        at = offset(bank, address)
        envelope.append(dict(bank=bank, tableByteOffset=operand, address=address,
                             sourceOffset=at, sourceHex=rom[at:at + 4].hex(),
                             sha256=sha(rom[at:at + 4])))
    return dict(dependency="Main sequence control-flow report still awaits independent review; settings are observed references, not complete runtime state.",
                settingCommands=sorted(operands.values(), key=lambda row: (row["bank"], row["address"])),
                modulationScripts=modulation, envelopePresets=envelope)


def inspect(profile: dict, output: Path) -> dict:
    path = gbc_rom(profile["title"])
    rom = path.read_bytes()
    assert sha(rom) == profile["sha256"]
    delta = profile["driver_delta"]
    sources = []
    # Half-open, instruction-aligned ranges. The known bank-one driver is
    # identical in each title's second audio bank, verified per excerpt.
    ranges = [("update-schedule", 0x404C, 0x4226),
              ("modulation", 0x4226, 0x42B5),
              ("envelope", 0x42B5, 0x436E),
              ("control-cycle", 0x436E, 0x4398),
              ("global-fade", 0x4398, 0x43E7),
              ("gate-start-release", 0x44A0, 0x44F3),
              ("hardware-output", 0x44F3, 0x4704)]
    for name, first, end in ranges:
        first += delta
        end += delta
        raw = rom[first:end]
        filename = f"{profile['id']}-{name}.txt"
        (output / filename).write_text(excerpt(rom, first, end))
        copies = []
        for bank in profile["banks"]:
            at = offset(bank, first)
            assert rom[at:at + len(raw)] == raw
            copies.append(dict(bank=bank, address=first, sourceOffset=at,
                               bytes=len(raw), sha256=sha(raw)))
        sources.append(dict(file=filename, copies=copies))
    idle_start, interrupt_start, interrupt_end = ((0x220, 0x23C, 0x32D)
                                                if profile["id"] == "thps1"
                                                else (0x251, 0x267, 0x358))
    assert rom[0x40:0x43] == b"\xc3" + struct.pack("<H", interrupt_start)
    assert rom[0x50] == 0xD9  # Timer vector returns without enqueueing work.
    for name, first, end in [("idle-update", idle_start, interrupt_start),
                             ("vblank", interrupt_start, interrupt_end),
                             ("vblank-vector", 0x40, 0x43),
                             ("timer-vector", 0x50, 0x51)]:
        filename = f"{profile['id']}-{name}.txt"
        (output / filename).write_text(excerpt(rom, first, end))
        sources.append(dict(file=filename, copies=[dict(bank=0, address=first,
                                                       sourceOffset=first, bytes=end-first,
                                                       sha256=sha(rom[first:end]))]))
    frequency_raw = rom[0x4A40 + delta:0x4BC0 + delta]
    frequency_table = struct.unpack("<192H", frequency_raw)
    tables = []
    # Pitch normalization proves exactly 192 entries. Wave selection takes a
    # low nibble, but only the first eight 16-byte shapes fit before the next
    # source-referenced table. Retain them as the bounded region, not a claim
    # that all 16 possible selectors are valid.
    for name, first, size in [("pitch-periods", 0x4A40, 384),
                              ("duration-counts", 0x4BC0, 16),
                              ("wave-region-before-modulation-table", 0x4C4F, 128)]:
        first += delta
        for bank in profile["banks"]:
            at = offset(bank, first)
            raw = rom[at:at + size]
            tables.append(dict(name=name, bank=bank, address=first, sourceOffset=at,
                               bytes=size, sha256=sha(raw), sourceHex=raw.hex()))
    enqueue_raw = rom[0x3F90:0x3F9A]
    state = profile["state"]
    assert enqueue_raw == b"\x21" + struct.pack("<H", state + 0x12) + bytes.fromhex("34 23 3e 03 86 77 c9")
    filename = f"{profile['id']}-enqueue.txt"
    (output / filename).write_text(excerpt(rom, 0x3F90, 0x3F9A))
    enqueue_sites = []
    for at in range(0x4000 - 2):
        if rom[at:at + 3] == bytes.fromhex("cd 90 3f"):
            enqueue_sites.append(at)
    return dict(id=profile["id"], romSha256=profile["sha256"], sources=sources,
                tables=tables, arithmetic=arithmetic_checks(frequency_table),
                referencedSettings=referenced_settings(rom, profile),
                enqueue=dict(address=0x3F90, bytes=10, sha256=sha(enqueue_raw),
                             file=filename, callByteMatches=enqueue_sites,
                             note="Call-byte matches are candidates, not independent reachability proof."),
                pitchPeriodTable=list(frequency_table),
                pitchExamples=[dict(value=value, register=native_pitch(value, frequency_table)[0])
                               for value in [0, 16, 191, 192, 384, 768, 1024, 49152, 65535]])


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=ROOT / "TestOutput/gbc-thps12-audio-state")
    args = parser.parse_args()
    args.output.mkdir(parents=True, exist_ok=True)
    results = [inspect(profile, args.output) for profile in PROFILES]
    report = dict(scope="source-state-research-only; no scheduler or PCM oracle", games=results)
    (args.output / "state-evidence.json").write_text(json.dumps(report, indent=2) + "\n")
    print(json.dumps(dict(output=str(args.output), games=len(results),
                          rateInputsPerGame=65536, pitchInputsPerGame=65536)))


if __name__ == "__main__":
    main()

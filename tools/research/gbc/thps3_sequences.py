"""Bounded original-instruction THPS3 bank-3F sequence state/read investigation.

No portable sequence interpreter, clock or APU. Reports exact executed readers,
observed source spans and explicit-update traces. A bounded run is not a claim
that every order, pattern or instrument extent is closed.
"""
from __future__ import annotations

import argparse
from collections import Counter, defaultdict
import gzip
import json
import os
from pathlib import Path
import struct
import tempfile

from thps3_audio import DEFAULT_ROM, ROOT, SHA, require, sha, source
from thps12_audio_instruction_probe import Cpu
from validate_audio_events_export import write_report

BASE, SIZE, BANK = 0xC400, 111, 0x3F
MAX_INSTRUCTIONS = 50_000_000
MAX_EVENTS = 1_000_000


def apu(address: int) -> bool:
    return 0xFF10 <= address <= 0xFF26 or 0xFF30 <= address <= 0xFF3F


class ReadMemory(bytearray):
    owner = None

    def __getitem__(self, key):
        value = super().__getitem__(key)
        if isinstance(key, int) and self.owner is not None:
            self.owner.observe_read(key & 65535, value)
        return value


class SequenceCpu(Cpu):
    def __init__(self, rom: bytes):
        require(len(rom) == 1048576 and sha(rom) == SHA, "Unverified THPS3 cartridge")
        super().__init__(rom)
        self.mem[0x4000:0x8000] = rom[BANK * 0x4000:(BANK + 1) * 0x4000]
        self.mem = ReadMemory(self.mem)
        self.mem.owner = self
        self.observing = False
        self.fetching = False
        self.instruction = 0
        self.ordinal = 0
        self.events: list[dict] = []
        self.executed_pcs = Counter()
        self.reads = defaultdict(Counter)
        self.write_locations = defaultdict(Counter)
        self.external_reads = defaultdict(Counter)
        self.phase = "Setup"

    def byte(self) -> int:
        self.fetching = True
        try:
            return super().byte()
        finally:
            self.fetching = False

    def observe_read(self, address: int, value: int) -> None:
        if not self.observing or self.fetching or 0xC700 <= address <= 0xC7FF:
            return
        self.reads[self.instruction][address] += 1
        if not (0x4000 <= address < 0x8000 or BASE <= address < BASE + SIZE):
            self.external_reads[(self.instruction, address)][value] += 1

    def step(self) -> None:
        require(self.executed < MAX_INSTRUCTIONS, "Sequence instruction bound exceeded")
        self.instruction = self.pc
        require(0x4000 <= self.pc <= 0x48F0, f"Sequence execution left proven driver code at {self.pc:04X}")
        self.executed_pcs[self.pc] += 1
        self.observing = True
        try:
            super().step()
        finally:
            self.observing = False

    def write_mem(self, address: int, value: int) -> None:
        super().write_mem(address, value)
        if self.observing and not 0xC700 <= address <= 0xC7FF:
            self.write_locations[self.instruction][address] += 1
            require(BASE <= address < BASE + SIZE or apu(address), f"Unexpected sequence write {address:04X}")
            if apu(address):
                require(self.ordinal < MAX_EVENTS, "Sequence APU event bound exceeded")
                self.ordinal += 1
                self.events.append(dict(ordinal=self.ordinal, phase=self.phase, bank=BANK,
                                        instructionAddress=self.instruction, register=address, value=value & 255))

    def state(self) -> bytes:
        return bytes(self.mem[BASE:BASE + SIZE])

    def control_key(self) -> bytes:
        # Include CPU return context and all written APU bytes, even if the read
        # census later proves them irrelevant. The source has no other writes.
        return self.state() + bytes(self.r) + bytes([self.f]) + bytes(self.mem[0xFF10:0xFF40])

    def operation(self, entry: int, selector: int | None = None) -> dict:
        self.events.clear()
        self.writes.clear()
        self.phase = "Update" if entry == 0x4006 else "Primary" if entry == 0x4000 else "Secondary"
        if selector is not None:
            self.r[3] = selector
        before = self.state()
        start = self.executed
        self.call(entry, 16384)
        after = self.state()
        encoded = b"".join(struct.pack("<HHB", event["instructionAddress"], event["register"], event["value"])
                           for event in self.events)
        return dict(entry=entry, selector=selector, beforeHex=before.hex(), afterHex=after.hex(),
                    afterSha256=sha(after), cpuReturnRegisters=self.r.copy(), cpuReturnFlags=self.f,
                    firstWriteOrdinal=self.events[0]["ordinal"] if self.events else None,
                    lastWriteOrdinal=self.ordinal, writes=self.events.copy(), writesSha256=sha(encoded),
                    instructions=self.executed - start)


def spans(addresses) -> list[tuple[int, int]]:
    result = []
    for address in sorted(set(addresses)):
        if result and address == result[-1][0] + result[-1][1]:
            result[-1] = (result[-1][0], result[-1][1] + 1)
        else:
            result.append((address, 1))
    return result


def write_trace(path: Path, data: bytes, protected: dict) -> None:
    target = path.resolve()
    require(target not in protected, "Sequence trace would replace an input")
    if target.exists():
        require(target.is_file() and not any(os.path.samefile(target, item) for item in protected),
                "Sequence trace aliases an input")
    target.parent.mkdir(parents=True, exist_ok=True)
    descriptor, temporary = tempfile.mkstemp(prefix=target.name + ".", suffix=".tmp", dir=target.parent)
    try:
        with os.fdopen(descriptor, "wb") as stream:
            stream.write(data)
        if target.exists():
            require(not any(os.path.samefile(target, item) for item in protected), "Sequence trace became an input alias")
        os.replace(temporary, target)
    finally:
        if os.path.exists(temporary):
            os.unlink(temporary)


def scenario(rom: bytes, kind: str, slot: int, updates: int) -> tuple[dict, SequenceCpu]:
    cpu = SequenceCpu(rom)
    setup = [cpu.operation(0x4000, 0)]
    setup.append(cpu.operation(0x4000, slot if kind == "primary" else 1))
    prefix = []
    if kind == "secondary":
        prefix = [cpu.operation(0x4006) for _ in range(120)]
        setup.append(cpu.operation(0x4003, slot))
    rows = []
    seen = {sha(cpu.control_key()): 0}
    repeat = None
    for index in range(updates):
        row = cpu.operation(0x4006)
        # State and ordered event bytes remain in every source trace. Store the
        # full per-call output rather than deriving it from a neighboring pointer.
        rows.append(row)
        key = sha(cpu.control_key())
        if key in seen:
            repeat = dict(firstBoundary=seen[key], repeatedBoundary=index + 1,
                          periodUpdates=index + 1 - seen[key], keySha256=key)
            break
        seen[key] = index + 1
    external = [dict(instruction=pc, address=address, values=dict(sorted(values.items())))
                for (pc, address), values in sorted(cpu.external_reads.items())]
    return dict(kind=kind, slot=slot, initialPolicy="Zeroed RAM/APU context, original primary slot0, then requested primary or music1 +120 updates + actual secondary priority gate",
                setup=setup, musicPrefix=prefix, steps=rows, requestedUpdates=updates, executedUpdates=len(rows),
                repeatedControlState=repeat, closurePolicy="Full 111-byte state plus CPU return registers/flags and APU output bytes repeat; external input reads must be audited separately",
                externalReads=external, instructions=cpu.executed, registerWrites=cpu.ordinal,
                effectTargetTransitions=[dict(step=index, before=row["beforeHex"][0x5F * 2:0x61 * 2],
                                              after=row["afterHex"][0x5F * 2:0x61 * 2])
                                         for index, row in enumerate(rows)
                                         if row["beforeHex"][0x5F * 2:0x61 * 2] != row["afterHex"][0x5F * 2:0x61 * 2]]), cpu


def investigate(rom_path: Path, output: Path, updates: int) -> dict:
    require(1 <= updates <= 16384, "Updates must be 1..16384")
    rom_path = rom_path.resolve(strict=True)
    stat = rom_path.stat()
    rom = rom_path.read_bytes()
    require(len(rom) == 1048576 and sha(rom) == SHA, "Unverified THPS3 cartridge")
    protected = {rom_path: (stat.st_size, stat.st_mtime_ns, sha(rom))}
    output = output.resolve()
    require(output.is_relative_to((ROOT / "TestOutput").resolve()), "Research output must stay under TestOutput")
    all_reads = defaultdict(Counter)
    all_writes = defaultdict(Counter)
    all_code = Counter()
    summaries = []
    total_instructions = total_events = total_bytes = 0
    for kind, slots in (("primary", range(7)), ("secondary", range(32))):
        for slot in slots:
            result, cpu = scenario(rom, kind, slot, updates)
            total_instructions += cpu.executed
            total_events += cpu.ordinal
            require(total_instructions <= MAX_INSTRUCTIONS and total_events <= MAX_EVENTS,
                    "Aggregate source sweep exceeds execution bound")
            payload = (json.dumps(result, separators=(",", ":")) + "\n").encode()
            total_bytes += len(payload)
            require(total_bytes <= 128 * 1024 * 1024, "Aggregate source traces exceed 128 MiB")
            require(len(payload) <= 32 * 1024 * 1024, "Sequence trace exceeds 32 MiB")
            compressed = gzip.compress(payload, mtime=0)
            name = f"{kind}-{slot:02d}.json.gz"
            write_trace(output / name, compressed, protected)
            for pc, values in cpu.reads.items():
                all_reads[pc].update(values)
            for pc, values in cpu.write_locations.items():
                all_writes[pc].update(values)
            all_code.update(cpu.executed_pcs)
            summaries.append({key: result[key] for key in ("kind", "slot", "executedUpdates", "repeatedControlState",
                                                           "externalReads", "instructions", "registerWrites", "effectTargetTransitions")})
            summaries[-1]["trace"] = dict(path=name, bytes=len(compressed), sha256=sha(compressed),
                                          decodedBytes=len(payload), decodedSha256=sha(payload))
            print(json.dumps(summaries[-1]), flush=True)
    reader_rows = []
    for pc, addresses in sorted(all_reads.items()):
        reader_rows.append(dict(instruction=pc, instructionSource=source(rom, BANK, pc, 1),
                                sourceSpans=[source(rom, bank, start, size)
                                             for bank, lower, upper in ((0, 0, 0x4000), (BANK, 0x4000, 0x8000))
                                             for start, size in spans(at for at in addresses if lower <= at < upper)],
                                ramReads=dict(sorted((at, count) for at, count in addresses.items() if at >= 0x8000))))
    report = dict(schemaVersion=1, romSha256=SHA, bank=BANK, stateBase=BASE, stateBytes=SIZE,
                  scope="Observed original-instruction readers and explicit update state; only reported repeated-state boundaries close; no cycle/interrupt/APU/PCM model",
                  requestedUpdates=updates, scenarios=summaries, sourceInstructionsExecuted=total_instructions,
                  registerWrites=total_events, executedInstructionStarts=len(all_code), executedInstructions=dict(sorted(all_code.items())),
                  readers=reader_rows, writers=[dict(instruction=pc, addresses=dict(sorted(addresses.items())))
                                               for pc, addresses in sorted(all_writes.items())])
    final = rom_path.stat()
    require((final.st_size, final.st_mtime_ns, sha(rom_path.read_bytes())) == protected[rom_path], "ROM changed during investigation")
    report["originalsUnchanged"] = True
    write_report(output / "census.json", report, protected)
    return report


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--rom", type=Path, default=DEFAULT_ROM)
    parser.add_argument("--output", type=Path, default=ROOT / "TestOutput/gbc-thps3-sequences")
    parser.add_argument("--updates", type=int, default=1200)
    args = parser.parse_args()
    result = investigate(args.rom, args.output, args.updates)
    print(json.dumps({key: result[key] for key in ("sourceInstructionsExecuted", "registerWrites", "originalsUnchanged")}))


if __name__ == "__main__":
    main()

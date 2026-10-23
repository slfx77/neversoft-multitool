"""Broaden untimed driver coverage using native instructions for every music/effect slot.

This is an instruction-derived oracle, distinct from real BizHawk captures.
The source runner has no cycle clock, interrupts, mapper or APU. Each step
explicitly calls the VBlank enqueue routine before the complete driver drain.
Requests are seeded into driver bytes; native priority/repeat gating is bypassed.
"""
from __future__ import annotations

import argparse
import json
import struct
from pathlib import Path
from gbc_sample_paths import build_dir

from inspect_thps12_audio_tables import PROFILES, ROOT, sha
from thps12_audio_instruction_probe import Cpu
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import gbc_rom  # noqa: E402


def apu_writes(cpu: Cpu) -> list[tuple[int, int]]:
    return [(address, value) for address, value in cpu.writes
            if 0xFF10 <= address <= 0xFF26 or 0xFF30 <= address <= 0xFF3F]


def write_hash(writes: list[tuple[int, int]]) -> str:
    return sha(b"".join(struct.pack("<HB", address, value) for address, value in writes))


def build(profile: dict, steps: int) -> dict:
    rom = gbc_rom(profile["title"]).read_bytes()
    assert sha(rom) == profile["sha256"]
    base = profile["state"]
    scenarios = []
    instructions = 0
    for kind, slots in (("music", 15), ("effect", 29 if profile["id"] == "thps1" else 32)):
        for slot in range(slots):
            bank = rom[profile["bank_table"] + slot] if kind == "music" and slot else 1
            assert bank in profile["banks"]
            cpu = Cpu(rom)
            cpu.mem[0x4000:0x8000] = rom[bank * 16384:(bank + 1) * 16384]
            instructions += cpu.call(0x4000)
            initialization = dict(stateSha256=sha(cpu.mem[base:base + 288]),
                                  writes=[list(item) for item in apu_writes(cpu)])
            # Explicit accepted request input, independent of public selector API.
            # The native pending consumer/descriptor interpreter performs changes.
            cpu.mem[base + (1 if kind == "music" else 2)] = slot
            if kind == "effect":
                cpu.mem[base + 0x17] = 1
            before = bytes(cpu.mem[base:base + 288])
            samples = []
            for step in range(steps):
                cpu.writes.clear()
                instructions += cpu.call(0x3F90)
                instructions += cpu.call(0x4002)
                writes = apu_writes(cpu)
                samples.append(dict(step=step, stateSha256=sha(cpu.mem[base:base + 288]),
                                    writeCount=len(writes), writesSha256=write_hash(writes)))
            scenarios.append(dict(kind=kind, slot=slot, bank=bank, initialization=initialization,
                                  beforeHex=before.hex(), steps=samples))
    print(f"{profile['id']}: {len(scenarios)} source scenarios, {len(scenarios) * steps} drains, "
          f"{instructions} native instructions.", flush=True)
    return dict(profile=profile["id"], romSha256=profile["sha256"], stateBase=base,
                sourceInstructionsExecuted=instructions, scenarios=scenarios)


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--steps", type=int, default=120)
    parser.add_argument("--output", type=Path, default=ROOT
                        / "tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps12AudioSequences.json")
    args = parser.parse_args()
    if not 1 <= args.steps <= 600:
        raise ValueError("Steps must be bounded to1..600")
    result = dict(schemaVersion=1,
                  scope="Bounded native instruction execution; explicit enqueue then drain; no interrupt interleaving, timing, APU or PCM claim",
                  requestPolicy="Accepted pending selectors are seeded; priority/repeat gate bypassed",
                  writeHashEncoding="Ordered register little-endian u16 followed by value u8, including repeated writes",
                  profiles=[build(profile, args.steps) for profile in PROFILES])
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(result, indent=2) + "\n")


if __name__ == "__main__":
    main()

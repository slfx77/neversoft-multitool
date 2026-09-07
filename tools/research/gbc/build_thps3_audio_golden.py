"""Independent THPS3 audio catalog, source-instruction and native-capture goldens.

Expected state/write values come from original cartridge instructions or the
retained BizHawk trace, never from the production C# helper.
"""
from __future__ import annotations

import argparse
import csv
import json
from pathlib import Path
import struct

from thps3_audio import (DEFAULT_ROM, ROOT, SHA, WaveCpu, apu_writes, read,
                        selectors, sequence_records, secondary_effect_records, sha, stream_records)


def write_hash(writes: list[tuple[int, int]]) -> str:
    return sha(b"".join(struct.pack("<HB", *item) for item in writes))


def native_capture(directory: Path) -> dict:
    manifest = json.loads((directory / "run.json").read_text())
    comparison = json.loads((directory / "wave-source-comparison.json").read_text())
    assert manifest["probeCompleted"] and manifest["originalsUnchanged"] and comparison["matched"]
    def rows(name):
        with (directory / name).open(newline="") as stream:
            return list(csv.DictReader(stream, delimiter="\t"))
    states, writes = rows("wave-states.tsv"), rows("wave-writes.tsv")
    before = next(row for row in states if row["phase"] == "before-setup")
    after = next(row for row in states if row["phase"] == "setup-complete")
    grouped = {}
    for row in writes:
        pc = int(row["PC"], 16)
        grouped.setdefault(int(row["block"]), []).append(dict(ordinal=int(row["ordinal"]),
            phase="Setup" if pc >= 0x4000 else "Timer", codeBank=0x3D if pc >= 0x4000 else 0,
            mappedBank=int(row["bank"], 16), instructionAddress=pc,
            register=int(row["register"], 16), value=int(row["A_before_write"], 16)))
    starts = {int(row["block"]): row for row in states if row["phase"] == "block-before"}
    ends = {int(row["block"]): row for row in states if row["phase"] == "timer-complete"}
    return dict(sourceDirectory=str(directory.relative_to(ROOT)).replace("\\", "/"),
                intervention=manifest["intervention"],
                traceHashes={name: sha((directory / name).read_bytes()) for name in ("wave-states.tsv", "wave-writes.tsv")},
                stream=6, beforeHex=before["state_hex"], preSetupNr51=int(before["routing_hex"], 16),
                afterSetupHex=after["state_hex"], setupWrites=grouped[0],
                steps=[dict(block=index-1, interruptedBank=int(starts[index]["bank"], 16),
                            afterHex=ends[index]["state_hex"], writes=grouped[index]) for index in sorted(starts)])


def build(rom: bytes, capture_directory: Path) -> dict:
    assert len(rom) == 1048576 and sha(rom) == SHA
    streams = stream_records(rom)
    instructions = 0
    for row in streams:
        raw = read(rom, row["source"]["bank"], row["source"]["address"], row["source"]["bytes"])
        row["nibbleSha256"] = sha(bytes(n for value in raw for n in (value >> 4, value & 15)))
        cpu = WaveCpu(rom)
        cpu.call(0x4009)
        cpu.writes.clear()
        cpu.mem[0xFF25] = 0xFF
        before = cpu.mem[0xC467:0xC46F].hex()
        cpu.r[3] = row["index"]
        cpu.call(0x4003)
        row["sourceReplay"] = dict(beforeHex=before, preSetupNr51=0xFF,
            afterSetupHex=cpu.mem[0xC467:0xC46F].hex(), setupWrites=apu_writes(cpu), steps=[])
        for block in range(row["blocks"]):
            cpu.writes.clear()
            cpu.call(0x095E, 1024)
            writes = apu_writes(cpu)
            row["sourceReplay"]["steps"].append(dict(block=block, interruptedBank=0x3D,
                afterHex=cpu.mem[0xC467:0xC46F].hex(), writeCount=len(writes), writesSha256=write_hash(writes)))
        instructions += cpu.executed
    priorities = []
    for slot in range(8):
        for priority in (0, 1, 0xA5):
            for routing in (0, 0xBB, 0xFF):
                cpu = WaveCpu(rom)
                cpu.call(0x4009)
                cpu.mem[0xC467:0xC46F] = bytes([3, 0, 1, 0x3E, 0xC4, 0x5E, 0xA7, priority])
                cpu.mem[0xFF25] = routing
                before = cpu.mem[0xC467:0xC46F].hex()
                cpu.writes.clear()
                cpu.r[3] = slot
                cpu.call(0x4003)
                writes = apu_writes(cpu)
                priorities.append(dict(stream=slot, beforeHex=before, preSetupNr51=routing,
                    accepted=bool(writes), afterHex=cpu.mem[0xC467:0xC46F].hex(), writes=writes))
                instructions += cpu.executed
    return dict(schemaVersion=1, romSha256=SHA,
                scope="Original source instructions and separate native BizHawk observations; no production-derived expectations, APU or cycle rendering",
                gameSelectors=selectors(rom),
                drivers=[dict(bank=bank, sequences=sequence_records(rom, bank), secondaryEffects=secondary_effect_records(rom, bank))
                         for bank in (0x3D, 0x3F)], streams=streams, priorityCases=priorities,
                sourceInstructionsExecuted=instructions, nativeCapture=native_capture(capture_directory))


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--rom", type=Path, default=DEFAULT_ROM)
    parser.add_argument("--native-run", type=Path, default=ROOT / "TestOutput/gbc-bizhawk/thps3-wave-stream-02")
    parser.add_argument("--output", type=Path, default=ROOT / "tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps3Audio.json")
    args = parser.parse_args()
    result = build(args.rom.read_bytes(), args.native_run)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(result, indent=2) + "\n")
    print(json.dumps(dict(streams=len(result["streams"]), sourceBlocks=sum(row["blocks"] for row in result["streams"]),
                          priorityCases=len(result["priorityCases"]), sourceInstructions=result["sourceInstructionsExecuted"],
                          nativeBlocks=len(result["nativeCapture"]["steps"]))))


if __name__ == "__main__":
    main()

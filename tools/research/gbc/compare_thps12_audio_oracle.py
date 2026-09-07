"""Compare completed native BizHawk drains with bounded source instruction execution.

Only source state and ordered APU writes are compared. The instruction runner
does not model cycles or interrupts; drains crossing frames are reported apart.
"""
from __future__ import annotations

import argparse
import csv
import json
import re
from pathlib import Path

from inspect_thps12_audio_tables import PROFILES, sha
from thps12_audio_instruction_probe import Cpu


def rows(path: Path) -> list[dict]:
    with path.open(newline="") as stream:
        return list(csv.DictReader(stream, delimiter="\t"))


def compare(directory: Path) -> dict:
    manifest = json.loads((directory / "run.json").read_text())
    assert manifest["probeCompleted"] and manifest["originalsUnchanged"]
    profile = next(p for p in PROFILES if p["id"] == manifest["intervention"]["profile"])
    config = (directory / "probe-config.lua").read_text()
    log = (directory / "probe.txt").read_text()
    declared_bound = int(re.search(r"max_drains=(\d+)", config).group(1))
    completed_count = int(re.search(r"complete frame=\d+ drains=(\d+)", log).group(1))
    exceeded_bound = completed_count > declared_bound
    rom = Path(manifest["copiedRom"]).read_bytes()
    assert sha(rom) == profile["sha256"]
    pairs = {}
    for row in rows(directory / "drains.tsv"):
        pair = pairs.setdefault(int(row["drain"]), {})
        assert row["kind"] not in pair
        pair[row["kind"]] = row
    writes = {}
    for row in rows(directory / "register-writes.tsv"):
        writes.setdefault(int(row["drain"]), []).append(row)
        bank = int(row["actual_bank"])
        address = int(row["PC"], 16)
        source = bytes.fromhex(row["instruction_hex"])
        assert rom[bank*16384+address-0x4000:bank*16384+address-0x4000+len(source)] == source
        assert source[0] in (0xE0, 0xE2)
        assert row["bank_fingerprint"] == rom[bank*16384+0x2000:bank*16384+0x2010].hex()
        if source[0] == 0xE0:
            assert int(row["register"], 16) == 0xFF00 + source[1]
    results, mismatches = [], []
    for number, pair in sorted(pairs.items()):
        if set(pair) != {"before", "after"}:
            results.append(dict(drain=number, status="incomplete-at-capture-bound"))
            continue
        before, after = pair["before"], pair["after"]
        if before["frame"] != after["frame"] or before["actual_bank"] != after["actual_bank"]:
            results.append(dict(drain=number, status="frame-or-bank-transition", beforeFrame=before["frame"], afterFrame=after["frame"]))
            continue
        bank = int(before["actual_bank"])
        cpu = Cpu(rom)
        cpu.mem[0x4000:0x8000] = rom[bank*16384:(bank+1)*16384]
        base = profile["state"]
        state = bytes.fromhex(before["state_hex"])
        expected_state = bytes.fromhex(after["state_hex"])
        assert len(state) == len(expected_state) == 0x120
        cpu.mem[base:base+0x120] = state
        cpu.writes.clear()
        instructions = cpu.call(0x4002)
        actual_state = bytes(cpu.mem[base:base+0x120])
        expected_writes = [(int(row["register"], 16), int(row["A_before_LDH"], 16)) for row in writes.get(number, [])]
        actual_writes = [(address,value) for address,value in cpu.writes
                         if 0xFF10 <= address <= 0xFF26 or 0xFF30 <= address <= 0xFF3F]
        state_equal, writes_equal = actual_state == expected_state, actual_writes == expected_writes
        row = dict(drain=number, frame=int(before["frame"]), bank=bank,
                   stateEqual=state_equal, registerWritesEqual=writes_equal,
                   registerWrites=len(expected_writes), instructions=instructions,
                   status="match" if state_equal and writes_equal else "mismatch")
        results.append(row)
        if row["status"] == "mismatch" and len(mismatches) < 32:
            mismatches.append(dict(**row, differences=[dict(offset=i, native=a, instructionRunner=b)
                                                       for i,(a,b) in enumerate(zip(expected_state, actual_state)) if a != b],
                                   nativeWrites=expected_writes, instructionWrites=actual_writes))
    counts = {status: sum(row["status"] == status for row in results) for status in sorted({row["status"] for row in results})}
    report = dict(profile=profile["id"], romSha256=profile["sha256"], runDirectory=str(directory.resolve()),
                  scope="exact state bytes and ordered raw LDH register writes; cycle timing not compared",
                  counts=counts, comparedRegisterWrites=sum(row.get("registerWrites", 0) for row in results),
                  declaredDrainBound=declared_bound, reportedDrainEntries=completed_count,
                  captureExceededDeclaredBound=exceeded_bound,
                  overlapObserved=manifest["audioOverlapObserved"], restorationObserved=manifest["audioRestorationObserved"],
                  results=results, firstMismatches=mismatches)
    (directory / "source-instruction-comparison.json").write_text(json.dumps(report, indent=2) + "\n")
    return report


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    args = parser.parse_args()
    result = compare(args.directory)
    print(json.dumps({key: result[key] for key in ("profile", "counts", "comparedRegisterWrites", "overlapObserved", "restorationObserved", "captureExceededDeclaredBound")}))
    if result["counts"].get("mismatch", 0) or result["captureExceededDeclaredBound"]:
        raise SystemExit(1)


if __name__ == "__main__":
    main()

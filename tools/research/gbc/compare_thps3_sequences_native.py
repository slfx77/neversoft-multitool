"""Compare retained bank3F native operation snapshots against original instructions.

Every replay restores the recorded 111 native bytes and AF/BC/DE/HL inputs. The
source runner has no interrupts or APU; nested operations are retained separately
as exclusions instead of silently reconstructing an interrupted call's inputs.
"""
from __future__ import annotations

import argparse
import csv
import io
import json
from pathlib import Path

from thps3_sequences import BASE, SIZE, SequenceCpu
from thps3_audio import DEFAULT_ROM, SHA, require, sha
from validate_audio_events_export import unique_object, write_report


def registers_hex(cpu: SequenceCpu) -> str:
    return bytes([cpu.r[7], cpu.f, cpu.r[0], cpu.r[1], cpu.r[2], cpu.r[3], cpu.r[4], cpu.r[5]]).hex()


def compare(directory: Path, rom_path: Path = DEFAULT_ROM) -> tuple[dict, dict]:
    directory = directory.resolve(strict=True)
    protected = {}

    def read_file(path: Path, limit: int = 16 * 1024 * 1024) -> bytes:
        path = path.resolve(strict=True)
        stat = path.stat()
        require(path.is_file() and stat.st_size <= limit, "Capture input exceeds its extent bound")
        data = path.read_bytes()
        require(len(data) == stat.st_size, "Capture input changed during read")
        protected[path] = (stat.st_size, stat.st_mtime_ns, sha(data))
        return data

    manifest = json.loads(read_file(directory / "run.json"), object_pairs_hook=unique_object)
    require(manifest["probeCompleted"] and manifest["originalsUnchanged"] and manifest["interventionValid"],
            "Native sequence run did not finish with verified intervention/source protection")
    require(manifest["audioSequenceMode"] in ("natural", "effect"), "Unknown native sequence mode")
    rom = read_file(rom_path, 1048576)
    require(len(rom) == 1048576 and sha(rom) == SHA, "Unverified cartridge")
    require(manifest["originalHashes"][str(rom_path.resolve())] == SHA, "Native run cartridge identity differs")

    def rows(name: str):
        data = read_file(directory / name)
        return list(csv.DictReader(io.StringIO(data.decode()), delimiter="\t"))

    states = rows("sequence-states.tsv")
    writes = rows("sequence-writes.tsv")
    requests = rows("sequence-requests.tsv")
    require(len(states) <= 2400 and len(writes) <= 32768 and len(requests) <= 4096, "Capture row bound exceeded")
    before, after, grouped = {}, {}, {}
    for row in states:
        target = before if row["kind"] == "before" else after if row["kind"] == "after" else None
        require(target is not None and int(row["operation"]) not in target, "Duplicate/unknown state row")
        target[int(row["operation"])] = row
    for ordinal, row in enumerate(writes, 1):
        require(int(row["ordinal"]) == ordinal and int(row["bank"], 16) == 0x3F, "Write ordinal/bank differs")
        pc = int(row["PC"], 16)
        source_bytes = bytes.fromhex(row["instruction_hex"])
        at = 0x3F * 16384 + pc - 0x4000
        require(0x4000 <= pc <= 0x48F0 and rom[at:at + len(source_bytes)] == source_bytes,
                "Native captured APU instruction bytes differ")
        grouped.setdefault(int(row["operation"]), []).append(dict(ordinal=ordinal, phase=row["phase"], bank=0x3F,
            instructionAddress=pc, register=int(row["register"], 16), value=int(row["A_before_write"], 16)))
    require(before.keys() == after.keys(), "Incomplete native operation pairs")
    require(not (set(grouped) - set(before) - {0}), "Native writes refer to missing operation pairs")
    nested_ids = {identifier for identifier, row in before.items() if int(row["depth"]) > 1}
    # A depth-one parent containing a nested operation also includes that child's
    # state changes. Retain the parent as an exclusion until IRQ replay exists.
    exclusions, mismatches, results = [], [], []
    instructions = compared_writes = 0
    for identifier, first in sorted(before.items()):
        last = after[identifier]
        start, end = int(first["write_ordinal"]), int(last["write_ordinal"])
        nested = identifier in nested_ids or any(start <= int(before[child]["write_ordinal"]) < end
                                                and child != identifier for child in nested_ids)
        require(first["phase"] == last["phase"] and first["SP"] == last["SP"]
                and first["return_PC"] == last["return_PC"], "Mismatched native operation return boundary")
        if nested:
            exclusions.append(dict(operation=identifier, reason="Nested native driver operation requires explicit IRQ replay"))
            continue
        cpu = SequenceCpu(rom)
        cpu.mem[BASE:BASE + SIZE] = bytes.fromhex(first["state_hex"])
        raw = bytes.fromhex(first["AFBCDEHL_hex"])
        require(len(raw) == 8, "Invalid native register snapshot")
        cpu.r = [raw[2], raw[3], raw[4], raw[5], raw[6], raw[7], 0, raw[0]]
        cpu.f = raw[1]
        cpu.ordinal = start
        entry = {"Primary": 0x4000, "Secondary": 0x4003, "Update": 0x4006}[first["phase"]]
        require(int(first["PC"], 16) == entry, "Native operation did not start at its entry veneer")
        result = cpu.operation(entry)
        native_writes = grouped.get(identifier, [])
        differences = []
        if result["afterHex"] != last["state_hex"]:
            differences.append(dict(field="state", source=result["afterHex"], native=last["state_hex"]))
        if registers_hex(cpu) != last["AFBCDEHL_hex"]:
            differences.append(dict(field="registers", source=registers_hex(cpu), native=last["AFBCDEHL_hex"]))
        if result["writes"] != native_writes:
            differences.append(dict(field="writes", source=result["writes"][:32], native=native_writes[:32]))
        if cpu.ordinal != end:
            differences.append(dict(field="finalOrdinal", source=cpu.ordinal, native=end))
        if differences and len(mismatches) < 32:
            mismatches.append(dict(operation=identifier, phase=first["phase"], differences=differences))
        instructions += result["instructions"]
        compared_writes += len(native_writes)
        results.append(dict(operation=identifier, phase=first["phase"], beforeFrame=int(first["frame"]),
                            afterFrame=int(last["frame"]), beforeCounter=int(first["core_cycles"]),
                            afterCounter=int(last["core_cycles"]), instructions=result["instructions"],
                            writes=len(native_writes), afterSha256=result["afterSha256"],
                            externalReads=[dict(instruction=pc,address=address,values=dict(values))
                                           for (pc,address),values in sorted(cpu.external_reads.items())]))
    for path, expected in protected.items():
        stat = path.stat()
        require((stat.st_size, stat.st_mtime_ns, sha(path.read_bytes())) == expected, "Native comparison input changed")
    return dict(schemaVersion=1, romSha256=SHA, mode=manifest["audioSequenceMode"], matched=not mismatches,
                sourceDirectory=str(directory), originalsUnchanged=True,
                scope="Native complete operation snapshots versus original source instructions, all 111 bytes, input/output CPU registers and ordered APU writes; no cycle/interrupt/APU model",
                comparedOperations=len(results), comparedRegisterWrites=compared_writes,
                sourceInstructionsExecuted=instructions, excludedOperations=exclusions,
                registerWritesOutsideOperations=len(grouped.get(0, [])), requests=requests,
                intervention=manifest["intervention"], interventionApplications=manifest["interventionApplications"],
                traceHashes={path.name: value[2] for path,value in protected.items() if path.parent == directory},
                results=results, firstMismatches=mismatches), protected


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    parser.add_argument("--rom", type=Path, default=DEFAULT_ROM)
    args = parser.parse_args()
    result, protected = compare(args.directory, args.rom)
    write_report(args.directory / "sequence-source-comparison.json", result, protected)
    print(json.dumps({key: result[key] for key in ("matched", "comparedOperations", "comparedRegisterWrites",
                                                   "sourceInstructionsExecuted", "originalsUnchanged")}))
    if not result["matched"]:
        raise SystemExit(1)


if __name__ == "__main__":
    main()

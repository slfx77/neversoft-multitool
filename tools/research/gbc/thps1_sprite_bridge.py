"""Audit the THPS1 script/artwork boundary against retained original calls.

This unfinished bridge proof reuses immutable source/native captures. It does
not launch an emulator, implement a scheduler, or change prior reference files.
"""
from __future__ import annotations

import argparse
from collections import Counter
import json
from pathlib import Path

from make_thps1_artwork_reference import SEGMENTS, changes, schema
from thps1_sprite_timeline import instruction_step, semantic_contract
from thps1_sprites import ROM_PATH, SHA256, sha


ART_ADDRESSES = [address + delta for _, address, size in SEGMENTS for delta in range(size)]
ART_INDICES = {address: index for index, address in enumerate(ART_ADDRESSES)}
OWNERS = (0xC93B, 0xC981, 0xC9A4, 0xC9C7)
GLOBALS = sorted(set(0xC000 + address for address in semantic_contract(0x9A4)) - set(range(0xC9A4, 0xC9C7)))
SHARED = sorted(set(GLOBALS) & set(ART_ADDRESSES))
assert len(GLOBALS) == 152 and len(SHARED) == 84


def compact(bus, io, bank):
    return bytes(bus[address - 0xC000] if address < 0xE000 else io[address - 0xFF00]
                 for address in ART_ADDRESSES) + bytes((bank, io[0x70], io[0x4F] & 1))


def file_record(path):
    raw = path.read_bytes()
    return dict(name=path.name, bytes=len(raw), sha256=sha(raw))


def checked_native_file(record):
    raw = Path(record["path"]).read_bytes()
    assert len(raw) == record["bytes"] and sha(raw) == record["sha256"]
    return raw


def audit(rom, source, native, timeline_golden):
    references = {row["name"]: row for row in timeline_golden["cases"]}
    cases, extra_writes, palette_outcomes, owner_objects = [], Counter(), Counter(), Counter()
    seed = None
    for kind, rows in (("source", source["rows"]), ("native", native["pairs"])):
        for row in rows:
            name = row.get("name", f'native_{row.get("operation", 0):04d}')
            reference = references[name]
            obj = row["objectAddress"]
            before, after = (bytes.fromhex(row[phase]["fullBusHex"]) for phase in ("before", "after"))
            if kind == "native":
                assert before == checked_native_file(row["nativeFiles"]["before_bus"])
                assert after == checked_native_file(row["nativeFiles"]["after_bus"])
                io = checked_native_file(row["nativeFiles"]["before_io"])
                native_after_io = checked_native_file(row["nativeFiles"]["after_io"])
            else:
                io = bytes.fromhex(source["seedBeforeIoHex"])
                native_after_io = None
            cpu = instruction_step(rom, row["beforeRegisters"], before, io)
            original_after = bytes(cpu.mem[0xC000:0xE000])
            assert original_after == after
            assert cpu.executed == row["originalInstructions"]
            assert cpu.instruction_pcs == row["originalInstructionPcs"]
            assert [(v["address"], v["opcode"]) for v in cpu.commands] == [
                (v["address"], v["opcode"]) for v in reference["commands"]]
            before_art = compact(before, io, row["beforeRegisters"]["rom_bank"])
            after_art = compact(original_after, bytes(cpu.mem[0xFF00:]), cpu.bank)
            # This is the proposed merge, independent of original writes. Its
            # inputs are the existing checked script contract and command log.
            projected = bytearray(before_art)
            seq_after = dict(zip(reference["contractAddresses"], bytes.fromhex(reference["afterContractHex"])))
            for address in SHARED:
                projected[ART_INDICES[address]] = seq_after[address]
            owner_slot = OWNERS.index(obj) if obj in OWNERS else None
            if owner_slot is not None:
                projected[167 + owner_slot] = seq_after[obj + 4]
            projected[ART_INDICES[0xC021]] = projected[172] = 2
            palette_commands = [command for command in reference["commands"] if command["opcode"] in (0x44, 0x46)]
            if palette_commands:
                projected[ART_INDICES[0xFFFA]] = before[obj - 0xC000 + 29]
                palette_outcomes.update(command.get("outcome", "continue") for command in palette_commands)
            assert bytes(projected) == after_art, dict(name=name, differences=[
                (i, projected[i], after_art[i]) for i in range(175) if projected[i] != after_art[i]])
            if native_after_io is not None:
                # These are native scratch/bank selectors, not hardware clocks.
                assert bytes(cpu.mem[address] for address in (0xFFFA, 0xFF70, 0xFF4F)) == bytes(
                    native_after_io[address - 0xFF00] for address in (0xFFFA, 0xFF70, 0xFF4F))
                assert compact(after, native_after_io, row["afterRegisters"]["rom_bank"]) == after_art
            covered = set(SHARED)
            if owner_slot is not None:
                covered.add(obj + 4)
            outside = [write for write in cpu.source_writes if write["address"] in ART_INDICES and write["address"] not in covered]
            assert all(write["address"] in (0xC021, 0xFFFA) for write in outside), (name, outside)
            extra_writes.update((write["pc"], write["address"]) for write in outside)
            owner_objects[(obj, owner_slot)] += 1
            if seed is None:
                seed = before_art
            cases.append(dict(name=name, kind=kind, objectAddress=obj, ownerSlot=owner_slot,
                              beforeChanges=changes(seed, before_art), afterChanges=changes(before_art, after_art),
                              beforeSha256=sha(before_art), afterSha256=sha(after_art),
                              originalInstructions=cpu.executed,
                              instructionPcsSha256=sha(b"".join(pc.to_bytes(2, "little") for pc in cpu.instruction_pcs)),
                              extraOriginalWrites=outside,
                              scriptFrameWrites=[write for write in cpu.source_writes if write["address"] == obj + 4]))
    assert len(cases) == 1962
    return dict(schemaVersion=1, romSha256=SHA256, artControlBytes=175, artStateSegments=schema(),
                sharedGlobalAddresses=SHARED, fixedOwnerAddresses=list(OWNERS), seedArtControlHex=seed.hex(),
                sourceCases=source["cases"], nativeCases=native["calls"],
                originalInstructions=sum(case["originalInstructions"] for case in cases),
                extraWriteCensus=[dict(pc=pc, address=address, count=count) for (pc, address), count in sorted(extra_writes.items())],
                paletteCommandOutcomes=dict(palette_outcomes),
                objectCensus=[dict(objectAddress=obj, ownerSlot=slot, calls=count) for (obj, slot), count in owner_objects.items()],
                expectedValueProvenance="All artwork control results are extracted from original SM83 execution; native cases additionally match the actual captured 175-byte projection. The merge consumes the separately frozen script after-contract and dispatch order and is compared byte-for-byte. No semantic merge result supplies an expected value.",
                scope="One explicit general-script call only. All 84 shared globals are synchronized; fixed-owner byte 4 aliases only by actual object address. Original C021/current ROM-bank selection and palette scratch writes are included. Audio helper internals, hardware clocks, consumers and scheduling stay outside this contract.",
                cases=cases)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--rom", type=Path, default=ROM_PATH)
    parser.add_argument("--timeline", type=Path, default=Path("TestOutput/gbc-thps1-sprite-timeline"))
    parser.add_argument("--timeline-golden", type=Path, default=Path("tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps1SpriteTimeline.json"))
    parser.add_argument("--output", type=Path, default=Path("TestOutput/gbc-thps1-sprite-bridge/bridge-proof.json"))
    parser.add_argument("--golden", type=Path, default=Path("tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps1SpriteBridge.json"))
    args = parser.parse_args()
    rom = args.rom.read_bytes()
    assert sha(rom) == SHA256
    paths = [args.timeline / "source-instruction-cases.json", args.timeline / "native-pair-comparison.json", args.timeline_golden]
    identities = [file_record(path) for path in paths]
    source, native, timeline_golden = [json.loads(path.read_text(encoding="utf-8")) for path in paths]
    result = audit(rom, source, native, timeline_golden)
    result["inputs"] = identities
    assert identities == [file_record(path) for path in paths] and sha(args.rom.read_bytes()) == SHA256
    raw = (json.dumps(result, indent=2) + "\n").encode("utf-8")
    for path in (args.output, args.golden):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(raw)
    print(json.dumps(dict(cases=len(result["cases"]), instructions=result["originalInstructions"],
                          extraWrites=result["extraWriteCensus"], palette=result["paletteCommandOutcomes"],
                          golden=file_record(args.golden))))


if __name__ == "__main__":
    main()

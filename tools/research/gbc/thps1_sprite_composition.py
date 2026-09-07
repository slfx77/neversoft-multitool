"""Read-only THPS1 script/art contract bridge audit using retained original/native calls."""
from __future__ import annotations

import argparse
from collections import Counter
import json
from pathlib import Path

from thps1_sprites import ROM_PATH, SHA256, sha
from thps1_sprite_timeline import instruction_step, cpu_registers

SCRIPT_GLOBALS = sorted(
    {0xC041, 0xC078, 0xC10C, 0xC10D, 0xC1F3, 0xC1F4, 0xC1F9, 0xC1FA}
    | set(range(0xC158, 0xC1D8)) | set(range(0xC433, 0xC443)))
ART_SEGMENTS = [
    ("graphicsBankScratch", 0xC000, 1), ("frameScratch", 0xC007, 1),
    ("romBankShadow", 0xC021, 1), ("hardwareMode", 0xC02B, 1),
    ("queueAndWork", 0xC02F, 81), ("paletteProducer", 0xC10C, 2),
    ("activeObjectPalettes", 0xC158, 64), ("requestRecords", 0xC433, 16),
    ("ownerFrame0", 0xC93F, 1), ("ownerFrame1", 0xC985, 1),
    ("ownerFrame2", 0xC9A8, 1), ("ownerFrame3", 0xC9CB, 1),
    ("hramScratch", 0xFFFA, 1),
]
ART_ADDRESSES = [address + index for _, address, count in ART_SEGMENTS for index in range(count)]
OWNERS = [0xC93B, 0xC981, 0xC9A4, 0xC9C7]


def art_state(bus, io, rom_bank, wram_bank, vram_bank):
    assert len(bus) == 8192 and len(io) == 256
    return bytes((bus[address - 0xC000] if address < 0xE000 else io[address - 0xFF00])
                 for address in ART_ADDRESSES) + bytes((rom_bank, wram_bank, vram_bank))


def packed_writes(writes):
    return b"".join(row["pc"].to_bytes(2, "little") + row["address"].to_bytes(2, "little")
                    + bytes((row["value"],)) for row in writes).hex()


def audit(rom, source_path, native_path):
    source = json.loads(source_path.read_text(encoding="utf-8"))
    native = json.loads(native_path.read_text(encoding="utf-8"))
    assert sha(rom) == SHA256
    script_indices = {address: index + 35 for index, address in enumerate(SCRIPT_GLOBALS)}
    art_indices = {address: index for index, address in enumerate(ART_ADDRESSES)}
    shared = sorted(set(script_indices) & set(art_indices))
    assert len(SCRIPT_GLOBALS) == 152 and len(ART_ADDRESSES) == 172 and len(shared) == 84
    rows, native_io_matches = [], 0

    def run(row, io, wram_bank, kind, native_after_io=None):
        nonlocal native_io_matches
        before_bus = bytes.fromhex(row["before"]["fullBusHex"])
        cpu = instruction_step(rom, row["beforeRegisters"], before_bus, io)
        after_bus = bytes(cpu.mem[0xC000:0xE000])
        assert after_bus.hex() == row["after"]["fullBusHex"]
        assert cpu_registers(cpu) == row["afterRegisters"]
        assert cpu.executed == row["originalInstructions"]
        assert cpu.instruction_pcs == row["originalInstructionPcs"]
        before = art_state(before_bus, io, row["beforeRegisters"]["rom_bank"], wram_bank, io[0x4F] & 1)
        after = art_state(after_bus, bytes(cpu.mem[0xFF00:]), cpu.bank, wram_bank, cpu.mem[0xFF4F] & 1)
        obj = row["objectAddress"]; obj_before = bytes.fromhex(row["before"]["objectHex"])
        obj_after = bytes.fromhex(row["after"]["objectHex"])
        # This model projects final script-contract outputs only. It never feeds the
        # source runner and cannot synthesize an artwork acceptance/upload.
        expected = bytearray(before)
        for address in shared: expected[art_indices[address]] = after_bus[address - 0xC000]
        if obj in OWNERS: expected[art_indices[obj + 4]] = obj_after[4]
        expected[art_indices[0xC021]] = expected[172] = 2
        palette_visits = [visit for visit in row["commands"] if visit["opcode"] in (0x44, 0x46)]
        if palette_visits: expected[art_indices[0xFFFA]] = obj_before[29]
        assert expected == after, (row.get("name", row.get("operation")), [
            (index, expected[index], after[index]) for index in range(175) if expected[index] != after[index]])
        scratch_writes = [write for write in cpu.source_writes if write["address"] == 0xFFFA]
        assert len(scratch_writes) == len(palette_visits)
        assert [write["pc"] for write in scratch_writes] == [
            0x2EE7 if visit["opcode"] == 0x44 else 0x2F20 for visit in palette_visits]
        assert all(write["value"] == obj_before[29] for write in scratch_writes)
        assert before[173:] == after[173:]
        if native_after_io is not None:
            assert native_after_io[0xFA] == after[171]
            assert native_after_io[0x4F] == cpu.mem[0xFF4F]
            assert native_after_io[0x70] == cpu.mem[0xFF70]
            native_io_matches += 1
        effects = [write for write in cpu.source_writes if write["address"] in art_indices]
        rows.append(dict(name=row.get("name", f'native_{row.get("operation", 0):04d}'), kind=kind,
                         objectAddress=obj, ownerSlot=OWNERS.index(obj) if obj in OWNERS else None,
                         originalInstructions=cpu.executed, beforeArtHex=before.hex(), afterArtHex=after.hex(),
                         beforeObjectHex=obj_before.hex(), afterObjectHex=obj_after.hex(),
                         paletteAttemptCount=len(palette_visits),
                         paletteBusy=any(visit.get("outcome") == "paletteBusy" for visit in palette_visits),
                         artContractWritesHex=packed_writes(effects),
                         originalInstructionPcsSha256=sha(b"".join(pc.to_bytes(2,"little") for pc in cpu.instruction_pcs))))

    seed_io = bytes.fromhex(source["seedBeforeIoHex"])
    for row in source["rows"]: run(row, seed_io, seed_io[0x70] & 7, "source")
    for row in native["pairs"]:
        before_io = Path(row["nativeFiles"]["before_io"]["path"]).read_bytes()
        after_io = Path(row["nativeFiles"]["after_io"]["path"]).read_bytes()
        assert sha(before_io) == row["nativeFiles"]["before_io"]["sha256"]
        assert sha(after_io) == row["nativeFiles"]["after_io"]["sha256"]
        run(row, before_io, row["wramBank"], "native", after_io)
    assert len(rows) == 1962 and native_io_matches == 683
    return dict(schemaVersion=1, romSha256=SHA256,
                inputReports=[dict(name=path.name, sha256=sha(path.read_bytes())) for path in (source_path, native_path)],
                sharedGlobals=[dict(address=address, scriptOffset=script_indices[address], artOffset=art_indices[address])
                               for address in shared],
                scriptOnlyGlobals=[dict(address=address, scriptOffset=script_indices[address])
                                   for address in SCRIPT_GLOBALS if address not in art_indices],
                objectOwnerAliases=[dict(slot=slot, objectAddress=address, scriptObjectOffset=4,
                                         artOffset=art_indices[address + 4]) for slot, address in enumerate(OWNERS)],
                sourceSideEffects=[dict(address=0xC021, artOffset=2, value=2, entryPc=0x2C7F, writePc=8),
                                   dict(address=None, artOffset=172, value=2, entryPc=0x2C7F, writePc=0x000B),
                                   dict(address=0xFFFA, artOffset=171, value="object[29]",
                                        commandOpcodes=[0x44,0x46], writePcs=[0x2EE7,0x2F20],
                                        condition="each attempted command, including busy return")],
                totals=dict(cases=len(rows), sourceCases=len(source["rows"]), nativeCases=len(native["pairs"]),
                            originalInstructions=sum(row["originalInstructions"] for row in rows),
                            nativeHramAndBankSelectorMatches=native_io_matches,
                            paletteCalls=sum(row["paletteAttemptCount"] > 0 for row in rows),
                            paletteAttempts=sum(row["paletteAttemptCount"] for row in rows),
                            paletteBusyCalls=sum(row["paletteBusy"] for row in rows),
                            objectAddresses=dict(Counter(f'{row["objectAddress"]:04X}' for row in rows))),
                cases=rows,
                scope="Projection proof only. Every runner starts from retained original inputs; 683 native after-IO bytes additionally check FFFA/VBK/SVBK. No C# execution, new emulator, scheduler, artwork acceptance or displayed-frame freshness is inferred.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=Path("TestOutput/gbc-thps1-sprite-composition/composition.json"))
    args = parser.parse_args()
    report = audit(ROM_PATH.read_bytes(), Path("TestOutput/gbc-thps1-sprite-timeline/source-instruction-cases.json"),
                   Path("TestOutput/gbc-thps1-sprite-timeline/native-pair-comparison.json"))
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(report["totals"]))


if __name__ == "__main__":
    main()

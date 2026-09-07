"""Portable THPS1 artwork-stage expectations from original instructions only.

The prior research report supplies declared test inputs and native artifacts.
No semantic-model expected value or accepted-event identity is used here.
"""
from __future__ import annotations

import argparse
from collections import defaultdict
import json
from pathlib import Path
import re

from thps1_sprite_artwork import ArtworkCpu, prepare_cpu
from thps1_sprites import ROM_PATH, SHA256, sha, source, u16


SEGMENTS = [("graphicsBankScratch", 0xC000, 1), ("frameScratch", 0xC007, 1),
            ("romBankShadow", 0xC021, 1), ("hardwareMode", 0xC02B, 1),
            ("queueAndWork", 0xC02F, 81), ("paletteProducer", 0xC10C, 2),
            ("activeObjectPalettes", 0xC158, 64), ("requestRecords", 0xC433, 16),
            ("ownerFrame0", 0xC93F, 1), ("ownerFrame1", 0xC985, 1),
            ("ownerFrame2", 0xC9A8, 1), ("ownerFrame3", 0xC9CB, 1),
            ("hramScratch", 0xFFFA, 1)]
STAGED = {"sourceOwnedApplication", "queueHandoff", "graphicsPalettePriority"}


def schema():
    offset, records = 0, []
    for name, address, size in SEGMENTS:
        records.append(dict(name=name, address=address, bytes=size, offset=offset))
        offset += size
    for name in ("currentRomBank", "currentWramBank", "currentVramBank"):
        records.append(dict(name=name, address=None, bytes=1, offset=offset))
        offset += 1
    assert offset == 175
    return records


def compact(cpu):
    raw = b"".join(bytes(cpu.mem[address:address + size]) for _, address, size in SEGMENTS)
    return raw + bytes((cpu.bank, cpu.mem[0xFF70], cpu.mem[0xFF4F] & 1))


def compact_wram(bus):
    return b"".join(bus[address - 0xC000:address - 0xC000 + size]
                    for _, address, size in SEGMENTS if address < 0xE000)


def changes(before, after):
    """Contiguous differing spans; applying them reproduces the exact after bytes."""
    assert len(before) == len(after)
    result, at = [], 0
    while at < len(after):
        if before[at] == after[at]: at += 1; continue
        start = at
        while at < len(after) and before[at] != after[at]: at += 1
        result.append(dict(offset=start, hex=after[start:at].hex()))
    check = bytearray(before)
    for record in result:
        data = bytes.fromhex(record["hex"])
        check[record["offset"]:record["offset"] + len(data)] = data
    assert check == after
    return result


def packet(rom, raw):
    assert len(raw) == 7
    bank, size, destination, address = raw[0], u16(raw, 1), u16(raw, 3), u16(raw, 5)
    assert bank < 64 and size in (192, 256) and 0x4000 <= address < 0x8000
    assert address + size <= 0x8000
    record = source(rom, bank, address, size)
    return dict(hex=raw.hex(), source=record, destinationAddress=destination, bytes=size)


def prepared_packet(rom, cpu):
    raw = cpu.mem[0xC07A:0xC080]
    size = raw[1] or 256
    return packet(rom, bytes((raw[0],)) + size.to_bytes(2, "little") + raw[2:])


def execute(cpu, entry):
    before = compact(cpu)
    start_pcs, start_writes, start_dma, start_palette = len(cpu.instruction_pcs), len(cpu.source_writes), len(cpu.dma), len(cpu.palette_writes)
    instructions = cpu.call(entry, 10000)
    after = compact(cpu)
    writes = cpu.source_writes[start_writes:]
    addresses = {address + delta for _, address, size in SEGMENTS for delta in range(size)}
    return dict(entryPc=entry, beforeHex=before.hex(), afterHex=after.hex(), originalInstructions=instructions,
                originalInstructionPcs=cpu.instruction_pcs[start_pcs:],
                nativeChanges=changes(before, after),
                orderedContractWrites=[write for write in writes if write["address"] in addresses],
                ioWrites=[write for write in writes if write["address"] in (0xFF4F, 0xFF51, 0xFF52, 0xFF53, 0xFF54, 0xFF55, 0xFF6A, 0xFF6B)],
                dmaCommands=cpu.dma[start_dma:], paletteWrites=cpu.palette_writes[start_palette:])


def build_source_cases(rom, report):
    seed = bytes.fromhex(report["sourceCases"]["seedBeforeBusHex"])
    bindings, cases, raw_sources = [], [], {}
    for reference in report["sourceCases"]["rows"]:
        before = bytearray(seed)
        for change in reference["inputChanges"]: before[change["address"] - 0xC000] = change["value"]
        cpu = prepare_cpu(rom, before)
        before_bytes = compact(cpu)
        service = execute(cpu, 0x28B2)
        application_bus_hash = sha(bytes(cpu.mem[0xC000:0xE000]))
        assert application_bus_hash == reference["applicationAfterSha256"]
        # Service acceptance is recognized from original writes to the fixed
        # owner frame addresses, never from the model's accepted-event list.
        applied = [write for write in service["orderedContractWrites"] if write["address"] in (0xC93F, 0xC985, 0xC9A8, 0xC9CB)]
        assert len(applied) <= 1
        stages = [service]
        queued = packet(rom, bytes(cpu.mem[0xC047:0xC04E])) if applied else None
        if queued:
            assert bytes(cpu.mem[0xC033:0xC03A]) == bytes.fromhex(queued["hex"])
            assert bytes(cpu.mem[0xC041:0xC044]) == b"\x01\0\0"
        if reference["category"] == "sourceOwnedApplication":
            match = re.fullmatch(r"slot_(\d)_mode_(\d)_frame_(\d+)", reference["name"])
            assert match and queued
            slot, mode, frame = map(int, match.groups())
            owner = u16(rom, 0x2B2D + slot * 4)
            assert applied[0]["address"] == owner + 4 and applied[0]["value"] == frame
            assert before[0x433 + slot * 4:0x436 + slot * 4] == bytes((1, frame, mode))
            src = queued["source"]
            key = (src["romOffset"], src["bytes"])
            if key not in raw_sources:
                raw_sources[key] = dict(index=len(raw_sources), source=src,
                                        rawHex=rom[src["romOffset"]:src["romEndExclusive"]].hex())
            bindings.append(dict(index=len(bindings), slot=slot, mode=mode, frame=frame,
                                 ownerAddress=owner, ownerSourceRecordIndex=slot,
                                 descriptorHex=queued["hex"], sourceIndex=raw_sources[key]["index"],
                                 destinationAddress=queued["destinationAddress"], bytes=queued["bytes"],
                                 vramBank=0, sourceCase=reference["name"]))
        prepared, submitted = None, None
        if reference["category"] in STAGED:
            assert queued
            stages.append(execute(cpu, 0x0705))
            prepared = prepared_packet(rom, cpu)
            assert prepared == queued
            stages.append(execute(cpu, 0x032D))
            assert len(stages[-1]["dmaCommands"]) == 1
            submitted = stages[-1]["dmaCommands"][0]
            assert (submitted["bank"], submitted["sourceAddress"], submitted["bytes"], submitted["destinationAddress"]) == (
                queued["source"]["bank"], queued["source"]["address"], queued["bytes"], queued["destinationAddress"])
            if reference["category"] == "graphicsPalettePriority": stages.append(execute(cpu, 0x032D))
        assert sum(stage["originalInstructions"] for stage in stages) == reference["originalInstructions"]
        cases.append(dict(name=reference["name"], category=reference["category"], beforeHex=before_bytes.hex(),
                          stages=stages, ownerFrameWrites=applied, queuedPacket=queued,
                          preparedPacket=prepared, submittedCommand=submitted,
                          fullApplicationBusSha256=application_bus_hash))
    assert len(bindings) == 1456 and len(cases) == 1552
    assert sum(stage["originalInstructions"] for case in cases for stage in case["stages"]) == 564891
    return bindings, cases, list(raw_sources.values())


def native_cases(rom, report):
    cases, accepted_packets = [], {}
    for reference in report["native"]["intervals"]:
        before = bytes.fromhex(reference["beforeBusHex"])
        cpu = prepare_cpu(rom, before, registers=reference["beforeRegisters"])
        cpu.mem[cpu.sp:cpu.sp + 2] = (0x02F2).to_bytes(2, "little")
        compact_before = compact(cpu)
        while cpu.pc != 0x02F2:
            assert cpu.executed < 10000
            cpu.step()
        assert bytes(cpu.mem[0xC000:0xE000]).hex() == reference["applicationAfterBusHex"]
        application_state = compact(cpu)
        application_instructions = cpu.executed
        application_pcs = list(cpu.instruction_pcs)
        application_writes = list(cpu.source_writes)
        applied = [write for write in application_writes if write["address"] in (0xC93F, 0xC985, 0xC9A8, 0xC9CB)]
        if applied:
            assert len(applied) == 1 and reference["case"] not in accepted_packets
            accepted_packets[reference["case"]] = packet(rom, bytes(cpu.mem[0xC047:0xC04E]))
        while cpu.pc != 0x02FB:
            assert cpu.executed < 10000
            cpu.step()
        actual_native_after = bytes.fromhex(reference["afterBusHex"])
        assert bytes(cpu.mem[0xC000:0xE000]) == actual_native_after
        assert cpu.executed == reference["originalInstructions"]
        cases.append(dict(case=reference["case"], frame=reference["frame"],
                          beforeRegisters=reference["beforeRegisters"], afterRegisters=reference["afterRegisters"],
                          beforeHex=compact_before.hex(), serviceAfterHex=application_state.hex(),
                          nativeAfterWramHex=compact_wram(actual_native_after).hex(),
                          observedWramBytes=171, unobservedNativeOffsets=list(range(171, 175)),
                          externalHudStateChanges=changes(application_state[:171], compact_wram(actual_native_after)),
                          serviceInstructions=application_instructions, originalInstructions=cpu.executed,
                          serviceInstructionPcs=application_pcs,
                          originalInstructionPcs=cpu.instruction_pcs,
                          originalServiceWrites=application_writes, ownerFrameWrites=applied,
                          nativeBeforeBusSha256=sha(before), nativeAfterBusSha256=sha(actual_native_after),
                          beforeFile=dict(name=Path(reference["beforeFile"]["path"]).name, sha256=reference["beforeFile"]["sha256"]),
                          afterFile=dict(name=Path(reference["afterFile"]["path"]).name, sha256=reference["afterFile"]["sha256"])))
    assert len(cases) == 50 and len(accepted_packets) == 10
    return cases, accepted_packets


def native_vram_evidence(rom, report, accepted_packets):
    rows = []
    base = None
    for reference in report["native"]["readySnapshots"]:
        raw = Path(reference["vram"]["path"]).read_bytes()
        wram = Path(reference["wram"]["path"]).read_bytes()
        assert len(raw) == 16384
        if base is None: base = raw
        queued = accepted_packets[reference["case"]]
        src, destination = queued["source"], queued["destinationAddress"] - 0x8000
        source_bytes = rom[src["romOffset"]:src["romEndExclusive"]]
        # Resolve from the accepted raw packet recorded above, not the later
        # snapshot's requested frame/mode or a production-export manifest.
        assert raw[destination:destination + len(source_bytes)] == source_bytes
        rows.append(dict(case=reference["case"], phase=reference["phase"], acceptedPacket=queued,
                         vramSha256=sha(raw), vramChangesFromBase=changes(base, raw),
                         nativeAppliedFrame=wram[0x93F], nativeRequestHex=wram[0x433:0x437].hex(),
                         nativeRawDescriptorHex=wram[0x33:0x3A].hex(),
                         sourceBytesSha256=sha(source_bytes), nativeRangeHex=raw[destination:destination + len(source_bytes)].hex(),
                         vramFile=dict(name=Path(reference["vram"]["path"]).name, sha256=reference["vram"]["sha256"])))
    assert len(rows) == 20
    ordinary = []
    for context in report["ordinaryRetainedUploads"]["contexts"]:
        vr = Path(context["vram"]["path"]).read_bytes()
        wr = Path(context["wram"]["path"]).read_bytes()
        for upload in context["uploads"]:
            # These observations prove the source byte range matches retained
            # VRAM. There is no captured acceptance ledger for these intervals.
            art, owner = upload["art"], upload["objectAddress"]
            src = art["source"]
            source_bytes = rom[src["romOffset"]:src["romEndExclusive"]]
            at = art["destinationAddress"] - 0x8000
            assert vr[at:at + len(source_bytes)] == source_bytes
            ordinary.append(dict(capture=context["capture"], frame=context["frame"], source=src,
                                 slot=art["slot"], ownerAddress=owner,
                                 observedRequestHex=wr[0x433 + art["slot"] * 4:0x437 + art["slot"] * 4].hex(),
                                 observedAppliedFrame=wr[owner - 0xC000 + 4],
                                 destinationAddress=art["destinationAddress"], nativeRangeHex=vr[at:at + len(source_bytes)].hex(),
                                 acceptedFrameIdentity=None, identityPolicy="Source-range match only; no retained acceptance ledger"))
    return dict(baseVramHex=base.hex(), baseVramSha256=sha(base), snapshots=rows, ordinaryRanges=ordinary)


def restore_cases(rom, bindings, raw_sources):
    source_by_id = {value["index"]: value for value in raw_sources}
    rows = []
    originals = [(0, 0, 35), (1, 2, 63), (2, 3, 64)]
    for slot, mode, frame in originals:
        binding = next(value for value in bindings if (value["slot"], value["mode"], value["frame"]) == (slot, mode, frame))
        # Source-owned synthetic state; a native restore has no identity ledger.
        before = bytearray(8192)
        before[0x21], before[0x2B] = 4, 0x11
        payload_index = slot & 1
        before[0x41:0x44] = bytes((1, 0, payload_index))
        payload_at = 0x47 + payload_index * 7
        before[payload_at:payload_at + 7] = bytes.fromhex(binding["descriptorHex"])
        before[0x433 + slot * 4:0x437 + slot * 4] = bytes((1, 127, 3, 0xA5))
        owner = binding["ownerAddress"] - 0xC000
        before[owner + 4] = 127
        cpu = prepare_cpu(rom, before)
        prepare = execute(cpu, 0x0705)
        assert prepared_packet(rom, cpu)["hex"] == binding["descriptorHex"]
        prepared_state = compact(cpu)
        # A later restore now replaces even the raw queue packet, while the
        # prepared packet must still determine the actual submission.
        newer = next(value for value in bindings if (value["slot"], value["mode"], value["frame"]) == (slot, 1, 0))
        cpu.mem[0xC041:0xC044] = bytes((1, 0, 0))
        cpu.mem[0xC047:0xC04E] = bytes.fromhex(newer["descriptorHex"])
        cpu.mem[0xC433 + slot * 4:0xC437 + slot * 4] = bytes((1, 0, 1, 0x5A))
        restored = compact(cpu)
        alternative = prepare_cpu(rom, bytes(cpu.mem[0xC000:0xE000]))
        alternative.mem[0xFF00:] = cpu.mem[0xFF00:]
        alternative.bank = cpu.bank
        alternative.mem[0x4000:0x8000] = cpu.mem[0x4000:0x8000]
        reprepare = execute(alternative, 0x0705)
        assert prepared_packet(rom, alternative)["hex"] == newer["descriptorHex"]
        resubmit = execute(alternative, 0x032D)
        newer_src = source_by_id[newer["sourceIndex"]]["source"]
        assert resubmit["dmaCommands"][0]["sourceAddress"] == newer_src["address"]
        assert resubmit["dmaCommands"][0]["bank"] == newer_src["bank"]
        submitted = execute(cpu, 0x032D)
        command = submitted["dmaCommands"][0]
        src = source_by_id[binding["sourceIndex"]]["source"]
        assert (command["bank"], command["sourceAddress"], command["bytes"]) == (src["bank"], src["address"], src["bytes"])
        rows.append(dict(name=f"restore_slot_{slot}_mode_{mode}_frame_{frame}", originalBindingIndex=binding["index"], payloadIndex=payload_index,
                         queuedIdentity=None, preparedIdentity=None, identityPolicy="NativeRestore supplies bytes only; do not infer a unique frame from either request",
                         prepare=prepare, externalRestoreChanges=changes(prepared_state, restored),
                         submit=submitted, reprepareAlternative=[reprepare, resubmit],
                         repreparePolicy="Calling original0705 again while C078 bit2 is already set overwrites prepared bytes from the new queue; original code has no graphics-busy guard here",
                         storedPacketHex=binding["descriptorHex"], newerPacketHex=newer["descriptorHex"]))
    return rows


def overlap_cases(rom, bindings, raw_sources):
    records = {row["index"]: row for row in raw_sources}
    a = next(row for row in bindings if (row["slot"], row["mode"], row["frame"]) == (0, 2, 63))
    b = next(row for row in bindings if (row["slot"], row["mode"], row["frame"]) == (1, 3, 64))
    base = bytes((i * 7 + 13) & 255 for i in range(16384))
    rows = []
    for order in ((a, b), (b, a)):
        vram = bytearray(base)
        for binding in order:
            raw = bytes.fromhex(records[binding["sourceIndex"]]["rawHex"])
            at = binding["destinationAddress"] - 0x8000
            vram[at:at + len(raw)] = raw
        rows.append(dict(bindingOrder=[value["index"] for value in order], afterVramSha256=sha(vram),
                         changesFromBase=changes(base, vram)))
    assert rows[0]["afterVramSha256"] != rows[1]["afterVramSha256"]
    return dict(seedPolicy="byte[i] = (i*7+13)&255 for 16384 bytes", seedSha256=sha(base), overlapBytes=64,
                cases=rows, scope="Independent ordered ROM-byte copy dictated by original submitted descriptors; not a retained native scene or cycle model")


def packed_writes(writes):
    return b"".join(write["pc"].to_bytes(2, "little") + write["address"].to_bytes(2, "little") +
                    bytes((write["value"],)) for write in writes).hex()


def portable_stage(stage):
    before, after = bytes.fromhex(stage.pop("beforeHex")), bytes.fromhex(stage.pop("afterHex"))
    stage["beforeSha256"], stage["afterSha256"] = sha(before), sha(after)
    pcs = stage.pop("originalInstructionPcs")
    stage["instructionPcsSha256"] = sha(b"".join(pc.to_bytes(2, "little") for pc in pcs))
    stage["contractWritesHex"] = packed_writes(stage.pop("orderedContractWrites"))
    stage["ioWritesHex"] = packed_writes(stage.pop("ioWrites"))
    return before, after


def make_portable(reference):
    cases = reference["sourceCases"]
    base = bytes.fromhex(cases[0]["beforeHex"])
    reference["sourceSeedHex"], reference["sourceSeedSha256"] = base.hex(), sha(base)
    for case in cases:
        before = bytes.fromhex(case.pop("beforeHex"))
        case["inputChangesFromSeed"] = changes(base, before)
        case["beforeSha256"] = sha(before)
        for stage in case["stages"]: portable_stage(stage)
        for role in ("queued", "prepared"):
            packet_record = case.pop(role + "Packet")
            case[role + "DescriptorHex"] = packet_record["hex"] if packet_record else None
        case["ownerFrameWritesHex"] = packed_writes(case.pop("ownerFrameWrites"))
    for case in reference["nativeCases"]:
        for field in ("serviceInstructionPcs", "originalInstructionPcs"):
            case[field + "Sha256"] = sha(b"".join(pc.to_bytes(2, "little") for pc in case.pop(field)))
        case["serviceWritesHex"] = packed_writes(case.pop("originalServiceWrites"))
        case["ownerFrameWritesHex"] = packed_writes(case.pop("ownerFrameWrites"))
    for case in reference["restoreCases"]:
        before, _ = portable_stage(case["prepare"])
        case["beforeHex"] = before.hex()
        portable_stage(case["submit"])
        for stage in case["reprepareAlternative"]: portable_stage(stage)
    reference["writeEncoding"] = "Packed records: original PC u16 LE, address u16 LE, value u8; preserve record order. Instruction-PC hashes cover the original u16 LE PC sequence retained in the research report."
    reference["stateChangeEncoding"] = "Apply contiguous offset/hex spans to the prior compact state. Source cases start from sourceSeedHex plus inputChangesFromSeed; stages then apply nativeChanges in order. These are original-result byte differences, not a semantic-model oracle."


def apply_changes(before, records):
    result = bytearray(before)
    end = 0
    for record in records:
        start, raw = record["offset"], bytes.fromhex(record["hex"])
        assert start >= end and start + len(raw) <= len(result)
        result[start:start + len(raw)] = raw
        end = start + len(raw)
    return bytes(result)


def validate_portable(reference):
    seed = bytes.fromhex(reference["sourceSeedHex"])
    assert len(seed) == 175 and sha(seed) == reference["sourceSeedSha256"]
    for case in reference["sourceCases"]:
        state = apply_changes(seed, case["inputChangesFromSeed"])
        assert sha(state) == case["beforeSha256"]
        for stage in case["stages"]:
            assert sha(state) == stage["beforeSha256"]
            state = apply_changes(state, stage["nativeChanges"])
            assert sha(state) == stage["afterSha256"]
            for field in ("contractWritesHex", "ioWritesHex"):
                assert len(bytes.fromhex(stage[field])) % 5 == 0
    for case in reference["restoreCases"]:
        state = bytes.fromhex(case["beforeHex"])
        assert sha(state) == case["prepare"]["beforeSha256"]
        state = apply_changes(state, case["prepare"]["nativeChanges"])
        assert sha(state) == case["prepare"]["afterSha256"]
        state = apply_changes(state, case["externalRestoreChanges"])
        assert sha(state) == case["submit"]["beforeSha256"]
        alternative = state
        for stage in case["reprepareAlternative"]:
            assert sha(alternative) == stage["beforeSha256"]
            alternative = apply_changes(alternative, stage["nativeChanges"])
            assert sha(alternative) == stage["afterSha256"]
        state = apply_changes(state, case["submit"]["nativeChanges"])
        assert sha(state) == case["submit"]["afterSha256"]
    for case in reference["nativeCases"]:
        assert len(bytes.fromhex(case["beforeHex"])) == len(bytes.fromhex(case["serviceAfterHex"])) == 175
        later = apply_changes(bytes.fromhex(case["serviceAfterHex"])[:171], case["externalHudStateChanges"])
        assert later.hex() == case["nativeAfterWramHex"]
    for record in reference["rawSources"]:
        raw = bytes.fromhex(record["rawHex"])
        assert len(raw) == record["source"]["bytes"] and sha(raw) == record["source"]["sha256"]
    vram = bytes.fromhex(reference["nativeVram"]["baseVramHex"])
    assert len(vram) == 16384 and sha(vram) == reference["nativeVram"]["baseVramSha256"]
    for record in reference["nativeVram"]["snapshots"]:
        assert sha(apply_changes(vram, record["vramChangesFromBase"])) == record["vramSha256"]
    overlap_seed = bytes((i * 7 + 13) & 255 for i in range(16384))
    for record in reference["orderedOverlap"]["cases"]:
        assert sha(apply_changes(overlap_seed, record["changesFromBase"])) == record["afterVramSha256"]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rom", type=Path, nargs="?", default=ROM_PATH)
    parser.add_argument("--research", type=Path, default=Path("TestOutput/gbc-thps1-sprite-artwork/artwork-service.json"))
    parser.add_argument("--output", type=Path, default=Path("tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps1SpriteArtwork.json"))
    args = parser.parse_args()
    rom = args.rom.read_bytes()
    assert sha(rom) == SHA256
    report = json.loads(args.research.read_text())
    assert report["romSha256"] == SHA256
    bindings, cases, raw = build_source_cases(rom, report)
    native, accepted = native_cases(rom, report)
    aliases = defaultdict(list)
    for binding in bindings: aliases[binding["descriptorHex"]].append(binding["index"])
    assert len(aliases) == 1440 and sum(len(value) > 1 for value in aliases.values()) == 8
    reference = dict(schemaVersion=1, romSha256=SHA256, stateBytes=175, stateSegments=schema(),
                     statePolicy="WRAM segments then FFFA and actual ROM/WRAM/VRAM bank bytes. Geometry and gameplay scheduling are external. Older native intervals directly observe only the first171 WRAM bytes.",
                     provenance="Expected states, packets, owner-frame writes, IO commands and registers come from original SM83 execution or retained native buffers. No semantic-model accepted-event or expected state is used by this generator.",
                     sourceProof=report["sourceProof"], sourceTables=report["sourceTables"], slotOwners=report["slotOwners"],
                     bindings=bindings, rawSources=raw, descriptorCandidates=[dict(descriptorHex=key, bindingIndices=value) for key, value in sorted(aliases.items())],
                     sourceCases=cases, nativeCases=native, nativeVram=native_vram_evidence(rom, report, accepted),
                     restoreCases=restore_cases(rom, bindings, raw), orderedOverlap=overlap_cases(rom, bindings, raw),
                     totals=dict(bindings=len(bindings), rawSources=len(raw), distinctDescriptors=len(aliases), aliasGroups=8,
                                 sourceCases=len(cases), sourceInstructions=564891, nativeCases=len(native), nativeInstructions=5916,
                                 readyVramSnapshots=20, readyVramBytes=5120, ordinaryRanges=56, ordinaryVramBytes=10752))
    make_portable(reference)
    validate_portable(reference)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(reference, indent=2) + "\n", encoding="utf-8")
    assert args.rom.read_bytes() == rom
    print(json.dumps(dict(**reference["totals"], bytes=args.output.stat().st_size, sha256=sha(args.output.read_bytes()))))


if __name__ == "__main__": main()

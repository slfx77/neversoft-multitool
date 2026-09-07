"""THPS1 request/application/queue stages from original code and retained probes.

No new emulator, Core edits or builds. Applied object frame is distinct from
prepared transfer, hardware DMA completion and displayed OAM.
"""
from __future__ import annotations

import argparse
from collections import Counter
import csv
import json
from pathlib import Path

from thps1_sprites import ROM_PATH, SHA256, dynamic_art, sha, source, u16
from thps1_sprite_timeline import TimelineCpu, cpu_registers


BUSY = (0x41, 0x57, 0x78, 0x2F)


class ArtworkCpu(TimelineCpu):
    def __init__(self, rom):
        super().__init__(rom)
        self.dma = []
        self.palette_writes = []

    def call(self, address, limit=10000):
        # The synthetic caller's return word is input, not an original CPU write.
        stack, start = self.sp, self.executed
        self.sp -= 2
        self.mem[self.sp:self.sp + 2] = (0xFFFE).to_bytes(2, "little")
        self.pc = address
        while self.pc != 0xFFFE:
            assert self.executed - start < limit
            self.step()
        assert self.sp == stack
        return self.executed - start

    def write_mem(self, address, value):
        super().write_mem(address, value)
        if address == 0xFF55:
            # This records the original register command; it does not emulate
            # hardware transfer cycles or mutate a synthetic VRAM image.
            self.dma.append(dict(pc=self.executing_pc, bank=self.bank,
                                 sourceAddress=self.mem[0xFF51] * 256 + (self.mem[0xFF52] & 0xF0),
                                 destinationAddress=0x8000 + (self.mem[0xFF53] & 31) * 256 + (self.mem[0xFF54] & 0xF0),
                                 vramBank=self.mem[0xFF4F] & 1, bytes=((value & 127) + 1) * 16,
                                 control=value))
        elif address in (0xFF6A, 0xFF6B):
            self.palette_writes.append(dict(pc=self.executing_pc, address=address, value=value))


def prepare_cpu(rom, bus, *, registers=None):
    assert len(bus) == 8192
    cpu = ArtworkCpu(rom)
    cpu.mem[0xC000:0xE000] = bus
    cpu.bank = bus[0x21]
    cpu.mem[0x4000:0x8000] = rom[cpu.bank * 16384:(cpu.bank + 1) * 16384]
    # Synthetic direct calls use an otherwise empty HRAM stack, separate from
    # WRAM. Retained intervals below use the actual recorded native registers.
    cpu.sp = 0xFFE0
    if registers:
        for i, key in ((0, "B"), (1, "C"), (2, "D"), (3, "E"), (4, "H"), (5, "L"), (7, "A")):
            cpu.r[i] = registers[key]
        cpu.f, cpu.sp, cpu.pc = registers["F"], registers["SP"], registers["PC"]
    return cpu


def model_apply(rom, before):
    state, events = bytearray(before), []
    for slot in range(4):
        at = 0x433 + slot * 4
        if not state[at] & 1 or any(state[flag] for flag in BUSY): continue
        frame, mode = state[at + 1], state[at + 2]
        if mode >= 4 or frame >= (54 if mode < 2 else 128):
            raise ValueError("Requested art lies outside the source-owned mode/frame census")
        art = dynamic_art(rom, slot, mode, frame)
        owner = u16(rom, 0x2B2D + slot * 4)
        descriptor = (bytes((art["source"]["bank"],)) + art["source"]["bytes"].to_bytes(2, "little") +
                      art["destinationAddress"].to_bytes(2, "little") + art["source"]["address"].to_bytes(2, "little"))
        state[at] = 0
        state[7] = frame
        state[0x33:0x3A] = descriptor
        # The service's C041==0 gate guarantees the first queue record is free.
        state[0x41:0x44] = bytes((1, 0, 0))
        state[0x47:0x4E] = descriptor
        old = state[owner - 0xC000 + 4]
        state[owner - 0xC000 + 4] = frame
        events.append(dict(slot=slot, objectAddress=owner, previousAppliedFrame=old,
                           appliedFrame=frame, mode=mode, descriptorHex=descriptor.hex(), art=art))
    assert len(events) <= 1
    return bytes(state), events


def model_prepare_transfer(before):
    state = bytearray(before)
    assert state[0x2F] == 0 and state[0x41:0x44] == bytes((1, 0, 0))
    descriptor = state[0x47:0x4E]
    size = u16(descriptor, 1)
    assert 0 < size <= 256
    state[0x21] = 7
    state[0x7A:0x80] = bytes((descriptor[0] or 1, size & 255)) + descriptor[3:7]
    state[0x78] |= 4
    if state[0x44]:
        state[0x41:0x44] = bytes((1, state[0x45], state[0x46]))
        state[0x44] = 0
    else:
        state[0x41] = 0
    return bytes(state)


def record_file(path):
    data = path.read_bytes()
    return dict(path=str(path.resolve()), bytes=len(data), sha256=sha(data))


def native_intervals(rom, directory):
    manifest = json.loads((directory / "run.json").read_text())
    assert manifest["probeCompleted"] and manifest["originalsUnchanged"] and manifest["interventionValid"]
    assert sha((directory / "input.gbc").read_bytes()) == SHA256
    assert sha((directory / "probe.lua").read_bytes()) == manifest["probeSource"]["sha256"]
    with (directory / "sprite-trace.tsv").open(newline="") as stream:
        trace = list(csv.DictReader(stream, delimiter="\t"))
    events, application = [], 0
    for row in trace:
        if row["phase"].endswith("-before"): application += 1
        if row["phase"].endswith(("-before", "-after")):
            row["application"] = application
            events.append(row)
    intervals = []
    for index, before_row in enumerate(events):
        if before_row["phase"] != "request-after": continue
        after_row = events[index + 1]
        assert after_row["phase"] == "pose-before"
        assert before_row["frame"] == after_row["frame"] and before_row["case"] == after_row["case"]
        before_path = directory / f'intervention_{before_row["application"]:04d}_after_wram.bin'
        after_path = directory / f'intervention_{after_row["application"]:04d}_before_wram.bin'
        before_full, after_full = before_path.read_bytes(), after_path.read_bytes()
        assert len(before_full) == len(after_full) == 32768
        before, after = before_full[:8192], after_full[:8192]
        before_regs = {key: int(before_row[key], 16) for key in ("A", "B", "C", "D", "E", "F", "H", "L", "SP", "PC")}
        after_regs = {key: int(after_row[key], 16) for key in before_regs}
        assert before_regs["PC"] == 0x28B2 and after_regs["PC"] == 0x02FB
        cpu = prepare_cpu(rom, before, registers=before_regs)
        # Older intervention snapshots contain no HRAM. The only incoming stack
        # word consumed by this path is independently fixed by CALL at 02EF.
        assert rom[0x02EF:0x02F2] == bytes.fromhex("cdb228")
        cpu.mem[cpu.sp:cpu.sp + 2] = (0x02F2).to_bytes(2, "little")
        expected_application, accepted = model_apply(rom, before)
        application_after = None
        while cpu.pc != 0x02FB:
            assert cpu.executed < 10000
            if cpu.pc == 0x02F2:
                application_after = bytes(cpu.mem[0xC000:0xE000])
                assert application_after == expected_application
            cpu.step()
        assert application_after is not None
        assert bytes(cpu.mem[0xC000:0xE000]) == after
        assert {key: value for key, value in cpu_registers(cpu).items() if key != "rom_bank"} == after_regs
        assert cpu.bank == after[0x21] == 2
        assert before_full[8192:] == after_full[8192:], "Other physical WRAM banks unexpectedly changed"
        intervals.append(dict(case=before_row["case"], frame=int(before_row["frame"]),
                              beforeApplication=before_row["application"], afterApplication=after_row["application"],
                              beforeRegisters=before_regs, afterRegisters=after_regs,
                              beforeBusHex=before.hex(), applicationAfterBusHex=application_after.hex(), afterBusHex=after.hex(),
                              originalInstructions=cpu.executed, originalInstructionPcs=cpu.instruction_pcs,
                              orderedWrites=cpu.source_writes, accepted=accepted,
                              beforeFile=record_file(before_path), afterFile=record_file(after_path)))
    assert len(intervals) == 50 and sum(row["originalInstructions"] for row in intervals) == 5916
    # Retained later snapshots prove the queued art actually reached VRAM. The
    # service intervals themselves do not claim DMA completion.
    ready = []
    for case in manifest["intervention"]["cases"]:
        for phase in ("assembled", "display"):
            stem = case["id"] + "_" + phase
            wr = (directory / (stem + "_wram.bin")).read_bytes()
            vr = (directory / (stem + "_vram.bin")).read_bytes()
            art = dynamic_art(rom, 0, wr[0x435], wr[0x93F])
            raw = rom[art["source"]["romOffset"]:art["source"]["romEndExclusive"]]
            assert vr[:len(raw)] == raw
            assert wr[0x33:0x3A] == bytes((art["source"]["bank"], 0, 1, 0, 0x80)) + art["source"]["address"].to_bytes(2, "little")
            ready.append(dict(case=case["id"], phase=phase, art=art, vramSourceSha256=sha(vr[:len(raw)]),
                              wram=record_file(directory / (stem + "_wram.bin")), vram=record_file(directory / (stem + "_vram.bin"))))
    return dict(directory=str(directory.resolve()), originalHashes=manifest["originalHashes"],
                run=record_file(directory / "run.json"), calls=len(intervals), originalInstructions=5916,
                accepted=sum(len(row["accepted"]) for row in intervals), intervals=intervals,
                readySnapshots=ready, readyVramBytes=sum(row["art"]["source"]["bytes"] for row in ready),
                scope="Exact retained post-input 28B2 to pre-input 02FB intervals, including intervening HUD producer 04:4214. All 8 KiB WRAM/GPR/SP match; other 24 KiB physical WRAM remain unchanged. Initial return word 02F2 comes from source CALL because these older snapshots lack HRAM. No hardware-clock or interrupt synthesis; no interval excluded.")


def source_cases(rom, seed):
    seed_bus = bytes.fromhex(seed["beforeBusHex"])
    rows = []

    def run(name, category, updates, stages=False):
        before = bytearray(seed_bus)
        for flag in BUSY: before[flag] = 0
        before[0x433:0x443] = bytes(16)
        for slot in range(4): before[0x436 + slot * 4] = 0x91 + slot
        before[0x41:0x57] = bytes(22)
        before[0x2B] = 0x11
        for at, value in updates.items(): before[at] = value
        before = bytes(before)
        cpu = prepare_cpu(rom, before)
        expected, accepted = model_apply(rom, before)
        cpu.call(0x28B2, 10000)
        actual = bytes(cpu.mem[0xC000:0xE000])
        assert actual == expected, (name, "Application model mismatch")
        application_instructions = cpu.executed
        application_writes = list(cpu.source_writes)
        prepared, completed, palette_completed = None, None, None
        if stages:
            assert len(accepted) == 1
            prepared_expected = model_prepare_transfer(actual)
            cpu.call(0x0705, 10000)
            prepared = bytes(cpu.mem[0xC000:0xE000])
            assert prepared == prepared_expected, (name, "Transfer preparation mismatch")
            assert cpu.bank == 7
            cpu.call(0x032D, 10000)
            completed = bytes(cpu.mem[0xC000:0xE000])
            expected_completed = bytearray(prepared)
            expected_completed[0] = accepted[0]["art"]["source"]["bank"]
            expected_completed[0x78] &= 251
            assert completed == expected_completed
            art = accepted[0]["art"]
            assert cpu.dma == [dict(pc=0x0525, bank=art["source"]["bank"], sourceAddress=art["source"]["address"],
                                    destinationAddress=art["destinationAddress"], vramBank=0,
                                    bytes=art["source"]["bytes"], control=art["source"]["bytes"] // 16 - 1)]
            if before[0x10C] & 4:
                # Graphics DMA wins the first 032D call; the palette remains
                # pending until a distinct next call, even though both are ready.
                assert not cpu.palette_writes and completed[0x10C] & 4
                cpu.call(0x032D, 10000)
                palette_completed = bytes(cpu.mem[0xC000:0xE000])
                expected_palette = bytearray(completed)
                expected_palette[0x10C] &= 251
                assert palette_completed == expected_palette
                slot = before[0x10D]
                assert 0 <= slot < 8
                assert cpu.palette_writes == [dict(pc=0x05EA, address=0xFF6A, value=0x80 + slot * 8)] + [
                    dict(pc=0x05F4, address=0xFF6B, value=value) for value in before[0x158 + slot * 8:0x160 + slot * 8]]
        rows.append(dict(name=name, category=category,
                         inputChanges=[dict(address=at + 0xC000, value=value) for at, value in enumerate(before) if value != seed_bus[at]],
                         beforeSha256=sha(before), applicationAfterSha256=sha(actual),
                         changedApplicationBytes=[dict(address=at + 0xC000, before=a, after=b)
                                                  for at, (a, b) in enumerate(zip(before, actual)) if a != b],
                         applicationInstructions=application_instructions, originalInstructions=cpu.executed,
                         originalInstructionPcs=cpu.instruction_pcs, orderedApplicationWrites=application_writes,
                         accepted=accepted, preparedDescriptorHex=prepared[0x7A:0x80].hex() if prepared else None,
                         preparedQueueHex=prepared[0x41:0x57].hex() if prepared else None,
                         preparedSha256=sha(prepared) if prepared else None,
                         dmaStageAfterSha256=sha(completed) if completed else None, dmaCommands=cpu.dma,
                         paletteStageAfterSha256=sha(palette_completed) if palette_completed else None,
                         paletteWrites=cpu.palette_writes))

    for slot in range(4):
        for mode in range(4):
            for frame in range(54 if mode < 2 else 128):
                run(f'slot_{slot}_mode_{mode}_frame_{frame:03d}', "sourceOwnedApplication", {
                    0x433 + slot * 4: 1, 0x434 + slot * 4: frame, 0x435 + slot * 4: mode}, stages=True)
    for slot in range(4):
        for pending in (0, 1, 2, 3, 254, 255):
            run(f'slot_{slot}_pending_{pending}', "pendingBitEdge", {0x433 + slot * 4: pending})
        for flag in BUSY:
            for busy in (1, 2, 255):
                run(f'slot_{slot}_gate_{flag:03X}_{busy}', "busyGateEdge", {0x433 + slot * 4: 1, flag: busy})
    for mask in range(1, 16):
        run(f'pending_mask_{mask:02X}', "slotPriority", {0x433 + slot * 4: 1 for slot in range(4) if mask & (1 << slot)})
        assert rows[-1]["accepted"][0]["slot"] == min(slot for slot in range(4) if mask & (1 << slot))
    # A waiting second record is retained when first-slot acceptance is free,
    # then handed to the primary queue by original 08F5 after preparation.
    run("secondary_queue_handoff", "queueHandoff", {0x433: 1, 0x44: 1, 0x45: 7, 0x46: 1}, stages=True)
    for slot in range(8):
        run(f"art_before_palette_{slot}", "graphicsPalettePriority", {0x433: 1, 0x10C: 4, 0x10D: slot}, stages=True)
    return dict(cases=len(rows), originalInstructions=sum(row["originalInstructions"] for row in rows),
                applicationInstructions=sum(row["applicationInstructions"] for row in rows),
                categories=dict(Counter(row["category"] for row in rows)), seedBeforeBusHex=seed_bus.hex(),
                rows=rows, scope="All source-owned applications plus busy/priority edges. Original CPU after-state checks cover the full 8 KiB bus; compact report retains reconstructible inputs and hashes/changes. DMA stage records original FF51..55 commands only, not hardware cycle completion. Synthetic direct calls use declared empty HRAM and VBK0; source and handler ROM bytes remain unchanged.")


def ordinary_uploads(rom, capture_root):
    contexts = []
    selected = [("thps1-gameplay-02", (2700, 3000, 3300, 3600))] + [
        (f"thps1-level-selector-{i:02d}", (2700, 3000)) for i in range(5)]
    for name, numbers in selected:
        directory = capture_root / name
        run = json.loads((directory / "run.json").read_text())
        assert run["status"] == "exited" and run["originalsUnchanged"]
        assert sha((directory / "input.gbc").read_bytes()) == SHA256
        for number in numbers:
            stem = f"frame_{number:06d}"
            wram_path, vram_path = directory / (stem + "_wram.bin"), directory / (stem + "_vram.bin")
            wram, vram = wram_path.read_bytes(), vram_path.read_bytes()
            uploads = []
            for slot in range(4):
                owner = u16(rom, 0x2B2D + slot * 4)
                art = dynamic_art(rom, slot, wram[0x435 + slot * 4], wram[owner - 0xC000 + 4])
                src = art["source"]
                raw = rom[src["romOffset"]:src["romEndExclusive"]]
                destination = art["destinationAddress"] - 0x8000
                assert vram[destination:destination + len(raw)] == raw
                uploads.append(dict(objectAddress=owner, art=art,
                                    nativeSha256=sha(vram[destination:destination + len(raw)])))
            contexts.append(dict(capture=name, frame=number, uploads=uploads,
                                 wram=record_file(wram_path), vram=record_file(vram_path)))
    return dict(contexts=contexts, uploads=sum(len(row["uploads"]) for row in contexts),
                bytes=sum(art["art"]["source"]["bytes"] for row in contexts for art in row["uploads"]),
                scope="Fresh raw-upload comparison of retained natural/level-selector snapshots using native modes/applied frames and source slot destinations. It supplements the earlier OAM/pixel proof; it does not assign upload timing between snapshots.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rom", type=Path, nargs="?", default=ROM_PATH)
    parser.add_argument("--capture", type=Path, default=Path("TestOutput/gbc-bizhawk/thps1-sprite-art-02"))
    parser.add_argument("--output", type=Path, default=Path("TestOutput/gbc-thps1-sprite-artwork"))
    args = parser.parse_args()
    rom = args.rom.read_bytes()
    assert sha(rom) == SHA256
    native = native_intervals(rom, args.capture)
    cases = source_cases(rom, native["intervals"][0])
    tables = [source(rom, 0, address, size) for address, size in
              ((0x2999, 8), (0x29A1, 8), (0x29A9, 8), (0x29B1, 108), (0x2A1D, 256), (0x2B2D, 16))]
    source_proof = [dict(name=name, source=source(rom, bank, address, size)) for name, bank, address, size in
                    (("request-helper", 0, 0x2896, 28), ("application-service", 0, 0x28B2, 231),
                     ("raw-queue-submission", 0, 0x0878, 34), ("queue-reservation", 0, 0x08BC, 34),
                     ("raw-queue-materializer", 0, 0x0705, 183), ("queue-handoff", 0, 0x08F5, 23),
                     ("transfer-count", 0, 0x090C, 18), ("hardware-dispatch", 0, 0x03E1, 53),
                     ("sprite-dma-command", 0, 0x0491, 152), ("source-call-order", 0, 0x02EF, 18),
                     ("palette-consumer", 0, 0x058A, 0x05F9 - 0x058A),
                     ("intervening-hud-producer", 4, 0x4214, 0x42F1 - 0x4214))]
    report = dict(romSha256=SHA256, sourceTables=tables, sourceProof=source_proof,
                  slotOwners=[dict(slot=slot, objectAddress=u16(rom, 0x2B2D + slot * 4),
                                   pointer=source(rom, 0, 0x2B2D + slot * 4, 2),
                                   retainedCompanionPointer=source(rom, 0, 0x2B2F + slot * 4, 2)) for slot in range(4)],
                  native=native, ordinaryRetainedUploads=ordinary_uploads(rom, args.capture.parent), sourceCases=cases)
    args.output.mkdir(parents=True, exist_ok=True)
    (args.output / "artwork-service.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    assert args.rom.read_bytes() == rom
    print(json.dumps(dict(nativeCalls=native["calls"], nativeInstructions=native["originalInstructions"], accepted=native["accepted"],
                          readySnapshots=len(native["readySnapshots"]), readyVramBytes=native["readyVramBytes"],
                          ordinaryUploads=report["ordinaryRetainedUploads"]["uploads"],
                          ordinaryVramBytes=report["ordinaryRetainedUploads"]["bytes"],
                          sourceCases=cases["cases"], sourceInstructions=cases["originalInstructions"], categories=cases["categories"])))


if __name__ == "__main__": main()

"""THPS1 source object-program census beyond the five prior observed clips.

Source control reachability is distinct from actor selection, object update
timing, deferred artwork and palette/transfer consumers. No production edits.
"""
from __future__ import annotations

import argparse
from collections import Counter
import csv
import json
from pathlib import Path

from thps1_sprites import ROM_PATH, SHA256, sha, source, u16
from thps12_audio_instruction_probe import Cpu


COMMANDS = [
    ("stop", 0), ("waitObjectUpdates", 1), ("call", 2), ("return", 0),
    ("jump", 2), ("loopBegin", 1), ("loopEnd", 0), ("clearObject", 0),
    ("timedVelocityY4_4", 2), ("timedVelocityX4_4", 2), ("timedVelocityXY4_4", 3),
    ("stopVelocity", 0), ("setFrameOffset", 1), ("incrementFrameOffset", 0),
    ("decrementFrameOffset", 0), ("xorObjectAttributes", 1), ("toggleVisible", 0),
    ("selectSimpleTimer", 1), ("selectMovementCallback", 1),
    ("addYIntegerByte", 1), ("addXIntegerByte", 1), ("submitTransfer", 1),
    ("setFrameBase", 1), ("requestArtFrame", 1), ("setObject1E", 1),
    ("setObject0C", 1), ("requestSound", 1), ("stopVelocityY", 0),
    ("show", 0), ("hide", 0), ("soundIfVisible", 1),
    ("timedCameraOrObjectVelocityXY4_4", 3), ("setPaletteAddend", 1),
    ("setArtModeWhenIdle", 1), ("flashObjectPalette", 0), ("restoreObjectPalette", 0),
]
HANDLERS = [0x2CBF, 0x2CC8, 0x2CDE, 0x2CEF, 0x2CFA, 0x2D01, 0x2D0F, 0x2D1F,
            0x2D24, 0x2D34, 0x2D4F, 0x2D7C, 0x2D89, 0x2D94, 0x2D9D, 0x2DA6,
            0x2DB1, 0x2DB9, 0x2DC4, 0x2DCF, 0x2DD4, 0x2DE0, 0x2DF4, 0x2DFF,
            0x2E1C, 0x2E27, 0x2E32, 0x2E3B, 0x2E45, 0x2E4D, 0x2E55, 0x2E68,
            0x2EC4, 0x2ECF, 0x2EE2, 0x2F1B]


class TimelineCpu(Cpu):
    def __init__(self, rom):
        super().__init__(rom)
        self.rom, self.bank, self.commands = rom, 1, []
        self.services = []
        self.instruction_pcs, self.source_writes = [], []
        self.executing_pc = None

    def write_mem(self, address, value):
        if 0x2000 <= address < 0x3000:
            assert value < 64
            self.bank = value
            self.mem[0x4000:0x8000] = self.rom[value * 16384:(value + 1) * 16384]
        elif 0x3000 <= address < 0x4000:
            assert value == 0
        else:
            super().write_mem(address, value)
            self.source_writes.append(dict(pc=self.executing_pc, address=address, value=value & 255,
                                            afterCommand=len(self.commands) - 1))

    def step(self):
        self.executing_pc = self.pc
        self.instruction_pcs.append(self.pc)
        if self.pc == 0x2CA2:
            self.commands.append(dict(address=self.pair(2), opcode=self.mem[self.pair(2)]))
        if self.pc == 0x3F9A:
            self.services.append(dict(kind="soundRequest", entryPc=self.pc,
                                      returnPc=u16(self.mem, self.sp), selector=self.r[7],
                                      afterCommand=len(self.commands) - 1))
        opcode = self.mem[self.pc]
        if opcode & 0xC7 == 0xC7:
            self.executed += 1
            self.push((self.pc + 1) & 65535)
            self.pc = opcode & 0x38
        else:
            super().step()


def semantic_contract(base):
    # Complete object, four exact art-request slots, palette producer flags,
    # active/restorable palette slots, camera velocity inputs and transfer busy
    # flag. External sound/physics and consumer execution are not synthesized.
    return sorted(set(range(base, base + 35)) | set(range(0x433, 0x443)) |
                  set(range(0x10C, 0x10E)) | set(range(0x158, 0x1D8)) |
                  {0x1F3, 0x1F4, 0x1F9, 0x1FA, 0x41, 0x78})


def model_step(rom, before, base):
    """Independent object/request-state semantics, no instruction runner calls."""
    state = bytearray(before)
    visits = []
    def put16(at, value): state[at:at + 2] = (value & 65535).to_bytes(2, "little")
    if state[base + 14] not in (1, 2): raise ValueError("Only initialized/active calls enter this bounded general-program model")
    if state[base + 14] == 1:
        selector = state[base + 15]
        if selector >= 88: raise ValueError("Unbounded initial program selector")
        state[base + 14] = 2
        put16(base + 15, u16(rom, 0x9479 + selector * 2))
        state[base + 17] = 0
    pc = u16(state, base + 15)
    for _ in range(4096):
        if not 0x5529 <= pc < 0x5BD6: raise ValueError(f"Unbounded active program {pc:04X}")
        opcode = rom[0x4000 + pc]
        assert opcode % 2 == 0 and opcode < 72
        name, size = COMMANDS[opcode // 2]
        operands = rom[0x4001 + pc:0x4001 + pc + size]
        current = pc; pc += size + 1
        visit = dict(address=current, opcode=opcode, name=name)
        visits.append(visit)
        if opcode == 0:
            state[base + 14] = 0; visit["outcome"] = "stop"
            return bytes(state), visits
        if opcode == 14:
            state[base] = 0; visit["outcome"] = "clearObject"
            return bytes(state), visits
        if opcode in (2, 16, 18, 20, 62):
            if state[base + 17] == 0:
                if opcode == 62 and state[base] & 15 == 4:
                    for at, value in ((0x1F3, operands[0]), (0x1F9, operands[1])):
                        put16(at, (value if value < 128 else value - 256) << 4)
                else:
                    if opcode in (16, 20, 62): state[base + 5] = operands[0]
                    if opcode in (18, 20, 62): state[base + 8] = operands[1] if opcode in (20, 62) else operands[0]
            count = state[base + 17] or operands[-1]
            state[base + 17] = (count - 1) & 255
            put16(base + 15, current if state[base + 17] else pc)
            visit["outcome"] = "waitObjectUpdate"
            return bytes(state), visits
        if opcode == 4: put16(base + 21, pc); pc = u16(operands, 0)
        elif opcode == 6: pc = u16(state, base + 21)
        elif opcode == 8: pc = u16(operands, 0)
        elif opcode == 10: state[base + 18] = operands[0]; put16(base + 19, pc)
        elif opcode == 12:
            state[base + 18] = (state[base + 18] - 1) & 255
            if state[base + 18]: pc = u16(state, base + 19)
        elif opcode == 22: state[base + 5] = 0; state[base + 8] = 0
        elif opcode == 24: state[base + 4] = operands[0]
        elif opcode == 26: state[base + 4] = (state[base + 4] + 1) & 255
        elif opcode == 28: state[base + 4] = (state[base + 4] - 1) & 255
        elif opcode == 30: state[base + 1] ^= operands[0]
        elif opcode == 32: state[base] ^= 64
        elif opcode == 34:
            if operands[0] == 255: state[base + 24] = 0
            else: state[base + 23] = operands[0]; state[base + 24] = 1
        elif opcode == 36: state[base + 11] = operands[0]
        elif opcode in (38, 40):
            at = base + (7 if opcode == 38 else 10)
            state[at] = (state[at] + operands[0]) & 255
        elif opcode == 42:
            raise ValueError("Unused source transfer opcode remains an explicit external service boundary")
        elif opcode == 44: state[base + 3] = operands[0]
        elif opcode == 46:
            slot = state[base + 29]
            if slot >= 4: raise ValueError("Unbounded art-request slot")
            at = 0x433 + slot * 4
            if state[at + 1] != operands[0]:
                state[at] = 1; state[at + 1] = operands[0]
                visit["outcome"] = "artRequested"
            else: visit["outcome"] = "sameArtRequest"
        elif opcode == 48: state[base + 30] = operands[0]
        elif opcode == 50: state[base + 12] = operands[0]
        elif opcode in (52, 60):
            if opcode == 52 or state[base] & 64: visit["externalSoundRequest"] = operands[0]
        elif opcode == 54: state[base + 5] = 0
        elif opcode == 56: state[base] |= 64
        elif opcode == 58: state[base] &= 191
        elif opcode == 64: state[base + 2] = operands[0]
        elif opcode == 66:
            if state[0x433]:
                put16(base + 15, current); visit["outcome"] = "artModeBusy"
                return bytes(state), visits
            state[0x435] = operands[0]
        elif opcode in (68, 70):
            if state[0x78] or state[0x10C]:
                put16(base + 15, current); visit["outcome"] = "paletteBusy"
                return bytes(state), visits
            slot = state[base + 29]
            if slot >= 8: raise ValueError("Unbounded object palette slot")
            state[0x10D] = slot
            at = 0x158 + slot * 8
            if opcode == 68: state[at + 2:at + 4] = b"\xff\x7f"
            else: state[at:at + 8] = state[at + 64:at + 72]
            state[0x10C] = 4
        else: raise ValueError(f"Unsupported semantic opcode {opcode:02X}")
    raise ValueError("Program semantic step exceeded the bounded command count")


REGISTERS = ("A", "B", "C", "D", "E", "F", "H", "L", "SP", "PC", "rom_bank")


def cpu_registers(cpu):
    return dict(A=cpu.r[7], B=cpu.r[0], C=cpu.r[1], D=cpu.r[2], E=cpu.r[3],
                F=cpu.f, H=cpu.r[4], L=cpu.r[5], SP=cpu.sp, PC=cpu.pc, rom_bank=cpu.bank)


def instruction_step(rom, registers, bus, io):
    """Execute unmodified original bytes from the captured native call boundary."""
    assert len(bus) == 8192 and len(io) == 256 and registers["PC"] == 0x2C7C
    cpu = TimelineCpu(rom)
    cpu.mem[0xC000:0xE000] = bus
    cpu.mem[0xFF00:] = io
    cpu.bank = registers["rom_bank"]
    cpu.mem[0x4000:0x8000] = rom[cpu.bank * 16384:(cpu.bank + 1) * 16384]
    for i, key in ((0, "B"), (1, "C"), (2, "D"), (3, "E"), (4, "H"), (5, "L"), (7, "A")):
        cpu.r[i] = registers[key]
    cpu.f, cpu.sp, cpu.pc = registers["F"], registers["SP"], registers["PC"]
    assert u16(cpu.mem, cpu.sp) == 0x2BD7
    while cpu.pc != 0x2BD7:
        assert cpu.executed < 50000, ("Bounded source execution exhausted", hex(cpu.pc))
        cpu.step()
    return cpu


def compare_model(rom, before, base, cpu):
    after, visits = model_step(rom, before, base)
    contract = semantic_contract(base)
    expected = bytes(cpu.mem[0xC000 + at] for at in contract)
    actual = bytes(after[at] for at in contract)
    assert actual == expected, dict(object=hex(base + 0xC000),
                                   differences=[hex(at + 0xC000) for at in contract if after[at] != cpu.mem[0xC000 + at]],
                                   visits=visits)
    assert [(r["address"], r["opcode"]) for r in visits] == [(r["address"], r["opcode"]) for r in cpu.commands]
    requests = [(i, v["externalSoundRequest"]) for i, v in enumerate(visits) if "externalSoundRequest" in v]
    assert requests == [(v["afterCommand"], v["selector"]) for v in cpu.services]
    return visits


def file_record(path):
    data = path.read_bytes()
    return dict(path=str(path.resolve()), bytes=len(data), sha256=sha(data))


def state_record(bus, base):
    return dict(objectHex=bus[base:base + 35].hex(),
                contractHex=bytes(bus[at] for at in semantic_contract(base)).hex(),
                fullBusHex=bus.hex(), fullBusSha256=sha(bus))


def compare_pairs(rom, directory):
    """Native pair checks retain external inter-call changes, never infer them."""
    manifest = json.loads((directory / "run.json").read_text())
    assert manifest["probeCompleted"] and manifest["originalsUnchanged"] and manifest["controlledFinished"]
    assert sha((directory / "input.gbc").read_bytes()) == SHA256
    assert sha((directory / "probe.lua").read_bytes()) == manifest["generatedProbeSha256"]
    with (directory / "timeline.tsv").open(newline="") as stream:
        rows = list(csv.DictReader(stream, delimiter="\t"))
    with (directory / "timeline-commands.tsv").open(newline="") as stream:
        native_commands = list(csv.DictReader(stream, delimiter="\t"))
    with (directory / "timeline-inputs.tsv").open(newline="") as stream:
        inputs = list(csv.DictReader(stream, delimiter="\t"))
    assert len(rows) % 2 == 0
    pairs, previous, controlled_previous, input_audit = [], {}, None, []
    input_by_frame = {int(r["frame"]): r for r in inputs}
    assert len(input_by_frame) == len(inputs)
    used_inputs = set()
    for before_row, after_row in zip(rows[::2], rows[1::2]):
        operation, frame, obj = int(before_row["operation"]), int(before_row["frame"]), int(before_row["object"], 16)
        base = obj - 0xC000
        assert before_row["phase"] == "before" and after_row["phase"] == "after"
        assert all(before_row[k] == after_row[k] for k in ("operation", "frame", "object", "wram_bank"))
        assert operation == len(pairs) + 1 and 0 <= base <= 8192 - 35
        before_regs = {k: int(before_row[k], 16) for k in REGISTERS}
        after_regs = {k: int(after_row[k], 16) for k in REGISTERS}
        assert before_regs["D"] * 256 + before_regs["E"] == obj
        assert before_regs["H"] * 256 + before_regs["L"] == obj + 15
        paths = {f"{phase}_{kind}": directory / f"timeline_{operation:06d}_{phase}_{kind}.bin"
                 for phase in ("before", "after") for kind in ("bus", "io")}
        before, after = paths["before_bus"].read_bytes(), paths["after_bus"].read_bytes()
        io = paths["before_io"].read_bytes()
        assert len(after) == 8192 and len(paths["after_io"].read_bytes()) == 256
        assert before_regs["A"] == before[base + 14]
        cpu = instruction_step(rom, before_regs, before, io)
        assert bytes(cpu.mem[0xC000:0xE000]) == after, (operation, "Full native bus mismatch")
        assert cpu_registers(cpu) == after_regs, (operation, "Native registers mismatch", cpu_registers(cpu), after_regs)
        observed = [dict(address=int(r["address"], 16), opcode=int(r["opcode"], 16))
                    for r in native_commands if int(r["operation"]) == operation]
        assert cpu.commands == observed, (operation, "Native command order mismatch")
        visits = compare_model(rom, before, base, cpu)
        intervening = []
        if obj in previous:
            old = previous[obj]
            intervening = [dict(address=at + 0xC000, previousAfter=old["bus"][at], currentBefore=before[at])
                           for at in semantic_contract(base) if old["bus"][at] != before[at]]
        if obj == 0xC9A4 and 3300 <= frame <= 3370:
            if frame in input_by_frame:
                change = input_by_frame[frame]
                original, updated = bytes.fromhex(change["before_object"]), bytes.fromhex(change["after_object"])
                expected = bytearray(original)
                if frame == 3300:
                    assert change["kind"] == "selectSourceProgram4"
                    expected[14], expected[15], expected[17] = 1, 4, 0
                else:
                    assert change["kind"] == "restorePreviousNativeVm" and controlled_previous is not None
                    expected[14:23] = controlled_previous[14:23]
                assert updated == expected == before[base:base + 35]
                input_audit.append(dict(frame=frame, kind=change["kind"], beforeObjectHex=original.hex(),
                                        afterObjectHex=updated.hex(), changedOffsets=[i for i in range(35) if original[i] != updated[i]],
                                        previousNativeAfterObjectHex=controlled_previous.hex() if controlled_previous else None))
                used_inputs.add(frame)
            elif controlled_previous is not None:
                assert before[base + 14:base + 23] == controlled_previous[14:23]
            controlled_previous = after[base:base + 35]
        pair = dict(operation=operation, frame=frame, objectAddress=obj, beforeRegisters=before_regs,
                    afterRegisters=after_regs, wramBank=int(before_row["wram_bank"], 16),
                    before=state_record(before, base), after=state_record(after, base),
                    contractAddresses=[at + 0xC000 for at in semantic_contract(base)],
                    originalInstructions=cpu.executed, commands=visits, externalServices=cpu.services,
                    originalInstructionPcs=cpu.instruction_pcs,
                    orderedContractWrites=[w for w in cpu.source_writes if w["address"] - 0xC000 in semantic_contract(base)],
                    nativeFiles={name: file_record(path) for name, path in paths.items()},
                    previousSameObjectOperation=previous[obj]["operation"] if obj in previous else None,
                    externalContractChangesSincePreviousCall=intervening)
        pairs.append(pair)
        previous[obj] = dict(operation=operation, bus=after)
    assert used_inputs == set(input_by_frame) and controlled_previous[14] == 0
    assert sum(len(p["commands"]) for p in pairs) == len(native_commands)
    return dict(directory=str(directory.resolve()), run=file_record(directory / "run.json"),
                originalHashes=manifest["originalHashes"], generatedProbeSha256=manifest["generatedProbeSha256"],
                calls=len(pairs), originalInstructions=sum(p["originalInstructions"] for p in pairs),
                commandDispatches=len(native_commands),
                opcodeCounts=dict(sorted(Counter(f'{c["opcode"]:02X}' for p in pairs for c in p["commands"]).items())),
                objects=dict(sorted(Counter(f'{p["objectAddress"]:04X}' for p in pairs).items())),
                controlledInputAudit=input_audit, pairs=pairs,
                scope="All 8192 WRAM bus bytes, all nine GPR/flag/SP values, exit PC, selected ROM bank and dispatch order match original instructions. Hardware IO clock values and interrupts are not synthesized. No pair was excluded. Inter-call changes are observed external inputs, never synthesized state continuity.")


def source_instruction_cases(rom, report, pairs, directory):
    seed = next(p for p in pairs["pairs"] if p["frame"] == 3300 and p["objectAddress"] == 0xC9A4)
    base, obj = 0x9A4, 0xC9A4
    seed_bus = bytes.fromhex(seed["before"]["fullBusHex"])
    seed_io = Path(seed["nativeFiles"]["before_io"]["path"]).read_bytes()
    cases = []

    def execute(name, category, pc=None, selector=None, updates=None, before_override=None):
        state = bytearray(seed_bus if before_override is None else before_override)
        if before_override is None:
            # Declared synthetic conditions. Original ROM/handler bytes remain exact.
            state[0x41] = state[0x78] = state[0x10C] = state[0x433] = 0
            state[base + 14], state[base + 17], state[base + 18] = 2, 0, 1
            state[base + 19:base + 21] = (0x5529).to_bytes(2, "little")
            state[base + 21:base + 23] = (0x5529).to_bytes(2, "little")
            if pc is not None: state[base + 15:base + 17] = pc.to_bytes(2, "little")
            if selector is not None:
                state[base + 14], state[base + 15], state[base + 17] = 1, selector, 0xA5
        for at, value in (updates or {}).items(): state[at] = value
        before = bytes(state)
        regs = dict(seed["beforeRegisters"])
        regs.update(A=state[base + 14], D=obj >> 8, E=obj & 255, H=(obj + 15) >> 8, L=(obj + 15) & 255)
        cpu = instruction_step(rom, regs, before, seed_io)
        visits = compare_model(rom, before, base, cpu)
        after = bytes(cpu.mem[0xC000:0xE000])
        case = dict(name=name, category=category, objectAddress=obj, sourceAddress=pc, selector=selector,
                    beforeRegisters=regs, afterRegisters=cpu_registers(cpu),
                    seedByteChanges=[dict(address=at + 0xC000, value=value) for at, value in enumerate(before) if value != seed_bus[at]],
                    before=state_record(before, base), after=state_record(after, base),
                    originalInstructions=cpu.executed, originalInstructionPcs=cpu.instruction_pcs,
                    commands=visits, externalServices=cpu.services,
                    orderedContractWrites=[w for w in cpu.source_writes if w["address"] - 0xC000 in semantic_contract(base)])
        cases.append(case)
        return after

    for command in report["commands"]:
        execute(f'command_{command["address"]:04X}', "sourceCommandStart", pc=command["address"])
    for program in report["programs"]:
        if program["address"]:
            execute(f'selector_{program["index"]:02d}', "sourceSelectorInitialize", selector=program["index"])
    for opcode in (2, 16, 18, 20, 62):
        addresses = [c["address"] for c in report["commands"] if c["opcode"] == opcode]
        for address in addresses if opcode in (16, 20, 62) else addresses[:1]:
            for count in (0, 1, 2, 255):
                for kind in ((4, 6) if opcode == 62 else (6,)):
                    execute(f'wait_{address:04X}_counter_{count}_kind_{kind}', "waitCounterEdge", pc=address,
                            updates={base + 17: count, base: 0x80 | kind, base + 5: 0x59, base + 8: 0xA7})
    for end, start in ((0x5552, 0x554D), (0x57ED, 0x57E1)):
        for count in (0, 1, 2, 255):
            execute(f'loop_{end:04X}_counter_{count}', "loopCounterEdge", pc=end,
                    updates={base + 18: count, base + 19: start & 255, base + 20: start >> 8})
    for address in (0x5779, 0x578B):
        for flag in (0x78, 0x10C):
            for busy in (0, 1, 4, 255):
                execute(f'palette_{address:04X}_flag_{flag:03X}_{busy}', "paletteBusyEdge", pc=address,
                        updates={flag: busy})
        for slot in range(4 if address == 0x5779 else 8):
            execute(f'palette_{address:04X}_slot_{slot}', "paletteSlotEdge", pc=address, updates={base + 29: slot})
    for slot in range(4):
        for busy in (0, 1, 2, 255):
            for frame in (0, 255):
                execute(f'art_slot_{slot}_busy_{busy}_previous_{frame}', "artRequestEdge", pc=0x554E,
                        updates={base + 29: slot, 0x433 + slot * 4: busy, 0x434 + slot * 4: frame})
        for busy in (0, 1, 2, 255):
            execute(f'mode_slot_{slot}_global_busy_{busy}', "artModeBusyEdge", pc=0x57DD,
                    updates={base + 29: slot, 0x433: busy, 0x435: 0xFA})
    for opcode in (52, 60):
        address = next(c["address"] for c in report["commands"] if c["opcode"] == opcode)
        for visible in (False, True):
            for busy in (0, 1):
                execute(f'sound_{opcode:02X}_visible_{visible}_busy_{busy}', "soundServiceBoundary", pc=address,
                        updates={base: 0xC6 if visible else 0x86, 0x1EF7: busy})
    # Complete selector streams use the immediately preceding *original CPU*
    # state as their only next input. No semantic-model state feeds the runner.
    # Both loops finish under an explicitly ready external art service. Program
    # 4 needs no service intervention; program 42 requests mode before art.
    for selector in (4, 42):
        state = execute(f'sequence_{selector}_000', "sourceLoopSequence", selector=selector)
        for step in range(1, 1000):
            if state[base + 14] == 0: break
            state = execute(f'sequence_{selector}_{step:03d}', "sourceLoopSequence", before_override=state)
        else: raise AssertionError("Source loop sequence did not stop within bound")
    assert {c["sourceAddress"] for c in cases if c["category"] == "sourceCommandStart"} == {c["address"] for c in report["commands"]}
    assert len([c for c in cases if c["category"] == "sourceSelectorInitialize"]) == 87
    assert {v["opcode"] for c in cases for v in c["commands"]} == {c["opcode"] for c in report["commands"]}
    result = dict(romSha256=SHA256, seedNativeOperation=seed["operation"], seedFrame=seed["frame"],
                  seedBeforeBusHex=seed_bus.hex(), seedBeforeIoHex=seed_io.hex(), seedRegisters=seed["beforeRegisters"],
                  contractAddresses=[at + 0xC000 for at in semantic_contract(base)],
                  cases=len(cases), originalInstructions=sum(c["originalInstructions"] for c in cases),
                  categories=dict(Counter(c["category"] for c in cases)), rows=cases,
                  scope="Original unmodified handler and bytecode bytes. Each declared source case starts from one retained native snapshot plus explicit byte changes. Independent-model state never feeds source execution. Complete loop sequences instead feed back the previous original-instruction result. External sound helper executes original instructions; art/palette/transfer consumers and physics are outside the entry/return boundary.")
    (directory / "source-instruction-cases.json").write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
    return result


def write_fixture(path, report, pairs, cases):
    def compact(row):
        return dict(name=row.get("name", f'native_{row.get("operation", 0):04d}'),
                    kind=row.get("category", "nativePair"), sourceAddress=row.get("sourceAddress"), selector=row.get("selector"),
                    nativeOperation=row.get("operation"), nativeFrame=row.get("frame"), objectAddress=row["objectAddress"],
                    contractAddresses=[at + 0xC000 for at in semantic_contract(row["objectAddress"] - 0xC000)],
                    beforeObjectHex=row["before"]["objectHex"], afterObjectHex=row["after"]["objectHex"],
                    beforeContractHex=row["before"]["contractHex"], afterContractHex=row["after"]["contractHex"],
                    beforeBusSha256=row["before"]["fullBusSha256"], afterBusSha256=row["after"]["fullBusSha256"],
                    originalInstructions=row["originalInstructions"], commands=row["commands"],
                    externalServices=row["externalServices"], orderedContractWrites=row["orderedContractWrites"])
    fixture = dict(schemaVersion=1, romSha256=SHA256, sourceRootTable=report["rootTable"],
                   sourceProgramRegion=report["programRegion"], dispatch=report["dispatch"], sourceCensus=report,
                   sourceCases=cases["cases"], nativeCases=pairs["calls"],
                   nativeOriginalInstructions=pairs["originalInstructions"], sourceOriginalInstructions=cases["originalInstructions"],
                   expectedValueProvenance="Expected bytes and ordered writes are original SM83 results or actual native after-state; never copied from the semantic model. Full before/after bus and source instruction PCs are retained in TestOutput/gbc-thps1-sprite-timeline.",
                   contractPolicy="Complete 35-byte object; four 4-byte art request records; C041 transfer busy; C078 palette busy; C10C/C10D palette producer; C158..C1D7 active/restorable palettes; camera velocity bytes C1F3/C1F4/C1F9/C1FA. Services and inter-call scheduling remain external.",
                   cases=[compact(r) for r in cases["rows"]] + [compact(r) for r in pairs["pairs"]])
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(fixture, indent=2) + "\n", encoding="utf-8")
    return file_record(path)


def control_walk(commands, root):
    """Exact single-slot return/loop control; wait/external consumers are skipped.

    This records structural program paths under ready-consumer assumptions,
    without claiming frame changes, native scheduling or elapsed time.
    """
    pc, loop_start, loop_count, return_pointer = root, None, None, None
    seen, visited, edges = set(), [], []
    while True:
        state = (pc, loop_start, loop_count, return_pointer)
        if state in seen: return dict(outcome="repeatedControlState", commands=visited, dynamicEdges=edges)
        seen.add(state)
        assert len(seen) < 100000
        record = commands[pc]
        opcode = record["opcode"]; raw = bytes.fromhex(record["hex"])
        visited.append(pc)
        next_pc = pc + len(raw)
        if opcode in (0, 14): return dict(outcome="stop" if opcode == 0 else "clearObject", commands=visited, dynamicEdges=edges)
        if opcode == 4:
            return_pointer = next_pc; next_pc = u16(raw, 1)
        elif opcode == 6:
            if return_pointer is None: return dict(outcome="unknownReturnPointer", commands=visited, dynamicEdges=edges)
            next_pc = return_pointer
        elif opcode == 8: next_pc = u16(raw, 1)
        elif opcode == 10: loop_count = raw[1]; loop_start = next_pc
        elif opcode == 12:
            if loop_start is None: return dict(outcome="unknownLoopPointer", commands=visited, dynamicEdges=edges)
            loop_count = (loop_count - 1) & 255
            if loop_count: next_pc = loop_start
            edges.append(dict(source=pc, target=next_pc, remaining=loop_count))
        pc = next_pc


def census(rom):
    assert len(rom) == 1048576 and sha(rom) == SHA256
    roots = [u16(rom, 0x9479 + i * 2) for i in range(88)]
    assert min(p for p in roots if p) == 0x5529
    assert 0x5479 + len(roots) * 2 == 0x5529
    assert [u16(rom, 0x2F5B + i * 2) for i in range(36)] == HANDLERS
    commands, queue, edges = {}, [p for p in roots if p], []
    while queue:
        pc = queue.pop()
        if pc in commands: continue
        assert 0x5529 <= pc < 0x5BD6, ("Unbounded program target", hex(pc))
        opcode = rom[0x4000 + pc]
        assert opcode % 2 == 0 and opcode < 72
        name, operands = COMMANDS[opcode // 2]
        raw = rom[0x4000 + pc:0x4000 + pc + operands + 1]
        assert pc + len(raw) <= 0x5BD6
        record = dict(address=pc, opcode=opcode, name=name, source=source(rom, 2, pc, len(raw)), hex=raw.hex())
        commands[pc] = record
        targets = []
        if opcode in (4, 8): targets.append(u16(raw, 1))
        if opcode not in (0, 6, 8, 14): targets.append(pc + len(raw))
        for target in targets:
            edges.append(dict(source=pc, target=target)); queue.append(target)
    coverage = Counter(at for pc, record in commands.items() for at in range(pc, pc + len(bytes.fromhex(record["hex"]))))
    assert len(commands) == 872 and len(coverage) == 1709
    assert set(coverage) == set(range(0x5529, 0x5BD6)) and set(coverage.values()) == {1}
    programs = []
    for index, root in enumerate(roots):
        program = dict(index=index, pointer=source(rom, 2, 0x5479 + index * 2, 2), address=root)
        if root:
            walk = control_walk(commands, root)
            program.update(walk)
        else: program.update(outcome="null", commands=[], dynamicEdges=[])
        programs.append(program)
    return dict(rootTable=source(rom, 2, 0x5479, 176), programs=programs,
                programRegion=source(rom, 2, 0x5529, 1709), commands=[commands[pc] for pc in sorted(commands)],
                staticEdges=edges, opcodeCounts={f"{op:02X}": count for op, count in sorted(Counter(r["opcode"] for r in commands.values()).items())},
                dispatchTable=source(rom, 0, 0x2F5B, 72),
                dispatch=[dict(opcode=i * 2, name=name, operandBytes=size, handler=HANDLERS[i], used=any(r["opcode"] == i * 2 for r in commands.values()))
                          for i, (name, size) in enumerate(COMMANDS)],
                timerRootTable=source(rom, 2, 0x5BD6, 2), timerProgram=source(rom, 2, 0x5BD8, 6),
                scope="Complete structurally bounded source command union; control walks assume consumers ready and skip wait timing. Actor reachability, palette/transfer completion and applied artwork are independent state boundaries")


def compare_old_trace(rom, report, directory):
    manifest = json.loads((directory / "run.json").read_text())
    assert manifest["probeCompleted"] and manifest["originalsUnchanged"]
    commands = {record["address"]: record for record in report["commands"]}
    owners = {pc: [p["index"] for p in report["programs"] if pc in p["commands"]] for pc in commands}
    rows = []
    with (directory / "trace.tsv").open(newline="") as stream:
        for native in csv.DictReader(stream, delimiter="\t"):
            pc = int(native["H"], 16) * 256 + int(native["L"], 16)
            assert int(native["PC"], 16) == 0x2CA2 and pc in commands
            assert commands[pc]["opcode"] == rom[0x4000 + pc]
            rows.append(dict(frame=int(native["frame"]), object=int(native["D"], 16) * 256 + int(native["E"], 16),
                             address=pc, opcode=commands[pc]["opcode"], structuralProgramOwners=owners[pc]))
    assert len(rows) == 717
    return dict(directory=str(directory), dispatcherCalls=len(rows), commandAddresses=len({r["address"] for r in rows}),
                sourcePrograms=sorted({p for r in rows for p in r["structuralProgramOwners"]}), rows=rows,
                scope="Prior natural dispatch observations associated with the complete source union; this is not paired full-state native stepping")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rom", type=Path, nargs="?", default=ROM_PATH)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--old-trace", type=Path)
    parser.add_argument("--paired-trace", type=Path)
    parser.add_argument("--golden", type=Path)
    args = parser.parse_args()
    rom = args.rom.read_bytes()
    report = dict(romSha256=SHA256, source=census(rom))
    args.output.mkdir(parents=True, exist_ok=True)
    if args.old_trace: report["priorNativeTrace"] = compare_old_trace(rom, report["source"], args.old_trace)
    if args.paired_trace:
        pairs = compare_pairs(rom, args.paired_trace)
        (args.output / "native-pair-comparison.json").write_text(json.dumps(pairs, indent=2) + "\n", encoding="utf-8")
        report["nativePairComparison"] = {k: v for k, v in pairs.items() if k != "pairs"}
        cases = source_instruction_cases(rom, report["source"], pairs, args.output)
        report["sourceInstructionComparison"] = {k: v for k, v in cases.items() if k not in ("rows", "seedBeforeBusHex", "seedBeforeIoHex")}
        if args.golden: report["golden"] = write_fixture(args.golden, report["source"], pairs, cases)
    elif args.golden:
        parser.error("--golden requires --paired-trace")
    assert args.rom.read_bytes() == rom
    args.output.mkdir(parents=True, exist_ok=True)
    (args.output / "timeline.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(dict(sourcePrograms=len(report["source"]["programs"]), commands=len(report["source"]["commands"]),
                          outcomes=dict(Counter(p["outcome"] for p in report["source"]["programs"])),
                          nativePairCalls=report.get("nativePairComparison", {}).get("calls"),
                          sourceInstructionCases=report.get("sourceInstructionComparison", {}).get("cases"),
                          priorNativeCalls=report.get("priorNativeTrace", {}).get("dispatcherCalls"))))


if __name__ == "__main__": main()

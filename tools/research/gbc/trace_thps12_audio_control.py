"""Follow source-proven sequence control flow without synthesizing sound or time.

Two byte loop counters and one return pointer determine control flow. They begin
unknown because descriptor selection does not reset those state fields. Stop on
an actual end command, an exactly repeated control state, or an unresolved read.
"""
from __future__ import annotations

import argparse
from collections import Counter
import hashlib
import json
from pathlib import Path
import struct
import sys

ROOT = Path(__file__).resolve().parents[3]
sys.dont_write_bytecode = True
sys.path.insert(0, str(ROOT / "tools/reverse-engineering/gbc"))
import gbc_disasm
FIXED_LENGTHS = {
    0xC0: 1, 0xC2: 2, 0xC4: 2, 0xC6: 3, 0xC8: 3, 0xCA: 3, 0xCC: 3, 0xCE: 1,
    0xD0: 2, 0xD2: 2, 0xD4: 1, 0xD6: 3, 0xD8: 1, 0xDA: 3, 0xDC: 2, 0xDE: 2,
    0xE0: 2, 0xE2: 1, 0xE4: 2, 0xE6: 3, 0xE8: 3, 0xEA: 2, 0xEC: 2, 0xEE: 2,
    0xF0: 2, 0xF2: 2, 0xF4: 2, 0xF6: 1,
}

# Exact pointer-table contents from the source ROM, in command order. The second
# title relocates every handler by five bytes. These assertions keep the proposed
# walker tied to the reviewed dispatch identities rather than only opcode shapes.
SHORT_HANDLERS = [0x4762] * 5 + [0x4781, 0x47B2, 0x47C5, 0x4805, 0x4811, 0x481E, 0x4831]
LONG_HANDLERS = [0x488B, 0x48C3, 0x48CE, 0x48D6, 0x48DB, 0x48E8, 0x48F6, 0x48F9,
                 0x4904, 0x490F, 0x4924, 0x4929, 0x494E, 0x495A, 0x4985, 0x4994,
                 0x49A7, 0x49B2, 0x49B5, 0x49C2, 0x49D2, 0x49E5, 0x49F0, 0x49FC,
                 0x4A10, 0x4A1A, 0x4A23, 0x4A34]


def evidence(rom: bytes, profile: dict, output: Path) -> dict:
    delta = profile["driver_delta"]
    banks = []
    for bank in profile["banks"]:
        base = bank * 16384 - 0x4000
        short = list(struct.unpack_from("<12H", rom, base + 0x474A + delta))
        long = list(struct.unpack_from("<28H", rom, base + 0x4853 + delta))
        assert short == [handler + delta for handler in SHORT_HANDLERS]
        assert long == [handler + delta for handler in LONG_HANDLERS]
        banks.append(dict(bank=bank, shortHandlers=short, longHandlers=long))
    excerpts = []
    for label, first, end in [("dispatcher", 0x4704, 0x474A),
                              ("short-handlers", 0x4762, 0x4853),
                              ("long-handlers", 0x488B, 0x4A3C)]:
        first += delta
        end += delta
        cursor, lines = first, []
        while cursor < end:
            ins = gbc_disasm.decode(rom, cursor)
            assert cursor + ins.size <= end
            lines.append(ins.text())
            cursor += ins.size
        filename = f"{profile['id']}-{label}.txt"
        (output / filename).write_text("\n".join(lines) + "\n")
        excerpts.append(dict(file=filename, bank=1, address=first, bytes=end-first,
                             sha256=hashlib.sha256(rom[first:end]).hexdigest()))
    return dict(id=profile["id"], banks=banks, excerpts=excerpts,
                durationTableAddress=0x4BC0 + delta,
                durationTable=list(rom[0x4BC0 + delta:0x4BD0 + delta]),
                highCommandBytes={f"{opcode:02X}": length for opcode,length in FIXED_LENGTHS.items()},
                specialLengthRule="DA/DB adds one byte iff the following byte after its u16 operand has bit7 clear; the peek itself is always retained")


def self_test() -> None:
    checks = 0

    def sample(data: bytes) -> dict:
        rom = bytes(16384) + data + bytes(16384 - len(data))
        return walk(rom, 1, 0x4000)

    end = sample(bytes.fromhex("c1"))
    assert end["status"] == "stop-command" and end["referencedBytes"] == 1
    checks += 1
    unknown = sample(bytes.fromhex("c6 00 40"))
    assert unknown["status"] == "loop-counter-needs-prior-state"
    checks += 1
    wrap = sample(bytes.fromhex("c2 00 00 c6 02 40 c0"))
    assert wrap["status"] == "stop-command" and wrap["controlStates"] == 514
    assert next(c for c in wrap["commands"] if c["opcode"] == 0xC6)["targets"] == [0x4002, 0x4006]
    checks += 1
    # Native CALL stores one return slot. A nested CALL overwrites it: both
    # subsequent returns go to 4009, producing a cycle, not a stack unwind.
    nested = sample(bytes.fromhex("ca 06 40 c0 00 00 ca 0a 40 ce ce"))
    assert nested["status"] == "repeated-control-state"
    assert next(c for c in nested["commands"] if c["address"] == 0x4009)["targets"] == [0x4009]
    checks += 1
    unknown_return = sample(bytes.fromhex("ce"))
    assert unknown_return["status"] == "return-needs-prior-state"
    checks += 1
    for value in [0, 1, 0x7F, 0x80, 0xC0]:
        row = sample(bytes([0xDA, 0, 0, value, 0xC0]))
        assert row["status"] == "stop-command"
        assert row["commands"][0]["bytes"] == (4 if value < 0x80 else 3)
        assert row["commands"][0]["optionalPeekAddress"] == 0x4003
        checks += 1
    assert sample(bytes.fromhex("f8"))["status"] == "unavailable-native-command-handler"
    checks += 1
    assert sample(bytes.fromhex("cc ff ff"))["status"] == "outside-selected-ROM-bank"
    checks += 1
    rom = bytes(32767) + b"\xda"
    assert walk(rom, 1, 0x7FFF)["status"] == "command-crosses-bank"
    checks += 1
    rom = bytes(32765) + bytes.fromhex("da 00 00")
    assert walk(rom, 1, 0x7FFD)["status"] == "optional-duration-peek-crosses-bank"
    checks += 1
    print(json.dumps(dict(selfTest="passed", checks=checks)))


def walk(rom: bytes, bank: int, start: int) -> dict:
    base = bank * 16384 - 0x4000
    pc, loop1, loop2, return_address = start, None, None, None
    states = set()
    commands = {}
    byte_uses = set()
    status = None
    control_trace = []
    while status is None:
        state = (pc, loop1, loop2, return_address)
        if state in states:
            status = "repeated-control-state"
            break
        if len(states) >= 250000:
            status = "control-state-bound"
            break
        if not 0x4000 <= pc < 0x8000:
            status = "outside-selected-ROM-bank"
            break
        states.add(state)
        value = rom[base + pc]
        opcode = value & 0xFE if value >= 0xC0 else value
        size = 1 if value < 0xC0 else FIXED_LENGTHS.get(opcode)
        if size is None:
            status = "unavailable-native-command-handler"
            break
        if pc + size > 0x8000:
            status = "command-crosses-bank"
            break
        peeked = None
        if opcode == 0xDA:
            if pc + size == 0x8000:
                status = "optional-duration-peek-crosses-bank"
                break
            peeked = pc + size
            byte_uses.add(peeked)
            if rom[base + peeked] < 0x80:
                size += 1
        for at in range(pc, pc + size):
            byte_uses.add(at)
        raw = rom[base + pc:base + pc + size]
        row = commands.setdefault(pc, dict(address=pc, sourceOffset=base + pc, opcode=value,
                                           bytes=size, sourceHex=raw.hex(), optionalPeekAddress=peeked,
                                           targets=set()))
        assert row["sourceHex"] == raw.hex()
        target = pc + size
        if opcode == 0xC0:
            status = "stop-command"
        elif opcode == 0xC2:
            loop1 = raw[1]
        elif opcode == 0xC4:
            loop2 = raw[1]
        elif opcode in (0xC6, 0xC8):
            counter = loop1 if opcode == 0xC6 else loop2
            if counter is None:
                status = "loop-counter-needs-prior-state"
            else:
                counter = (counter - 1) & 255
                if opcode == 0xC6:
                    loop1 = counter
                else:
                    loop2 = counter
                if counter:
                    target = struct.unpack_from("<H", raw, 1)[0]
        elif opcode == 0xCA:
            return_address = pc + 3
            target = struct.unpack_from("<H", raw, 1)[0]
        elif opcode == 0xCC:
            target = struct.unpack_from("<H", raw, 1)[0]
        elif opcode == 0xCE:
            if return_address is None:
                status = "return-needs-prior-state"
            else:
                target = return_address
        if status is None:
            row["targets"].add(target)
        if opcode >= 0xC0 and len(control_trace) < 64:
            control_trace.append(dict(address=pc, opcode=value, loop1=loop1, loop2=loop2,
                                      returnAddress=return_address, nextAddress=target,
                                      terminalStatus=status))
        pc = target
    ranges = []
    for address in sorted(byte_uses):
        if ranges and ranges[-1][0] + ranges[-1][1] == address:
            ranges[-1][1] += 1
        else:
            ranges.append([address, 1])
    result_ranges = [dict(address=address, sourceOffset=base + address, bytes=size,
                          sha256=hashlib.sha256(rom[base + address:base + address + size]).hexdigest())
                     for address, size in ranges]
    for command in commands.values():
        command["targets"] = sorted(command["targets"])
    return dict(bank=bank, startAddress=start, startOffset=base + start, status=status,
                controlStates=len(states), uniqueCommands=len(commands), referencedBytes=len(byte_uses),
                ranges=result_ranges, commands=sorted(commands.values(), key=lambda row: row["address"]),
                firstControlEvents=control_trace)


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=ROOT / "TestOutput/gbc-thps12-audio-control")
    parser.add_argument("--self-test", action="store_true")
    args = parser.parse_args()
    if args.self_test:
        self_test()
        return
    source = json.loads((ROOT / "TestOutput/gbc-thps12-audio-tables/census.json").read_text())
    report = []
    args.output.mkdir(parents=True, exist_ok=True)
    evidence_rows = []
    for title in source["titles"]:
        profile = title["profile"]
        rom = Path(title["sourcePath"]).read_bytes()
        assert hashlib.sha256(rom).hexdigest() == profile["sha256"]
        evidence_rows.append(evidence(rom, profile, args.output))
        aliases = {}
        for bank in title["banks"]:
            for kind in ("music", "effects"):
                for descriptor in bank[kind]:
                    for channel in descriptor["channels"]:
                        if channel["status"] == "start-channel-sequence":
                            key = (bank["bank"], channel["pointer"])
                            aliases.setdefault(key, []).append(dict(kind=kind, descriptor=descriptor["index"], channel=channel["channel"]))
        sequences = []
        for (bank, pointer), bindings in sorted(aliases.items()):
            row = walk(rom, bank, pointer)
            row["bindings"] = bindings
            sequences.append(row)
        report.append(dict(id=profile["id"], romSha256=profile["sha256"], sequences=sequences,
                           statuses=dict(Counter(row["status"] for row in sequences)),
                           totalControlStates=sum(row["controlStates"] for row in sequences),
                           totalCommandInstances=sum(row["uniqueCommands"] for row in sequences)))
    (args.output / "control-flow.json").write_text(json.dumps(dict(schemaVersion=1, titles=report), indent=2))
    (args.output / "opcode-evidence.json").write_text(json.dumps(dict(schemaVersion=1, titles=evidence_rows), indent=2))
    print(json.dumps([dict(id=t["id"], sequences=len(t["sequences"]), statuses=t["statuses"],
                           controlStates=t["totalControlStates"], uniqueCommands=t["totalCommandInstances"]) for t in report]))


if __name__ == "__main__":
    main()

"""Source-owned THPS3 GBC audio selectors and bounded wave-block decoding.

The two banked sequence drivers remain distinct. Stream bytes are copied directly
to channel-3 wave RAM; unpacked nibbles are memory-order digital values, not a PCM
render. Native instruction checks below have explicit timer invocations and a
fixed LCD-mode input, with no clock, interrupt interleaving or APU simulation.
"""
from __future__ import annotations

import argparse
import csv
import json
import os
from pathlib import Path
from gbc_sample_paths import build_dir
import statistics
import struct
import wave

from inspect_thps12_audio_tables import ROOT, sha, gbc_disasm
from thps12_audio_instruction_probe import Cpu
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import gbc_rom  # noqa: E402

SHA = "1320a14ccfcd0e36a578620ea943da13655f85ed2a99f31eb96bd43b7bde57ec"
_DEFAULT_BUILD = "Tony Hawk's Pro Skater 3 (2001-11, GBC - Final)"


def __getattr__(name):
    """Resolve the legacy source path only when it is explicitly requested."""
    if name == "DEFAULT_ROM":
        return gbc_rom(_DEFAULT_BUILD)
    raise AttributeError(f"module {__name__!r} has no attribute {name!r}")
STREAM_TABLE = 0x54BE
STREAM_COUNT = 8


def require(condition: bool, message: str) -> None:
    if not condition:
        raise ValueError(message)


def source(rom: bytes, bank: int, address: int, size: int) -> dict:
    require(bank == 0 and 0 <= address < 0x4000 or 1 <= bank < 64 and 0x4000 <= address < 0x8000,
            "Source address leaves the cartridge banks")
    require(size >= 0 and address + size <= (0x4000 if bank == 0 else 0x8000), "Source extent crosses bank")
    offset = address if bank == 0 else bank * 0x4000 + address - 0x4000
    return dict(bank=bank, address=address, romOffset=offset, bytes=size,
                sha256=sha(rom[offset:offset + size]))


def read(rom: bytes, bank: int, address: int, size: int) -> bytes:
    row = source(rom, bank, address, size)
    return rom[row["romOffset"]:row["romOffset"] + size]


def stream_records(rom: bytes) -> list[dict]:
    require(sha(rom) == SHA, "Unverified THPS3 cartridge")
    require(read(rom, 0x3D, 0x4724, 3) == b"\x21\xbe\x54", "Stream table source operand changed")
    result = []
    for index in range(STREAM_COUNT):
        address = STREAM_TABLE + index * 6
        raw = read(rom, 0x3D, address, 6)
        priority, pointer, blocks, bank = struct.unpack("<BHHB", raw)
        require(priority in (0, 1) and 1 <= blocks <= 1024 and bank in (0x3D, 0x3E), "Unexpected wave descriptor")
        result.append(dict(index=index, descriptor=source(rom, 0x3D, address, 6), descriptorHex=raw.hex(),
                           priority=priority, source=source(rom, bank, pointer, blocks * 16), blocks=blocks,
                           storedNibbles=blocks * 32,
                           extentPolicy="Exact blockCount*16 bytes read by the timer, including the final copied/retriggered block whose channel is then unpanned; not an inferred audible duration"))
    require(min(row["source"]["address"] for row in result if row["source"]["bank"] == 0x3D)
            == STREAM_TABLE + STREAM_COUNT * 6, "First independently referenced payload no longer closes stream table")
    for row in result:
        start, end = row["source"]["romOffset"], row["source"]["romOffset"] + row["source"]["bytes"]
        row["overlapsOtherCopiedSpans"] = [dict(index=other["index"], bytes=min(end, other["source"]["romOffset"] + other["source"]["bytes"])
                                                - max(start, other["source"]["romOffset"]))
                                            for other in result if other is not row and start < other["source"]["romOffset"] + other["source"]["bytes"]
                                            and other["source"]["romOffset"] < end]
    return result


def selectors(rom: bytes) -> list[dict]:
    require(rom[0x21F9:0x21FC] == b"\x01\x40\x21", "Game selector table operand changed")
    rows = []
    for index in range((0x2196 - 0x2140) // 2):
        flags, selection = rom[0x2140 + index * 2:0x2142 + index * 2]
        require(flags & ~0x83 == 0, "Unexpected game audio flags")
        rows.append(dict(index=index, source=source(rom, 0, 0x2140 + index * 2, 2), flags=flags,
                         selection=selection, enableAddress=0xC974 if flags & 1 else 0xC975,
                         comparesRetainedSelection=True, updatesRetainedSelection=not bool(flags & 1),
                         driverBank=0x3D if flags & 0x80 else 0x3F,
                         queueB=(flags & 0x80) | ((flags >> 1) & 1),
                         driverEntry=0x4003 if flags & 2 else 0x4000))
    return rows


def sequence_records(rom: bytes, bank: int) -> list[dict]:
    table, end = (0x485A, 0x4A1A) if bank == 0x3D else (0x4A07, 0x4A69)
    operand = 0x45EE if bank == 0x3D else 0x4758
    require(read(rom, bank, operand, 3) == b"\x21" + struct.pack("<H", table), "Sequence table operand changed")
    require((end - table) % 14 == 0, "Sequence descriptor table extent changed")
    result = []
    for index in range((end - table) // 14):
        address = table + 14 * index
        raw = read(rom, bank, address, 14)
        rate, mask = raw[:2]
        require(mask & 0xF0 == 0, "Unknown sequence channel mask")
        at, channels = 2, []
        for channel in range(4):
            if mask & (1 << channel):
                pointer = struct.unpack_from("<H", raw, at)[0]
                source(rom, bank, pointer, 1)
                channels.append(dict(channel=channel, operation="replaceOrderList", address=pointer,
                                     pointerSource=source(rom, bank, address + at, 2)))
                at += 2
            else:
                channels.append(dict(channel=channel, operation="preserveExistingState"))
        wave = None
        if bank == 0x3F and mask & 4:
            envelope, wave_pointer = struct.unpack_from("<HH", raw, at)
            wave = dict(envelopeAddress=envelope, wave=source(rom, bank, wave_pointer, 16))
            source(rom, bank, envelope, 1)
            at += 4
        result.append(dict(index=index, source=source(rom, bank, address, 14), rawHex=raw.hex(),
                           rateDivider=rate, channelMask=mask, channels=channels, waveInitialization=wave,
                           bytesRead=at, unreadTailHex=raw[at:].hex(),
                           extentPolicy="Channel order-list starts only; sequence command and loop extents remain a separate traversal"))
    return result


def secondary_effect_records(rom: bytes, bank: int) -> list[dict]:
    # Bank3F's table ends at the independently referenced sequence table. Bank3D
    # has only one verified record before unrelated/unresolved trailing bytes;
    # the source's broad E>=31 branch is not a valid table-extent assertion.
    table, slots = (0x4987, range(32)) if bank == 0x3F else (0x4850, range(31, 32))
    result = []
    for physical, slot in enumerate(slots):
        address = table + physical * 4
        raw = read(rom, bank, address, 4)
        priority, pattern, channel = struct.unpack("<BHB", raw)
        require(channel in (2, 3), "Unknown secondary effect destination")
        source(rom, bank, pattern, 1)
        result.append(dict(index=slot, source=source(rom, bank, address, 4), rawHex=raw.hex(),
                           priority=priority, patternAddress=pattern,
                           nativeChannelValue=channel, channel="pulse2" if channel == 2 else "noise",
                           extentPolicy="Source record and initial pattern/event-stream pointer; command extent not inferred from neighboring pointers"))
    return result


class WaveCpu(Cpu):
    """Keep mapper handling narrow: only this cartridge's 2150 ROM-bank write."""

    def __init__(self, rom: bytes):
        super().__init__(rom)
        self.rom = rom
        self.bank = 0x3D
        self.allowed_banks = {0x3D, 0x3E, 0x3F}
        self.mem[0x4000:0x8000] = rom[0x3D * 0x4000:0x3E * 0x4000]
        self.mem[0xFF8B] = self.bank
        self.mem[0xC977] = 0x80
        self.mem[0xFF41] = 1  # Explicit stable mode-1 input lets both final STAT waits return.

    def write_mem(self, address: int, value: int) -> None:
        if address == 0x2150:
            require(value in self.allowed_banks, "Unexpected streamed-audio bank switch")
            self.bank = value
            self.mem[0x4000:0x8000] = self.rom[value * 0x4000:(value + 1) * 0x4000]
            self.writes.append((address, value))
        else:
            super().write_mem(address, value)


def apu_writes(cpu: Cpu) -> list[tuple[int, int]]:
    return [(address, value) for address, value in cpu.writes
            if 0xFF10 <= address <= 0xFF26 or 0xFF30 <= address <= 0xFF3F]


def check_stream(rom: bytes, row: dict) -> dict:
    cpu = WaveCpu(rom)
    cpu.call(0x4009)
    cpu.r[3] = row["index"]  # E, actual native selector argument.
    cpu.call(0x4003)
    raw = read(rom, row["source"]["bank"], row["source"]["address"], row["source"]["bytes"])
    require(struct.unpack_from("<H", cpu.mem, 0xC467)[0] == row["blocks"], "Native block count differs")
    require(struct.unpack_from("<H", cpu.mem, 0xC46B)[0] == row["source"]["address"], "Native sample start differs")
    require(cpu.mem[0xC46A] == row["source"]["bank"], "Native sample bank differs")
    initialization = dict(stateHex=cpu.mem[0xC467:0xC46F].hex(), writes=apu_writes(cpu))
    writes = []
    for block in range(row["blocks"]):
        cpu.writes.clear()
        cpu.call(0x095E, 1024)
        expected = [(0xFF25, 0xBB), (0xFF1A, 0), (0xFF1A, 0)]
        expected += [(0xFF30 + index, value) for index, value in enumerate(raw[block * 16:block * 16 + 16])]
        expected += [(0xFF1A, 0xFF), (0xFF1A, 0x80), (0xFF1E, 0x87), (0xFF25, 0xFF)]
        if block == row["blocks"] - 1:
            expected.append((0xFF25, 0xBB))
        actual = apu_writes(cpu)
        require(actual == expected, f"Stream {row['index']} block {block} native register sequence differs")
        require(struct.unpack_from("<H", cpu.mem, 0xC467)[0] == row["blocks"] - block - 1, "Native counter differs")
        require(struct.unpack_from("<H", cpu.mem, 0xC46B)[0] == row["source"]["address"] + (block + 1) * 16, "Native source pointer differs")
        require(cpu.bank == 0x3D and cpu.mem[0xFF8B] == 0x3D, "Native interrupt failed to restore bank")
        writes.extend(actual)
    require(cpu.mem[0xC469] == cpu.mem[0xC46E] == 0, "Native stream flags did not clear")
    cpu.writes.clear()
    cpu.call(0x095E, 1024)
    require(not apu_writes(cpu), "Finished stream emitted another block")
    return dict(index=row["index"], initialization=initialization, blocksChecked=row["blocks"],
                timerRegisterWrites=len(writes), writesSha256=sha(b"".join(struct.pack("<HB", *item) for item in writes)),
                finalStateHex=cpu.mem[0xC467:0xC46F].hex(), instructions=cpu.executed)


def inspect(rom: bytes, output: Path) -> dict:
    require(len(rom) == 1048576 and sha(rom) == SHA, "Unverified THPS3 cartridge")
    streams = stream_records(rom)
    game = selectors(rom)
    banks = [dict(bank=bank, source=source(rom, bank, 0x4000, 0x4000),
                  sequences=sequence_records(rom, bank), secondaryEffects=secondary_effect_records(rom, bank))
             for bank in (0x3D, 0x3F)]
    checks = [check_stream(rom, row) for row in streams]
    output.mkdir(parents=True, exist_ok=True)
    for row in streams:
        payload = read(rom, row["source"]["bank"], row["source"]["address"], row["source"]["bytes"])
        stem = f"stream_{row['index']:02d}"
        (output / (stem + ".wave-ram-blocks.bin")).write_bytes(payload)
        nibbles = bytes(nibble for value in payload for nibble in (value >> 4, value & 15))
        (output / (stem + ".u4-memory-order.bin")).write_bytes(nibbles)
        row["nibbleSha256"] = sha(nibbles)
    for label, bank, start, end in (("fixed-selector-queue", 0, 0x2196, 0x233B),
                                   ("timer-wave-stream", 0, 0x095E, 0x0A0D),
                                   ("driver-3d", 0x3D, 0x4000, 0x47BA),
                                   ("driver-3f", 0x3F, 0x4000, 0x48F1)):
        cursor = source(rom, bank, start, 1)["romOffset"]
        last = cursor + end - start
        lines = []
        while cursor < last:
            # The queue's RST00 dispatch words at227A..2283 are data, not code.
            if cursor == 0x227A:
                lines.append("00227A..002283: five u16 RST00 dispatch targets: " + rom[cursor:cursor + 10].hex())
                cursor += 10
                continue
            instruction = gbc_disasm.decode(rom, cursor)
            require(cursor + instruction.size <= last, "Excerpt ends inside an instruction")
            lines.append(instruction.text())
            cursor += instruction.size
        (output / (label + ".txt")).write_text("\n".join(lines) + "\n")
    result = dict(schemaVersion=1, romSha256=SHA, gameSelectors=game, banks=banks, streams=streams,
                  sourceInstructionChecks=checks,
                  decodePolicy="Each stored byte expands to upper then lower nibble in wave-RAM memory order; this does not simulate trigger/sample-buffer ordering, DAC polarity, mixing, filtering or interrupt timing",
                  timingPolicy="Original stream init writes TIMA=TMA=E0,TAC=04,NR33=00; each timer writes NR34=87. Nominal hardware rates require CGB speed evidence; actual retrigger/STAT/interrupt timing remains unmodeled",
                  sequencePolicy="Two native drivers (banks3D/3F), with source-owned descriptor extents and raw order-list pointers; complete command/state/loop traversal remains unfinished")
    (output / "census.json").write_text(json.dumps(result, indent=2) + "\n")
    return result


def compare_native(rom: bytes, directory: Path) -> dict:
    manifest = json.loads((directory / "run.json").read_text())
    require(manifest["probeCompleted"] and manifest["originalsUnchanged"] and manifest["audioStreamObserved"],
            "Incomplete or changed native stream capture")
    require(manifest["intervention"]["kind"] == "firstNativeAudioSelectorOverride"
            and manifest["intervention"]["value"] == 40, "Unexpected native intervention")
    require(sha(Path(manifest["copiedRom"]).read_bytes()) == sha(rom) == SHA, "Native ROM identity differs")
    def rows(name: str) -> list[dict]:
        path = directory / name
        require(path.stat().st_size <= 8 * 1024 * 1024, "Native trace exceeds bound")
        with path.open(newline="") as stream:
            return list(csv.DictReader(stream, delimiter="\t"))
    states, recorded = rows("wave-states.tsv"), rows("wave-writes.tsv")
    require(len(states) <= 4096 and len(recorded) <= 8192, "Native record count exceeds bound")
    row = stream_records(rom)[6]
    before = next(item for item in states if item["phase"] == "before-setup")
    setup = next(item for item in states if item["phase"] == "setup-complete")
    require("routing_hex" in before, "Capture must retain pre-setup NR51 input; use the current probe")
    starts = {int(item["block"]): item for item in states if item["phase"] == "block-before"}
    ends = {int(item["block"]): item for item in states if item["phase"] == "timer-complete"}
    require(set(starts) == set(ends) == set(range(1, row["blocks"] + 1)), "Incomplete native block pairs")
    groups = {}
    for index, item in enumerate(recorded, 1):
        require(int(item["ordinal"]) == index, "Native write ordinals are not contiguous")
        block, pc, bank = int(item["block"]), int(item["PC"], 16), int(item["bank"], 16)
        raw = bytes.fromhex(item["instruction_hex"])
        require(read(rom, 0 if pc < 0x4000 else bank, pc, len(raw)) == raw, "Native write source bytes differ")
        register, value = int(item["register"], 16), int(item["A_before_write"], 16)
        require(raw[0] in (0xE0, 0xE2, 0x12, 0x77), "Unexpected source write opcode")
        if raw[0] == 0xE0:
            require(register == 0xFF00 + raw[1], "Native immediate LDH register differs")
        groups.setdefault(block, []).append((register, value))
    require(set(groups) == set(range(row["blocks"] + 1)), "Unexpected native block write group")
    cpu = WaveCpu(rom)
    cpu.mem[0xC467:0xC46F] = bytes.fromhex(before["state_hex"])
    cpu.mem[0xFF25] = int(before["routing_hex"], 16)
    cpu.set_pair(0, row["blocks"])
    cpu.set_pair(2, row["source"]["address"])
    cpu.r[7] = row["source"]["bank"]
    cpu.call(0x476C)
    require(apu_writes(cpu) == groups[0], "Native setup register writes differ")
    require(cpu.mem[0xC467:0xC46F].hex() == setup["state_hex"], "Native setup state differs")
    for block in range(1, row["blocks"] + 1):
        # Restore only the observed interrupted cartridge bank. No driver state,
        # work counter, source pointer or register event is reconstructed.
        bank = int(starts[block]["bank"], 16)
        require(1 <= bank < 64, "Native interrupted bank leaves ROM")
        cpu.allowed_banks.add(bank)
        cpu.write_mem(0x2150, bank)
        cpu.mem[0xFF8B] = bank
        cpu.writes.clear()
        cpu.call(0x095E, 1024)
        require(apu_writes(cpu) == groups[block], f"Native stream block {block} register writes differ")
        require(cpu.mem[0xC467:0xC46F].hex() == ends[block]["state_hex"], f"Native stream block {block} state differs")
        require(cpu.bank == bank == int(ends[block]["bank"], 16), "Native interrupted bank restore differs")
    ticks = [int(starts[index]["core_cycles"]) for index in sorted(starts)]
    deltas = [b-a for a, b in zip(ticks, ticks[1:])]
    audio = None
    audio_path = directory / "audio.wav"
    if audio_path.exists():
        with wave.open(str(audio_path), "rb") as stream:
            data = stream.readframes(stream.getnframes())
            audio = dict(channels=stream.getnchannels(), sampleWidth=stream.getsampwidth(),
                         rate=stream.getframerate(), frames=stream.getnframes(), nonzero=any(data))
    result = dict(schemaVersion=1, romSha256=SHA, directory=str(directory.resolve()), matched=True,
                  blocks=row["blocks"], registerWrites=len(recorded), setupStateBytes=8,
                  completeTimerStates=len(ends), completeTimerStateBytes=8 * len(ends),
                  instructions=cpu.executed, sourceBytes=row["source"]["bytes"],
                  originalsUnchanged=all(sha(Path(path).read_bytes()) == expected for path, expected in manifest["originalHashes"].items()),
                  intervention=manifest["intervention"],
                  replayPolicy="Original476C setup from retained entry state/NR51 and source-owned arguments, then253 explicit095E calls; only the observed interrupted bank is supplied per call. LCD mode1 lets final STAT waits terminate; timing/interrupt interleaving/APU are not simulated",
                  observedCounterDeltas=dict(count=len(deltas), minimum=min(deltas), median=statistics.median(deltas),
                                             maximum=max(deltas), nominal8192Matches=deltas.count(8192),
                                             policy="Unmodified observed Gambatte callback counter units; managed wrapper ClockRate=2097152 and35112 units/frame. Variation retains native interrupt/STAT latency; no fixed event placement is inferred"),
                  capturedMixedAudio=audio)
    report = directory / "wave-source-comparison.json"
    protected = [Path(manifest["originalRom"]), Path(manifest["copiedRom"]), directory / "run.json",
                 directory / "wave-states.tsv", directory / "wave-writes.tsv"]
    require(all(report.resolve() != path.resolve() and not (report.exists() and os.path.samefile(report, path))
                for path in protected), "Native comparison report aliases an input")
    report.write_text(json.dumps(result, indent=2) + "\n")
    return result


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--rom", type=Path)
    parser.add_argument("--output", type=Path, default=ROOT / "TestOutput/gbc-thps3-audio")
    parser.add_argument("--native-run", type=Path, help="Compare one current isolated selector40 native wave capture")
    args = parser.parse_args()
    args.rom = args.rom or gbc_rom(_DEFAULT_BUILD)
    original = args.rom.resolve(strict=True)
    before = (original.stat().st_size, original.stat().st_mtime_ns, sha(original.read_bytes()))
    output = args.output.resolve()
    require(output.is_relative_to((ROOT / "TestOutput").resolve()) and output != (ROOT / "TestOutput").resolve(),
            "Research outputs must be a child of repository TestOutput")
    require(not original.is_relative_to(output), "Output would contain the original cartridge")
    planned = [output / "census.json"] + [output / (name + ".txt") for name in
        ("fixed-selector-queue", "timer-wave-stream", "driver-3d", "driver-3f")]
    planned += [output / f"stream_{index:02d}.{suffix}.bin" for index in range(STREAM_COUNT)
                for suffix in ("wave-ram-blocks", "u4-memory-order")]
    for destination in planned:
        require(destination.resolve() != original and not (destination.exists() and os.path.samefile(destination, original)),
                "Research destination aliases the original cartridge")
        require(not destination.is_dir(), "Research destination is a directory")
    result = inspect(original.read_bytes(), output)
    require((original.stat().st_size, original.stat().st_mtime_ns, sha(original.read_bytes())) == before, "Original cartridge changed")
    print(json.dumps(dict(gameSelectors=len(result["gameSelectors"]), sequences=[len(bank["sequences"]) for bank in result["banks"]],
                          streams=len(result["streams"]), nativeBlocks=sum(row["blocksChecked"] for row in result["sourceInstructionChecks"]),
                          originalsUnchanged=True)))
    if args.native_run:
        native = compare_native(original.read_bytes(), args.native_run)
        print(json.dumps({key: native[key] for key in ("matched", "blocks", "registerWrites", "instructions", "originalsUnchanged")}))


if __name__ == "__main__":
    main()

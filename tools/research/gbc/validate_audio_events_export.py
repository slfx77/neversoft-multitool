"""Validate an audio-events CLI export against the original cartridge instructions.

Unlike the broad seeded-selector fixtures, this runs the actual fixed-bank music
selector and effect priority/repeat request routine. The source runner has no
clock, interrupts, mapper or APU. Each VBlank enqueue is explicit, followed by
mapping the selected verified bank and executing the native complete drain.
"""
from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
from gbc_sample_paths import build_dir
import struct
import tempfile

from inspect_thps12_audio_tables import PROFILES, ROOT, sha
from thps12_audio_instruction_probe import Cpu
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import gbc_rom  # noqa: E402

MAX_BYTES = 32 * 1024 * 1024
MAX_EVENTS = 65536
MAX_STEPS = 3600
MAX_INSTRUCTIONS = 50_000_000
NAMES = ("initial-state.bin", "requested-state.bin", "final-state.bin",
         "gbc-audio-events.json", "gbc-audio-events-manifest.json")


def require(condition: bool, message: str) -> None:
    if not condition:
        raise ValueError(message)


def unique_object(pairs: list[tuple[str, object]]) -> dict:
    result = {}
    for key, value in pairs:
        require(key not in result, f"Duplicate JSON key: {key}")
        result[key] = value
    return result


def is_apu(address: int) -> bool:
    return 0xFF10 <= address <= 0xFF26 or 0xFF30 <= address <= 0xFF3F


def writes_hash(writes: list[dict]) -> str:
    return sha(b"".join(struct.pack("<HB", row["register"], row["value"]) for row in writes))


class ObservedCpu(Cpu):
    """Only explicit verified bank mapping; the original generic runner is unchanged."""

    def __init__(self, rom: bytes, profile: dict):
        super().__init__(rom)
        self.rom = rom
        self.profile = profile
        self.bank = 1
        self.phase = "Initialize"
        self.instruction_address = 0
        self.events: list[dict] = []
        self.ordinal = 0
        self.phase_entries: list[str] = []

    def map_selected_bank(self) -> None:
        bank = self.mem[self.profile["selected_bank"]]
        require(bank in self.profile["banks"], "Native selector produced an unverified audio bank")
        self.mem[0x4000:0x8000] = self.rom[bank * 0x4000:(bank + 1) * 0x4000]
        self.bank = bank

    def step(self) -> None:
        require(self.executed < MAX_INSTRUCTIONS, "Native instruction execution exceeds its global bound")
        self.instruction_address = self.pc
        delta = self.profile["driver_delta"]
        if self.pc in (0x4067 + delta, 0x41AF + delta):
            self.phase = "Frame" if self.pc == 0x4067 + delta else "Rate"
            self.phase_entries.append(self.phase)
        super().step()

    def write_mem(self, address: int, value: int) -> None:
        super().write_mem(address, value)
        if is_apu(address):
            require(self.ordinal < MAX_EVENTS, "Native register events exceed the export bound")
            pc = self.instruction_address
            instruction = self.mem[pc:pc + (2 if self.mem[pc] == 0xE0 else 1)]
            require(instruction[0] in (0xE0, 0xE2), "Unexpected native audio-write instruction")
            self.ordinal += 1
            self.events.append(dict(ordinal=self.ordinal, phase=self.phase, bank=self.bank,
                                    register=address, value=value & 255, nativeInstruction=pc,
                                    nativeInstructionHex=instruction.hex()))


def validate(directory: Path, rom_path: Path | None = None) -> tuple[dict, dict[Path, tuple]]:
    directory = directory.resolve(strict=True)
    require(directory.is_dir(), "Expected audio-events output directory")
    source_files: dict[Path, tuple] = {}
    total_bytes = 0

    def read_file(path: Path, maximum: int) -> bytes:
        nonlocal total_bytes
        path = path.resolve(strict=True)
        stat = path.stat()
        require(path.is_file() and stat.st_size <= maximum, f"Source extent exceeds bound: {path}")
        data = path.read_bytes()
        require(len(data) == stat.st_size, f"Source changed during read: {path}")
        source_files[path] = (stat.st_size, stat.st_mtime_ns, sha(data))
        return data

    files = {}
    for name in NAMES:
        path = directory / name
        require(path.resolve(strict=True).is_relative_to(directory), "Export member leaves its directory")
        files[name] = read_file(path, MAX_BYTES - total_bytes)
        total_bytes += len(files[name])
    manifest = json.loads(files["gbc-audio-events-manifest.json"], object_pairs_hook=unique_object)
    exported = json.loads(files["gbc-audio-events.json"], object_pairs_hook=unique_object)
    require(manifest["schemaVersion"] == exported["schemaVersion"] == 1, "Unsupported export schema")
    profile = next((row for row in PROFILES if row["sha256"] == manifest["sourceSha256"]), None)
    require(profile is not None, "Unsupported exported ROM identity")
    if rom_path is None:
        rom_path = (gbc_rom(profile["title"]))
    rom = read_file(rom_path, 2097152)
    require(sha(rom) == profile["sha256"] == exported["sourceSha256"], "ROM/export identity differs")
    require(len(rom) == (1048576 if profile["id"] == "thps1" else 2097152), "Unexpected ROM extent")
    require(manifest["titleId"] == ("thps-gbc" if profile["id"] == "thps1" else "thps2-gbc"), "Wrong title profile")
    require(manifest["nativeStateAddress"] == profile["state"], "Wrong driver state base")
    require(manifest["maximumVBlanks"] == MAX_STEPS and manifest["maximumEvents"] == MAX_EVENTS
            and manifest["maximumOutputBytes"] == MAX_BYTES, "Unexpected declared export bounds")
    steps = manifest["vBlanks"]
    require(type(steps) is int and 1 <= steps <= MAX_STEPS, "Invalid step count")
    require(len(exported["steps"]) == steps, "Exported step list differs from requested count")
    music, effect = manifest["selection"]["musicSlot"], manifest["selection"]["effectSlot"]
    require(type(music) is int and 0 <= music < 15, "Invalid source music selection")
    require(effect is None or type(effect) is int and 0 <= effect < (29 if profile["id"] == "thps1" else 32),
            "Invalid source effect selection")
    artifact_names = set()
    for artifact in manifest["artifacts"]:
        name = artifact["path"]
        require(name in NAMES[:-1] and name not in artifact_names, "Unexpected or duplicate artifact")
        artifact_names.add(name)
        require(artifact["bytes"] == len(files[name]) and artifact["sha256"] == sha(files[name]),
                f"Artifact metadata differs: {name}")
    require(artifact_names == set(NAMES[:-1]), "Incomplete export artifact metadata")

    ranges_checked = 0

    def source_ranges(value: object) -> None:
        nonlocal ranges_checked
        if isinstance(value, dict):
            if {"bank", "address", "romOffset", "bytes", "sha256"}.issubset(value):
                bank, address, offset, size = (value[key] for key in ("bank", "address", "romOffset", "bytes"))
                require(all(type(item) is int for item in (bank, address, offset, size)), "Invalid source range number")
                require(bank == 0 and 0 <= address < 0x4000 or bank in profile["banks"] and 0x4000 <= address < 0x8000,
                        "Source range leaves the fixed or verified audio banks")
                require(offset == (address if bank == 0 else bank * 0x4000 + address - 0x4000), "Wrong source range offset")
                require(size >= 0 and address + size <= (0x4000 if bank == 0 else 0x8000), "Source range crosses bank")
                require(sha(rom[offset:offset + size]) == value["sha256"], "Source range hash differs")
                ranges_checked += 1
            for item in value.values():
                source_ranges(item)
        elif isinstance(value, list):
            for item in value:
                source_ranges(item)

    source_ranges(manifest["catalog"])
    source_ranges(manifest["selection"])
    cpu = ObservedCpu(rom, profile)
    base = profile["state"]
    # Explicit host cold-start context. The real music selector may preserve this
    # byte for THPS2 stop. No other driver/request state is seeded or reconstructed.
    cpu.mem[profile["selected_bank"]] = 1
    mismatches: list[dict] = []

    def compare(label: str, actual: object, expected: object) -> None:
        if actual != expected and len(mismatches) < 64:
            mismatches.append(dict(check=label, native=actual, exported=expected))

    def state(label: str, metadata: dict, raw: bytes | None = None) -> None:
        native = bytes(cpu.mem[base:base + 288])
        if raw is not None:
            compare(label + ".bytes", native.hex(), raw.hex())
        compare(label + ".sha256", sha(native), metadata["sha256"])
        compare(label + ".extent", 288, metadata["bytes"])
        compare(label + ".mappedBank", cpu.bank, metadata["mappedBank"])
        compare(label + ".selectedBank", cpu.mem[profile["selected_bank"]], metadata["selectedBank"])
        compare(label + ".selectedMusic", cpu.mem[profile["selected_bank"] - 1], metadata["selectedMusic"])
        compare(label + ".ordinal", cpu.ordinal, metadata["writeOrdinal"])
        compare(label + ".nextPhase", "FrameCheck", metadata["nextPhase"])

    def events(label: str, rows: list[dict]) -> None:
        compare(label + ".count", len(cpu.events), len(rows))
        for index, (native, exported_row) in enumerate(zip(cpu.events, rows)):
            for key in ("ordinal", "phase", "bank", "register", "value"):
                compare(f"{label}[{index}].{key}", native[key], exported_row[key])
        require(len(rows) <= MAX_EVENTS, "Exported event count exceeds bound")

    cpu.call(0x4000)
    state("initial", manifest["initialState"], files["initial-state.bin"])
    events("initialization", exported["nativeInitialization"])
    initialization = dict(stateSha256=sha(cpu.mem[base:base + 288]), writes=cpu.events.copy())
    cpu.events.clear()
    cpu.writes.clear()
    cpu.r[7] = music
    music_instructions = cpu.call(profile["select"])
    music_writes = [dict(address=address, value=value) for address, value in cpu.writes
                    if address in (profile["selected_bank"], profile["selected_bank"] - 1, base + 1)]
    effect_writes = []
    effect_instructions = 0
    effect_result = None
    if effect is not None:
        cpu.writes.clear()
        cpu.r[7] = effect
        effect_instructions = cpu.call(0x3F9A)
        effect_writes = [dict(address=address, value=value) for address, value in cpu.writes
                         if address in (base + 2, base + 0x17)]
        accepted = (base + 2, effect) in cpu.writes and (base + 0x17, 1) in cpu.writes
        effect_result = "Accepted" if accepted else "RejectedWhileActive"
    compare("request.effectResult", effect_result, manifest["selection"]["effectRequestResult"])
    compare("request.registerWrites", [], cpu.events)
    state("requested", manifest["requestedState"], files["requested-state.bin"])
    selected_bank = cpu.mem[profile["selected_bank"]]
    descriptor_checks = []
    for kind, slot, table in (("music", music, profile["music"]), ("effect", effect, profile["effects"])):
        descriptor = manifest["selection"][kind + "Descriptor"]
        if slot is None:
            compare("selection.effectDescriptor", None, descriptor)
            continue
        at = selected_bank * 0x4000 + table - 0x4000 + slot * 2
        pointer = struct.unpack_from("<H", rom, at)[0]
        raw = rom[selected_bank * 0x4000 + pointer - 0x4000:selected_bank * 0x4000 + pointer - 0x4000 + 9]
        compare(kind + ".rateByte", raw[0], descriptor["rateByte"])
        compare(kind + ".sourceAddress", pointer, descriptor["source"]["address"])
        compare(kind + ".rawChannelWords", list(struct.unpack_from("<4H", raw, 1)),
                [channel["rawWord"] for channel in descriptor["channels"]])
        descriptor_checks.append(dict(kind=kind, slot=slot, bank=selected_bank, address=pointer, rawHex=raw.hex()))
    results = []
    exported_count = len(exported["nativeInitialization"])
    for index, row in enumerate(exported["steps"]):
        cpu.writes.clear()
        cpu.events.clear()
        cpu.phase_entries.clear()
        instructions_before = cpu.executed
        cpu.call(0x3F90)
        counters_enqueued = list(cpu.mem[base + 0x12:base + 0x14])
        cpu.map_selected_bank()
        cpu.call(0x4002)
        compare(f"step[{index}].index", index, row["index"])
        compare(f"step[{index}].phases", len(cpu.phase_entries), row["phases"])
        compare(f"step[{index}].phaseOrder", ["Frame", "Rate", "Rate", "Rate"], cpu.phase_entries)
        compare(f"step[{index}].drained", True, row["drained"])
        events(f"step[{index}].writes", row["writes"])
        state(f"step[{index}].state", row["after"])
        exported_count += len(row["writes"])
        require(exported_count <= MAX_EVENTS, "Exported events exceed global count bound")
        results.append(dict(step=index, bank=cpu.bank, enqueuedCounters=counters_enqueued,
                            completedCounters=list(cpu.mem[base + 0x12:base + 0x14]), phases=cpu.phase_entries.copy(),
                            stateSha256=sha(cpu.mem[base:base + 288]), writeCount=len(cpu.events),
                            writesSha256=writes_hash(cpu.events), instructions=cpu.executed - instructions_before))
    state("final", manifest["finalState"], files["final-state.bin"])
    compare("totalEvents", cpu.ordinal, manifest["eventCount"])
    compare("listedEvents", cpu.ordinal, exported_count)
    for path, before in source_files.items():
        stat = path.stat()
        require((stat.st_size, stat.st_mtime_ns, sha(path.read_bytes())) == before, f"Source changed: {path}")
    return dict(schemaVersion=1, profile=profile["id"], romSha256=profile["sha256"],
                exportDirectory=str(directory), originalsUnchanged=True, matched=not mismatches,
                scope="Original native instructions versus production CLI bytes and untimed ordered register events; no cycle, interrupt, mapper, APU or PCM claim",
                requestPolicy="Actual fixed-bank music selector and effect priority/repeat request routine execute with A=slot; only the initial selected-bank shadow is explicitly seeded to bank 1",
                bankPolicy="After each native 3F90 enqueue, copy only the verified bank selected by the native shadow into 4000..7FFF; this is an explicit mapping boundary, not mapper emulation",
                initialization=initialization,
                selection=dict(music=music, effect=effect, musicRoutine=profile["select"],
                               effectRoutine=0x3F9A if effect is not None else None,
                               musicInstructions=music_instructions, effectInstructions=effect_instructions,
                               musicWrites=music_writes, effectWrites=effect_writes,
                               effectRequestResult=effect_result, descriptors=descriptor_checks),
                sourceRangesChecked=ranges_checked, steps=steps, comparedRegisterWrites=cpu.ordinal,
                sourceInstructionsExecuted=cpu.executed, exportBytes=total_bytes,
                exportedFileHashes={name: sha(data) for name, data in files.items()},
                results=results, firstMismatches=mismatches), source_files


def write_report(path: Path, result: dict, protected: dict[Path, tuple]) -> None:
    target = path.resolve()
    require(target not in protected, "Validation report would overwrite an input")
    if target.exists():
        require(target.is_file(), "Validation report destination is not a regular file")
        require(not any(os.path.samefile(target, original) for original in protected), "Validation report aliases an input")
    data = (json.dumps(result, indent=2) + "\n").encode()
    require(len(data) <= MAX_BYTES, "Validation report exceeds 32 MiB")
    target.parent.mkdir(parents=True, exist_ok=True)
    descriptor, temporary = tempfile.mkstemp(prefix=target.name + ".", suffix=".tmp", dir=target.parent)
    try:
        with os.fdopen(descriptor, "wb") as stream:
            stream.write(data)
        if target.exists():
            require(not any(os.path.samefile(target, original) for original in protected), "Validation report became an input alias")
        os.replace(temporary, target)
    finally:
        if os.path.exists(temporary):
            os.unlink(temporary)


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    parser.add_argument("--rom", type=Path, help="Verified source cartridge; defaults to its canonical imported sample")
    parser.add_argument("--output", type=Path, help="Report path; defaults beside the export directory")
    args = parser.parse_args()
    result, protected = validate(args.directory, args.rom)
    output = args.output or args.directory.parent / (args.directory.name + "-native-validation.json")
    write_report(output, result, protected)
    print(json.dumps({key: result[key] for key in ("profile", "matched", "steps", "comparedRegisterWrites",
                                                   "sourceInstructionsExecuted", "originalsUnchanged")}))
    if not result["matched"]:
        raise SystemExit(1)


if __name__ == "__main__":
    main()

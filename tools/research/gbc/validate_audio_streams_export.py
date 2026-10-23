"""Validate THPS3 audio-streams exports with original source instructions.

Runs native 4009 initialization, 4003 request/priority gate and 095E timer calls.
The only hardware inputs are the declared NR51, mode and interrupted bank plus a
fixed STAT=1 input to terminate the native epilogue waits. No APU or clock is
simulated. Expected output events include the actual executing instruction PC.
"""
from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import struct

import thps3_audio as _audio
from thps3_audio import (SHA, WaveCpu, read, require, secondary_effect_records,
                        selectors, sequence_records, sha, source, stream_records)
from validate_audio_events_export import unique_object, write_report

MAX_BYTES = 32 * 1024 * 1024
MAX_EVENTS = 65536
MAX_INSTRUCTIONS = 1_000_000
MANIFEST = "gbc-audio-streams-manifest.json"
STREAM_FILES = ("descriptor.bin", "wave-ram-blocks.bin", "u4-memory-order.bin", "final-state.bin", "timer-events.json")


class ObservedWaveCpu(WaveCpu):
    def __init__(self, rom: bytes):
        super().__init__(rom)
        self.observing = False
        self.instruction = 0
        self.ordinal = 0
        self.events: list[dict] = []

    def step(self) -> None:
        require(self.executed < MAX_INSTRUCTIONS, "Source instruction bound exceeded")
        self.instruction = self.pc
        super().step()

    def write_mem(self, address: int, value: int) -> None:
        super().write_mem(address, value)
        if self.observing and (0xFF10 <= address <= 0xFF26 or 0xFF30 <= address <= 0xFF3F):
            require(self.ordinal < MAX_EVENTS, "Source event bound exceeded")
            pc = self.instruction
            require(self.mem[pc] in (0xE0, 0xE2, 0x12, 0x77), "Unknown APU write opcode")
            self.ordinal += 1
            self.events.append(dict(ordinal=self.ordinal, phase="Setup" if pc >= 0x4000 else "Timer",
                                    codeBank=self.bank if pc >= 0x4000 else 0, mappedBank=self.bank,
                                    instructionAddress=pc, register=address, value=value & 255))


def metadata(cpu: ObservedWaveCpu) -> dict:
    data = bytes(cpu.mem[0xC467:0xC46F])
    return dict(bytes=8, hex=data.hex(), sha256=sha(data), writeOrdinal=cpu.ordinal)


def header(rom: bytes) -> dict:
    return dict(title=rom[0x134:0x13F].decode("ascii").rstrip("\0 "),
                manufacturerCode=rom[0x13F:0x143].decode("ascii"), cgbFlag=rom[0x143],
                cartridgeType=rom[0x147], romSizeCode=rom[0x148], romBytes=len(rom),
                ramSizeCode=rom[0x149], ramBytes={0: 0, 2: 8192, 3: 32768, 4: 131072, 5: 65536}[rom[0x149]],
                newLicenseeCode=rom[0x144:0x146].decode("ascii"), oldLicenseeCode=rom[0x14B],
                sgbFlag=rom[0x146], destinationCode=rom[0x14A], revision=rom[0x14C],
                headerChecksum=rom[0x14D], globalChecksum=int.from_bytes(rom[0x14E:0x150], "big"),
                headerHex=rom[0x100:0x150].hex(), romBanks=len(rom) // 16384)


def catalog_metadata(rom: bytes, streams: list[dict]) -> dict:
    """Adapt the independent research census to the public inspection schema."""
    drivers = []
    for bank in (0x3D, 0x3F):
        sequences = []
        for row in sequence_records(rom, bank):
            channels = [dict(index=item["channel"], replacesOrderList=item["operation"] == "replaceOrderList",
                             orderAddress=item.get("address"), pointerSource=item.get("pointerSource"))
                        for item in row["channels"]]
            wave = row["waveInitialization"]
            if wave is not None:
                at = row["source"]["address"] + row["bytesRead"] - 4
                wave = dict(**wave, envelopePointerSource=source(rom, bank, at, 2),
                            wavePointerSource=source(rom, bank, at + 2, 2))
            sequences.append(dict(index=row["index"], source=row["source"], rateDivider=row["rateDivider"],
                                  channelMask=row["channelMask"], channels=channels, waveInitialization=wave,
                                  bytesRead=row["bytesRead"], unreadTail=source(rom, bank,
                                      row["source"]["address"] + row["bytesRead"], 14 - row["bytesRead"])))
        effects = [{key: value for key, value in row.items() if key not in ("rawHex", "extentPolicy")}
                   for row in secondary_effect_records(rom, bank)]
        primary = source(rom, bank, 0x485A if bank == 0x3D else 0x4A07, len(sequences) * 14)
        secondary = source(rom, bank, 0x4850 if bank == 0x3D else 0x4987, len(effects) * 4)
        drivers.append(dict(bank=bank, source=source(rom, bank, 0x4000, 0x4000), primaryTable=primary,
                            secondaryTable=secondary, unresolvedSecondaryTail=source(rom, bank, 0x4854, 6)
                            if bank == 0x3D else None, sequences=sequences, secondaryEffects=effects))
    return dict(gameSelectorTable=source(rom, 0, 0x2140, 86),
                streamDescriptorTable=source(rom, 0x3D, 0x54BE, 48), gameSelectors=selectors(rom), drivers=drivers,
                streams=[dict(index=row["index"], descriptor=row["descriptor"], priority=row["priority"],
                              source=row["source"], blocks=row["blocks"], storedNibbles=row["storedNibbles"],
                              overlaps=[dict(otherStreamIndex=item["index"], bytes=item["bytes"])
                                        for item in row["overlapsOtherCopiedSpans"]]) for row in streams])


def without_policies(value: object) -> object:
    if isinstance(value, dict):
        return {key: without_policies(item) for key, item in value.items() if not key.endswith("Policy")}
    if isinstance(value, list):
        return [without_policies(item) for item in value]
    return value


def __getattr__(name):
    """Preserve explicit legacy default-path access without resolving it on import."""
    if name == "DEFAULT_ROM":
        return _audio.DEFAULT_ROM
    raise AttributeError(f"module {__name__!r} has no attribute {name!r}")


def validate(directory: Path, rom_path: Path | None = None) -> tuple[dict, dict[Path, tuple]]:
    directory = directory.resolve(strict=True)
    require(directory.is_dir(), "Expected an audio-streams export directory")
    protected: dict[Path, tuple] = {}
    total = 0

    def read_file(path: Path, limit: int) -> bytes:
        path = path.resolve(strict=True)
        stat = path.stat()
        require(path.is_file() and stat.st_size <= limit, f"Invalid source extent: {path}")
        data = path.read_bytes()
        require(len(data) == stat.st_size, "Input changed during read")
        protected[path] = (stat.st_size, stat.st_mtime_ns, sha(data))
        return data

    def export_file(name: str) -> bytes:
        nonlocal total
        path = directory / name
        require(path.resolve(strict=True).is_relative_to(directory), "Export member leaves its directory")
        data = read_file(path, MAX_BYTES - total)
        total += len(data)
        return data

    files = {MANIFEST: export_file(MANIFEST)}
    manifest = json.loads(files[MANIFEST], object_pairs_hook=unique_object)
    require(manifest["schemaVersion"] == 1 and manifest["titleId"] == "thps3-gbc"
            and manifest["sourceSha256"] == SHA, "Unsupported export identity")
    selected = manifest["selectedStreams"]
    require(isinstance(selected, list) and 1 <= len(selected) <= 8
            and all(type(index) is int and 0 <= index < 8 for index in selected)
            and selected == sorted(set(selected)), "Invalid stream selections")
    require(len(selected) == 1 or selected == list(range(8)), "Unsupported CLI selection combination")
    require(manifest["nativeStateAddress"] == 0xC467 and manifest["maximumEvents"] == MAX_EVENTS
            and manifest["maximumOutputBytes"] == MAX_BYTES, "Unexpected state/budget metadata")
    policy = dict(preSetupNr51=0xFF, interruptedBank=0x3D, streamingModeEnabled=True)
    require(all(manifest[key] == value for key, value in policy.items()), "Unexpected explicit native inputs")
    require("untimed" in manifest["schedulePolicy"] and "no CPU interrupts" in manifest["schedulePolicy"]
            and "PCM" in manifest["schedulePolicy"], "Missing timing/render limitations")
    require("source order-list starts" in manifest["sequenceExtentPolicy"] and "not inferred" in manifest["sequenceExtentPolicy"]
            and "no audible duration" in manifest["streamExtentPolicy"]
            and "Upper then lower" in manifest["nibblePolicy"], "Missing source extent/sample policy")
    rom_path = rom_path or _audio.DEFAULT_ROM
    rom = read_file(rom_path, 1048576)
    require(len(rom) == 1048576 and sha(rom) == SHA, "Unverified THPS3 source cartridge")
    require(manifest["header"] == header(rom), "Cartridge header metadata differs")
    require(manifest["sourceName"] == rom_path.name, "Source filename metadata differs")
    streams = stream_records(rom)
    catalog = catalog_metadata(rom, streams)
    require(without_policies(manifest["catalog"]) == catalog, "Catalog source/selection metadata differs")
    require(all("pattern/event-stream" in effect["extentPolicy"] for driver in manifest["catalog"]["drivers"]
                for effect in driver["secondaryEffects"]), "Secondary pattern entry policy differs")
    expected_raw = {"game-selectors.bin": read(rom, 0, 0x2140, 86),
                    "wave-descriptors.bin": read(rom, 0x3D, 0x54BE, 48)}
    for driver in catalog["drivers"]:
        for kind in ("primary", "secondary"):
            row = driver[kind + "Table"]
            expected_raw[f"drivers/{driver['bank']:02x}-{kind}.bin"] = read(rom, row["bank"], row["address"], row["bytes"])
    names = set(expected_raw) | {f"stream_{index:02d}/{name}" for index in selected for name in STREAM_FILES} | {MANIFEST}
    actual_names = set()
    nodes = 0
    for parent, directories, members in os.walk(directory, followlinks=False):
        nodes += len(directories) + len(members)
        require(nodes <= 64, "Export tree exceeds its file bound")
        require(not any((Path(parent) / name).is_symlink()
                        or getattr((Path(parent) / name).lstat(), "st_file_attributes", 0) & 0x400
                        for name in directories + members), "Export tree contains a reparse point")
        actual_names.update(str((Path(parent) / name).relative_to(directory)).replace("\\", "/") for name in members)
    require(actual_names == names, "Output membership differs from the complete declared plan")
    for name in sorted(names - {MANIFEST}):
        files[name] = export_file(name)
    artifacts = manifest["artifacts"]
    require(len(artifacts) == len(names) - 1 and {item["path"] for item in artifacts} == names - {MANIFEST},
            "Artifact manifest contains missing or duplicate entries")
    for item in artifacts:
        require(item == dict(path=item["path"], bytes=len(files[item["path"]]), sha256=sha(files[item["path"]])),
                "Artifact extent/hash metadata differs")
    for name, raw in expected_raw.items():
        require(files[name] == raw, f"Source table bytes differ: {name}")

    count = 0
    blocks = 0
    instructions = 0
    results = []
    for index in selected:
        row = streams[index]
        prefix = f"stream_{index:02d}/"
        packed = read(rom, row["source"]["bank"], row["source"]["address"], row["source"]["bytes"])
        require(files[prefix + "descriptor.bin"].hex() == row["descriptorHex"], "Source descriptor bytes differ")
        require(files[prefix + "wave-ram-blocks.bin"] == packed, "Source packed wave bytes differ")
        require(files[prefix + "u4-memory-order.bin"] == bytes(n for value in packed for n in (value >> 4, value & 15)),
                "Memory-order digital nibbles differ")
        trace = json.loads(files[prefix + "timer-events.json"], object_pairs_hook=unique_object)
        require(trace["schemaVersion"] == 1 and trace["sourceSha256"] == SHA and trace["streamIndex"] == index,
                "Trace identity differs")
        require(all(trace[key] == value for key, value in policy.items())
                and trace["schedulePolicy"] == manifest["schedulePolicy"], "Trace explicit input policies differ")
        cpu = ObservedWaveCpu(rom)
        cpu.call(0x4009)
        require(trace["initialState"] == metadata(cpu), "Native initial state differs")
        cpu.mem[0xFF25] = policy["preSetupNr51"]
        cpu.observing = True
        cpu.r[3] = index
        cpu.call(0x4003)
        require(trace["requestAccepted"] is True and trace["requestedState"] == metadata(cpu)
                and trace["setupWrites"] == cpu.events, "Native gated request/setup differs")
        require(len(trace["steps"]) == row["blocks"], "Timer trace block extent differs")
        for block, step in enumerate(trace["steps"]):
            cpu.events.clear()
            cpu.writes.clear()
            cpu.call(0x095E, 1024)
            expected = dict(index=block, finalBlock=block == row["blocks"] - 1, restoredBank=cpu.bank,
                            block=dict(streamIndex=index, blockIndex=block, source=source(rom,
                                row["source"]["bank"], row["source"]["address"] + block * 16, 16)),
                            after=metadata(cpu), writes=cpu.events)
            require(step == expected, f"Native timer state/source/ordered write metadata differs: stream {index} block {block}")
        require(trace["finalState"] == metadata(cpu)
                and files[prefix + "final-state.bin"] == bytes(cpu.mem[0xC467:0xC46F]), "Native final state differs")
        count += cpu.ordinal
        blocks += row["blocks"]
        instructions += cpu.executed
        require(count <= MAX_EVENTS and instructions < MAX_INSTRUCTIONS, "Aggregate source execution exceeds bounds")
        results.append(dict(stream=index, blocks=row["blocks"], writes=cpu.ordinal, instructions=cpu.executed,
                            finalState=metadata(cpu), packedSha256=sha(packed)))
    require(manifest["blockCount"] == blocks and manifest["eventCount"] == count, "Aggregate event/block metadata differs")
    for path, before in protected.items():
        stat = path.stat()
        require((stat.st_size, stat.st_mtime_ns, sha(path.read_bytes())) == before, f"Input changed: {path}")
    return dict(schemaVersion=1, romSha256=SHA, matched=True, originalsUnchanged=True,
                scope="Original source instructions versus CLI source bytes, full catalog/state/event metadata and output membership; no independent cycle/interrupt/APU/PCM model",
                nativeInputPolicy=dict(**policy, statEpilogueInput=1, request="Original 4003 gate with E=slot after native 4009 initialization"),
                exportDirectory=str(directory), streams=len(selected), blocks=blocks, comparedRegisterWrites=count,
                sourceInstructionsExecuted=instructions, exportBytes=total, exportedFiles=len(files),
                exportedFileHashes={name: sha(data) for name, data in files.items()}, results=results), protected


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    parser.add_argument("--rom", type=Path)
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    result, protected = validate(args.directory, args.rom)
    output = args.output or args.directory.parent / (args.directory.name + "-native-validation.json")
    write_report(output, result, protected)
    print(json.dumps({key: result[key] for key in ("matched", "streams", "blocks", "comparedRegisterWrites",
                                                   "sourceInstructionsExecuted", "originalsUnchanged")}))


if __name__ == "__main__":
    main()

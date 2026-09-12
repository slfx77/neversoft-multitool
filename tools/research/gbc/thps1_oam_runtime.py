"""Original THPS1 object-pool OAM calls and retained VRAM/display evidence.

Unfinished runtime composition research. Uses retained captures only, preserves
source ROM and old reports, and distinguishes malformed capacity exits from a
normal caller return. It never launches an emulator or implements its timing.
"""
from __future__ import annotations

import argparse
from collections import Counter
import csv
import json
from pathlib import Path
import zipfile

from PIL import Image

from extract_bizhawk_state import read_fields
from make_thps1_artwork_reference import changes
from thps1_sprite_cases import template_pose
from thps1_sprite_timeline import TimelineCpu, cpu_registers
from thps1_sprites import ROM_PATH, SHA256, assemble, sha, source, u16


OBJECTS = [0xC800 + index * 35 for index in range(29)]
SEGMENTS = [("objects", 0xC800, 1015), ("poolEnable", 0xC025, 3),
            ("hardwareMode", 0xC02B, 1), ("cameraYDelta", 0xC1F6, 1),
            ("cameraXDelta", 0xC1FC, 1), ("shadowOam", 0xDE00, 160),
            ("assemblyScratch", 0xFFFA, 5)]
CONTRACT = [address + delta for _, address, count in SEGMENTS for delta in range(count)]
assert len(CONTRACT) == 1186 and len(set(CONTRACT)) == 1186


class WatchedMemory(bytearray):
    def __init__(self, raw):
        super().__init__(raw)
        self.reads = set()
        self.enabled = False

    def __getitem__(self, key):
        if self.enabled and isinstance(key, int):
            self.reads.add(key)
        return super().__getitem__(key)


class OamCpu(TimelineCpu):
    def __init__(self, rom):
        super().__init__(rom)
        self.mem = WatchedMemory(self.mem)
        self.object_calls = []
        self.pieces = []

    def step(self):
        if self.pc == 0x40DB:
            self.object_calls.append(dict(address=self.pair(2), firstOamIndex=(self.pair(1) - 0xDE00) // 4,
                                          remaining=self.mem[0xFFFA]))
        if self.pc == 0x4149:
            self.pieces.append(dict(sourceAddress=self.pair(2) - 2, destinationAddress=self.pair(1),
                                   objectAddress=self.object_calls[-1]["address"]))
        self.mem.enabled = True
        super().step()
        self.mem.enabled = False


def compact(cpu):
    return bytes(cpu.mem[address] for address in CONTRACT)


def prepare(rom, wram, io=None, registers=None):
    assert len(wram) == 32768
    cpu = OamCpu(rom)
    cpu.mem[0xC000:0xE000] = wram[:8192]
    cpu.mem[0xFF00:] = io if io is not None else bytes(256)
    cpu.bank = 2
    cpu.mem[0x4000:0x8000] = rom[0x8000:0xC000]
    if registers is None:
        registers = dict(A=2, B=0xA5, C=0x3C, D=0xA7, E=0x59, H=0x19, L=0x72, F=0x10, SP=0xFFE0, PC=0x02FB)
    for index, name in ((0, "B"), (1, "C"), (2, "D"), (3, "E"), (4, "H"), (5, "L"), (7, "A")):
        cpu.r[index] = registers[name]
    cpu.f, cpu.sp, cpu.pc = registers["F"], registers["SP"], registers["PC"]
    assert cpu.pc == 0x02FB
    return cpu


def execute(cpu):
    while cpu.pc != 0x02FE and cpu.pc < 0x8000:
        assert cpu.pc == 0x02FB or 0x4000 <= cpu.pc < 0x416F, hex(cpu.pc)
        assert cpu.executed < 30000
        cpu.step()
    if cpu.pc == 0x02FE:
        outcome = "returnedToCaller"
    else:
        assert cpu.pc == 0xC027 and cpu.instruction_pcs[-1] in (0x4032, 0x4084)
        outcome = "firstPoolCapacityReturnsThroughSavedC027"
    return outcome


def model(rom, before):
    memory = bytearray(before)
    if memory[0xC025] == 0:
        return memory, "returnedToCaller", []
    memory[0xFFFA] = 40
    emitted, visited = 0, []
    for pool, (enabled, objects) in enumerate(((memory[0xC026], OBJECTS[:27]), (memory[0xC027], OBJECTS[27:]))):
        if not enabled:
            continue
        for address in objects:
            obj = bytearray(memory[address:address + 35])
            if obj[0] & 128:
                if obj[1] & 2:
                    obj[7] = (obj[7] + memory[0xC1F6]) & 255
                if obj[1] & 1:
                    obj[10] = (obj[10] + memory[0xC1FC]) & 255
                memory[address:address + 35] = obj
            if obj[0] & 64:
                flags = obj[1] & 240
                memory[0xFFFB] = (obj[7] - (16 if flags & 64 else 0)) & 255
                memory[0xFFFC] = (obj[10] - (8 if flags & 32 else 0)) & 255
                memory[0xFFFD], memory[0xFFFE] = obj[13], obj[2]
                parts, frame = assemble(rom, obj, 40 - emitted)
                visited.append(dict(address=address, firstOamIndex=emitted, remaining=40 - emitted, frame=frame))
                raw = b"".join(parts)
                memory[0xDE00 + emitted * 4:0xDE00 + emitted * 4 + len(raw)] = raw
                emitted += len(parts)
                memory[0xFFFA] = 40 - emitted
            if emitted == 40:
                return memory, "firstPoolCapacityReturnsThroughSavedC027" if pool == 0 else "returnedToCaller", visited
    for index in range(emitted, 40):
        memory[0xDE00 + index * 4] = 0xF0
    return memory, "returnedToCaller", visited


def checked_call(rom, wram, io=None, registers=None):
    cpu = prepare(rom, wram, io, registers)
    before = bytes(cpu.mem)
    before_compact = compact(cpu)
    initial_registers = cpu_registers(cpu)
    outcome = execute(cpu)
    modeled, model_outcome, visits = model(rom, before)
    assert outcome == model_outcome
    assert bytes(cpu.mem[0xC000:0xE000]) == modeled[0xC000:0xE000]
    assert compact(cpu) == bytes(modeled[address] for address in CONTRACT)
    assert cpu.object_calls == [{key: visit[key] for key in ("address", "firstOamIndex", "remaining")} for visit in visits]
    after = compact(cpu)
    # The only non-contract RAM touched is the direct caller's declared HRAM stack.
    outside = set(cpu.mem.reads) - set(CONTRACT) - set(range(0x8000))
    assert all(cpu.sp - 20 <= address < initial_registers["SP"] for address in outside), [hex(address) for address in outside]
    writes = [write for write in cpu.source_writes if write["address"] in CONTRACT]
    return cpu, dict(outcome=outcome, beforeHex=before_compact.hex(), afterHex=after.hex(),
                     beforeRegisters=initial_registers, afterRegisters=cpu_registers(cpu),
                     originalInstructions=cpu.executed,
                     instructionPcsSha256=sha(b"".join(pc.to_bytes(2, "little") for pc in cpu.instruction_pcs)),
                     nativeChanges=changes(before_compact, after), originalContractWrites=writes,
                     objects=visits, pieces=cpu.pieces, contractReadAddresses=sorted(set(cpu.mem.reads) & set(CONTRACT)))


def record(path):
    raw = path.read_bytes()
    return dict(name=path.name, bytes=len(raw), sha256=sha(raw))


def native_calls(rom, directories):
    result = []
    for directory in directories:
        manifest = json.loads((directory / "run.json").read_text(encoding="utf-8"))
        assert manifest["probeCompleted"] and manifest["originalsUnchanged"]
        with (directory / "sprite-trace.tsv").open() as stream:
            rows = list(csv.DictReader(stream, delimiter="\t"))
        interventions = [row for row in rows if row["phase"].endswith("-after")]
        for endpoint in (row for row in rows if row["phase"] == "assembled"):
            index, entry = next((index, row) for index, row in enumerate(interventions, 1)
                                if row["phase"] == "pose-after" and row["case"] == endpoint["case"] and row["frame"] == endpoint["frame"])
            before_path = directory / f"intervention_{index:04d}_after_wram.bin"
            after_path = directory / f'{endpoint["case"]}_assembled_wram.bin'
            after_io_path = directory / f'{endpoint["case"]}_assembled_io.bin'
            before, after, after_io = before_path.read_bytes(), after_path.read_bytes(), after_io_path.read_bytes()
            assert len(after) == 32768 and after_io[0x70] & 7 in (0, 1)
            registers = {name: int(entry[name], 16) for name in ("A", "B", "C", "D", "E", "F", "H", "L", "SP", "PC")}
            cpu, row = checked_call(rom, before, registers=registers)
            assert bytes(cpu.mem[0xC000:0xE000]) == after[:8192]
            assert before[8192:] == after[8192:]
            actual_registers = {name: int(endpoint[name], 16) for name in registers}
            assert {name: cpu_registers(cpu)[name] for name in registers} == actual_registers
            assert bytes(cpu.mem[0xFFFA:0xFFFF]) == after_io[0xFA:0xFF]
            row.update(name=f'{directory.name}_{endpoint["case"]}', nativeFrame=int(endpoint["frame"]),
                       nativeWramBankRegister=after_io[0x70],
                       nativeInput=record(before_path), nativeEndpoint=record(after_path), nativeEndpointIo=record(after_io_path),
                       nativeBeforeScratchObserved=False,
                       beforeHramPolicy="Incoming HRAM was not captured. Zero scratch input is declared; each visible call overwrites FFFA..FFFE before use. Original CALL 02FB writes its own stack return word. All five final scratch bytes and all GPR/WRAM bytes match the native endpoint.")
            result.append(row)
    assert len(result) == 22
    return result


def source_cases(rom):
    seed = bytearray(32768)
    seed[0x25:0x28] = b"\1\1\1"
    seed[0x2B] = 0x11
    seed[0x1E00:0x1EA0] = bytes((index * 37 + 19) & 255 for index in range(160))
    io = bytearray(256)
    io[0xFA:0xFF] = bytes.fromhex("192a3b4c5d")
    result = []

    def run(name, state, category):
        cpu, row = checked_call(rom, state, io)
        row.update(name=name, category=category)
        result.append(row)

    for template in (19, 26, 32):
        for slot in (0, 9, 26, 27, 28):
            for flip in (0, 32, 64, 96):
                for y, x in ((0, 0), (16, 8), (72, 88), (159, 167), (160, 168), (255, 255)):
                    state = bytearray(seed)
                    obj, _ = template_pose(rom, template, flip)
                    obj = bytearray(obj)
                    obj[7], obj[10] = y, x
                    at = OBJECTS[slot] - 0xC000
                    state[at:at + 35] = obj
                    run(f"template{template}_slot{slot}_flip{flip:02x}_y{y}_x{x}", state, "placementAndClipping")
    for camera in (False, True):
        for visible in (False, True):
            for axes in range(4):
                for delta in (0, 1, 127, 128, 255):
                    state = bytearray(seed)
                    obj = bytearray(template_pose(rom, 26)[0])
                    obj[0] = (obj[0] & 15) | (128 if camera else 0) | (64 if visible else 0)
                    obj[1], obj[7], obj[10] = axes, 250, 1
                    state[0x800:0x823] = obj
                    state[0x1F6], state[0x1FC] = delta, (256 - delta) & 255
                    run(f"camera{camera}_visible{visible}_axes{axes}_delta{delta}", state, "cameraBeforeVisibility")
    for template in (19, 26, 32):
        for flip in (0, 32, 64, 96):
            for attribute, tile in ((0, 255), (7, 1), (8, 127), (15, 128), (127, 0), (128, 254), (255, 255)):
                state = bytearray(seed)
                obj = bytearray(template_pose(rom, template, flip)[0])
                obj[2], obj[13] = attribute, tile
                state[0x800:0x823] = obj
                run(f"addends_template{template}_flip{flip:02x}_attr{attribute}_tile{tile}", state, "wrappedAttributesAndTiles")
    for group in range(8):
        for base, offset in ((255, 1), (128, 0), (255, 2), (1, 255)):
            state = bytearray(seed)
            obj = bytearray(template_pose(rom, 26)[0])
            obj[0], obj[3], obj[4] = 0x40 | group, base, offset
            state[0x800:0x823] = obj
            run(f"selector_group{group}_base{base}_offset{offset}", state, "wrappedFrameSelector")
    for master in (0, 1, 2, 255):
        for first in (0, 1):
            for second in (0, 1):
                state = bytearray(seed)
                state[0x25:0x28] = bytes((master, first, second))
                for slot in (0, 27):
                    at = OBJECTS[slot] - 0xC000
                    state[at:at + 35] = template_pose(rom, 26)[0]
                run(f"gates_{master}_{first}_{second}", state, "poolEnables")
    for name, poses in (
        ("first_pool_exact40", [(slot, 26) for slot in range(5)]),
        ("first_pool_over40", [(0, 19), (1, 19)]),
        ("second_pool_over40", [(27, 19), (28, 19)]),
        ("first_then_second_over40", [(0, 19), (27, 19)]),
        ("capacity_skips_later_camera", [(slot, 26) for slot in range(6)]),
    ):
        state = bytearray(seed)
        for slot, template in poses:
            obj = bytearray(template_pose(rom, template)[0])
            obj[0] |= 128
            obj[1] |= 3
            state[OBJECTS[slot] - 0xC000:OBJECTS[slot] - 0xC000 + 35] = obj
        state[0x1F6] = state[0x1FC] = 1
        run(name, state, "capacityBoundary")
    return result


def portable(report):
    frames, frame_indices, rows = [], {}, []
    seed = bytes.fromhex(report["cases"][0]["beforeHex"])
    for original in report["cases"]:
        row = dict(original)
        before, after = bytes.fromhex(row.pop("beforeHex")), bytes.fromhex(row.pop("afterHex"))
        row["beforeChangesFromSeed"] = changes(seed, before)
        row["beforeSha256"], row["afterSha256"] = sha(before), sha(after)
        writes = row.pop("originalContractWrites")
        row["originalContractWritesHex"] = b"".join(write["pc"].to_bytes(2, "little") +
            write["address"].to_bytes(2, "little") + bytes((write["value"],)) for write in writes).hex()
        row["objects"] = []
        for original_object in original["objects"]:
            obj = dict(original_object)
            frame = obj.pop("frame")
            key = json.dumps(frame, sort_keys=True)
            if key not in frame_indices:
                frame_indices[key] = len(frames)
                frames.append(frame)
            obj["frameIndex"] = frame_indices[key]
            row["objects"].append(obj)
        rows.append(row)
    return {**report, "seedControlHex": seed.hex(), "frameReferences": frames, "cases": rows}


def render_plane(oam, vram, palette):
    assert len(oam) == 160 and len(vram) == 16384 and len(palette) == 64
    image = Image.new("RGBA", (160, 144))
    covered = set()
    selected = [set(index for index in range(40) if oam[index * 4] - 16 <= y < oam[index * 4])
                for y in range(144)]
    selected = [set(sorted(indices)[:10]) for indices in selected]
    for index in range(40):
        y, x, tile, attr = oam[index * 4:index * 4 + 4]
        y, x = y - 16, x - 8
        address = (8192 if attr & 8 else 0) + (tile & 254) * 16
        for iy in range(16):
            for ix in range(8):
                point = x + ix, y + iy
                if not (0 <= point[0] < 160 and 0 <= point[1] < 144) or point in covered:
                    continue
                if index not in selected[point[1]]:
                    continue
                source_y = 15 - iy if attr & 64 else iy
                bit = ix if attr & 32 else 7 - ix
                lo, hi = vram[address + source_y * 2:address + source_y * 2 + 2]
                color = ((lo >> bit) & 1) | (((hi >> bit) & 1) << 1)
                if color == 0:
                    continue
                word = u16(palette, (attr & 7) * 8 + color * 2)
                rgba = tuple(((word >> shift & 31) * 255 + 15) // 31 for shift in (0, 5, 10)) + (255,)
                image.putpixel(point, rgba)
                covered.add(point)
    return image, covered


def raster_record(oam, vram, palette, native_image=None):
    image, opaque = render_plane(oam, vram, palette)
    # Positions follow the transparent sprite-plane policy. Native expected
    # color bytes come from the actual framebuffer, not the renderer under test.
    pixels = bytearray()
    for x, y in sorted(opaque, key=lambda point: (point[1], point[0])):
        color = native_image.getpixel((x, y)) if native_image is not None else image.getpixel((x, y))
        assert image.getpixel((x, y)) == color
        pixels.extend((y * 160 + x).to_bytes(2, "little") + bytes(color))
    scanline_count = max(sum(oam[index * 4] - 16 <= y < oam[index * 4] and oam[index * 4] != 0
                            for index in range(40)) for y in range(144))
    return dict(width=160, height=144, opaquePixels=len(opaque), sparseRgbaHex=pixels.hex(),
                rgbaSha256=sha(image.tobytes()), maximumScanlineCandidates=scanline_count)


def pixel_cases(rom, directories):
    native, mixed = [], []
    vram_seed = palette_seed = None
    manifest_path = Path("TestOutput/gbc-thps2-oam/gambatte-source/source-manifest.json")
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    assert manifest["bizhawkRelease"] == "2.6.3"
    assert manifest["submoduleCommit"] == "41625838dfcd4904c4f143cce9b7a118b9f6edc3"
    for name, digest in (("sprite_mapper.cpp", "3ae9dc6105a67de25ab813beadb70c602cd924d890283844aebbda7f01d6ef1e"),
                         ("ppu.cpp", "119b2bc31fdaa9b7519c8f6b3f74aef992150bd8ba549dcd8afef934d0938684")):
        assert sha((manifest_path.parent / name).read_bytes()) == digest
    for directory in directories:
        run = json.loads((directory / "run.json").read_text(encoding="utf-8"))
        for definition in run["intervention"]["cases"]:
            stem = definition["id"] + "_display"
            oam_path, vram_path = directory / (stem + "_oam.bin"), directory / (stem + "_vram.bin")
            state_path, image_path = directory / (stem + ".State"), directory / (stem + ".png")
            oam, vram = oam_path.read_bytes(), vram_path.read_bytes()
            with zipfile.ZipFile(state_path) as archive:
                version = archive.read("BizVersion.txt").decode("utf-8-sig").strip()
                assert version == "Version 2.6.3"
            _, fields = read_fields(state_path)
            palette = fields["p_->cpu/mem_/lcd_/objpData_"]
            frame = Image.open(image_path).convert("RGBA")
            raster = raster_record(oam, vram, palette, frame)
            assert raster["maximumScanlineCandidates"] <= 10
            if vram_seed is None:
                vram_seed, palette_seed = vram, palette
            native.append(dict(name=directory.name + "_" + stem, kind="nativeDisplay", oamHex=oam.hex(),
                               nativeEmulatorVersion=version,
                               vramChangesFromSeed=changes(vram_seed, vram), vramSha256=sha(vram), paletteHex=palette.hex(),
                               expected=raster, nativeOam=record(oam_path), nativeVram=record(vram_path),
                               nativeState=record(state_path), nativeFramebuffer=record(image_path)))
    artwork_path = Path("tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps1SpriteArtwork.json")
    artwork = json.loads(artwork_path.read_text(encoding="utf-8"))
    old_seed = bytes((index * 7 + 13) & 255 for index in range(16384))
    assert sha(old_seed) == artwork["orderedOverlap"]["seedSha256"]
    for order, reference in enumerate(artwork["orderedOverlap"]["cases"]):
        vram = bytearray(old_seed)
        for change in reference["changesFromBase"]:
            value = bytes.fromhex(change["hex"])
            vram[change["offset"]:change["offset"] + len(value)] = value
        assert sha(vram) == reference["afterVramSha256"]
        for flip in (0, 32, 64, 96):
            state = bytearray(32768)
            state[0x25:0x28] = b"\1\1\0"
            state[0x2B] = 0x11
            for slot, binding_index in enumerate(reference["bindingOrder"]):
                binding = artwork["bindings"][binding_index]
                obj = bytearray(template_pose(rom, 26, flip)[0])
                obj[4] = 127 - slot  # Geometry selector explicitly differs from both uploaded frame identities.
                obj[13] = (binding["destinationAddress"] - 0x8000) // 16
                obj[2] = slot
                at = OBJECTS[slot] - 0xC000
                state[at:at + 35] = obj
            cpu, call = checked_call(rom, state)
            assert call["outcome"] == "returnedToCaller"
            oam = bytes(cpu.mem[0xDE00:0xDEA0])
            mixed.append(dict(name=f"overlap_order{order}_flip{flip:02x}", kind="orderedMaterializedVram",
                              originalInstructions=call["originalInstructions"], bindingOrder=reference["bindingOrder"],
                              objectInputsHex=bytes(state[0x800:0x846]).hex(), oamHex=oam.hex(),
                              vramChangesFromSeed=changes(vram_seed, vram), vramSha256=sha(vram), paletteHex=palette_seed.hex(),
                              expected=raster_record(oam, vram, palette_seed)))
    return dict(schemaVersion=1, romSha256=SHA256, vramSeedHex=vram_seed.hex(),
                artworkFixture=record(artwork_path), nativeCases=len(native), mixedCases=len(mixed),
                scanlineSource=record(manifest_path),
                nativeOpaquePixels=sum(row["expected"]["opaquePixels"] for row in native),
                policy="Explicit 160x144 8x16 OAM sprite plane from the supplied physical 16 KiB VRAM and 64 raw OBJ-palette bytes. Pinned Gambatte source selects the first ten Y candidates per scanline before X/transparency tests; lower OAM index wins nonzero-color overlaps. Color zero is transparent, both flip bits and tile-bit-zero masking apply. No BG priority or LCD scheduling is synthesized. THPS1 native comparisons have at most eight candidates per scanline; the independent THPS2 scanline source-rule proof covers the limit. Mixed source cases exercise deliberate geometry/upload disagreement and both proven overlapping upload orders without claiming native gameplay combinations.",
                cases=native + mixed)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=Path("TestOutput/gbc-thps1-oam-runtime/oam-proof.json"))
    parser.add_argument("--golden", type=Path, default=Path("tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps1OamRuntime.json"))
    args = parser.parse_args()
    rom = ROM_PATH.read_bytes()
    assert sha(rom) == SHA256
    directories = [Path("TestOutput/gbc-bizhawk/thps1-sprite-assembly-01"), Path("TestOutput/gbc-bizhawk/thps1-sprite-art-02")]
    native = native_calls(rom, directories)
    print(json.dumps(dict(nativeCalls=len(native), nativeInstructions=sum(row["originalInstructions"] for row in native))), flush=True)
    cases = source_cases(rom)
    rows = native + cases
    report = dict(schemaVersion=1, romSha256=SHA256, contractBytes=1186,
                  segments=[dict(name=name, address=address, bytes=count) for name, address, count in SEGMENTS],
                  sourceCode=source(rom, 2, 0x4000, 0x16F), caller=source(rom, 0, 0x02FB, 3),
                  entryPolicy="Original CALL at 02FB with bank 2 selected. Shadow writes address WRAM bank 1; the assembler does not switch banks. CPU timing, interrupts and hardware OAM DMA are external.",
                  nativeCalls=len(native), sourceCases=len(cases), originalInstructions=sum(row["originalInstructions"] for row in rows),
                  outcomes=dict(Counter(row["outcome"] for row in rows)),
                  contractReadAddresses=sorted(set(address for row in rows for address in row["contractReadAddresses"])),
                  cases=rows)
    assert sha(ROM_PATH.read_bytes()) == SHA256
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    args.golden.parent.mkdir(parents=True, exist_ok=True)
    args.golden.write_text(json.dumps(portable(report), indent=2) + "\n", encoding="utf-8")
    print(json.dumps(dict(nativeCalls=len(native), sourceCases=len(cases), instructions=report["originalInstructions"],
                          outcomes=report["outcomes"], golden=record(args.golden))))
    pixels = pixel_cases(rom, directories)
    pixel_path = args.golden.with_name("GbcThps1OamPixels.json")
    pixel_path.write_text(json.dumps(pixels, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(dict(nativeRasters=pixels["nativeCases"], mixedRasters=pixels["mixedCases"],
                          nativePixels=pixels["nativeOpaquePixels"], golden=record(pixel_path))))


if __name__ == "__main__":
    main()

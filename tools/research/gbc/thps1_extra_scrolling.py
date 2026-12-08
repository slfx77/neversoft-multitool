"""THPS1 scrolling maps6..8: source owners, original loader and retained native proof.

No emulator, Core edit or build. These contexts use C446=5..7, independently
of the five downward-scrolling level contexts in thps1_levels.py.
"""
from __future__ import annotations

import json
from pathlib import Path
import struct

from PIL import Image

from extract_bizhawk_state import read_fields
import thps12_graphics as graphics
from thps1_levels import render
from thps1_sprites import ROM_PATH, ROOT, SHA256, sha, source, u16
from thps1_sprite_timeline import TimelineCpu
from thps3_static_census import excerpt

OUTPUT = ROOT / "TestOutput/gbc-thps1-extra-scrolling"
GOLDEN = ROOT / "tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps1ExtraScrolling.json"


def region(rom, bank, address, count):
    row = source(rom, bank, address, count)
    row["sourceHex"] = rom[row["romOffset"]:row["romEndExclusive"]].hex()
    return row


def catalog(rom):
    assert sha(rom) == SHA256
    assert rom[0x195CF:0x195D7] == bytes.fromhex("fa04c5c605ea46c4")
    assert rom[0x195F6:0x19602] == bytes.fromhex("fa04c5fe022003af18183c18")
    assert rom[0x16F89:0x16F8C] == bytes((6, 7, 8))
    palettes = graphics.thps1_palettes(rom)["records"]
    contexts = []
    for selector in range(3):
        level = selector + 5
        map_id = rom[0x16F89 + selector]
        descriptor = region(rom, 7, 0x4522 + map_id * 8, 8)
        raw = bytes.fromhex(descriptor["sourceHex"])
        height, width = raw[:2]
        assert (width, height) == (2, 2)
        grid_source = region(rom, raw[4], u16(raw, 2), width * height)
        grid = bytes.fromhex(grid_source["sourceHex"])
        assert grid == bytes(range(4))
        root = region(rom, 7, 0x45A1 + level * 2, 2)
        auxiliary = region(rom, 7, 0x456A + level * 3, 3)
        table = region(rom, 7, int.from_bytes(bytes.fromhex(root["sourceHex"]), "little"), 12)
        chunks, data = [], []
        maximum = 0
        for index in range(4):
            pointer = region(rom, 7, table["address"] + 3 * index, 3)
            pointer_raw = bytes.fromhex(pointer["sourceHex"])
            chunk = source(rom, pointer_raw[2], u16(pointer_raw, 0), 512)
            chunk_bytes = rom[chunk["romOffset"]:chunk["romEndExclusive"]]
            maximum = max(maximum, *(chunk_bytes[i] | chunk_bytes[i + 256] << 8 for i in range(256)))
            chunks.append(dict(index=index, pointer=pointer, data=chunk))
            data.append(chunk_bytes)
        dictionary = source(rom, raw[7], u16(raw, 5), (maximum + 1) * 8)
        assert dictionary["romEndExclusive"] == chunks[0]["data"]["romOffset"]
        d = rom[dictionary["romOffset"]:dictionary["romEndExclusive"]]
        tiles, attributes = bytearray(4096), bytearray(4096)
        for cell, chunk_index in enumerate(grid):
            chunk = data[chunk_index]
            for index in range(256):
                metatile = chunk[index] | chunk[index + 256] << 8
                for corner in range(4):
                    destination = ((cell // 2) * 32 + (index // 16) * 2 + corner // 2) * 64
                    destination += (cell % 2) * 32 + (index % 16) * 2 + corner % 2
                    attributes[destination], tiles[destination] = d[metatile * 8 + corner * 2:metatile * 8 + corner * 2 + 2]
        transfer_row = region(rom, 5, 0x6F7A + 4 * selector, 4)
        ids = list(bytes.fromhex(transfer_row["sourceHex"]))
        ids = ids[:ids.index(0)] if 0 in ids else ids
        vram, owners, transfers = bytearray(16384), [-1] * 16384, []
        for index in ids:
            transfer = graphics.descriptor(rom, 0x1C01C, index)
            assert transfer["source_range_in_rom"]
            size, at = transfer["count"] * 16, transfer["physical_source"]
            target = transfer["destination_address"] - 0x8000 + (8192 if transfer["bank_and_flag"] & 128 else 0)
            assert 0 <= target <= len(vram) - size
            vram[target:target + size] = rom[at:at + size]
            owners[target:target + size] = [index] * size
            transfers.append(transfer)
        palette_id = rom[0x16F86 + selector]
        raw_palette = bytes.fromhex(palettes[palette_id]["source_hex"])
        effective = b"".join(struct.pack("<H", value | ((value >> 8) & 2))
                             for value, in struct.iter_unpack("<H", raw_palette))
        image, referenced = render(vram, owners, tiles, attributes, effective, 64, 64)
        folder = OUTPUT / f"map_{map_id:02d}"
        folder.mkdir(parents=True, exist_ok=True)
        image.save(folder / "background.png")
        raw_image, _ = render(vram, owners, tiles, attributes, raw_palette, 64, 64)
        raw_image.save(folder / "background-raw-palette.png")
        for name, value in (("grid", grid), ("tiles", tiles), ("attributes", attributes),
                            ("palette", effective), ("palette.raw", raw_palette), ("metatile-prefix", d)):
            (folder / f"{name}.bin").write_bytes(value)
        contexts.append(dict(selector=selector, nativeC446=level, mapIndex=map_id, width=512, height=512,
                             descriptor=descriptor, grid=grid_source, chunkRoot=root, chunkTable=table,
                             auxiliaryRoot=auxiliary,
                             chunks=chunks, dictionary=dictionary, transferRow=transfer_row,
                             transfers=transfers, referencedTransfers=referenced, paletteIndex=palette_id,
                             palette=palettes[palette_id], rawPaletteSha256=sha(raw_palette),
                             effectivePaletteSha256=sha(effective), rgbaSha256=sha(image.tobytes()),
                             rawPaletteRgbaSha256=sha(raw_image.tobytes()), tilesSha256=sha(tiles),
                             attributesSha256=sha(attributes), output=str(folder.relative_to(ROOT))))
        image.close()
        raw_image.close()
    return contexts


def cpu(rom, state=None):
    result = TimelineCpu(rom)
    if state is not None:
        result.mem[:] = state
    result.mem[:0x4000] = rom[:0x4000]
    result.mem[0x4000:0x8000] = rom[5 * 16384:6 * 16384]
    result.bank = 5
    result.mem[0xC021] = 5
    result.r = [0x53, 0xA6, 0x29, 0xD7, 0xC1, 0xD9, 0, 0x87]
    result.f = 0xB0
    result.sp = 0xFFDC
    result.mem[result.sp:result.sp + 2] = bytes.fromhex("f0ff")
    return result


def run(machine, entry):
    machine.pc = entry
    while machine.pc != 0xFFF0:
        assert machine.executed < 200000, (hex(machine.pc), machine.executed)
        machine.step()
    assert machine.sp == 0xFFDE
    return dict(entry=entry, instructions=machine.executed, bank=machine.bank,
                registers=machine.r, flags=machine.f, stackDelta=0,
                wramSha256=sha(machine.mem[0xC000:0xE000]),
                scratchHex=machine.mem[0xFFFA:0xFFFF].hex())


def original_proof(rom, contexts):
    cases = []
    for context in contexts:
        for phase in range(3):
            machine = cpu(rom)
            machine.mem[0xC446] = context["nativeC446"]
            machine.mem[0xC543] = phase
            machine.mem[0xC103:0xC105] = bytes.fromhex("d2c0")
            item = run(machine, 0x6F17)
            item.update(mapIndex=context["mapIndex"], phase=phase)
            assert machine.bank == 5 and machine.mem[0xC021] == 5
            if phase == 0:
                ids = [value["index"] for value in context["transfers"]]
                expected = b"".join(rom[0x1C01C + value * 6:0x1C022 + value * 6] for value in ids) + b"\0"
                assert machine.mem[0xC0D2:0xC0D2 + len(expected)] == expected
                assert machine.mem[0xC543] == 1 and machine.mem[0xC023] == 1
                item["queueHex"] = expected.hex()
            elif phase == 1:
                assert machine.mem[0xC116:0xC118] == bytes((context["paletteIndex"], 2))
                assert machine.mem[0xC543] == 2
            else:
                assert machine.mem[0xC1D8:0xC1DB] == bytes((1, context["mapIndex"], 0))
                assert u16(machine.mem, 0xC1E4) == context["chunkTable"]["address"]
                auxiliary = bytes.fromhex(context["auxiliaryRoot"]["sourceHex"])
                assert bytes((machine.mem[0xC1E8], machine.mem[0xC1E6], machine.mem[0xC1E7])) == auxiliary
                assert machine.mem[0xC543] == 0 and machine.mem[0xC1E3] == 0
            cases.append(item)
        folder = ROOT / context["output"]
        tiles, attrs = (folder / "tiles.bin").read_bytes(), (folder / "attributes.bin").read_bytes()
        for top in (0, 256):
            for left in (0, 256):
                machine = cpu(rom)
                machine.mem[0xC1D9] = context["mapIndex"]
                machine.mem[0xC1E4:0xC1E6] = context["chunkTable"]["address"].to_bytes(2, "little")
                machine.mem[0xC1F7:0xC1F9] = (top + 48).to_bytes(2, "little")
                machine.mem[0xC1FD:0xC1FF] = (left + 48).to_bytes(2, "little")
                item = run(machine, 0x0CA9)
                assert machine.mem[0xC1DB:0xC1E3].hex() == context["descriptor"]["sourceHex"]
                expected_tiles, expected_attrs = bytearray(1024), bytearray(1024)
                for y in range(32):
                    for x in range(32):
                        at = (top // 8 + y) * 64 + left // 8 + x
                        expected_tiles[y * 32 + x], expected_attrs[y * 32 + x] = tiles[at], attrs[at]
                assert machine.mem[0xD000:0xD400] == expected_tiles
                assert machine.mem[0xD400:0xD800] == expected_attrs
                item.update(mapIndex=context["mapIndex"], origin=[left, top], tileAttributePairs=1024,
                            tilesSha256=sha(expected_tiles), attributesSha256=sha(expected_attrs),
                            tilesHex=expected_tiles.hex(), attributesHex=expected_attrs.hex())
                cases.append(item)
    return cases


def native_proof(rom, contexts):
    context = contexts[0]
    folder = ROOT / context["output"]
    tiles, attrs = (folder / "tiles.bin").read_bytes(), (folder / "attributes.bin").read_bytes()
    effective = (folder / "palette.bin").read_bytes()
    image = Image.open(folder / "background.png").convert("RGBA")
    matches, excluded, provenance = [], [], []
    for capture in ("thps1-sprite-default-mode-01", "thps1-sprite-default-mode-02"):
        directory = ROOT / "TestOutput/gbc-bizhawk" / capture
        metadata = json.loads((directory / "run.json").read_text())
        assert metadata["originalsUnchanged"] and metadata["probeCompleted"] and metadata["exitCode"] == 0
        assert metadata.get("intervention") is None
        assert sha((directory / "input.gbc").read_bytes()) == SHA256
        assert sha((directory / "probe.lua").read_bytes()) == metadata["probeSource"]["sha256"]
        assert metadata["screenshotColorPolicy"] == "vivid: (component5 * 255 + 15) / 31"
        provenance.append(dict(capture=str(directory.relative_to(ROOT)), copiedRomSha256=SHA256,
                               intervention=None, nativeLoaderBoundaryCalls=0,
                               artifacts={name: sha((directory / name).read_bytes()) for name in
                                          ("run.json", "probe.lua", "probe-config.lua", "trace.tsv", "frames.tsv")}))
        for path in sorted(directory.glob("frame_*_wram.bin")):
            wram = path.read_bytes()
            if wram[0x1D8:0x1DA] != bytes((1, 6)):
                continue
            stem = path.with_name(path.name.removesuffix("_wram.bin"))
            _, fields = read_fields(Path(str(stem) + ".State"))
            palette = fields["p_->cpu/mem_/lcd_/bgpData_"]
            if palette != effective:
                excluded.append(dict(capture=str(stem.relative_to(ROOT)), reason="Captured live palette differs from source full-bright palette", paletteSha256=sha(palette)))
                continue
            vram = Path(str(stem) + "_vram.bin").read_bytes()
            oam = Path(str(stem) + "_oam.bin").read_bytes()
            io = Path(str(stem) + "_io.bin").read_bytes()
            assert wram[0x446] == 5 and wram[0x1DB:0x1E3].hex() == context["descriptor"]["sourceHex"]
            upload_bytes = 0
            for transfer in context["transfers"]:
                at, size = transfer["physical_source"], transfer["count"] * 16
                target = transfer["destination_address"] - 0x8000 + (8192 if transfer["bank_and_flag"] & 128 else 0)
                assert vram[target:target + size] == rom[at:at + size]
                upload_bytes += size
            x, y = u16(wram, 0x1FD), u16(wram, 0x1F7)
            pairs = 0
            for wy in range(y // 8, (y + 151) // 8):
                for wx in range(x // 8, (x + 167) // 8):
                    if not (0 <= wx < 64 and 0 <= wy < 64):
                        continue
                    at, ring = wy * 64 + wx, (wy & 31) * 32 + (wx & 31)
                    assert (tiles[at], attrs[at]) == (wram[0x1000 + ring], wram[0x1400 + ring])
                    assert (tiles[at], attrs[at]) == (vram[0x1800 + ring], vram[0x3800 + ring])
                    pairs += 1
            px = x + int.from_bytes(wram[0x1FC:0x1FD], "little", signed=True)
            py = y + int.from_bytes(wram[0x1F6:0x1F7], "little", signed=True)
            height = 16 if io[0x40] & 4 else 8
            boxes = [(oam[i + 1] - 8, oam[i] - 16) for i in range(0, 160, 4)]
            screen = Image.open(Path(str(stem) + ".png")).convert("RGBA")
            compared = different = 0
            mask, expected_pixels = bytearray(2560), bytearray()
            for sy in range(128):
                for sx in range(160):
                    if any(bx <= sx < bx + 8 and by <= sy < by + height for bx, by in boxes):
                        continue
                    if not (0 <= px + sx < 512 and 0 <= py + sy < 512):
                        continue
                    different += screen.getpixel((sx, sy)) != image.getpixel((px + sx, py + sy))
                    bit = sy * 160 + sx
                    mask[bit // 8] |= 1 << (bit % 8)
                    expected_pixels.extend(screen.getpixel((sx, sy)))
                    compared += 1
            screen.close()
            assert different == 0, (stem.name, different, compared, [px, py])
            matches.append(dict(capture=str(stem.relative_to(ROOT)), mapIndex=6, camera=[x, y],
                                displayedCamera=[px, py], tileAttributePairs=pairs, uploadBytes=upload_bytes,
                                comparedPixels=compared, differingPixels=different,
                                includedPixelMaskHex=mask.hex(), expectedNativeRgbaSha256=sha(expected_pixels),
                                excludedHudRows=[128, 143], excludedOamBoxes=True,
                                artifactHashes={suffix: sha(Path(str(stem) + suffix).read_bytes()) for suffix in
                                                ("_wram.bin", "_vram.bin", "_oam.bin", "_io.bin", ".State", ".png")}))
    image.close()
    assert matches
    return dict(matches=matches, excluded=excluded, provenance=provenance, naturalMapSelectors=[6],
                map7And8NativeCoverage=0)


def main():
    before = ROM_PATH.stat()
    rom = ROM_PATH.read_bytes()
    OUTPUT.mkdir(parents=True, exist_ok=True)
    (OUTPUT / ".keep").touch()
    contexts = catalog(rom)
    original = original_proof(rom, contexts)
    native = native_proof(rom, contexts)
    static = json.loads((ROOT / "TestOutput/gbc-thps12-graphics/graphics.json").read_text())["games"]["thps1"]
    static_starts = {(row["block_bank"], row["block_address"]) for row in static["metatile_maps"]["records"]}
    assert all((row["dictionary"]["bank"], row["dictionary"]["address"]) not in static_starts for row in contexts)
    existing_screens = static["bound_screens"]
    existing_rasters = {(row["width"], row["height"], row["rgbaSha256"]) for row in existing_screens}
    assert all((row["width"], row["height"], row["rgbaSha256"]) not in existing_rasters for row in contexts)
    evidence = [("three-selector-domain", 0x19588, 0x19637), ("setup-callback", 0x16F17, 0x16F7A),
                ("script-selector", 0x16B56, 0x16B5C), ("chunk-table-selection", 0xAF8, 0xB45),
                ("scrolling-loader", 0xCA9, 0xE7A)]
    for name, start, end in evidence:
        (OUTPUT / f"{name}.txt").write_text(excerpt(rom, start, end), encoding="utf-8")
    assert ROM_PATH.read_bytes() == rom and ROM_PATH.stat().st_mtime_ns == before.st_mtime_ns
    report = dict(schemaVersion=1, romSha256=SHA256,
                  scope="Three source-owned additional scrolling backgrounds; all original loader cells and retained natural map6 evidence; no actor, collision or timing claim",
                  contexts=contexts, originalCases=original, native=native,
                  setupSources=dict(literalC446Entry=region(rom, 6, 0x5580, 5),
                                    selectorDomain=region(rom, 6, 0x5588, 0xAF),
                                    callbackEntry=region(rom, 5, 0x6F17, 0x63),
                                    scriptSelector=region(rom, 5, 0x6B56, 6),
                                    firstScript=region(rom, 5, 0x6EBF, 0x33),
                                    transitionScript=region(rom, 5, 0x6EF2, 0x25),
                                    transferRows=region(rom, 5, 0x6F7A, 12),
                                    paletteSelectors=region(rom, 5, 0x6F86, 3),
                                    mapSelectors=region(rom, 5, 0x6F89, 3),
                                    chunkTableSelection=region(rom, 0, 0x0AF8, 0x4D),
                                    scrollingLoader=region(rom, 0, 0x0CA9, 0x1D1),
                                    paletteRepack=region(rom, 4, 0x4770, 5)),
                  existingStaticDictionaryStartsMatch=False,
                  existingStaticRasterComparison=dict(report="TestOutput/gbc-thps12-graphics/graphics.json",
                      reportSha256=sha((ROOT / "TestOutput/gbc-thps12-graphics/graphics.json").read_bytes()),
                      staticDescriptors=len(static["metatile_maps"]["records"]), boundRasters=len(existing_screens),
                      dimensions=sorted({(row["width"], row["height"]) for row in existing_screens}),
                      matchingCompleteRasters=0),
                  totals=dict(contexts=3, sourcePixels=3 * 512 * 512, originalCalls=len(original),
                              originalInstructions=sum(row["instructions"] for row in original),
                              originalTileAttributePairs=sum(row.get("tileAttributePairs", 0) for row in original),
                              nativeFrames=len(native["matches"]), nativeComparedPixels=sum(row["comparedPixels"] for row in native["matches"]),
                              nativeTileAttributePairs=sum(row["tileAttributePairs"] for row in native["matches"])),
                  originalsUnchanged=True)
    (OUTPUT / "proof.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    fixture = dict(report)
    fixture["contexts"] = [dict(row,
        tilesHex=(ROOT / row["output"] / "tiles.bin").read_bytes().hex(),
        attributesHex=(ROOT / row["output"] / "attributes.bin").read_bytes().hex(),
        rawPaletteHex=(ROOT / row["output"] / "palette.raw.bin").read_bytes().hex(),
        effectivePaletteHex=(ROOT / row["output"] / "palette.bin").read_bytes().hex(),
        vramSha256=sha(materialize_vram(rom, row["transfers"]))) for row in contexts]
    GOLDEN.write_text(json.dumps(fixture, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(report["totals"], indent=2))


def materialize_vram(rom, transfers):
    vram = bytearray(16384)
    for transfer in transfers:
        size, at = transfer["count"] * 16, transfer["physical_source"]
        target = transfer["destination_address"] - 0x8000 + (8192 if transfer["bank_and_flag"] & 128 else 0)
        vram[target:target + size] = rom[at:at + size]
    return vram


if __name__ == "__main__":
    main()

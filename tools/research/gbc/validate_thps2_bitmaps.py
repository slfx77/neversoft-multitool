"""Verify THPS2 CLI artifacts against a fresh independent ROM map/upload/render census."""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path

from PIL import Image
import thps2_screens as reference
import thps2_highcolor as high_reference


def sha(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rom", type=Path)
    parser.add_argument("--export", type=Path, required=True)
    parser.add_argument("--reference-output", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    rom = args.rom.read_bytes()
    assert sha(rom) == reference.SHA256
    manifest = json.loads((args.export / "gbc-bitmaps-manifest.json").read_text())
    assert manifest["sourceSha256"] == sha(rom) and manifest["titleId"] == "thps2-gbc"
    game = dict(metatile_maps=reference.static_maps(rom), palette_table=reference.palettes(rom),
                transfer_table=dict(records=[reference.graphics.descriptor(rom, 0x1F1EC, i) for i in range(119)]))
    game["display_scripts"] = reference.display_scripts(rom)
    bindings = reference.direct_owners(rom, game) + reference.native_owners(rom)
    expected, unresolved = {}, []
    for binding in bindings:
        try:
            rendered = reference.render_screen(rom, game, args.reference_output, binding)
            assert binding["mapIndex"] not in expected
            expected[binding["mapIndex"]] = (binding, rendered)
        except (AssertionError, KeyError) as error:
            unresolved.append(dict(mapIndex=binding["mapIndex"], reason=type(error).__name__))
    assert len(expected) == 36
    checked = {"gbc-bitmaps-manifest.json"}

    def check(path: str, data: bytes) -> None:
        assert (args.export / path).read_bytes() == data, path
        checked.add(path)

    for native, actual in zip(game["metatile_maps"]["records"], manifest["thps2Maps"], strict=True):
        index = native["index"]
        assert actual["index"] == index
        stem = f"maps/map_{index:02d}"
        check(stem + "/descriptor.bin", bytes.fromhex(native["raw"]))
        if "map_source_offset" not in native:
            assert actual["mapRomOffset"] is None
            continue
        check(stem + "/map.stored.bin", bytes.fromhex(native["map_source_hex"]))
        check(stem + "/tiles.bin", bytes.fromhex(native["tile_indices_hex"]))
        check(stem + "/attributes.bin", bytes.fromhex(native["attributes_hex"]))
        offset, size = native["block_source_offset"], native["referenced_metatile_prefix_size"]
        check(stem + "/metatile-prefix.bin", rom[offset:offset+size])
        assert actual["metatileRomOffset"] == offset and actual["metatileBytes"] == size
    decoded = {}
    for resource in manifest["thps2CompressedResources"]:
        selector = resource["index"]
        assert selector in (0, 3)
        descriptor = rom[0x1F4B6+selector*4:0x1F4BA+selector*4]
        offset = reference.source_offset(descriptor[1], int.from_bytes(descriptor[2:4], "little"))
        data, metadata = reference.graphics.decode_lzss(rom, offset, descriptor[0]*16)
        decoded[selector] = data
        assert resource["decodedSha256"] == sha(data) and resource["requestedBytes"] == descriptor[0]*16
        assert resource["decodedBytes"] == len(data)
        # The reference decoder retains the consumed input length, including its header.
        consumed = metadata["consumed_size"]
        assert resource["storedBytes"] == consumed
        check(f"compressed/resource_{selector:02d}.stored.bin", rom[offset:offset+consumed])
        check(f"compressed/resource_{selector:02d}.decoded.bin", data)
    assert set(decoded) == {0, 3}
    rasters = {row["sourceIndex"]: row for row in manifest["rasters"] if row["sourceKind"] == "static-map"}
    assert set(rasters) == set(expected)
    rows, pixels, uploads = [], 0, 0
    for screen in manifest["thps2Screens"]:
        index = screen["mapIndex"]
        binding, rendered = expected[index]
        raster = rasters[index]
        image_path = args.export / raster["path"]
        with Image.open(image_path) as image:
            assert image.size == (rendered["width"], rendered["height"])
            rgba = image.convert("RGBA").tobytes()
        assert sha(rgba) == rendered["rgbaSha256"] == raster["rgbaSha256"]
        assert sha(image_path.read_bytes()) == raster["pngSha256"]
        checked.add(raster["path"])
        pixels += len(rgba)//4
        stem = screen["name"]
        palette = game["palette_table"]["records"][binding["bgPaletteIndex"]]
        check(stem + "/palette.bin", bytes.fromhex(palette["source_hex"]))
        attributes = bytes.fromhex(game["metatile_maps"]["records"][index]["attributes_hex"])
        if "attributeOverride" in binding:
            attributes = bytes([binding["attributeOverride"]])*len(attributes)
        check(stem + "/effective-attributes.bin", attributes)
        assert screen["effectiveAttributesSha256"] == sha(attributes)
        operations = binding.get("transferOperations", [dict(index=i) for i in binding["transferIndices"]])
        for order, (operation, upload) in enumerate(zip(operations, screen["uploads"], strict=True)):
            transfer = game["transfer_table"]["records"][operation["index"]]
            size = transfer["count"]*16
            if "compressionIndex" in operation:
                data = decoded[operation["compressionIndex"]][:size]
            else:
                offset = transfer["physical_source"]
                data = rom[offset:offset+size]
            assert upload["order"] == order and upload["transfer"]["index"] == operation["index"]
            assert upload["transfer"]["sha256"] == sha(data)
            check(f'{stem}/upload_{order:02d}_transfer_{operation["index"]:03d}.bin', data)
            uploads += 1
        for context in screen["selectorContexts"]:
            for evidence in context["evidence"]:
                data = bytes.fromhex(evidence["hex"])
                assert data == rom[evidence["romOffset"]:evidence["romOffset"]+len(data)]
        rows.append(dict(mapIndex=index, rgbaSha256=sha(rgba), differingPixels=0))
    high, vram, high_tiles, high_attrs, prompt_palette = high_reference.load_source(rom)
    high_rgba, schedule = high_reference.render_background(rom, vram, high_tiles, high_attrs)
    high_metadata = manifest["thps2HighColor"]
    high_rasters = [r for r in manifest["rasters"] if r["sourceKind"] == "high-color"]
    assert len(high_rasters) == 1 and high_rasters[0]["path"] == "highcolor_title.png"
    high_raster = high_rasters[0]
    with Image.open(args.export/high_raster["path"]) as image:
        assert image.size == (160,144) and image.convert("RGBA").tobytes() == high_rgba
    assert high_raster["rgbaSha256"] == sha(high_rgba)
    assert high_raster["pngSha256"] == sha((args.export/high_raster["path"]).read_bytes())
    checked.add(high_raster["path"])
    check("highcolor_title/tiles.bin",high_tiles)
    check("highcolor_title/attributes.bin",high_attrs)
    check("highcolor_title/row-offsets.bin",rom[high_reference.ROW_TABLE:high_reference.ROW_TABLE+36])
    check("highcolor_title/palette-stream.bin",rom[high_reference.PALETTE_STREAM:high_reference.PALETTE_STREAM+132*32])
    for upload in high["uploads"]:
        offset,size=upload["sourceOffset"],upload["bytes"]
        name = f'highcolor_title/transfer_{upload["index"]:03d}.bin' if upload["index"] != 45 else "highcolor_title/prompt/transfer.bin"
        check(name,rom[offset:offset+size])
    check("highcolor_title/prompt/object-table.bin",rom[0x3637:0x3637+37])
    check("highcolor_title/prompt/palette.bin",prompt_palette)
    for actual,native in zip(high_metadata["scanlines"],schedule,strict=True):
        assert actual == dict(y=native["y"],firstHalfChunk=native["slots0Through3Chunk"],secondHalfChunk=native["slots4Through7Chunk"])
    assert len(high_metadata["paletteChunks"]) == 132
    for index,chunk in enumerate(high_metadata["paletteChunks"]):
        offset=high_reference.PALETTE_STREAM+index*32
        assert chunk == dict(index=index,romOffset=offset,bytes=32,firstPaletteSlot=(index&1)*4,sha256=sha(rom[offset:offset+32]))
    pixels += len(high_rgba)//4
    rows.append(dict(sourceKind="high-color",sourceIndex=0,rgbaSha256=sha(high_rgba),differingPixels=0))
    actual_files = {path.relative_to(args.export).as_posix() for path in args.export.rglob("*") if path.is_file()}
    assert actual_files == checked
    assert sha(args.rom.read_bytes()) == sha(rom)
    report = dict(passed=True, sourceSha256=sha(rom), mapDescriptors=45, romMaps=44,
                  backgrounds=len(rows), ordinaryBackgrounds=36, highColorBackgrounds=1,
                  pixels=pixels, orderedOrdinaryUploads=uploads, files=len(checked),
                  unresolvedMapIndices=sorted(set(range(1,45))-set(expected)),
                  evidence="Fresh independent source map/upload/compression/raster census; not native capture of every layer",
                  originalsUnchanged=True, unresolvedOwnerCandidates=unresolved, rasters=rows)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(report, indent=2)+"\n")
    print(f"Verified {len(checked)} artifacts, {len(rows)} layers/{pixels} pixels and {uploads} ordered uploads.")


if __name__ == "__main__":
    main()

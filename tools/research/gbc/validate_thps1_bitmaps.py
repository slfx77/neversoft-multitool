"""Verify actual THPS1 bitmap exports against source bytes and independent image goldens."""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path

from PIL import Image
from thps12_graphics import PROFILES, thps1_metatile_maps


def sha(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rom", type=Path)
    parser.add_argument("--export", type=Path, required=True)
    parser.add_argument("--golden", type=Path, default=Path(__file__).resolve().parents[3]
                        / "tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps1Screens.json")
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    rom = args.rom.read_bytes()
    assert sha(rom) == PROFILES["thps1"]["sha256"]
    manifest = json.loads((args.export / "gbc-bitmaps-manifest.json").read_text())
    golden = json.loads(args.golden.read_text())
    assert manifest["sourceSha256"] == golden["romSha256"] == sha(rom)
    assert manifest["titleId"] == "thps-gbc"
    maps = thps1_metatile_maps(rom)["records"]
    assert len(maps) == len(manifest["thps1Maps"]) == 58
    assert len(manifest["thps1MetatilePrefixes"]) == 53
    for reference, actual in zip(maps, manifest["thps1Maps"], strict=True):
        index = reference["index"]
        directory = args.export / f"maps/map_{index:02d}"
        assert actual["index"] == index
        assert (directory / "descriptor.bin").read_bytes() == bytes.fromhex(reference["raw"])
        if "map_source_offset" not in reference:
            assert actual["mapRomOffset"] is None
            continue
        offset, size = reference["map_source_offset"], reference["map_source_size"]
        assert (directory / "map.stored.bin").read_bytes() == rom[offset:offset + size]
        assert (directory / "tiles.bin").read_bytes() == bytes.fromhex(reference["tile_indices_hex"])
        assert (directory / "attributes.bin").read_bytes() == bytes.fromhex(reference["attributes_hex"])
        offset = reference["block_source_offset"]
        size = (max(reference["metatile_indices"]) + 1) * 8
        prefix = (directory / "metatile-prefix.bin").read_bytes()
        assert prefix == rom[offset:offset + size]
        assert next(p for p in manifest["thps1MetatilePrefixes"] if p["mapIndex"] == index) == dict(
            mapIndex=index, romOffset=offset, bytes=size, sha256=sha(prefix))
    expected = {screen["mapIndex"]: screen for screen in golden["screens"]}
    assert len(expected) == len(manifest["thps1Screens"]) == len(manifest["rasters"]) == 52
    assert {r["sourceIndex"] for r in manifest["rasters"]} == set(expected)
    context_count = transfer_files = transfer_references = pixels = 0
    rows = []
    for screen, raster in zip(manifest["thps1Screens"], manifest["rasters"], strict=True):
        index = screen["mapIndex"]
        assert raster["sourceIndex"] == index
        reference = expected[index]
        png_path = args.export / raster["path"]
        with Image.open(png_path) as image:
            assert image.size == (reference["width"], reference["height"])
            rgba = image.convert("RGBA").tobytes()
        assert sha(rgba) == reference["rgbaSha256"] == raster["rgbaSha256"]
        assert sha(png_path.read_bytes()) == raster["pngSha256"]
        pixels += len(rgba) // 4
        directory = args.export / screen["name"]
        palette = (directory / "palette.bin").read_bytes()
        source = screen["palette"]["romOffset"]
        assert palette == rom[source:source + 64]
        assert sha(palette) == screen["palette"]["sha256"]
        transfer_ids = set()
        for transfer in screen["transfers"]:
            if transfer["index"] in transfer_ids:
                continue
            transfer_ids.add(transfer["index"])
            data = (directory / f'transfer_{transfer["index"]:03d}.bin').read_bytes()
            offset, size = transfer["romOffset"], transfer["bytes"]
            assert data == rom[offset:offset + size] and sha(data) == transfer["sha256"]
            descriptor = transfer["descriptorOffset"]
            assert bytes.fromhex(transfer["descriptorHex"]) == rom[descriptor:descriptor + 6]
            transfer_files += 1
        for context in screen["selectorContexts"]:
            assert context["palette"]["sha256"] == sha(palette)
            for evidence in context["evidence"]:
                raw = bytes.fromhex(evidence["hex"])
                offset = evidence["romOffset"]
                assert raw == rom[offset:offset + len(raw)]
            for transfer in context["transfers"]:
                assert transfer["index"] in transfer_ids
                data = (directory / f'transfer_{transfer["index"]:03d}.bin').read_bytes()
                assert sha(data) == transfer["sha256"]
                transfer_references += 1
            context_count += 1
        rows.append(dict(mapIndex=index, width=image.width, height=image.height,
                         rgbaSha256=sha(rgba), differingPixels=0))
    assert context_count == 103
    assert (args.export / "maps/map_02/map.stored.bin").is_file()
    assert not (args.export / "screen_02.png").exists()
    assert sha(args.rom.read_bytes()) == sha(rom)
    report = dict(passed=True, sourceSha256=sha(rom), mapDescriptors=58, romMaps=53,
                  backgrounds=52, selectionContexts=context_count, transferFiles=transfer_files,
                  contextTransferReferences=transfer_references, pixels=pixels,
                  unresolvedMapIndices=[2], originalsUnchanged=True,
                  evidence="Source map expansion, exact source ranges and independent image goldens; not a native capture of all52 backgrounds",
                  rasters=rows)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(report, indent=2) + "\n")
    print(f"Verified 58 descriptors, 53 maps, 52 backgrounds/{pixels} pixels and 103 selection contexts.")


if __name__ == "__main__":
    main()

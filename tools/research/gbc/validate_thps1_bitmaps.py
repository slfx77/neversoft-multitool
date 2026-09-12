"""Verify actual THPS1 bitmap exports against source bytes and independent image goldens."""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path

from PIL import Image
from thps12_graphics import PROFILES, thps1_metatile_maps
from validate_thps1_extra_scrolling import verify_extra_scrolling


def sha(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rom", type=Path)
    parser.add_argument("--export", type=Path, required=True)
    parser.add_argument("--golden", type=Path, default=Path(__file__).resolve().parents[3]
                        / "tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps1Screens.json")
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--extra-golden", type=Path, default=Path(__file__).resolve().parents[3]
                        / "tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps1ExtraScrolling.json")
    parser.add_argument("--require-extra", action="store_true")
    args = parser.parse_args()
    rom = args.rom.read_bytes()
    protected = [args.rom, args.golden]
    before = {str(path): (sha(path.read_bytes()), path.stat().st_mtime_ns) for path in protected}
    read_files = set()

    def read(path):
        resolved = path.resolve()
        assert resolved.is_relative_to(args.export.resolve()), path
        read_files.add(resolved.relative_to(args.export.resolve()).as_posix())
        return resolved.read_bytes()

    assert sha(rom) == PROFILES["thps1"]["sha256"]
    manifest = json.loads(read(args.export / "gbc-bitmaps-manifest.json"))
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
        assert read(directory / "descriptor.bin") == bytes.fromhex(reference["raw"])
        for key, value in golden["maps"][index].items():
            assert actual[key] == value, (index, key)
        if "map_source_offset" not in reference:
            assert actual["mapRomOffset"] is None
            continue
        offset, size = reference["map_source_offset"], reference["map_source_size"]
        assert read(directory / "map.stored.bin") == rom[offset:offset + size]
        assert read(directory / "tiles.bin") == bytes.fromhex(reference["tile_indices_hex"])
        assert read(directory / "attributes.bin") == bytes.fromhex(reference["attributes_hex"])
        offset = reference["block_source_offset"]
        size = (max(reference["metatile_indices"]) + 1) * 8
        prefix = read(directory / "metatile-prefix.bin")
        assert prefix == rom[offset:offset + size]
        assert next(p for p in manifest["thps1MetatilePrefixes"] if p["mapIndex"] == index) == dict(
            mapIndex=index, romOffset=offset, bytes=size, sha256=sha(prefix))
    expected = {screen["mapIndex"]: screen for screen in golden["screens"]}
    static_rasters = [row for row in manifest["rasters"] if row["sourceKind"] == "static-map"]
    assert len(expected) == len(manifest["thps1Screens"]) == len(static_rasters) == 52
    assert {r["sourceIndex"] for r in static_rasters} == set(expected)
    context_count = transfer_files = transfer_references = pixels = 0
    rows = []
    for ordinal, (screen, raster) in enumerate(zip(manifest["thps1Screens"], static_rasters, strict=True)):
        index = screen["mapIndex"]
        assert raster["sourceIndex"] == index and raster["index"] == ordinal
        reference = expected[index]
        assert screen["palette"]["index"] == reference["bgPaletteIndex"]
        assert [value["index"] for value in screen["transfers"]] == reference["transferIndices"]
        assert screen["referencedTransferIndices"] == reference["usedTransferIndices"]
        assert len(screen["selectorContexts"]) == len(reference["selectorContexts"])
        for key in ("mapCommandOffset", "transferCommandOffset", "paletteCommandOffset"):
            assert screen[key] == reference.get(key), (index, key)
        entry = manifest["entries"][ordinal]
        assert entry == dict(index=ordinal, sourceIndex=index, name=screen["name"],
                             width=reference["width"], height=reference["height"],
                             tilemapX=manifest["thps1Maps"][index]["xTiles"],
                             tilemapY=manifest["thps1Maps"][index]["yTiles"], sourceKind="static-map")
        png_path = args.export / raster["path"]
        with Image.open(png_path) as image:
            assert image.size == (reference["width"], reference["height"])
            rgba = image.convert("RGBA").tobytes()
        assert sha(rgba) == reference["rgbaSha256"] == raster["rgbaSha256"]
        assert sha(read(png_path)) == raster["pngSha256"]
        pixels += len(rgba) // 4
        directory = args.export / screen["name"]
        palette = read(directory / "palette.bin")
        source = screen["palette"]["romOffset"]
        assert palette == rom[source:source + 64]
        assert sha(palette) == screen["palette"]["sha256"]
        transfer_ids = set()
        for transfer in screen["transfers"]:
            if transfer["index"] in transfer_ids:
                continue
            transfer_ids.add(transfer["index"])
            data = read(directory / f'transfer_{transfer["index"]:03d}.bin')
            offset, size = transfer["romOffset"], transfer["bytes"]
            assert data == rom[offset:offset + size] and sha(data) == transfer["sha256"]
            descriptor = transfer["descriptorOffset"]
            assert bytes.fromhex(transfer["descriptorHex"]) == rom[descriptor:descriptor + 6]
            transfer_files += 1
        for context, context_reference in zip(screen["selectorContexts"], reference["selectorContexts"], strict=True):
            for key in ("kind", "scriptRootOffset", "outerSelector", "innerSelector", "referencedContentSha256"):
                assert context[key] == context_reference[key], (index, key)
            assert [value["index"] for value in context["transfers"]] == context_reference["transferIndices"]
            assert context["referencedTransferIndices"] == context_reference["usedTransferIndices"]
            assert context["palette"]["index"] == context_reference["bgPaletteIndex"]
            assert context["palette"]["sha256"] == sha(palette)
            for evidence in context["evidence"]:
                raw = bytes.fromhex(evidence["hex"])
                offset = evidence["romOffset"]
                assert raw == rom[offset:offset + len(raw)]
            for transfer in context["transfers"]:
                assert transfer["index"] in transfer_ids
                data = read(directory / f'transfer_{transfer["index"]:03d}.bin')
                assert sha(data) == transfer["sha256"]
                transfer_references += 1
            context_count += 1
        rows.append(dict(mapIndex=index, width=image.width, height=image.height,
                         rgbaSha256=sha(rgba), differingPixels=0))
    assert context_count == 103
    extra = None
    if manifest.get("thps1ExtraScrolling") is not None:
        protected.append(args.extra_golden)
        before[str(args.extra_golden)] = (sha(args.extra_golden.read_bytes()), args.extra_golden.stat().st_mtime_ns)
        extra = verify_extra_scrolling(rom, manifest, json.loads(args.extra_golden.read_bytes()), args.export, read)
    assert extra is not None or not args.require_extra, "Extra scrolling backgrounds are required"
    assert len(manifest["rasters"]) == len(manifest["entries"]) == 52 + (3 if extra else 0)
    actual_files = {path.relative_to(args.export).as_posix() for path in args.export.rglob("*") if path.is_file()}
    assert actual_files == read_files, dict(missing=sorted(read_files - actual_files), unexpected=sorted(actual_files - read_files))
    assert (args.export / "maps/map_02/map.stored.bin").is_file()
    assert not (args.export / "screen_02.png").exists()
    assert sha(args.rom.read_bytes()) == sha(rom)
    assert before == {str(path): (sha(path.read_bytes()), path.stat().st_mtime_ns) for path in protected}
    report = dict(passed=True, sourceSha256=sha(rom), mapDescriptors=58, romMaps=53,
                  backgrounds=52 + (3 if extra else 0), staticBackgrounds=52,
                  selectionContexts=context_count, transferFiles=transfer_files,
                  contextTransferReferences=transfer_references, pixels=pixels,
                  unresolvedMapIndices=[2], originalsUnchanged=True,
                  evidence="Source map expansion, exact source ranges and independent image goldens; not a native capture of all52 backgrounds",
                  rasters=rows, extraScrolling=extra, completeFiles=len(actual_files),
                  exportManifestSha256=sha(read(args.export / "gbc-bitmaps-manifest.json")))
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(report, indent=2) + "\n")
    print(f"Verified 58 descriptors, 53 maps, 52 static backgrounds/{pixels} pixels and 103 selection contexts; "
          f"{3 if extra else 0} extra backgrounds; {len(actual_files)} exact files.")


if __name__ == "__main__":
    main()

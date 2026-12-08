"""Independent source/fixture checks for the optional THPS1 scrolling export family."""
from __future__ import annotations

import hashlib

from PIL import Image


def sha(data):
    return hashlib.sha256(data).hexdigest()


def source(rom, offset, size):
    bank = offset // 16384
    address = offset % 16384 + (0x4000 if bank else 0)
    assert size > 0 and address + size <= (0x8000 if bank else 0x4000)
    raw = rom[offset:offset + size]
    assert len(raw) == size
    return dict(bank=bank, address=address, romOffset=offset, bytes=size,
                sha256=sha(raw), romEndExclusive=offset + size)


def verify_extra_scrolling(rom, manifest, golden, directory, read):
    assert golden["romSha256"] == sha(rom)
    metadata = manifest["thps1ExtraScrolling"]
    assert len(metadata["backgrounds"]) == len(golden["contexts"]) == 3
    setup = golden["setupSources"]
    expected_sources = {}

    def own(actual, reference):
        expected = source(rom, reference["romOffset"], reference["bytes"])
        for field in ("bank", "address", "romOffset", "bytes", "sha256"):
            assert expected[field] == reference[field], (field, reference)
        assert actual == expected, (actual, expected)
        key = (actual["romOffset"], actual["bytes"])
        expected_sources[key] = expected

    rasters = []
    for actual, expected in zip(metadata["backgrounds"], golden["contexts"], strict=True):
        index, map_id = expected["selector"], expected["mapIndex"]
        name = f"scrolling_map_{map_id:02d}"
        assert actual["index"] == index and actual["nativeC446"] == expected["nativeC446"]
        assert actual["mapIndex"] == map_id and actual["name"] == name
        assert actual["widthChunks"] == actual["heightChunks"] == 2
        assert actual["widthTiles"] == actual["heightTiles"] == 64
        assert actual["pixelWidth"] == actual["pixelHeight"] == 512
        assert actual["descriptorHex"] == expected["descriptor"]["sourceHex"]
        for actual_name, expected_name in (
            ("descriptor", "descriptor"), ("grid", "grid"), ("chunkPointerTable", "chunkTable"),
            ("metatileDictionary", "dictionary"), ("auxiliaryRoot", "auxiliaryRoot")):
            own(actual[actual_name], expected[expected_name])
        assert len(actual["chunks"]) == 4
        for chunk, reference in zip(actual["chunks"], expected["chunks"], strict=True):
            assert chunk["index"] == reference["index"]
            assert chunk["pointerHex"] == reference["pointer"]["sourceHex"]
            own(chunk["pointer"], reference["pointer"])
            own(chunk["data"], reference["data"])
        assert actual["metatileDictionary"]["romEndExclusive"] == actual["chunks"][0]["data"]["romOffset"]
        assert actual["referencedTransferIndices"] == expected["referencedTransfers"]
        vram = bytearray(16384)
        for transfer, reference in zip(actual["transfers"], expected["transfers"], strict=True):
            assert transfer["index"] == reference["index"]
            assert transfer["descriptorHex"] == reference["raw"]
            assert transfer["vramBank"] == reference["bank_and_flag"] >> 7
            assert transfer["vramAddress"] == reference["destination_address"]
            own(transfer["descriptor"], source(rom, reference["offset"], 6))
            own(transfer["data"], source(rom, reference["physical_source"], reference["count"] * 16))
            start, size = transfer["data"]["romOffset"], transfer["data"]["bytes"]
            target = transfer["vramBank"] * 8192 + transfer["vramAddress"] - 0x8000
            assert 0 <= target <= len(vram) - size
            vram[target:target + size] = rom[start:start + size]
        palette = actual["palette"]
        palette_reference = expected["palette"]
        assert palette["index"] == expected["paletteIndex"] and palette["nativeSelectorByte"] == 0
        assert palette["colors"] == 32 and palette["effectiveSha256"] == expected["effectivePaletteSha256"]
        own(palette["pointer"], source(rom, palette_reference["offset"], 2))
        own(palette["rawSource"], source(rom, palette_reference["source_offset"], 64))

        evidence = {
            "literalC446Entry": setup["literalC446Entry"],
            "threeChoiceSelector": setup["selectorDomain"],
            "scriptSelector": setup["scriptSelector"],
            "initialScript": setup["firstScript"],
            "transitionScript": setup["transitionScript"],
            "threePhaseCallback": setup["callbackEntry"],
            "selectedTransferIndices": expected["transferRow"],
            "selectedPaletteIndex": source(rom, setup["paletteSelectors"]["romOffset"] + index, 1),
            "selectedMapIndex": source(rom, setup["mapSelectors"]["romOffset"] + index, 1),
            "chunkTableSelector": expected["chunkRoot"],
            "auxiliaryRootSelector": expected["auxiliaryRoot"],
            "mapSetup0AF8": setup["chunkTableSelection"],
            "scrollingLoader0CA9": setup["scrollingLoader"],
            "fullBrightPaletteRepack": setup["paletteRepack"]
        }
        assert [value["role"] for value in actual["selectorEvidence"]] == list(evidence)
        for item in actual["selectorEvidence"]:
            own(item["source"], evidence[item["role"]])
            start, size = item["source"]["romOffset"], item["source"]["bytes"]
            assert item["hex"] == rom[start:start + size].hex()

        stem = directory / "extra-scrolling" / name
        for filename, key in (("tiles.bin", "tilesHex"), ("attributes.bin", "attributesHex"),
                              ("palette.raw.bin", "rawPaletteHex"), ("palette.bin", "effectivePaletteHex")):
            assert read(stem / filename) == bytes.fromhex(expected[key])
        assert actual["tileIndicesSha256"] == expected["tilesSha256"]
        assert actual["attributesSha256"] == expected["attributesSha256"]
        assert read(stem / "physical-vram.bin") == vram
        assert sha(vram) == expected["vramSha256"]
        bitmap_index = 52 + index
        assert manifest["entries"][bitmap_index] == dict(index=bitmap_index, sourceIndex=map_id,
            name=name, width=512, height=512, tilemapX=0, tilemapY=0, sourceKind="extra-scrolling")
        raster = manifest["rasters"][bitmap_index]
        assert raster["index"] == bitmap_index and raster["sourceIndex"] == map_id
        assert raster["sourceKind"] == "extra-scrolling" and raster["path"] == name + ".png"
        assert raster["width"] == raster["height"] == 512
        png = directory / raster["path"]
        assert sha(read(png)) == raster["pngSha256"]
        with Image.open(png) as image:
            assert image.size == (512, 512)
            rgba = image.convert("RGBA").tobytes()
        assert sha(rgba) == raster["rgbaSha256"] == expected["rgbaSha256"]
        rasters.append(dict(index=bitmap_index, sourceMapIndex=map_id, rgbaSha256=sha(rgba),
                            pixels=512 * 512, differingPixels=0))

    source_paths, actual_sources = set(), {}
    for entry in metadata["sources"]:
        item = entry["source"]
        key = (item["romOffset"], item["bytes"])
        assert key not in actual_sources and entry["path"] not in source_paths
        assert item == expected_sources[key]
        assert entry["path"] == f"extra-scrolling/sources/rom-{item['bank']:02x}-{item['address']:04x}-{item['bytes']}.bin"
        start, size = item["romOffset"], item["bytes"]
        assert read(directory / entry["path"]) == rom[start:start + size]
        actual_sources[key] = item
        source_paths.add(entry["path"])
    assert actual_sources == expected_sources
    return dict(backgrounds=3, pixels=3 * 512 * 512, sourceRanges=len(actual_sources),
                selectorEvidenceBindings=42, uniqueSourceBytes=sum(item["bytes"] for item in actual_sources.values()),
                files=len(actual_sources) + 18, rasters=rasters,
                nativeEvidence="Original loader fixture for all three maps; retained native pixels only for map 6; no new native capture")

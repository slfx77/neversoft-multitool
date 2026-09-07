"""Verify production bitmap exports against native stream transcription and BizHawk."""
from __future__ import annotations

import argparse
import csv
import hashlib
import json
from pathlib import Path

from PIL import Image
from extract_bizhawk_state import read_fields
from thps3_graphics_reference import sentinel, render
import thps3_highcolor


def sha(data):
    return hashlib.sha256(data).hexdigest()


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("rom", type=Path)
    ap.add_argument("--export", type=Path, required=True)
    ap.add_argument("--capture", type=Path, required=True)
    ap.add_argument("--controlled-capture", type=Path, action="append", default=[],
                    help="Additional native-loader selector-override run; repeat for each tested selector")
    ap.add_argument("--output", type=Path, required=True)
    ap.add_argument("--highcolor-capture-root", type=Path, required=True)
    args = ap.parse_args()
    rom = args.rom.read_bytes()
    manifest = json.loads((args.export / "gbc-bitmaps-manifest.json").read_text())
    assert manifest["sourceSha256"] == sha(rom)
    assert len(manifest["bitmaps"]) == 9 and len(manifest["rasters"]) == 12
    captured = []
    controlled_selectors = []
    for capture in [args.capture, *args.controlled_capture]:
        run = json.loads((capture / "run.json").read_text())
        assert run["status"] == "exited" and run["exitCode"] == 0 and run["probeCompleted"] and run["originalsUnchanged"]
        intervention = run.get("intervention")
        if capture != args.capture:
            assert intervention["kind"] == "firstNativeBitmapSelectorOverride" and intervention["address"] == 0x0D08
            selector = intervention["value"]
            assert selector not in controlled_selectors and 3 <= selector <= 8
            controlled_selectors.append(selector)
            assert f"selector-override frame=30 address=0D08 A=0->{selector}" in (capture / "probe.txt").read_text()
        else:
            assert intervention is None
        for state in sorted(capture.glob("frame_*.State")):
            extra, fields = read_fields(state)
            frame = extra["Frame"]
            with Image.open(state.with_suffix(".png")) as image:
                rgba = image.convert("RGBA").tobytes()
            captured.append((frame, rgba, fields, state, intervention))
    assert len(captured) > 0
    rows = []
    streams_verified = 0
    for bitmap, raster in zip(manifest["bitmaps"], manifest["rasters"][:9], strict=True):
        index = bitmap["index"]
        assert index == raster["index"]
        directory = args.export / f"bitmap_{index:02d}"
        descriptor = (directory / "descriptor.bin").read_bytes()
        assert descriptor == bytes.fromhex(bitmap["descriptorHex"]) == rom[bitmap["descriptorOffset"]:bitmap["descriptorOffset"] + 15]
        palette_source = bitmap["palette"]
        palette = (directory / "palette.bin").read_bytes()
        assert palette == rom[palette_source["romOffset"]:palette_source["romOffset"] + 64]
        assert sha(palette) == palette_source["sha256"]
        decoded = []
        for stream in bitmap["streams"]:
            slot, offset = stream["slot"], stream["romOffset"]
            source = rom[offset:(offset // 16384 + 1) * 16384]
            data, consumed = sentinel(source)
            stored = (directory / f"stream_{slot}.stored.bin").read_bytes()
            assert stored == source[:consumed]
            assert data == (directory / f"stream_{slot}.decoded.bin").read_bytes()
            assert (consumed, len(data), sha(stored), sha(data)) == (stream["storedBytes"], stream["decodedBytes"], stream["storedSha256"], stream["decodedSha256"])
            decoded.append(data)
            streams_verified += 1
        png = (args.export / raster["path"]).read_bytes()
        with Image.open(args.export / raster["path"]) as image:
            assert image.size == (160, 144)
            actual = image.convert("RGBA").tobytes()
        assert (sha(png), sha(actual)) == (raster["pngSha256"], raster["rgbaSha256"])
        reference_image, reference_rgba, _ = render(decoded, palette)
        reference_image.close()
        assert actual == reference_rgba
        differences = [(sum(actual[i:i + 4] != rgba[i:i + 4] for i in range(0, len(actual), 4)), frame, fields, state, intervention)
                       for frame, rgba, fields, state, intervention in captured]
        difference, frame, fields, state, intervention = min(differences, key=lambda item: item[:2])
        row = dict(index=index, nearestCaptureFrame=frame, capture=str(state), intervention=intervention,
                   differingPixels=difference, totalPixels=23040)
        if difference == 0:
            assert fields["p_->cpu/mem_/lcd_/bgpData_"] == palette
            vram = state.with_name(state.stem + "_vram.bin").read_bytes()
            io = state.with_name(state.stem + "_io.bin").read_bytes()
            map_offset = 7168 if io[0x40] & 8 else 6144
            for bank in range(2):
                tiles, tilemap = decoded[bank * 2:bank * 2 + 2]
                # Native CGB upload wraps from9800 back to8800 at tile128.
                first = min(len(tiles), 2048)
                assert vram[bank * 8192 + 4096:bank * 8192 + 4096 + first] == tiles[:first]
                if len(tiles) > 2048:
                    assert vram[bank * 8192 + 2048:bank * 8192 + len(tiles)] == tiles[2048:]
                packed = b"".join(vram[bank * 8192 + map_offset + y * 32:bank * 8192 + map_offset + y * 32 + 20] for y in range(18))
                assert packed == tilemap
            row["runtimePaletteTilesAndMapMatch"] = True
        rows.append(row)
    # This boot scenario source-selects0,1,2; remaining authored records need
    # separate runtime scenarios. Their source decoder checks still apply.
    assert all(rows[index]["differingPixels"] == 0 for index in range(3)), rows[:3]
    assert all(rows[index]["differingPixels"] == 0 for index in controlled_selectors)
    with (args.capture / "trace.tsv").open() as source:
        hits = list(csv.DictReader(source, delimiter="\t"))
    assert [int(hit["A"], 16) for hit in hits] == [0, 1, 2]
    assert all(hit["registered_address"] == hit["PC"] == "0D08" for hit in hits)
    highcolor = verify_highcolor(rom, manifest, args.export, args.highcolor_capture_root)
    files = {'gbc-bitmaps-manifest.json'}
    for index in range(9):
        stem=f'bitmap_{index:02}'
        files.update((stem+'.png',stem+'/descriptor.bin',stem+'/palette.bin'))
        files.update(f'{stem}/stream_{slot}.{kind}.bin' for slot in range(4) for kind in ('stored','decoded'))
    for index in range(3):
        stem=f'highcolor_{index:02}'
        files.update((stem+'.png',stem+'/descriptor.bin'))
        files.update(f'{stem}/stream_{slot}.{kind}.bin' for slot in range(5) for kind in ('stored','decoded'))
    files.update('highcolor_00/prompt/'+name for name in ('tiles.stored.bin','tiles.decoded.bin','palettes.bin'))
    assert {p.relative_to(args.export).as_posix() for p in args.export.rglob('*') if p.is_file()}==files
    assert len(files)==139 and args.rom.read_bytes()==rom
    report = dict(schemaVersion=1, passed=True, sourceSha256=sha(rom), decodedStreamsVerified=streams_verified,
                  independentlyComparedBitmapPixels=12 * 23040,filesVerified=len(files),
                  runtimeMatchedBitmaps=[row["index"] for row in rows if row["differingPixels"] == 0],
                  runtimeComparedPixels=sum(row["differingPixels"] == 0 for row in rows) * 23040,
                  controlledSelectors=sorted(controlled_selectors), bitmaps=rows,highColor=highcolor)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(report, indent=2))
    print(json.dumps({key: value for key, value in report.items() if key != "bitmaps"}))


def verify_highcolor(rom, manifest, output, native_root):
    records,decoded=thps3_highcolor.load(rom)
    metadata=manifest['thps3HighColor']
    assert len(metadata['pictures'])==3
    comparisons=[]
    for index,(record,streams) in enumerate(zip(records,decoded)):
        actual=metadata['pictures'][index]
        for key in ('index','name','descriptorOffset','descriptorHex','consumedPaletteChunks'):
            assert actual[key]==record[key]
        stem=record['name']
        assert (output/stem/'descriptor.bin').read_bytes()==bytes.fromhex(record['descriptorHex'])
        for slot,source in enumerate(record['streams']):
            for key,value in source.items():
                if key!='slot': assert actual['streams'][slot][key]==value
            start=source['romOffset']
            assert (output/stem/f'stream_{slot}.stored.bin').read_bytes()==rom[start:start+source['storedBytes']]
            assert (output/stem/f'stream_{slot}.decoded.bin').read_bytes()==streams[slot]
        pixels,schedule=thps3_highcolor.render(index,streams)
        assert actual['scanlines']==schedule
        raster=manifest['rasters'][9+index]
        assert raster['index']==9+index and raster['sourceIndex']==index and raster['sourceKind']=='high-color'
        assert raster['path']==stem+'.png'
        with Image.open(output/raster['path']) as image:
            assert image.size==(160,144) and image.convert('RGBA').tobytes()==pixels
        assert raster['rgbaSha256']==sha(pixels) and raster['pngSha256']==sha((output/raster['path']).read_bytes())
        comparisons.append(thps3_highcolor.compare(rom,index,streams,pixels,native_root/f'thps3-highcolor-{index}-01'))
    prompt,tiles=thps3_highcolor.prompt_source(rom)
    actual=metadata['prompt']
    for key in ('bank','address','romOffset','storedBytes','decodedBytes','storedSha256','decodedSha256'):
        assert actual['tiles'][key]==prompt[key]
    assert actual['paletteRomOffset']==prompt['paletteOffset'] and actual['paletteBytes']==16
    assert actual['paletteSha256']==prompt['paletteSha256']
    start=prompt['romOffset']
    assert (output/'highcolor_00/prompt/tiles.stored.bin').read_bytes()==rom[start:start+prompt['storedBytes']]
    assert (output/'highcolor_00/prompt/tiles.decoded.bin').read_bytes()==tiles
    assert (output/'highcolor_00/prompt/palettes.bin').read_bytes()==rom[0x2100:0x2110]
    for source in metadata['evidence']:
        start=source['romOffset']; raw=bytes.fromhex(source['hex'])
        assert rom[start:start+len(raw)]==raw
    return dict(pictures=3,decodedStreams=15,promptStreams=1,native=comparisons)


if __name__ == "__main__":
    main()

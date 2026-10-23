"""Source-only THPS2 GBC title image with alternating scanline palette halves.

Reads the verified cartridge and retained native captures; does not execute a
cartridge or change emulator configuration. The independent renderer uses only
ROM bytes. Captured state and pixels are compared afterward, never substituted.
"""
from __future__ import annotations

import argparse
import csv
import hashlib
import json
from pathlib import Path
from gbc_sample_paths import gbc_rom
import struct
import sys

from PIL import Image

sys.dont_write_bytecode = True
from extract_bizhawk_state import read_fields

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / "tools/reverse-engineering/gbc"))
import gbc_disasm

ROM_SHA256 = "9b3505986288ff7f7648472e3caa555c044ec1f6b0e8f656f64811fd65b489a3"
WIDTH, HEIGHT = 160, 144
BANK = 0x19
BASE = BANK * 0x4000
ROW_TABLE = BASE + 0x5B
TILE_MAP = BASE + 0x7F
ATTRIBUTE_MAP = BASE + 0x1E7
PALETTE_STREAM = BASE + 0x34F
CHUNKS, CHUNK_BYTES = 132, 32
TRANSFER_TABLE = 0x1F1EC


def sha(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def word(data: bytes, offset: int) -> int:
    return struct.unpack_from("<H", data, offset)[0]


def rgba(color: int) -> bytes:
    return bytes([((color >> shift & 31) * 255 + 15) // 31 for shift in (0, 5, 10)] + [255])


def resource(rom: bytes, offset: int, size: int, role: str) -> dict:
    if not 0 <= offset < len(rom) or not 0 < size <= len(rom) - offset:
        raise ValueError("Resource exceeds verified ROM")
    return dict(role=role, offset=offset, bytes=size, end=offset+size, sha256=sha(rom[offset:offset+size]))


def transfer(rom: bytes, index: int) -> dict:
    at = TRANSFER_TABLE + index * 6
    raw = rom[at:at+6]
    size, bank, address, destination = raw[0]*16, raw[1]&127, word(raw, 2), word(raw, 4)
    if not 0 < bank < 128 or not 0x4000 <= address < address+size <= 0x8000:
        raise ValueError("Unbounded title tile source")
    if not 0x8000 <= destination < destination+size <= 0x9800:
        raise ValueError("Title upload exceeds VRAM tile region")
    source = bank*0x4000 + address-0x4000
    return dict(index=index, descriptorOffset=at, descriptorHex=raw.hex(), bank=bank,
                address=address, sourceOffset=source, bytes=size, vramBank=raw[1]>>7,
                vramAddress=destination, sha256=sha(rom[source:source+size]))


def load_source(rom: bytes) -> tuple[dict, bytes, bytes, bytes, bytes]:
    if len(rom) != 2097152 or sha(rom) != ROM_SHA256:
        raise ValueError("Unverified THPS2 GBC cartridge")
    # Native 19:4000 and 19:402A select compact 20x18 planes, copying each
    # 20-byte row through the shared 18-entry destination-offset array.
    assert rom[BASE:BASE+3] == bytes.fromhex("217f40")
    assert rom[BASE+0x2A:BASE+0x2D] == bytes.fromhex("21e741")
    assert rom[BASE+0x1A:BASE+0x1C] == bytes.fromhex("0e14")
    assert rom[BASE+0x26:BASE+0x28] == bytes.fromhex("fe12")
    assert rom[0x359D:0x35A1] == bytes.fromhex("214f43f9")
    assert rom[0x35E9:0x35EE] == bytes.fromhex("3e84bb20c2")
    assert rom[0x181AC:0x181B5] == bytes.fromhex("0e045a5b5c2d246a35")
    assert TILE_MAP + 20*18 == ATTRIBUTE_MAP
    assert ATTRIBUTE_MAP + 20*18 == PALETTE_STREAM
    row_offsets = [word(rom, ROW_TABLE+i*2) for i in range(18)]
    assert row_offsets == list(range(0, 18*32, 32))
    tiles = rom[TILE_MAP:ATTRIBUTE_MAP]
    attrs = rom[ATTRIBUTE_MAP:PALETTE_STREAM]
    assert all(a & ~15 == 0 for a in attrs), "Unexpected title flips or priority flags"
    stream = rom[PALETTE_STREAM:PALETTE_STREAM+CHUNKS*CHUNK_BYTES]
    uploads = [transfer(rom, index) for index in (90, 91, 92, 45)]
    vram = bytearray(16384)
    owners = [-1]*16384
    for upload in uploads:
        target = upload["vramBank"]*8192 + upload["vramAddress"]-0x8000
        start, size = upload["sourceOffset"], upload["bytes"]
        vram[target:target+size] = rom[start:start+size]
        owners[target:target+size] = [upload["index"]]*size
    owner_counts: dict[int, int] = {}
    selected_tiles = set()
    for tile, attr in zip(tiles, attrs):
        address = (attr>>3&1)*8192+4096+(tile-256 if tile>=128 else tile)*16
        owner = owners[address]
        assert owner >= 0 and owners[address:address+16] == [owner]*16
        owner_counts[owner] = owner_counts.get(owner, 0)+1
        selected_tiles.add(address)
    assert owner_counts == {90:128, 91:128, 92:104} and len(selected_tiles) == 360
    obj_palette_index = rom[0x181B7+5]
    assert obj_palette_index == 18
    palette_pointer = 0x10728 + obj_palette_index*2
    palette_offset = 4*0x4000 + word(rom, palette_pointer)-0x4000
    palette = rom[palette_offset:palette_offset+64]
    prompt_count = rom[0x3637]
    assert prompt_count == 9
    info = dict(romSha256=ROM_SHA256, width=WIDTH, height=HEIGHT,
        sourceSelection=dict(scriptOffset=0x1819A, scriptBytes=0x35,
            literalCallerOffset=0x1807D, mapSetupWrapper=0x356A,
            mapSetupBank=BANK, mapSetupAddress=0x4000, streamRoutine=0x3579),
        rows=resource(rom,ROW_TABLE,36,"18 little-endian WRAM destination row offsets"),
        tileMap=resource(rom,TILE_MAP,360,"20x18 signed tile numbers"),
        attributes=resource(rom,ATTRIBUTE_MAP,360,"20x18 native CGB attributes, palette0..7 and VRAM bank"),
        paletteStream={**resource(rom,PALETTE_STREAM,len(stream),"132 alternating half-palette chunks"),
            "chunks":CHUNKS,"chunkBytes":CHUNK_BYTES,"wordsPerChunk":16,
            "paletteSlotsPerChunk":4,"firstHalfSlots":[0,1,2,3],"secondHalfSlots":[4,5,6,7]},
        uploads=uploads, referencedTileCountsByTransfer=owner_counts,
        uniqueReferencedTiles=len(selected_tiles), rowDestinationOffsets=row_offsets,
        prompt=dict(table=resource(rom,0x3637,1+prompt_count*4,"count plus nine Y,X,tile,attribute sprite records"),
            count=prompt_count, spriteWidth=8, spriteHeight=16, baseOamY=0x90, baseOamX=0x34,
            paletteIndex=obj_palette_index, palettePointerOffset=palette_pointer,
            palette=resource(rom,palette_offset,64,"source OBJ palette18"),
            uploadIndex=45, blinkConsumer=0x35F7,
            visibleRule="C023 != 0 and (C028 & 0x20) != 0 at the prompt updater; hidden state sets OAM Y to F0",
            frameCounterOrder="35F7 runs before 3586 increments C028"),
        extentStatus="one explicitly selected 160x144 title background and separate native prompt; no additional image table inferred",
        rasterPolicy="ROM-only authored background using source half-palette scanline schedule and vivid RGB555; separate optional source prompt; no sampled runtime colors or arbitrary live fades")
    return info, bytes(vram), tiles, attrs, palette


def render_background(rom: bytes, vram: bytes, tiles: bytes, attrs: bytes) -> tuple[bytes, list[dict]]:
    pixels = bytearray(WIDTH*HEIGHT*4)
    schedule = []
    for y in range(HEIGHT):
        # LY has already become zero during the final VBlank line. Two chunks
        # initialize all eight slots; later HBlanks alternate the two halves.
        even = min(130, 2*((y+1)//2))
        odd = min(131, 2*(y//2)+1)
        palette = (rom[PALETTE_STREAM+even*32:PALETTE_STREAM+(even+1)*32]
                   +rom[PALETTE_STREAM+odd*32:PALETTE_STREAM+(odd+1)*32])
        schedule.append(dict(y=y, slots0Through3Chunk=even, slots4Through7Chunk=odd,
                             effectivePaletteSha256=sha(palette)))
        for x in range(WIDTH):
            cell = y//8*20+x//8
            tile, attr = tiles[cell], attrs[cell]
            start = (attr>>3&1)*8192+4096+(tile-256 if tile>=128 else tile)*16+y%8*2
            bit = 7-x%8
            color = (vram[start]>>bit&1) | (vram[start+1]>>bit&1)<<1
            at = (y*WIDTH+x)*4
            pixels[at:at+4] = rgba(word(palette,(attr&7)*8+color*2))
    return bytes(pixels), schedule


def render_prompt(rom: bytes, vram: bytes, palette: bytes) -> tuple[bytes, bytes]:
    pixels = bytearray(WIDTH*HEIGHT*4)
    oam = bytearray()
    for index in range(rom[0x3637]):
        relative_y, relative_x, tile, attr = rom[0x3638+index*4:0x363C+index*4]
        oam_y, oam_x = relative_y+0x90, relative_x+0x34
        assert attr == 3 and tile%2 == 0
        oam.extend([oam_y,oam_x,tile,attr])
        x, y = oam_x-8, oam_y-16
        assert 0 <= x <= WIDTH-8 and 0 <= y <= HEIGHT-16
        for py in range(16):
            start = tile*16+py*2
            for px in range(8):
                bit = 7-px
                color = (vram[start]>>bit&1) | (vram[start+1]>>bit&1)<<1
                if color:
                    at = ((y+py)*WIDTH+x+px)*4
                    pixels[at:at+4] = rgba(word(palette,(attr&7)*8+color*2))
    return bytes(pixels), bytes(oam)


def composite(background: bytes, overlay: bytes) -> bytes:
    result = bytearray(background)
    for at in range(0,len(result),4):
        if overlay[at+3]:
            result[at:at+4] = overlay[at:at+4]
    return bytes(result)


def compare_captures(rom: bytes, source: dict, tiles: bytes, attrs: bytes, palette: bytes,
                     background: bytes, prompt_image: bytes, prompt_oam: bytes, directory: Path) -> list[dict]:
    comparisons = []
    final_palette = rom[PALETTE_STREAM+130*32:PALETTE_STREAM+132*32]
    for frame in (720,840,960,1080,1200):
        stem = directory/f"frame_{frame:06}"
        vram = stem.with_name(stem.name+"_vram.bin").read_bytes()
        oam = stem.with_name(stem.name+"_oam.bin").read_bytes()
        wram = stem.with_name(stem.name+"_wram.bin").read_bytes()
        io = stem.with_name(stem.name+"_io.bin").read_bytes()
        _, fields = read_fields(stem.with_suffix(".State"))
        native_bg = fields["p_->cpu/mem_/lcd_/bgpData_"]
        native_obj = fields["p_->cpu/mem_/lcd_/objpData_"]
        with Image.open(stem.with_suffix(".png")) as image:
            assert image.size == (WIDTH,HEIGHT)
            native = image.convert("RGBA").tobytes()
        map_differences = sum(vram[0x1800+y*32+x] != tiles[y*20+x] or
            vram[0x3800+y*32+x] != attrs[y*20+x] for y in range(18) for x in range(20))
        uploads = []
        for upload in source["uploads"]:
            start, size = upload["sourceOffset"], upload["bytes"]
            target = upload["vramBank"]*8192+upload["vramAddress"]-0x8000
            uploads.append(dict(index=upload["index"], bytes=size,
                                exact=rom[start:start+size] == vram[target:target+size]))
        # OAM DMA at 357A runs before this frame's updater at 3580. Thus live
        # OAM and the current C028 predicate differ by the documented pipeline.
        # Compare source-authored visible and hidden OAM states directly.
        visible = oam[:len(prompt_oam)] == prompt_oam
        hidden = bytearray(prompt_oam)
        hidden[::4] = bytes([0xF0])*9
        assert visible or oam[:len(prompt_oam)] == hidden
        expected = prompt_image if visible else background
        different = sum(native[at:at+4] != expected[at:at+4] for at in range(0,len(native),4))
        bg_different = sum(native[at:at+4] != background[at:at+4] for at in range(0,len(native),4))
        row = dict(capture=stem.name, pngSha256=sha(stem.with_suffix(".png").read_bytes()),
            stateSha256=sha(stem.with_suffix(".State").read_bytes()),
            nativeRgbaSha256=sha(native), sourceRgbaSha256=sha(expected), differentPixels=different,
            backgroundOnlyDifferentPixels=bg_different, promptVisible=visible,
            mapAndAttributeCells=360, mapAndAttributeDifferences=map_differences,
            uploads=uploads, nativeFinalBackgroundPaletteMatchesSource=native_bg==final_palette,
            nativeObjectPaletteMatchesSource=native_obj==palette, nativePromptOamHex=oam[:36].hex(),
            lcdc=io[0x40], scx=io[0x43], scy=io[0x42], key1=io[0x4D],
            currentC023=wram[0x23], currentC028=wram[0x28],
            nativeLineTicks=int.from_bytes(fields["p_->cpu/mem_/lcd_/ppu_/p_.lyCounter/lineTime_"],"little"),
            nativeDoubleSpeed=int.from_bytes(fields["p_->cpu/mem_/lcd_/ppu_/p_.lyCounter/ds_"],"little"))
        assert different == 0 and map_differences == 0 and all(upload["exact"] for upload in uploads)
        assert native_bg == final_palette and native_obj == palette
        assert io[0x40] == 0xC7 and io[0x42] == io[0x43] == 0 and io[0x4D]&0x80
        comparisons.append(row)
    return comparisons


def compare_timing(loop_directory: Path, write_directory: Path) -> dict:
    loop_rows = list(csv.DictReader((loop_directory/"trace.tsv").open(),delimiter="\t"))
    assert len(loop_rows) == CHUNKS
    for index, row in enumerate(loop_rows):
        assert int(row["PC"],16) == 0x35B0 and int(row["E"],16) == index
        assert int(row["SP"],16) == 0x434F+index*32
        assert int(row["bus_C021"],16) == BANK
        assert int(row["bus_FF68"],16)&63 == index%2*32
    states = []
    for index, path in enumerate(sorted(write_directory.glob("watch_*.State"))):
        _, fields = read_fields(path)
        root = "p_->cpu/mem_/lcd_/ppu_/p_."
        values = {name:int.from_bytes(fields[root+name],"little")
                  for name in ("now","lyCounter/time_","lyCounter/lineTime_","lyCounter/ly_","lyCounter/ds_")}
        assert values["lyCounter/lineTime_"] == 912 and values["lyCounter/ds_"] == 1
        assert values["lyCounter/ly_"] == (153 if index<2 else index-2)
        states.append(dict(index=index,state=path.name,stateSha256=sha(path.read_bytes()),nativePpu=values))
    assert len(states) == 8
    manifests = []
    for directory in (loop_directory,write_directory):
        manifest = json.loads((directory/"run.json").read_text(encoding="utf-8-sig"))
        assert manifest["probeCompleted"] and manifest["originalsUnchanged"]
        manifests.append(dict(path=str(directory.relative_to(ROOT)),manifestSha256=sha((directory/"run.json").read_bytes()),
                              completed=manifest["probeCompleted"],originalsUnchanged=manifest["originalsUnchanged"]))
    return dict(runs=manifests, completeLoopHits=len(loop_rows), initialSP=0x434F, finalConsumedSP=0x53CF,
        loopTraceSha256=sha((loop_directory/"trace.tsv").read_bytes()),
        writeStartTraceSha256=sha((write_directory/"trace.tsv").read_bytes()), writeStartStates=states,
        interpretation="Native PPU counter is 153 for the first two half-palette writes, then 0..5; first two halves initialize row0; subsequent chunks update alternating halves for the following row",
        peekCaveat="System Bus FF44/FF41 peeks expose stale backing IO bytes; they are not current computed LY/STAT and are excluded from timing assertions",
        cycleCaveat="Wrapper core_cycles is retained in the original trace; serialized CPU cycleCounter_ can lag inside callbacks. Native PPU fields establish line selection, not cycle-perfect CPU write timestamps")


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--rom",type=Path)
    parser.add_argument("--output",type=Path,default=ROOT/"TestOutput/gbc-thps2-highcolor")
    parser.add_argument("--captures",type=Path,default=ROOT/"TestOutput/gbc-bizhawk/thps2-boot-01")
    parser.add_argument("--loop-timing",type=Path,default=ROOT/"TestOutput/gbc-bizhawk/thps2-highcolor-timing-01")
    parser.add_argument("--write-timing",type=Path,default=ROOT/"TestOutput/gbc-bizhawk/thps2-highcolor-write-start-01")
    args = parser.parse_args()
    rom_path = args.rom or gbc_rom("Tony Hawk's Pro Skater 2 (2000-11, GBC - Final)")
    output = args.output.resolve()
    if output == ROOT/"TestOutput" or not output.is_relative_to(ROOT/"TestOutput"):
        parser.error("Output must be a repository TestOutput child")
    rom = rom_path.read_bytes()
    source, vram, tiles, attrs, obj_palette = load_source(rom)
    background, schedule = render_background(rom,vram,tiles,attrs)
    prompt, prompt_oam = render_prompt(rom,vram,obj_palette)
    with_prompt = composite(background,prompt)
    source["scanlinePaletteSchedule"] = schedule
    source["backgroundRgbaSha256"] = sha(background)
    source["promptLayerRgbaSha256"] = sha(prompt)
    source["backgroundWithPromptRgbaSha256"] = sha(with_prompt)
    source["captureComparisons"] = compare_captures(rom,source,tiles,attrs,obj_palette,background,with_prompt,prompt_oam,args.captures)
    source["timingEvidence"] = compare_timing(args.loop_timing.resolve(),args.write_timing.resolve())
    source["technicalReferences"] = ["https://gbdev.io/pandocs/STAT.html", "https://github.com/gbdev/pandocs/issues/646"]
    source["limitations"] = ["Validated the selected static title and two prompt states; no arbitrary scanline renderer or all-hardware timing equivalence claimed",
        "No fade table is applied by the source palette streamer; transient scene entry/exit remains live state",
        "132 half-palette chunks are a transfer schedule, not132 independent images; all144 raster rows use the explicit schedule"]
    output.mkdir(parents=True,exist_ok=True)
    for name,data in (("title.png",background),("press-start.png",prompt),("title-with-prompt.png",with_prompt)):
        Image.frombytes("RGBA",(WIDTH,HEIGHT),data).save(output/name)
    for name,data in (("tile-map.bin",tiles),("attributes.bin",attrs),
        ("palette-stream.bin",rom[PALETTE_STREAM:PALETTE_STREAM+CHUNKS*CHUNK_BYTES]),("prompt-oam.bin",prompt_oam),
        ("prompt-palette.bin",obj_palette)):
        (output/name).write_bytes(data)
    for upload in source["uploads"]:
        at,size=upload["sourceOffset"],upload["bytes"]
        (output/f"transfer-{upload['index']:03}.bin").write_bytes(rom[at:at+size])
    source["sourceExcerpts"] = []
    for start,end,label in ((0x356A,0x3579,"map-setup-wrapper"),(0x3579,0x35F7,"palette-streamer"),
                            (0x35F7,0x3637,"prompt-updater"),(BASE,BASE+0x5B,"map-setup")):
        lines=[];at=start
        while at<end:
            instruction=gbc_disasm.decode(rom,at);lines.append(instruction.text());at+=instruction.size
        assert at==end
        name=f"{label}.asm.txt";(output/name).write_text("\n".join(lines)+"\n",encoding="utf-8")
        source["sourceExcerpts"].append(dict(file=name,offset=start,bytes=end-start,sha256=sha(rom[start:end])))
    (output/"highcolor.json").write_text(json.dumps(source,indent=2)+"\n",encoding="utf-8")
    print(json.dumps(dict(width=WIDTH,height=HEIGHT,backgroundRgbaSha256=sha(background),
        withPromptRgbaSha256=sha(with_prompt),nativeFrames=len(source["captureComparisons"]),
        exactComparedPixels=sum(WIDTH*HEIGHT for _ in source["captureComparisons"]),
        verifiedPaletteChunks=source["timingEvidence"]["completeLoopHits"],output=str(output))))


if __name__ == "__main__":
    main()

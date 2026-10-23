"""Source census of five THPS1 scrolling backgrounds; gameplay state remains separate."""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path
from gbc_sample_paths import build_dir
import struct

from PIL import Image
import thps12_graphics as graphics
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import gbc_rom  # noqa: E402

ROOT = Path(__file__).resolve().parents[3]
SHA256 = graphics.PROFILES["thps1"]["sha256"]


def sha(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def source(bank: int, address: int, size: int) -> int:
    assert 0 < bank < 64 and 0x4000 <= address <= 0x8000-size
    return bank*16384+address-0x4000


def render(vram: bytes, owners: list[int], tiles: bytes, attrs: bytes, palette: bytes,
           width_tiles: int, height_tiles: int) -> tuple[Image.Image, list[int]]:
    image = Image.new("RGBA", (width_tiles*8, height_tiles*8))
    cache, used = {}, set()
    for cell, (tile, attr) in enumerate(zip(tiles, attrs, strict=True)):
        key = (tile, attr)
        if key not in cache:
            at = (8192 if attr & 8 else 0)+4096+(tile if tile < 128 else tile-256)*16
            assert owners[at] >= 0 and len(set(owners[at:at+16])) == 1
            used.add(owners[at])
            pixels = bytearray()
            for y in range(8):
                sy = 7-y if attr & 64 else y
                lo, hi = vram[at+sy*2:at+sy*2+2]
                for x in range(8):
                    bit = x if attr & 32 else 7-x
                    color = ((lo >> bit)&1) | (((hi >> bit)&1)<<1)
                    word = struct.unpack_from("<H", palette, (attr&7)*8+color*2)[0]
                    pixels.extend([((word>>shift&31)*255+15)//31 for shift in (0,5,10)]+[255])
            cache[key] = Image.frombytes("RGBA", (8,8), bytes(pixels))
        image.paste(cache[key], (cell%width_tiles*8, cell//width_tiles*8))
    return image, sorted(used)


def inspect(rom: bytes, output: Path) -> list[dict]:
    assert sha(rom) == SHA256
    # Source progression 200A stops at4, otherwise increments C446; 211B selects
    # five scripts at2234, 213C maps the same selector through220C to maps1..5.
    assert rom[0x200A:0x2015] == bytes.fromhex("fa46c4fe0428123cea46c4")
    rows = []
    palette_records = graphics.thps1_palettes(rom)["records"]
    for level in range(5):
        map_id = rom[0x220C+level]
        descriptor_offset = 0x1C522+map_id*8
        raw = rom[descriptor_offset:descriptor_offset+8]
        height, width = raw[:2]
        grid_at = source(raw[4], struct.unpack_from("<H",raw,2)[0], width*height)
        grid = rom[grid_at:grid_at+width*height]
        table_address = struct.unpack_from("<H",rom,0x1C5A1+level*2)[0]
        table = source(7,table_address,(max(grid)+1)*3)
        chunks, chunk_data = [], {}
        maximum_metatile = 0
        for chunk_id in sorted(set(grid)):
            at = table+chunk_id*3
            address, bank = struct.unpack_from("<HB",rom,at)
            offset = source(bank,address,512)
            data = rom[offset:offset+512]
            chunk_data[chunk_id] = data
            ids = [data[i] | data[i+256]<<8 for i in range(256)]
            maximum_metatile = max(maximum_metatile,max(ids))
            chunks.append(dict(index=chunk_id,pointerOffset=at,pointerHex=rom[at:at+3].hex(),
                               bank=bank,address=address,romOffset=offset,romEndExclusive=offset+512,
                               bytes=512,sha256=sha(data)))
        dictionary_bytes = (maximum_metatile+1)*8
        dictionary_at = source(raw[7],struct.unpack_from("<H",raw,5)[0],dictionary_bytes)
        dictionary = rom[dictionary_at:dictionary_at+dictionary_bytes]
        tw, th = width*32,height*32
        tiles, attrs = bytearray(tw*th),bytearray(tw*th)
        for cx in range(width):
            for cy in range(height):
                # Native BC is the vertical coordinate and DE is horizontal;
                # 0E16 indexes the outer grid as row*width+column.
                data = chunk_data[grid[cy*width+cx]]
                for i in range(256):
                    metatile = data[i] | data[i+256]<<8
                    for corner in range(4):
                        target = (cy*32+i//16*2+corner//2)*tw+cx*32+i%16*2+corner%2
                        attrs[target],tiles[target] = dictionary[metatile*8+corner*2:metatile*8+corner*2+2]
        # Script callbacks21BE/21D7 load common and four per-level descriptors;
        # final22CA supplies the UI transfer6 after setup. Raw source ownership
        # is retained even when an upload contributes no background pixels.
        transfer_ids = [4,5,15,16]+[i for i in rom[0x21F8+level*4:0x21FC+level*4] if i]+[6]
        vram, owners, transfers = bytearray(16384),[-1]*16384,[]
        for index in transfer_ids:
            transfer = graphics.descriptor(rom,0x1C01C,index)
            assert transfer["source_range_in_rom"]
            at, size = transfer["physical_source"],transfer["count"]*16
            target = transfer["destination_address"]-0x8000+(8192 if transfer["bank_and_flag"]&128 else 0)
            assert 0 <= target <= 16384-size
            vram[target:target+size] = rom[at:at+size]
            owners[target:target+size] = [index]*size
            transfers.append(transfer)
        palette_id = rom[0x2211+level*2]
        raw_palette = bytes.fromhex(palette_records[palette_id]["source_hex"])
        # Full-brightness native fade/repack path471A..4790. SWAP;SLA at4770
        # moves green bit4 into red bit1 before OR C. Preserve this source
        # behavior, distinct from direct-copy palettes selected with C bit7.
        assert rom[0x10770:0x10775] == bytes.fromhex("cb37cb27b1")
        palette = b"".join(struct.pack("<H", word | ((word >> 8) & 2))
                           for (word,) in struct.iter_unpack("<H", raw_palette))
        image, used = render(vram,owners,tiles,attrs,palette,tw,th)
        directory = output/f"level_{level:02d}"
        directory.mkdir(parents=True,exist_ok=True)
        image.save(directory/"background.png")
        for name,data in (("grid.bin",grid),("tiles.bin",tiles),("attributes.bin",attrs),
                          ("metatile-prefix.bin",dictionary),("palette.bin",palette),("palette.raw.bin",raw_palette)):
            (directory/name).write_bytes(data)
        rows.append(dict(levelIndex=level,mapIndex=map_id,descriptorOffset=descriptor_offset,
                         descriptorHex=raw.hex(),width=image.width,height=image.height,
                         gridBank=raw[4],gridAddress=struct.unpack_from("<H",raw,2)[0],
                         gridOffset=grid_at,gridEndExclusive=grid_at+len(grid),gridBytes=len(grid),gridSha256=sha(grid),gridOrder="y*width+x",
                         chunkTableSelectorOffset=0x1C5A1+level*2,chunkTableBank=7,chunkTableAddress=table_address,
                         chunkTableOffset=table,chunkTablePrefixBytes=(max(grid)+1)*3,
                         chunkTablePrefixSha256=sha(rom[table:table+(max(grid)+1)*3]),chunks=chunks,
                         dictionaryBank=raw[7],dictionaryAddress=struct.unpack_from("<H",raw,5)[0],
                         dictionaryOffset=dictionary_at,dictionaryPrefixBytes=dictionary_bytes,
                         dictionaryEndExclusive=dictionary_at+dictionary_bytes,dictionarySha256=sha(dictionary),
                         tilesSha256=sha(tiles),attributesSha256=sha(attrs),rgbaSha256=sha(image.tobytes()),
                         paletteIndex=palette_id,palette=palette_records[palette_id],effectivePaletteSha256=sha(palette),
                         palettePolicy="Native full-brightness fade/repack path471A..4790; green bit4 also sets red bit1 at4770; raw ROM palette retained separately",
                         orderedTransfers=transfers,referencedTransfers=used,
                         scriptPointerOffset=0x2234+level*2,
                         scriptOffset=struct.unpack_from("<H",rom,0x2234+level*2)[0]))
    return rows


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output",type=Path,default=ROOT/"TestOutput/gbc-thps1-levels")
    parser.add_argument("--rom",type=Path)
    args = parser.parse_args()
    args.rom = args.rom or gbc_rom("Tony Hawk's Pro Skater (2000-3, GBC - Final)")
    args.output=args.output.resolve()
    if args.output == ROOT/"TestOutput" or not args.output.is_relative_to(ROOT/"TestOutput"):
        parser.error("Output must be a child of repository TestOutput")
    path = args.rom
    rom = path.read_bytes()
    rows = inspect(rom,args.output)
    report = dict(sourceSha256=SHA256,scope="Source-derived initial scrolling backgrounds; separate native evidence retained by validate_thps1_levels.py; no object/collision/movement claim",levels=rows)
    args.output.mkdir(parents=True,exist_ok=True)
    (args.output/"levels.json").write_text(json.dumps(report,indent=2)+"\n")
    print(json.dumps([dict(level=row["levelIndex"],map=row["mapIndex"],width=row["width"],height=row["height"],
                           chunks=len(row["chunks"]),referencedTransfers=row["referencedTransfers"],rgbaSha256=row["rgbaSha256"])
                      for row in rows],indent=2))


if __name__ == "__main__":
    main()

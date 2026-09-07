"""ROM-derived THPS3 high-color backgrounds and independent native comparisons.

The 1E90 route owns three 16-byte records, separate from the nine 0D08 records.
No emulator data is substituted into source rendering.
"""
from __future__ import annotations

import argparse
import csv
import hashlib
import json
from pathlib import Path

from PIL import Image
from extract_bizhawk_state import read_fields
from thps3_graphics_reference import tokens, sentinel, gb
from thps3_static_census import SHA, excerpt

WIDTH, HEIGHT = 160, 144
EXTENTS = (2048, 3712, 360, 360, 4608)


def sha(data):
    return hashlib.sha256(data).hexdigest()


def word(data, at):
    return int.from_bytes(data[at:at+2], 'little')


def load(rom):
    if len(rom) != 1048576 or sha(rom) != SHA:
        raise ValueError('Requires the verified THPS3 cartridge')
    assert rom[0x1E9F:0x1EA2] == bytes.fromhex('011021')
    assert rom[0x1F0B:0x1F10] == bytes.fromhex('31e5c90e7f')
    assert rom[0x1F16:0x1F18] == bytes.fromhex('0e8e')
    assert rom[0x1F5C:0x1F61] == bytes.fromhex('f044b920c3')
    records, all_decoded = [], []
    for index in range(3):
        at = 0x2110 + index*16
        raw = rom[at:at+16]
        assert raw[15] == 0
        streams, decoded = [], []
        for slot, size in enumerate(EXTENTS):
            bank, address = raw[slot*3], word(raw, slot*3+1)
            offset = gb.rom_offset(bank, address)
            source = rom[offset:(bank+1)*16384]
            data, stored, _ = tokens(source, size)
            assert (data, stored) == sentinel(source, size)
            assert len(data) == size
            decoded.append(data)
            streams.append(dict(slot=slot,bank=bank,address=address,romOffset=offset,
                storedBytes=stored,decodedBytes=size,storedSha256=sha(source[:stored]),decodedSha256=sha(data)))
        records.append(dict(index=index,name=f'highcolor_{index:02}',descriptorOffset=at,
            descriptorHex=raw.hex(),streams=streams,width=WIDTH,height=HEIGHT,
            consumedPaletteChunks=129 if index==0 else 144,
            selectorEvidence=('Natural title caller 1:4CB7 with C=0' if index==0 else
                'Literal A=1 at 1:4DF2 through 1:4E13' if index==1 else
                'Source table record; natural selector caller not yet located')))
        all_decoded.append(decoded)
    return records, all_decoded


def vram_image(decoded):
    vram = bytearray(16384)
    owners = bytearray(16384)
    for slot, start, end, target in ((0,0,2048,0x800),(1,0,2048,0x1000),(1,2048,3712,0x2800)):
        data = decoded[slot][start:end]
        vram[target:target+len(data)] = data
        owners[target:target+len(data)] = bytes([1])*len(data)
    for tile, attr in zip(decoded[2], decoded[3]):
        at = (attr>>3&1)*8192+4096+(tile-256 if tile>=128 else tile)*16
        assert all(owners[at:at+16]) and len(owners[at:at+16])==16
    return bytes(vram)


def render(index, decoded):
    vram = vram_image(decoded)
    pixels, schedule = bytearray(WIDTH*HEIGHT*4), []
    last_even, last_odd = (128,127) if index==0 else (142,143)
    for y in range(HEIGHT):
        even, odd = min(last_even,2*((y+1)//2)), min(last_odd,2*(y//2)+1)
        palette = bytearray(decoded[4][even*32:even*32+32]+decoded[4][odd*32:odd*32+32])
        # 2093 resets palette0 to white after the image portion. Its separate
        # blinking map-row overlay is excluded from the authored background.
        if index==0 and y>=129:
            palette[:8] = b'\xff\x7f'*4
        schedule.append(dict(y=y,firstHalfChunk=even,secondHalfChunk=odd,
            palette0White=index==0 and y>=129))
        for x in range(WIDTH):
            cell=y//8*20+x//8
            tile,attr=decoded[2][cell],decoded[3][cell]
            sy=7-y%8 if attr&64 else y%8
            bit=x%8 if attr&32 else 7-x%8
            at=(attr>>3&1)*8192+4096+(tile-256 if tile>=128 else tile)*16+sy*2
            color=(vram[at]>>bit&1)|(vram[at+1]>>bit&1)<<1
            raw=word(palette,(attr&7)*8+color*2)
            rgba=bytes([((raw>>shift&31)*255+15)//31 for shift in (0,5,10)]+[255])
            p=(y*WIDTH+x)*4; pixels[p:p+4]=rgba
    return bytes(pixels),schedule


def prompt_source(rom):
    at=gb.rom_offset(0x2D,0x60EE)
    data,stored,_=tokens(rom[at:0x2E*16384],320)
    assert (data,stored)==sentinel(rom[at:0x2E*16384],320) and len(data)==320
    return dict(bank=0x2D,address=0x60EE,romOffset=at,storedBytes=stored,decodedBytes=len(data),
        storedSha256=sha(rom[at:at+stored]),decodedSha256=sha(data),
        paletteOffset=0x2100,paletteBytes=16,paletteSha256=sha(rom[0x2100:0x2110]),
        consumerOffset=0x2093,visibleRows=list(range(129,136)),
        status='Separate blinked background-map row, no OAM sprites'),data


def with_prompt(rom,pixels,tiles):
    result=bytearray(pixels)
    for y in range(129,136):
        for x in range(WIDTH):
            at=x//8*16+(y%8)*2;bit=7-x%8
            color=(tiles[at]>>bit&1)|(tiles[at+1]>>bit&1)<<1
            raw=word(rom,0x2100+color*2)
            p=(y*WIDTH+x)*4
            result[p:p+4]=bytes([((raw>>shift&31)*255+15)//31 for shift in (0,5,10)]+[255])
    return bytes(result)


def compare(rom,index, decoded, pixels, directory):
    run=json.loads((directory/'run.json').read_text())
    assert run['probeCompleted'] and run['originalsUnchanged'] and run['highColorSelector']==index
    loaded=(directory/'loaded_vram.bin').read_bytes()
    expected=vram_image(decoded)
    for begin,size in ((0x800,2048),(0x1000,2048),(0x2800,1664)):
        assert loaded[begin:begin+size]==expected[begin:begin+size]
    for plane,base in ((2,0x1800),(3,0x3800)):
        assert bytes(loaded[base+y*32+x] for y in range(18) for x in range(20))==decoded[plane]
    assert (directory/'loaded_palette-stream.bin').read_bytes()==decoded[4]
    rows=list(csv.DictReader((directory/'palette.tsv').open(),delimiter='\t'))
    assert len(rows)==(129 if index==0 else 144)
    for n,row in enumerate(rows):
        assert int(row['chunk'])==n and int(row['SP'],16)==0xC9E5+n*32
        assert int(row['C'],16)==(127 if index==0 else 142)
        assert int(row['BGPI_bus'],16)&63==n%2*32
    native_lines=[]
    for n in range(8):
        _,fields=read_fields(directory/f'write_{n:02}.State')
        line=int.from_bytes(fields['p_->cpu/mem_/lcd_/ppu_/p_.lyCounter/ly_'],'little')
        assert line==(153 if n<2 else n-2)
        assert int.from_bytes(fields['p_->cpu/sp'],'little')==0xC9E7+n*32
        if n>=2:
            even=(n-1)//2*2;odd=(n-2)//2*2+1
            assert fields['p_->cpu/mem_/lcd_/bgpData_']==decoded[4][even*32:even*32+32]+decoded[4][odd*32:odd*32+32]
        native_lines.append(line)
    comparisons=[]
    for frame in (720,840,960):
        path=directory/f'frame_{frame:06}.png'
        with Image.open(path) as image:
            assert image.size==(WIDTH,HEIGHT)
            native=image.convert('RGBA').tobytes()
        differences=[p//4 for p in range(0,len(pixels),4) if pixels[p:p+4]!=native[p:p+4]]
        prompt_visible=False
        if index==0:
            _,tiles=prompt_source(rom)
            assert loaded[0x3000:0x3140]==tiles
            assert loaded[0x1E00:0x1E14]==bytes(range(20))
            assert loaded[0x3E00:0x3E14]==b'\x08'*20
            # Captured HRAM is after 2093 increments FFA6, so compare its
            # previous byte to the source bit4 predicate.
            counter=(directory/f'frame_{frame:06}_hram.bin').read_bytes()[0x26]
            prompt_visible=bool((counter-1)&0x10)
            assert native==(with_prompt(rom,pixels,tiles) if prompt_visible else pixels)
        else:
            assert not differences
        comparisons.append(dict(frame=frame,pixelDifferences=len(differences),
            differingRows=sorted(set(p//WIDTH for p in differences)),
            promptVisible=prompt_visible,verifiedCompositePixels=WIDTH*HEIGHT,
            sourceRgbaSha256=sha(pixels),nativeRgbaSha256=sha(native)))
    return dict(index=index,sourceDirectory=str(directory),loadedBytes=5760+720+4608,
        paletteChunks=len(rows),nativePrewriteLines=native_lines,frames=comparisons)


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('rom')
    parser.add_argument('--output',type=Path,required=True)
    parser.add_argument('--native-root',type=Path)
    parser.add_argument('--golden',type=Path)
    args=parser.parse_args()
    rom,member=gb.load(args.rom)
    records,all_decoded=load(rom)
    out=args.output;out.mkdir(parents=True,exist_ok=True)
    native=[]
    for record,decoded in zip(records,all_decoded):
        index=record['index'];pixels,schedule=render(index,decoded)
        record.update(rgbaSha256=sha(pixels),scanlines=schedule)
        Image.frombytes('RGBA',(WIDTH,HEIGHT),pixels).save(out/f'highcolor_{index:02}.png')
        for stream,data in zip(record['streams'],decoded):
            (out/f'highcolor_{index:02}_stream_{stream["slot"]}.bin').write_bytes(data)
        if args.native_root:
            native.append(compare(rom,index,decoded,pixels,args.native_root/f'thps3-highcolor-{index}-01'))
    prompt,tiles=prompt_source(rom)
    (out/'prompt-tiles.bin').write_bytes(tiles)
    report=dict(schemaVersion=1,romSha256=SHA,member=member,bitmaps=records,prompt=prompt,native=native)
    (out/'reference.json').write_text(json.dumps(report,indent=2)+'\n')
    if args.golden:
        if len(native)!=3: raise ValueError('Golden requires all three retained native comparisons')
        args.golden.write_text(json.dumps(report,indent=2)+'\n')
    for name,start,end in (('loader',0x1E90,0x1F91),('helpers',0x2021,0x2100),('callers',0x4DEF,0x4E31)):
        (out/f'{name}.txt').write_text(excerpt(rom,start,end))
    print(json.dumps(dict(bitmaps=len(records),native=native),indent=2))


if __name__=='__main__':
    main()

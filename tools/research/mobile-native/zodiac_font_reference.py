#!/usr/bin/env python3
"""Source-bound reference for the six THSL Zodiac font/icon members.

Reads original archive bytes and exact verified ARM code. Never executes the
game. Preserves both compressed streams, every metadata byte, every glyph index,
native advance transformation, five explicit text palettes and all 18 icons.
"""
import argparse
import collections
import hashlib
import json
from pathlib import Path
import struct

import capstone
from PIL import Image, ImageDraw

from inspect_zodiac_lvc import zodiac_contents
from inspect_zodiac_native import arm_resource, ARM_SHA


EXPECTED = {
    'licensefont.fnt': '20b1ea1dd1dda308f0f44aa0ff1ca35af121af31c3eccc91fb063d6aaf4ae39a',
    'monofont.fnt': 'cecb64f40788ff63f1bf4597c7e5b1c50c131848b394a47710c63d928422465c',
    'smallfont.fnt': '81d0bcb74401f0a006209e2f6fe66328f99d80dc15ba8f0166b92a344a67a60f',
    'tinyfont.fnt': 'c3cb4a878008019e8457404a3a9a3ab7fc36922fd0306c7f6b00a278482214a6',
    'uifont.fnt': '43ee35f8933e08895a9611f689e2dd35ed014d71d767ebefd220de7e75fc9a45',
    'icons.fnt': 'b2825f17d089fb0c734c3cd2d13a96f920565accb33cd3d32f2b7476b944c896',
}


def sha(raw): return hashlib.sha256(raw).hexdigest()
def word(raw, at): return struct.unpack_from('<I', raw, at)[0]


def rle40(raw):
    """ARM 14F0: repeats use count&127, literals use count+1, final run clips."""
    assert len(raw) >= 4 and raw[0] == 0x40
    size = word(raw, 0) >> 8
    assert 0 < size <= 16 * 1024 * 1024
    position = 4; output = bytearray(); tokens = []
    while len(output) < size:
        at = position; assert position < len(raw)
        opcode = raw[position]; position += 1
        declared = opcode & 127 if opcode & 128 else opcode + 1
        count = min(declared, size - len(output)); start = len(output)
        if opcode & 128:
            assert position < len(raw)
            value = raw[position]; position += 1; output.extend(bytes([value]) * count)
        else:
            assert count <= len(raw) - position
            output.extend(raw[position:position+count]); position += count
        tokens.append(dict(offset=at, opcode=opcode, inputBytes=position-at,
            outputOffset=start, declaredCount=declared, writtenCount=count))
    assert position == len(raw), (position, len(raw))
    # Independent token replay keeps original operands and literal boundaries;
    # no re-encoding or normalization silently repairs a source stream.
    replay = bytearray()
    for token in tokens:
        at = token['offset']; count = token['writtenCount']
        if token['opcode'] & 128:
            for _ in range(count): replay.append(raw[at+1])
        else:
            for i in range(count): replay.append(raw[at+1+i])
    assert replay == output
    return bytes(output), dict(storedLength=len(raw), decodedLength=size, sha256=sha(raw),
        decodedSha256=sha(output), tokens=tokens)


def rgb565(value, transparent=False):
    r, g, b = value >> 11 & 31, value >> 5 & 63, value & 31
    return (0,0,0,0) if transparent else (r << 3 | r >> 2, g << 2 | g >> 4, b << 3 | b >> 2, 255)


def native_palette(value):
    # Exact ARM7CC10 conversion: source red occupies bits0..4, not framebuffer
    # bits11..15. In the six-bit output green field the low bit remains zero.
    return (value & 31) << 11 | (value >> 5 & 31) << 6 | value >> 10 & 31


def decode_indices(raw, width, height):
    assert len(raw) == width * height // 2 and width % 2 == 0
    packed = bytes(nibble for value in raw for nibble in (value & 15, value >> 4))
    # Match ARM7AE(D8/F14)'s independent row/column nibble addressing.
    reference = bytearray(width * height)
    for y in range(height):
        for x in range(width):
            byte = raw[y * (width // 2) + x // 2]
            reference[y*width+x] = byte >> 4 if x & 1 else byte & 15
    assert packed == reference
    return packed


def source_proofs(arm, output):
    ranges = [
        ('font-constructor', 0x85654, 0x85698, True),
        ('glyph-and-icon-draw', 0x85b38, 0x85cb4, True),
        ('font-loader', 0x863d4, 0x865dc, True),
        ('icon-map-and-loader', 0x865dc, 0x866c8, True),
        ('font-style-markup', 0x861e0, 0x86294, True),
        ('decompression-dispatch', 0x8e4c8, 0x8e62e, True),
        ('rle40', 0x14f0, 0x15fc, False),
        ('icon-and-glyph-submit', 0x7848c, 0x78618, False),
        ('queue-and-palette', 0x78640, 0x78e90, False),
        ('indexed-and-direct-pixels', 0x7aaf8, 0x7b25c, False),
        ('palette-convert', 0x7cc10, 0x7cc34, False),
        ('level-palette-load', 0x55a4, 0x55e8, False),
        ('palette-copy', 0x2e14, 0x2e90, False),
    ]
    proofs = []
    for name, start, end, thumb in ranges:
        decoder = capstone.Cs(capstone.CS_ARCH_ARM, capstone.CS_MODE_THUMB if thumb else capstone.CS_MODE_ARM)
        decoder.skipdata = True
        rows = [f'{i.address:08x} {i.mnemonic} {i.op_str}' for i in decoder.disasm(arm[start:end], start)]
        (output/(name+'.txt')).write_text('\n'.join(rows)+'\n')
        proofs.append(dict(name=name, offset=start, length=end-start, thumb=thumb, sha256=sha(arm[start:end])))
    decoder = capstone.Cs(capstone.CS_ARCH_ARM, capstone.CS_MODE_ARM)
    veneers = []
    for at, target in [(0x8e660,0x14f0),(0x85ca8,0x7848c),(0x85cb0,0x78548),
        (0x865c8,0x5e074),(0x865d0,0x5d698)]:
        instruction = next(decoder.disasm(arm[at:at+4], at))
        assert instruction.mnemonic == 'b' and instruction.op_str == f'#{target:#x}'
        veneers.append(dict(offset=at,target=target,rawHex=arm[at:at+4].hex()))
    return proofs, veneers


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--catalog', type=Path, default=Path('Sample/Builds/mobile-catalog.json'))
    parser.add_argument('--output', type=Path, default=Path('output/mobile-zodiac-font-research'))
    args = parser.parse_args(); args.output.mkdir(parents=True, exist_ok=True)
    contents = zodiac_contents(args.catalog); prc_path = next(contents.rglob('*.prc')); archive_path = next(contents.rglob('THSL.dat'))
    before = {str(path):sha(path.read_bytes()) for path in (prc_path,archive_path)}
    arm, arm_offset, arm_stored = arm_resource(prc_path.read_bytes()); assert sha(arm) == ARM_SHA
    archive = archive_path.read_bytes(); members = {}
    for index in range(word(archive,0)):
        name, opaque, at, length = struct.unpack_from('<64sIII',archive,4+index*76)
        name = name.split(b'\0')[0].decode('ascii'); basename = name.rsplit('\\')[-1]
        if basename.lower() not in EXPECTED: continue
        assert 0 <= at <= len(archive) and 0 <= length <= len(archive)-at and basename.lower() not in members
        raw = archive[at:at+length]; assert sha(raw) == EXPECTED[basename.lower()]
        members[basename.lower()] = (raw,dict(name=name,tableIndex=index,tableOffset=4+index*76,
            opaque=opaque,offset=at,length=length,sha256=sha(raw)))
    assert set(members) == set(EXPECTED)
    proofs, veneers = source_proofs(arm,args.output)
    assert word(arm,0x57b8) == 0xa39d0 and word(arm,0x865a8) == 0x186ed4
    assert word(arm,0x865b8) == 0x108 and word(arm,0x865bc) == 256
    assert word(arm,0x86648) == 0x186e84 and word(arm,0x86650) == 0x186efc
    level_palettes = [word(arm,0xa39d0+level*60+48) for level in range(9)]
    assert level_palettes == [0x92198]*9
    all_colors = struct.unpack_from('<160H',arm,0x92198)
    palettes = []
    for index in range(5):
        raw = all_colors[index*16:index*16+16]; framebuffer = [native_palette(v) for v in raw]
        colors = [rgb565(value, pixel == 0) for pixel,value in enumerate(framebuffer)]
        assert all(value & 32 == 0 for value in framebuffer)
        palettes.append(dict(index=index,offset=0x92198+index*32,rawRgb555=list(raw),rgb565=framebuffer,rgba=colors))
    icon_family = list(struct.unpack_from('<10I',arm,0x186e84)); assert set(icon_family)=={0,2}
    mappings = []
    for family in (0,2):
        codes = list(struct.unpack_from('<15I',arm,0x186efc+family*60))
        indices = list(struct.unpack_from('<15I',arm,0x186efc+(family+1)*60))
        assert all(index < 18 for index in indices)
        mappings.append(dict(family=family,offset=0x186efc+family*60,
            entries=[dict(code=code,icon=index) for code,index in zip(codes,indices)]))
    selectors = []
    for index in range(10):
        at = word(arm,0x186ed4+index*4); end = arm.index(0,at)
        path = arm[at:end].decode('ascii'); name = path.rsplit('\\')[-1].lower(); assert name in EXPECTED
        selectors.append(dict(index=index,pathOffset=at,path=path,name=name,iconMappingFamily=icon_family[index]))
    fonts=[];counts=collections.Counter()
    for name,(raw,member) in sorted(members.items()):
        if name=='icons.fnt':continue
        split=word(raw,0);assert 8 <= split < len(raw)-4
        metadata,first=rle40(raw[4:split]);pixels,second=rle40(raw[split:])
        assert len(metadata)==520
        stride,glyph_count,width,height=metadata[:4]
        assert (stride,width,height)==(128,16,16) and len(pixels)==glyph_count*stride
        lookup=list(metadata[8:264]);advances=list(metadata[264:520]);assert max(lookup)<glyph_count
        native_advances=[min((value>>1)&127,8) for value in advances]
        directory=args.output/name;directory.mkdir(exist_ok=True)
        (directory/'metadata.bin').write_bytes(metadata);(directory/'pixels.bin').write_bytes(pixels)
        glyphs=[];contact=Image.new('RGBA',(16*24,((glyph_count+15)//16)*36),(40,40,40,255));labels=ImageDraw.Draw(contact)
        for glyph in range(glyph_count):
            at=glyph*stride;encoded=pixels[at:at+stride];indices=decode_indices(encoded,width,height)
            rgba_hashes=[]
            for palette in palettes:
                image=Image.frombytes('RGBA',(width,height),bytes(channel for index in indices for channel in palette['rgba'][index]))
                target=directory/f"palette_{palette['index']}";target.mkdir(exist_ok=True)
                image.save(target/f'glyph_{glyph:03d}.png');rgba_hashes.append(sha(image.tobytes()))
                if palette['index']==0:
                    x,y=glyph%16*24,glyph//16*36;contact.alpha_composite(image,(x,y));labels.text((x,y+17),str(glyph),fill='white')
            glyphs.append(dict(index=glyph,decodedOffset=at,encodedLength=stride,width=width,height=height,
                encodedSha256=sha(encoded),indicesSha256=sha(indices),codes=[code for code,value in enumerate(lookup) if value==glyph],
                paletteRgbaSha256=rgba_hashes))
        contact.save(directory/'glyphs.png')
        fonts.append(dict(member=member,secondStreamOffset=split,streams=[dict(offset=4,**first),dict(offset=split,**second)],
            headerHex=metadata[:8].hex(),glyphStride=stride,glyphCount=glyph_count,width=width,height=height,
            opaqueHeaderTailHex=metadata[4:8].hex(),characterMap=lookup,rawAdvances=advances,nativeAdvances=native_advances,
            nativeSpaceAdvance=native_advances[32]>>1,glyphs=glyphs))
        counts.update(fonts=1,physicalGlyphs=glyph_count,paletteGlyphImages=glyph_count*len(palettes),
            glyphPixels=glyph_count*width*height,paletteGlyphPixels=glyph_count*width*height*len(palettes),
            compressedBytes=len(raw),metadataBytes=len(metadata),decodedPixelBytes=len(pixels))
        print(name,glyph_count,'glyphs',len(raw),'source bytes, both streams exact',flush=True)
    raw,member=members['icons.fnt'];assert len(raw)==18*16*16*2
    icons=[];directory=args.output/'icons';directory.mkdir(exist_ok=True)
    contact=Image.new('RGBA',(6*48,3*48),(40,40,40,255));labels=ImageDraw.Draw(contact)
    for index in range(18):
        at=index*512;words=struct.unpack_from('<256H',raw,at)
        image=Image.frombytes('RGBA',(16,16),bytes(channel for value in words for channel in rgb565(value,value==0xf81f)))
        image.save(directory/f'icon_{index:02d}.png');x,y=index%6*48,index//6*48
        contact.alpha_composite(image,(x,y));labels.text((x,y+19),str(index),fill='white')
        icons.append(dict(index=index,offset=at,length=512,width=16,height=16,
            sha256=sha(raw[at:at+512]),rgbaSha256=sha(image.tobytes()),transparentPixels=sum(v==0xf81f for v in words)))
    contact.save(directory/'icons.png');counts.update(icons=18,iconPixels=18*256,sourceBytes=sum(len(raw) for raw,member in members.values()))
    after={str(path):sha(path.read_bytes()) for path in (prc_path,archive_path)};assert before==after
    result=dict(schemaVersion=1,armSha256=ARM_SHA,prcPath=str(prc_path),armCompressedOffset=arm_offset,
        armCompressedLength=arm_stored,archivePath=str(archive_path),originalHashes=before,counts=dict(counts),proofs=proofs,
        veneers=veneers,fontSelectors=selectors,iconMappings=mappings,levelPaletteOffsets=level_palettes,textPalettes=palettes,
        fonts=fonts,iconMember=member,icons=icons,
        limits=["Only the six supplied THSL members and exact ARM revision are covered.",
            "Metadata bytes4..7 are retained opaque; character codes are raw byte mappings, not inferred Unicode.",
            "Five explicit text style palettes are exported; arbitrary gameplay palette replacement is not simulated.",
            "16x16 source glyph/icon images preserve their original raster; native text coordinates and pen advances use the engine's separate logical coordinate scale."])
    (args.output/'reference.json').write_text(json.dumps(result,indent=2)+'\n')
    print(json.dumps(result['counts'],indent=2))


if __name__=='__main__':main()

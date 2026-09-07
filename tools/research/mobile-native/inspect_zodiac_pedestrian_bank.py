#!/usr/bin/env python3
"""Static source-bound census of Zodiac's separate pedestrian sprite bank.

The literal native relocation loops select the tables and their lengths. Every
bank byte is accounted for without scanning for a plausible sprite signature.
Palette ownership, frame selection and scene placement remain separate work.
"""
import argparse
from collections import Counter
import hashlib
import json
from pathlib import Path
import struct

import capstone
from inspect_zodiac_lvc import zodiac_contents, lvc_members, decode_lvc
from inspect_zodiac_native import arm_resource, ARM_SHA


BANK_SHA = '4e90aa6733d9710af9dfb4b1220400bd6e88a6d1e5536dbced607c53fd33660f'


def sha(raw):
    return hashlib.sha256(raw).hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--catalog', type=Path, default=Path('Sample/Builds/mobile-catalog.json'))
    parser.add_argument('--output', type=Path, default=Path('output/mobile-zodiac-pedestrian-bank'))
    args = parser.parse_args()
    contents = zodiac_contents(args.catalog)
    arm, _, _ = arm_resource(next(contents.rglob('*.prc')).read_bytes())
    assert sha(arm) == ARM_SHA
    bank = next(decode_lvc(raw)[0] for name, _, raw in lvc_members(contents) if name == 'peddata.lvc')
    assert sha(bank) == BANK_SHA
    word = lambda at: struct.unpack_from('<I', arm, at)[0]
    assert arm[word(0x62c28):word(0x62c28)+41] == b'\\PALM\\Programs\\TonyHawk-THSL\\peddata.bin\x00'
    tables=[]
    for address in range(0x62368,0x62c20,0x48):
        # MOV r6,#count; the repeated loop loads each word, adds the loaded
        # peddata allocation base, and writes the rebased word to the same table.
        instruction=word(address)
        assert instruction & 0xffffff00 == 0xe3a06000
        count=instruction & 255
        load=address+16; instruction=word(load)
        assert instruction & 0xfffff000 == 0xe59f0000
        literal=load+8+(instruction & 4095); table=word(literal)
        offsets=list(struct.unpack_from('<'+'I'*count,arm,table))
        assert all(0 <= offset < len(bank) for offset in offsets)
        tables.append(dict(index=len(tables),loaderOffset=address,loaderSha256=sha(arm[address:address+0x48]),
                           literalOffset=literal,tableOffset=table,tableBytes=arm[table:table+count*4].hex(),frameOffsets=offsets))
    starts=sorted({offset for table in tables for offset in table['frameOffsets']})
    assert starts[0] == 0
    frames=[]; shapes=Counter(); tile_count=0; component_count=0
    for index,start in enumerate(starts):
        end=starts[index+1] if index+1<len(starts) else len(bank)
        header=bank[start:start+8]; tiles=header[2]; count=header[3]
        assert end-start == 8+count*8+tiles*32
        records=[]; pixel_start=start+8+count*8; consumed=0
        for component in range(count):
            at=start+8+component*8; raw=bank[at:at+8]
            width,height,size,order=raw[:4]; attr0,attr1=struct.unpack_from('<HH',raw,4)
            assert width*height == size and order == count-component-1
            shape,dimension=attr0>>14,attr1>>14
            shapes[(shape,dimension,width,height)]+=1
            # The native packed dimensions redundantly match all observed
            # GBA-style shape/size fields; these alone do not prove placement.
            expected={0:((1,1),(2,2),(4,4),(8,8)),1:((2,1),(4,1),(4,2),(8,4)),
                      2:((1,2),(1,4),(2,4),(4,8))}[shape][dimension]
            assert (width,height) == expected
            pixel_offset=pixel_start+consumed*32
            records.append(dict(index=component,offset=at,rawHex=raw.hex(),tileWidth=width,tileHeight=height,
                                tiles=size,storedOrder=order,packedAttribute0=attr0,packedAttribute1=attr1,
                                tileOffset=pixel_offset,tileSha256=sha(bank[pixel_offset:pixel_offset+size*32])))
            consumed+=size
        assert consumed == tiles
        tile_count+=tiles;component_count+=count
        frames.append(dict(index=index,offset=start,length=end-start,sha256=sha(bank[start:end]),headerHex=header.hex(),
                           dimensionBytes=list(header[:2]),tileCount=tiles,componentCount=count,
                           opaqueHeaderWord=struct.unpack_from('<I',header,4)[0],components=records))
    assert len(tables)==31 and len(starts)==583 and sum(len(t['frameOffsets']) for t in tables)==934
    assert sum(frame['length'] for frame in frames)==len(bank)
    report=dict(armSha256=ARM_SHA,bankSha256=BANK_SHA,bankBytes=len(bank),tables=tables,frames=frames,
                counts=dict(tables=len(tables),frameReferences=934,physicalFrames=len(frames),components=component_count,tiles=tile_count),
                shapes=[dict(shape=s,size=d,tileWidth=w,tileHeight=h,count=n) for (s,d,w,h),n in sorted(shapes.items())],
                limitations='Bank structure and native frame-table routing only; palette ownership, frame cadence, component painter order and scene placement remain unimplemented')
    args.output.mkdir(parents=True,exist_ok=True)
    (args.output/'census.json').write_text(json.dumps(report,indent=2)+'\n',encoding='utf-8')
    decoder=capstone.Cs(capstone.CS_ARCH_ARM,capstone.CS_MODE_ARM)
    (args.output/'loader.txt').write_text('\n'.join(f'{i.address:08x} {i.mnemonic} {i.op_str}'
        for i in decoder.disasm(arm[0x62318:0x62c28],0x62318))+'\n',encoding='utf-8')
    print(json.dumps(dict(report['counts'],bankBytes=len(bank),report=str(args.output/'census.json')),indent=2))


if __name__=='__main__':
    main()

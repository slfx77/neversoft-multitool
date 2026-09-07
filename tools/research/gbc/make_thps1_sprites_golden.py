"""Create independent source/native-backed THPS1 isolated-frame golden hashes."""
from __future__ import annotations

import argparse
import json
from pathlib import Path
import struct

from thps1_sprites import GROUP_TABLES, ROM_PATH, ROOT, SHA256, dynamic_art, frame, graphics, sha, source, u16
from validate_thps1_sprites import repack


def render(rom: bytes, record: dict, art: dict, raw_palette: bytes, palette_add: int,
           *, flip_x: bool = False, flip_y: bool = False) -> tuple[bytes, dict]:
    pieces=record['pieces']
    xs=[-8-piece['xOffset'] if flip_x else piece['xOffset'] for piece in pieces]
    ys=[-16-piece['yOffset'] if flip_y else piece['yOffset'] for piece in pieces]
    min_x,min_y=min(xs),min(ys);width=max(xs)-min_x+8;height=max(ys)-min_y+16
    canvas=bytearray(width*height*4)
    for piece,x0,y0 in zip(pieces,xs,ys):
        flags=(((piece['flagsXor']^(32 if flip_x else 0)^(64 if flip_y else 0))|piece['attributesOr'])+palette_add)&255
        tile_offset=(8192 if flags&8 else 0)+(piece['tileOffset']&254)*16-art['vramBank']*8192-art['vramOffset']
        assert 0<=tile_offset<=art['source']['bytes']-32
        at=art['source']['romOffset']+tile_offset
        for y in range(16):
            sy=15-y if flags&64 else y
            low,high=rom[at+sy*2:at+sy*2+2]
            for x in range(8):
                shift=x if flags&32 else 7-x
                color=(low>>shift&1)|(high>>shift&1)<<1
                pos=((y0-min_y+y)*width+x0-min_x+x)*4
                if not color or canvas[pos+3]:continue
                word=u16(raw_palette,(flags&7)*8+color*2)
                canvas[pos:pos+4]=bytes([((word>>n&31)*255+15)//31 for n in (0,5,10)]+[255])
    return bytes(canvas),dict(width=width,height=height,minimumOamOffsetX=min_x,minimumOamOffsetY=min_y,
        pixelOriginOffsetX=min_x-8,pixelOriginOffsetY=min_y-16,objectAnchorX=8-min_x,objectAnchorY=16-min_y)


def contexts(rom: bytes) -> list[dict]:
    result=[]
    for mode in range(4):
        group=4 if mode<2 else 3
        palettes=[]
        for appearance in range(10):
            raw_source=source(rom,4 if mode<2 else 5,(0x58B1 if mode<2 else 0x781C)+appearance*8,8)
            raw=rom[raw_source['romOffset']:raw_source['romEndExclusive']]
            palettes.append(dict(index=appearance,source=raw_source,rawHex=raw.hex(),effectiveHex=repack(raw).hex()))
        frames=[]
        for selector in range(54 if mode<2 else 128):
            art=dynamic_art(rom,0,mode,selector)
            frames.append(dict(index=selector,group=group,selector=selector,paletteAdd=0,record=frame(rom,group,selector*2),
                art=dict(source=art['source'],vramBank=0,vramOffset=0),dynamicArt=art))
        result.append(dict(index=mode,name=f'artwork_mode_{mode}',artMode=mode,group=group,palettes=palettes,frames=frames))
    # Independently retained natural contexts supply the exact frame/palette-add
    # combinations, not an arbitrary cross product of all group1 frames/art.
    native=json.loads((ROOT/'TestOutput/gbc-thps1-sprites/extended-native/verification.json').read_text())
    for capture in native['naturalContexts']:
        if capture['group']!=1:continue
        palette=capture['palette'];raw=rom[palette['source']['romOffset']:palette['source']['romEndExclusive']]
        effective=repack(raw) if palette['policy']=='repack' else raw
        art=capture['art'];transfer=graphics.descriptor(rom,0x1C01C,capture['binding']['transferIndex'])
        frames=[]
        for obj in capture['objects']:
            objbytes=bytes.fromhex(obj['hex'])
            frames.append(dict(index=len(frames),group=1,selector=obj['frame']['selector'],paletteAdd=objbytes[2],record=obj['frame'],
                art=dict(source=art,vramBank=transfer['bank_and_flag']>>7,vramOffset=transfer['destination_address']-0x8000)))
        result.append(dict(index=len(result),name=f"menu_map_{capture['binding']['mapIndex']:02d}",artMode=None,group=1,
            palettes=[dict(index=0,source=palette['source'],rawHex=raw.hex(),effectiveHex=effective.hex())],frames=frames,
            naturalReference=dict(capture=capture['capture'],frame=capture['frame'])))
    assert len(result)==7 and sum(len(row['frames']) for row in result)==386
    return result


def main() -> None:
    ap=argparse.ArgumentParser(description=__doc__)
    ap.add_argument('--rom',type=Path,default=ROM_PATH)
    ap.add_argument('--output',type=Path,default=ROOT/'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps1Sprites.json')
    args=ap.parse_args();rom=args.rom.read_bytes();assert sha(rom)==SHA256
    result=contexts(rom);raster_count=0;pixel_count=0
    for context in result:
        for row in context['frames']:
            variants=[]
            for palette in context['palettes']:
                pixels,layout=render(rom,row['record'],row['art'],bytes.fromhex(palette['effectiveHex']),row['paletteAdd'])
                variants.append(dict(clothing=palette['index'],rgbaSha256=sha(pixels)))
                raster_count+=1;pixel_count+=len(pixels)//4
            flips=[]
            if context['artMode'] is None or row['selector'] in ((0,21,53) if context['artMode']<2 else (0,63,64,88,127)):
                for fx,fy in ((True,False),(False,True),(True,True)):
                    pixels,bounds=render(rom,row['record'],row['art'],bytes.fromhex(context['palettes'][0]['effectiveHex']),row['paletteAdd'],flip_x=fx,flip_y=fy)
                    flips.append(dict(flipX=fx,flipY=fy,layout=bounds,rgbaSha256=sha(pixels)))
                    raster_count+=1;pixel_count+=len(pixels)//4
            row.update(layout=layout,rasters=variants,flips=flips)
    groups=[dict(index=g,source=source(rom,2,address,count*2),frames=[frame(rom,g,i*2)for i in range(count)])for g,(address,count)in enumerate(GROUP_TABLES)]
    census=json.loads((ROOT/'TestOutput/gbc-thps1-sprites/sprites.json').read_text())
    report=dict(schemaVersion=1,sourceSha256=SHA256,provenance='Independent Python source reader and native-verified menu combinations; no C# output is consumed',
        contexts=result,groups=groups,objectTemplates=census['objectTemplates'],scriptClips=census['nativeScriptTrace']['sourceClips'],
        totals=dict(contexts=len(result),frames=386,rasters=raster_count,pixels=pixel_count))
    args.output.parent.mkdir(parents=True,exist_ok=True);args.output.write_text(json.dumps(report,separators=(',',':'))+'\n')
    print(json.dumps(report['totals']))


if __name__=='__main__':main()

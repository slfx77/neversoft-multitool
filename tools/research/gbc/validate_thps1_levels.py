#!/usr/bin/env python3
"""Verify THPS1 initial scrolling backgrounds against retained native captures.

Initial ring data, background tile uploads, full-bright palette and unobscured
framebuffer pixels are distinct checks. Dynamic objects are not reconstructed.
"""
import argparse
import csv
import json
from pathlib import Path
from gbc_sample_paths import build_dir
import struct

from PIL import Image
from extract_bizhawk_state import read_fields
from thps1_levels import ROOT, SHA256, inspect, sha
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import gbc_rom  # noqa: E402


def guard(value, message):
    if not value:
        raise ValueError(message)


def u16(data, offset):
    return struct.unpack_from('<H', data, offset)[0]


def camera(wram):
    return u16(wram, 0x1fd), u16(wram, 0x1f7)


def read_capture(stem):
    result = {name: Path(str(stem)+'_'+name+'.bin').read_bytes() for name in ('wram','vram','oam','io')}
    guard([len(result[name]) for name in ('wram','vram','oam','io')] == [32768,16384,160,256], 'Truncated memory capture')
    return result


def verify_context(rom, level, captured):
    wram, vram = captured['wram'], captured['vram']
    guard(wram[0x446] == level['levelIndex'], 'Native selected level differs')
    guard(wram[0x1db:0x1e3].hex() == level['descriptorHex'], 'Native eight-byte map descriptor differs')
    compared = []
    for transfer in level['orderedTransfers']:
        if transfer['index'] not in level['referencedTransfers']:
            continue
        offset, size = transfer['physical_source'], transfer['count']*16
        target = transfer['destination_address']-0x8000+(8192 if transfer['bank_and_flag'] & 128 else 0)
        raw = rom[offset:offset+size]
        guard(vram[target:target+size] == raw, f'Native background upload differs: transfer{transfer["index"]}')
        compared.append(dict(index=transfer['index'],romOffset=offset,bytes=size,sha256=sha(raw),
            vramBank=target//8192,vramOffset=target))
    guard(len(compared) == 4 and sum(row['bytes'] for row in compared) == 7168, 'Expected four source background transfers')
    return compared


def compare_ring(level, tiles, attrs, captured, rectangle, include_vram):
    width, height = level['width']//8, level['height']//8
    wram, vram = captured['wram'], captured['vram']
    left, top, right, bottom = rectangle
    count = excluded = 0
    for y in range(top//8, (bottom+7)//8):
        for x in range(left//8, (right+7)//8):
            if not 0 <= x < width or not 0 <= y < height:
                excluded += 1
                continue
            source = y*width+x
            ring = (y&31)*32+(x&31)
            expected = tiles[source], attrs[source]
            guard(expected == (wram[0x1000+ring], wram[0x1400+ring]), f'Native WRAM ring differs at world tile{x},{y}')
            if include_vram:
                guard(expected == (vram[0x1800+ring], vram[0x3800+ring]), f'Native VRAM9800 ring differs at world tile{x},{y}')
            count += 1
    guard(count > 0, 'No source-backed ring cells compared')
    return dict(tileAttributePairs=count, excludedOutsideWorld=excluded, worldPixelRectangle=list(rectangle),
                wramTileBase=0xd000,wramAttributeBase=0xd400,wramBank=1,ringWidth=32,
                vramMapAddress=0x9800 if include_vram else None,differingPairs=0)


def verify_frame(rom, level, source_folder, stem):
    captured = read_capture(stem)
    transfers = verify_context(rom,level,captured)
    wram,oam,io = captured['wram'],captured['oam'],captured['io']
    tiles=(source_folder/'tiles.bin').read_bytes(); attrs=(source_folder/'attributes.bin').read_bytes()
    x,y=camera(wram)
    ring=compare_ring(level,tiles,attrs,captured,(x,y,x+160,y+144),True)
    _, fields=read_fields(Path(str(stem)+'.State'))
    palette=fields['p_->cpu/mem_/lcd_/bgpData_']
    expected_palette=(source_folder/'palette.bin').read_bytes()
    guard(palette == expected_palette, 'Native BG palette differs from source full-bright fade/repack result')
    guard(sha(expected_palette) == level['effectivePaletteSha256'], 'Retained effective palette source changed')
    previous_x=x+struct.unpack_from('b',wram,0x1fc)[0]
    previous_y=y+struct.unpack_from('b',wram,0x1f6)[0]
    sprite_height=16 if io[0x40]&4 else 8
    # The HUD changes LCDC late in the frame, including OBJ enable. A final
    # register read does not describe the pixels already drawn above the HUD.
    # Conservatively exclude all retained OAM boxes regardless of that bit.
    boxes=[(oam[i+1]-8,oam[i]-16) for i in range(0,160,4)]
    with Image.open(source_folder/'background.png') as image, Image.open(Path(str(stem)+'.png')) as screenshot:
        background=image.convert('RGBA'); actual=screenshot.convert('RGBA')
        guard(actual.size == (160,144), 'Expected native160x144 screenshot')
        guard(sha(background.tobytes()) == level['rgbaSha256'], 'Retained source image changed')
        count=sprites=outside=0
        for screen_y in range(128):
            for screen_x in range(160):
                if any(bx<=screen_x<bx+8 and by<=screen_y<by+sprite_height for bx,by in boxes):
                    sprites+=1
                    continue
                wx,wy=previous_x+screen_x,previous_y+screen_y
                if not 0<=wx<level['width'] or not 0<=wy<level['height']:
                    outside+=1
                    continue
                guard(actual.getpixel((screen_x,screen_y)) == background.getpixel((wx,wy)),
                    f'Native unobscured framebuffer differs at screen{screen_x},{screen_y}, world{wx},{wy}')
                count+=1
    guard(count >= 16000, 'Too few unobscured source-backed pixels for this verification context')
    return dict(capture=str(stem),levelIndex=level['levelIndex'],camera=[x,y],displayedCamera=[previous_x,previous_y],
        backgroundRing=ring,backgroundTransfers=transfers,paletteColors=32,effectivePaletteSha256=sha(palette),
        comparedPixels=count,differingPixels=0,excludedSpriteBoxPixels=sprites,excludedOutsideWorldPixels=outside,
        excludedHudRows=[128,143],spriteBoxHeight=sprite_height)


def verify_run(rom, levels, source_root, folder):
    run=json.loads((folder/'run.json').read_text())
    guard(run['status']=='exited' and run['exitCode']==0 and run['probeCompleted'] and run['originalsUnchanged']
          and run['originalHashes'][run['originalRom']]==SHA256,'Native run did not finish with intact originals')
    guard(sha(Path(run['copiedRom']).read_bytes())==SHA256,'Private executed ROM differs')
    guard(sha((folder/'probe.lua').read_bytes())==run['probeSource']['sha256'],'Private probe differs from launch provenance')
    intervention=run.get('intervention')
    if intervention:
        guard(intervention['kind']=='firstNativeThps1LevelSelectorWrite' and run['interventionAppliedExactlyOnce'], 'Unexpected intervention')
        with (folder/'level-trace.tsv').open() as stream:
            rows=list(csv.DictReader(stream,delimiter='\t'))
        before=next(row for row in rows if row['phase']=='before')
        injected=next(row for row in rows if row['phase']=='injected')
        names=('PC','SP','A','B','C','D','E','F','H','L')
        guard(all(before[name]==injected[name] for name in names) and int(before['PC'],16)==0x211b,
              'Selector intervention changed CPU registers or missed setup entry')
        bw=(folder/'before_wram.bin').read_bytes(); iw=(folder/'injected_wram.bin').read_bytes()
        guard(len(bw)==len(iw)==32768 and all(a==b or index==0x446 for index,(a,b) in enumerate(zip(bw,iw))),
              'Selector intervention changed memory outside C446')
        guard(iw[0x446]==intervention['value']==int(injected['C446'],16),'Injected selector differs')
        matches=[row for row in rows if row['phase']=='initial-loader']
        guard(len(matches)==1 and int(matches[0]['PC'],16)==0x0d52,'Expected exactly one initial loader observation')
        frame=int(matches[0]['frame'])
    else:
        with (folder/'trace.tsv').open() as stream:
            rows=list(csv.DictReader(stream,delimiter='\t'))
        guard(len(rows)==1 and int(rows[0]['registered_address'],16)==int(rows[0]['PC'],16)==0x0d52,'Unexpected natural watch')
        frame=int(rows[0]['frame'])
    stem=folder/f'watch_000001_frame_{frame:06d}'
    captured=read_capture(stem)
    level=levels[captured['wram'][0x446]]
    source_folder=source_root/f'level_{level["levelIndex"]:02d}'
    transfers=verify_context(rom,level,captured)
    x,y=camera(captured['wram'])
    origin_x,origin_y=(x-48)&~15,(y-48)&~15
    initial=compare_ring(level,(source_folder/'tiles.bin').read_bytes(),(source_folder/'attributes.bin').read_bytes(),
        captured,(origin_x,origin_y,origin_x+256,origin_y+256),False)
    frames=[]
    for path in sorted(folder.glob('frame_*.State')):
        if int(path.stem.split('_')[1])>=2700:
            frames.append(verify_frame(rom,level,source_folder,path.with_suffix('')))
    guard(frames,'No fully lit post-load frames retained')
    names=['probe.lua','probe-config.lua','probe.txt']
    names+=['level-trace.tsv','before_wram.bin','injected_wram.bin'] if intervention else ['trace.tsv']
    stems=[stem]+[Path(frame['capture']) for frame in frames]
    names += [item.name+suffix for item in stems for suffix in ('.State','.png','_wram.bin','_vram.bin','_oam.bin','_io.bin')]
    return dict(run=str(folder),sourceSha256=SHA256,levelIndex=level['levelIndex'],intervention=intervention,
        initialCapture=str(stem),initialBackgroundRing=initial,initialBackgroundTransfers=transfers,
        frames=frames,validationPassed=True,originalsUnchanged=True,
        evidenceArtifactSha256={name:sha((folder/name).read_bytes()) for name in names})


def main():
    ap=argparse.ArgumentParser(description=__doc__)
    ap.add_argument('--rom',type=Path)
    ap.add_argument('--source-output',type=Path,default=ROOT/'TestOutput/gbc-thps1-levels')
    ap.add_argument('--capture',type=Path,action='append',required=True)
    ap.add_argument('--output',type=Path,default=ROOT/'TestOutput/gbc-thps1-levels/native-verification.json')
    args=ap.parse_args()
    args.rom = args.rom or gbc_rom("Tony Hawk's Pro Skater (2000-3, GBC - Final)")
    source_root=args.source_output.resolve(); output=args.output.resolve()
    guard(source_root.is_relative_to(ROOT/'TestOutput') and output.is_relative_to(ROOT/'TestOutput'), 'Research output must stay under TestOutput')
    rom=args.rom.read_bytes()
    guard(sha(rom)==SHA256,'Unverified cartridge')
    levels=inspect(rom,source_root)
    runs=[verify_run(rom,levels,source_root,folder.resolve()) for folder in args.capture]
    result=dict(sourceSha256=SHA256,validationPassed=True,scope='Initial scrolling backgrounds and unobscured native background pixels; no object, collision or movement model',
        levelsVerified=sorted({run['levelIndex'] for run in runs}),runs=runs,
        initialTileAttributePairs=sum(run['initialBackgroundRing']['tileAttributePairs'] for run in runs),
        visibleTileAttributePairs=sum(frame['backgroundRing']['tileAttributePairs'] for run in runs for frame in run['frames']),
        framebufferPixels=sum(frame['comparedPixels'] for run in runs for frame in run['frames']),
        paletteColors=sum(frame['paletteColors'] for run in runs for frame in run['frames']))
    output.parent.mkdir(parents=True,exist_ok=True)
    output.write_text(json.dumps(result,indent=2)+'\n')
    print(json.dumps({key:value for key,value in result.items() if key!='runs'}))


if __name__=='__main__':
    main()

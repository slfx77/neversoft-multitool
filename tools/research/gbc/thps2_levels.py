"""Bounded THPS2 GBC scrolling-background source research, separate from static maps.

Reads the verified ROM and optional retained native loader captures. Produces
authored backgrounds from their source maps, chunks, metatiles, uploads and
palettes. Native execution is an explicit isolated --native-selector mode;
the default only reads source data and retained captures. No production edits.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
from gbc_sample_paths import gbc_rom
import struct
import subprocess
import sys
import time

from PIL import Image

sys.dont_write_bytecode = True
from extract_bizhawk_state import read_fields

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0,str(ROOT/"tools/reverse-engineering/gbc"))
import gbc_disasm

ROM_SHA256 = "9b3505986288ff7f7648472e3caa555c044ec1f6b0e8f656f64811fd65b489a3"


def sha(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def word(data: bytes, at: int) -> int:
    return struct.unpack_from("<H",data,at)[0]


def source_offset(bank: int, address: int, size: int) -> int:
    if not 0 < bank < 128 or not 0x4000 <= address < address+size <= 0x8000:
        raise ValueError(f"Unbounded ROM source {bank:02X}:{address:04X}+{size:X}")
    return bank*0x4000+address-0x4000


def evidence(rom: bytes, at: int, size: int, role: str) -> dict:
    return dict(role=role,offset=at,bytes=size,hex=rom[at:at+size].hex(),sha256=sha(rom[at:at+size]))


def transfer(rom: bytes, index: int) -> dict:
    at=0x1F1EC+index*6;raw=rom[at:at+6]
    size=raw[0]*16;bank=raw[1]&127;address=word(raw,2);destination=word(raw,4)
    start=source_offset(bank,address,size)
    assert 0x8000 <= destination < destination+size <= 0x9800
    return dict(index=index,descriptorOffset=at,descriptorHex=raw.hex(),sourceBank=bank,sourceAddress=address,
        sourceOffset=start,bytes=size,vramBank=raw[1]>>7,vramAddress=destination,sha256=sha(rom[start:start+size]))


def load_stage(rom: bytes, global_index: int) -> tuple[dict,bytes,bytes,bytes,bytes]:
    pair=0x18BBB+global_index*2;group,selector=rom[pair:pair+2]
    assert group in(0,1) and selector < (3 if group==0 else 4)
    map_index=rom[0x1DEF+selector]
    assert map_index==selector+1
    table=0x22A3D if group==0 else 0x22A5D
    at=table+map_index*8;raw=rom[at:at+8]
    height,width=raw[:2];grid_address=word(raw,2);grid_bank=raw[4];meta_address=word(raw,5);meta_bank=raw[7]
    assert height==2 and width in (10,12,14,16,18)
    grid_at=source_offset(grid_bank,grid_address,width*height);grid=rom[grid_at:grid_at+width*height]
    pointer_at=(0x22AB5 if group==0 else 0x22ABB)+selector*2
    far_address=word(rom,pointer_at);far_at=source_offset(8,far_address,(max(grid)+1)*3)
    chunks=[];max_metatile=0
    for index in range(max(grid)+1):
        ptr=far_at+index*3;address=word(rom,ptr);bank=rom[ptr+2]
        start=source_offset(bank,address,512);data=rom[start:start+512]
        ids=[data[i] | data[256+i]<<8 for i in range(256)]
        max_metatile=max(max_metatile,max(ids))
        chunks.append(dict(index=index,pointerOffset=ptr,pointerHex=rom[ptr:ptr+3].hex(),bank=bank,address=address,
            sourceOffset=start,bytes=512,sha256=sha(data),metatileIds=ids))
    meta_size=(max_metatile+1)*8;meta_at=source_offset(meta_bank,meta_address,meta_size)
    width_tiles,height_tiles=width*32,height*32
    tiles,attrs=bytearray(width_tiles*height_tiles),bytearray(width_tiles*height_tiles)
    for cy in range(height):
        for cx in range(width):
            chunk=chunks[grid[cy*width+cx]]
            for cell,block in enumerate(chunk['metatileIds']):
                by,bx=divmod(cell,16);data=rom[meta_at+block*8:meta_at+block*8+8]
                for corner in range(4):
                    x=cx*32+bx*2+corner%2;y=cy*32+by*2+corner//2
                    attrs[y*width_tiles+x],tiles[y*width_tiles+x]=data[corner*2:corner*2+2]
    transfer_at=(0x1DD3 if group==0 else 0x1DDF)+selector*4
    indices=[index for index in rom[transfer_at:transfer_at+4] if index]+[9]
    uploads=[transfer(rom,index) for index in indices]
    vram=bytearray(16384);owners=[-1]*16384
    for upload in uploads:
        source,size=upload['sourceOffset'],upload['bytes'];target=upload['vramBank']*8192+upload['vramAddress']-0x8000
        vram[target:target+size]=rom[source:source+size];owners[target:target+size]=[upload['index']]*size
    used=set();unknown=set()
    for tile,attr in zip(tiles,attrs):
        address=(attr>>3&1)*8192+4096+(tile-256 if tile>=128 else tile)*16
        owner=owners[address]
        if owner<0 or owners[address:address+16]!=[owner]*16:unknown.add((tile,attr))
        else:used.add(owner)
    if unknown:raise ValueError(f"Stage {global_index} has {len(unknown)} unowned tile/attribute combinations")
    palette_at=(0x1DFA if group==0 else 0x1E00)+selector*2
    bg, obj=rom[palette_at:palette_at+2]
    pointer=0x10728+bg*2;palette_source=source_offset(4,word(rom,pointer),64);palette=rom[palette_source:palette_source+64]
    info=dict(globalIndex=global_index,group=group,selector=selector,mapIndex=map_index,
        descriptorOffset=at,descriptorHex=raw.hex(),heightChunks=height,widthChunks=width,
        widthTiles=width_tiles,heightTiles=height_tiles,width=width_tiles*8,height=height_tiles*8,
        gridOffset=grid_at,gridBytes=len(grid),gridHex=grid.hex(),gridSha256=sha(grid),
        chunkPointerOffset=pointer_at,chunkFarTableOffset=far_at,chunkFarTableBytes=len(chunks)*3,
        chunks=chunks,metatilePrefixOffset=meta_at,metatilePrefixBytes=meta_size,
        metatilePrefixSha256=sha(rom[meta_at:meta_at+meta_size]),tilesSha256=sha(tiles),attributesSha256=sha(attrs),
        uploads=uploads,referencedTransferIndices=sorted(used),paletteIndex=bg,objPaletteIndex=obj,
        palettePointerOffset=pointer,paletteSourceOffset=palette_source,paletteSha256=sha(palette),
        tileNumberAddend=0,destinationSelector=0,mapMode=1,
        evidence=[evidence(rom,pair,2,'global-level-to-mode-and-stage'),evidence(rom,0x18A9E,30,'level-selector-consumer'),
            evidence(rom,0x18BE2,13,'global-selector-domain0..6'),evidence(rom,transfer_at,4,'selected-transfer-row'),
            evidence(rom,0x1C45,0x30,'transfer-row-consumer-plus-common9'),evidence(rom,0x1CB0,18,'native-map-submit'),
            evidence(rom,palette_at,2,'selected-palette-pair'),evidence(rom,0x1CCC,30,'palette-pair-consumer'),
            evidence(rom,pointer_at,2,'selected-chunk-far-table')],
        status='source-bound authored scrolling background; live HUD, objects, camera and palette effects excluded')
    return info,bytes(tiles),bytes(attrs),bytes(vram),palette


def render(stage: dict, tiles: bytes, attrs: bytes, vram: bytes, palette: bytes) -> Image.Image:
    image=Image.new('RGBA',(stage['width'],stage['height']))
    cache={}
    for cell,(tile,attr) in enumerate(zip(tiles,attrs)):
        key=(tile,attr)
        if key not in cache:
            start=(attr>>3&1)*8192+4096+(tile-256 if tile>=128 else tile)*16
            pixels=bytearray()
            for y in range(8):
                sy=7-y if attr&0x40 else y
                for x in range(8):
                    sx=7-x if attr&0x20 else x;bit=7-sx
                    color=(vram[start+sy*2]>>bit&1)|(vram[start+sy*2+1]>>bit&1)<<1
                    rgb=word(palette,(attr&7)*8+color*2)
                    pixels.extend([((rgb>>shift&31)*255+15)//31 for shift in(0,5,10)]+[255])
            cache[key]=Image.frombytes('RGBA',(8,8),bytes(pixels))
        y,x=divmod(cell,stage['widthTiles']);image.paste(cache[key],(x*8,y*8))
    return image


def fade_repacked_palette(rom: bytes, raw: bytes) -> bytes:
    # Native green packing uses SWAP A; SLA A; OR C without masking the low
    # carry. Green bit4 consequently contributes red bit1 at full brightness
    # when this fade path runs. The level startup's C=81 direct-copy bypasses it.
    assert rom[0x105CD:0x105D2] == rom[0x106D9:0x106DE] == bytes.fromhex('cb37cb27b1')
    return b''.join(struct.pack('<H',word(raw,i)|((word(raw,i)>>8)&2)) for i in range(0,64,2))


def capture_bytes(stem: Path, kind: str) -> bytes:
    return stem.with_name(stem.name+'_'+kind+'.bin').read_bytes()


def native_comparisons(rom: bytes, sources: list[tuple], output: Path) -> dict:
    root=ROOT/'TestOutput/gbc-bizhawk'
    natural=root/'thps2-level-natural-03'
    directories=[natural]+[root/f'thps2-level-selector-0{i}{"b" if i==0 else ""}' for i in range(7)]
    loaders=[];frames=[]
    for directory in directories:
        manifest=json.loads((directory/'run.json').read_text())
        assert manifest['probeCompleted'] and manifest['originalsUnchanged']
        controlled=directory!=natural
        if controlled:assert manifest['interventionAppliedExactlyOnce']
        captures=list(directory.glob('watch_*_wram.bin'))
        assert len(captures)==1
        stem=captures[0].with_name(captures[0].name.removesuffix('_wram.bin'))
        wram=capture_bytes(stem,'wram');native_vram=capture_bytes(stem,'vram')
        index=wram[0x5F6];stage,tiles,attrs,vram,palette=sources[index]
        assert [wram[at] for at in (0x5F2,0x5F5,0x177)]==[stage['group'],stage['selector'],stage['mapIndex']]
        assert wram[0x179:0x181].hex()==stage['descriptorHex']
        assert word(wram,0x182)==stage['chunkFarTableOffset']%0x4000+0x4000
        cy,cx=word(wram,0x192),word(wram,0x198);origin_y,origin_x=(cy-48)&~15,(cx-48)&~15
        compared=different=0
        for y in range(32):
            ty=origin_y//8+y
            for x in range(32):
                tx=origin_x//8+x
                if not 0<=tx<stage['widthTiles'] or not 0<=ty<stage['heightTiles']:continue
                source=ty*stage['widthTiles']+tx;ring=ty%32*32+tx%32
                compared+=1
                different+=wram[0x1000+ring]!=tiles[source] or wram[0x1400+ring]!=attrs[source]
        uploads=[]
        for upload in stage['uploads']:
            start,size=upload['sourceOffset'],upload['bytes'];target=upload['vramBank']*8192+upload['vramAddress']-0x8000
            uploads.append(dict(index=upload['index'],bytes=size,
                exact=rom[start:start+size]==native_vram[target:target+size],nativeSha256=sha(native_vram[target:target+size])))
        assert different==0 and compared>0 and all(upload['exact'] for upload in uploads)
        loaders.append(dict(directory=str(directory.relative_to(ROOT)),capture=stem.name,
            captureSha256=sha(stem.with_suffix('.State').read_bytes()),globalIndex=index,
            controlledSelector=controlled,intervention=manifest.get('intervention'),
            cameraY=cy,cameraX=cx,originY=origin_y,originX=origin_x,
            nativeTileRingHex=wram[0x1000:0x1400].hex(),nativeAttributeRingHex=wram[0x1400:0x1800].hex(),
            comparedTileAttributePairs=compared,differentPairs=different,uploads=uploads,
            bgPaletteSelector=wram[0xB4],objPaletteSelector=wram[0xB5],
            paletteScope='Loader return precedes palette staging; palette contents are not asserted here'))
        if controlled:
            later=directory/'frame_003300'
            _,fields=read_fields(later.with_suffix('.State'))
            native_palette=fields['p_->cpu/mem_/lcd_/bgpData_']
            assert native_palette==palette
            loaders[-1]['laterPaletteVerification']=dict(capture=later.name,
                stateSha256=sha(later.with_suffix('.State').read_bytes()),bytes=64,
                nativePaletteSha256=sha(native_palette),matchesRawSource=True,
                matchesFadeRepack=native_palette==fade_repacked_palette(rom,palette))
    for frame in (3300,3600,3900,4200):
        stem=natural/f'frame_{frame:06}';wram=capture_bytes(stem,'wram');oam=capture_bytes(stem,'oam')
        io=capture_bytes(stem,'io');stage,tiles,attrs,vram,palette=sources[wram[0x5F6]]
        _,fields=read_fields(stem.with_suffix('.State'))
        native_palette=fields['p_->cpu/mem_/lcd_/bgpData_']
        assert native_palette==palette
        current_y,current_x=word(wram,0x192),word(wram,0x198)
        dy=wram[0x191]-(256 if wram[0x191]&128 else 0);dx=wram[0x197]-(256 if wram[0x197]&128 else 0)
        previous_y,previous_x=current_y+dy,current_x+dx
        source=render(stage,tiles,attrs,vram,palette)
        viewport=source.crop((previous_x,previous_y,previous_x+160,previous_y+144))
        actual=Image.open(stem.with_suffix('.png')).convert('RGBA').tobytes();expected=viewport.tobytes()
        mask=set();sprite_height=16 if io[0x40]&4 else 8
        # Final-frame LCDC is the HUD's CD (objects disabled). The gameplay
        # rows were already drawn with objects; conservatively mask OAM boxes
        # regardless of that end-of-frame enable bit.
        for i in range(0,160,4):
            y,x=oam[i]-16,oam[i+1]-8
            for sy in range(max(0,y),min(128,y+sprite_height)):
                for sx in range(max(0,x),min(160,x+8)):mask.add(sy*160+sx)
        compared=different=0;source_unmasked=bytearray();native_unmasked=bytearray()
        for cell in range(160*128):
            if cell in mask:continue
            compared+=1;at=cell*4;different+=expected[at:at+4]!=actual[at:at+4]
            source_unmasked.extend(expected[at:at+4]);native_unmasked.extend(actual[at:at+4])
        assert different==0
        viewport.save(output/f'natural-{frame:06}-source-viewport.png')
        frames.append(dict(directory=str(natural.relative_to(ROOT)),frame=frame,
            pngSha256=sha(stem.with_suffix('.png').read_bytes()),stateSha256=sha(stem.with_suffix('.State').read_bytes()),
            globalIndex=stage['globalIndex'],currentCameraY=current_y,currentCameraX=current_x,
            deltaY=dy,deltaX=dx,previousCameraY=previous_y,previousCameraX=previous_x,
            hudFirstRow=128,conservativeOamMaskedPixels=len(mask),spriteHeight=sprite_height,finalLcdc=io[0x40],
            nativeOamHex=oam.hex(),sourceUnmaskedRgbaSha256=sha(source_unmasked),nativeUnmaskedRgbaSha256=sha(native_unmasked),
            comparedPixels=compared,differentPixels=different,
            sourceRawPaletteMatchesNative=True,sourceViewportRgbaSha256=sha(expected)))
    return dict(loaderCaptures=loaders,naturalFrames=frames,
        totalLoaderTileAttributePairs=sum(row['comparedTileAttributePairs'] for row in loaders),
        totalNaturalComparedPixels=sum(row['comparedPixels'] for row in frames),
        scope='Initial native loader map buffers and all ordered tile uploads for seven controlled source selectors plus one natural load; four natural gameplay rasters exclude OAM bounding boxes and HUD rows128..143',
        incrementalRingCaveat='Later 32x32 rings retain off-camera cells; the current 32x32 world rectangle is not asserted after scrolling')


def native_selector(rom_path: Path, rom: bytes, index: int, output: Path) -> None:
    """One source-domain selector intervention before original native loading.

    The shared launcher only prepares a private copy. This research-owned
    adapter adds a recorded one-shot selector callback to that private Lua,
    then launches and reaps only its own hidden child. No original code/data,
    camera bytes, map bytes, VRAM or PC/SP are patched.
    """
    if os.name!='nt':raise ValueError('The retained BizHawk runtime requires Windows')
    if not 0<=index<7:raise ValueError('Selector must be0..6')
    stage,*_=load_stage(rom,index)
    command=[sys.executable,'-B',str(ROOT/'tools/research/gbc/run_bizhawk_probe.py'),str(rom_path),
        '--output',str(output),'--frames','3300','--capture-every','3300',
        '--press','1200:Start:8','--press','1500:A:8','--press','1800:A:8',
        '--press','2100:Down:8','--press','2200:A:8','--press','2500:A:8',
        '--press','2800:A:8','--press','3100:A:8','--watch','execute:0x0C5F',
        '--trace-start','1800','--trace-end','3300','--max-hits','1','--capture-on-watch',
        '--peek','0xC5F2','--peek','0xC5F5','--peek','0xC5F6','--peek','0xC177','--prepare-only']
    subprocess.run(command,check=True,cwd=ROOT)
    probe=output/'probe.lua';script=probe.read_text(encoding='utf-8')
    hook='''
local thps2_selector_id = nil
local thps2_selector_hits = 0
local function start_thps2_selector()
  thps2_selector_id = event.onmemoryexecute(function()
    assert(thps2_selector_hits == 0, "THPS2 selector repeated")
    thps2_selector_hits = 1
    local before = {}
    local addresses = {0xC5F2,0xC5F5,0xC5F6}
    local selected = {%d,%d,%d}
    for i,address in ipairs(addresses) do
      before[i] = memory.read_u8(address,"System Bus")
      memory.write_u8(address,selected[i],"System Bus")
      assert(memory.read_u8(address,"System Bus") == selected[i], "THPS2 selector write failed")
    end
    write_log(string.format("thps2-selector frame=%%d address=1C45 before=%%d,%%d,%%d after=%%d,%%d,%%d",
      emu.framecount(),before[1],before[2],before[3],selected[1],selected[2],selected[3]))
    assert(event.unregisterbyid(thps2_selector_id),"THPS2 selector unregister failed")
    thps2_selector_id = nil
  end,0x1C45,"nm-thps2-source-stage-selector","System Bus")
  assert(thps2_selector_id and thps2_selector_id ~= "","THPS2 selector registration unavailable")
end
'''%(stage['group'],stage['selector'],index)
    assert script.count('local function main()')==1 and script.count('  start_level_override()')==1
    script=script.replace('local function main()',hook+'\nlocal function main()')
    script=script.replace('  start_level_override()','  start_level_override()\n  start_thps2_selector()')
    script=script.replace('  stop_level_override()\n  write_log("complete frame=',
        '  stop_level_override()\n  assert(thps2_selector_hits == 1,"THPS2 selector not applied")\n  write_log("complete frame=')
    probe.write_text(script,encoding='utf-8')
    manifest_path=output/'run.json';manifest=json.loads(manifest_path.read_text())
    manifest['intervention']=dict(kind='sourceOwnedTHPS2StageSelectors',address=0x1C45,
        writes=[dict(address=address,value=value) for address,value in zip((0xC5F2,0xC5F5,0xC5F6),(stage['group'],stage['selector'],index))],
        sourceTableOffset=0x18BBB+index*2,maximumApplications=1,
        purpose='Verify original loader output for all source-bound stage contexts; natural menu reachability and full gameplay state are not claimed')
    manifest['researchAdapter']=dict(path=str(Path(__file__).relative_to(ROOT)),sha256=sha(Path(__file__).read_bytes()),
        privateProbeSha256=sha(probe.read_bytes()))
    startup=subprocess.STARTUPINFO();startup.dwFlags|=subprocess.STARTF_USESHOWWINDOW;startup.wShowWindow=subprocess.SW_HIDE
    start=time.monotonic()
    with (output/'stdout.txt').open('wb') as stdout,(output/'stderr.txt').open('wb') as stderr:
        process=subprocess.Popen(manifest['command'],cwd=output/'runtime',
            env=dict(os.environ,NM_GBC_PROBE_CONFIG=str(output/'probe-config.lua')),
            startupinfo=startup,creationflags=subprocess.CREATE_NO_WINDOW,stdout=stdout,stderr=stderr)
        manifest.update(status='running',pid=process.pid);manifest_path.write_text(json.dumps(manifest,indent=2))
        try:
            code=process.wait(timeout=180);manifest.update(status='exited',exitCode=code)
        except subprocess.TimeoutExpired:
            process.kill();process.wait();manifest.update(status='timeout',exitCode=process.returncode)
    log=(output/'probe.txt').read_text() if (output/'probe.txt').exists() else ''
    manifest['elapsedSeconds']=round(time.monotonic()-start,3)
    manifest['probeCompleted']='complete frame=3300 hits=1' in log
    manifest['originalsUnchanged']=all(sha(Path(path).read_bytes())==value for path,value in manifest['originalHashes'].items())
    applications=[line for line in log.splitlines() if line.startswith('thps2-selector ')]
    manifest['interventionApplications']=applications
    manifest['interventionAppliedExactlyOnce']=len(applications)==1 and applications[0].endswith(f"after={stage['group']},{stage['selector']},{index}")
    manifest_path.write_text(json.dumps(manifest,indent=2)+'\n',encoding='utf-8')
    if not all(manifest[k] for k in('probeCompleted','originalsUnchanged','interventionAppliedExactlyOnce')):
        raise ValueError(f'Incomplete isolated stage oracle: {output}')
    print(json.dumps({k:manifest[k] for k in('status','probeCompleted','originalsUnchanged','interventionAppliedExactlyOnce')}),flush=True)


def main() -> None:
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--rom',type=Path)
    parser.add_argument('--output',type=Path,default=ROOT/'TestOutput/gbc-thps2-levels')
    parser.add_argument('--native-selector',type=int,choices=range(7),help='Explicit isolated native source-selector oracle; requires a fresh output directory')
    parser.add_argument('--compare-native',action='store_true',help='Require the retained seven-selector and natural captures and check exact source parity')
    args=parser.parse_args()
    output=args.output.resolve()
    if output==ROOT/'TestOutput' or not output.is_relative_to(ROOT/'TestOutput'):
        parser.error('Output must be a repository TestOutput child')
    path=args.rom or gbc_rom("Tony Hawk's Pro Skater 2 (2000-11, GBC - Final)")
    rom=path.read_bytes()
    if len(rom)!=2097152 or sha(rom)!=ROM_SHA256:raise ValueError('Unverified THPS2 GBC cartridge')
    if args.native_selector is not None:
        native_selector(path.resolve(),rom,args.native_selector,output)
        return
    output.mkdir(parents=True,exist_ok=True);stages=[];sources=[]
    for index in range(7):
        stage,tiles,attrs,vram,palette=load_stage(rom,index)
        image=render(stage,tiles,attrs,vram,palette)
        stage['rgbaSha256']=sha(image.tobytes());image.save(output/f'level-{index:02}.png')
        repacked=fade_repacked_palette(rom,palette)
        stage['separateFadeRepackPaletteSha256']=sha(repacked)
        stage['separateFadeRepackChangedWords']=[i//2 for i in range(0,64,2) if palette[i:i+2]!=repacked[i:i+2]]
        (output/f'level-{index:02}-palette-raw.bin').write_bytes(palette)
        (output/f'level-{index:02}-palette-separate-fade-repack.bin').write_bytes(repacked)
        (output/f'level-{index:02}-tiles.bin').write_bytes(tiles)
        (output/f'level-{index:02}-attributes.bin').write_bytes(attrs)
        stages.append(stage)
        sources.append((stage,tiles,attrs,vram,palette))
    result=dict(romSha256=ROM_SHA256,stages=stages,
        schema='descriptor:heightChunks,widthChunks,gridAddress16,gridBank,metatileAddress16,metatileBank; grid row-major Y*width+X; chunk256low+256high metatile-index planes; row-major16x16 metatiles; eight-byte attr/tile corners',
        axisEvidence='0D23 preserves original DE high as horizontal chunk coordinate;0D73 uses original BC low*4 for WRAM row offset and original DE low>>3 for column offset; BC is vertical and DE horizontal',
        rawRasterPolicy='ROM-only palette; level startup direct-copy mode C=81 bypasses fade repacking; all seven native palettes match raw source',
        separateFadeRepackPolicy='If the fade path runs at full brightness, word | ((word >> 8) & 2); source SWAP A; SLA A; OR C at physical105CD and106D9. This is separate metadata, not the authored level palette or raster; arbitrary live fades remain outside scope',
        unsupported='scrolling null descriptors at index0 of both tables remain unbound; no gameplay HUD, sprites, geometry, collision or animation inferred')
    if args.compare_native:result['nativeComparison']=native_comparisons(rom,sources,output)
    (output/'levels.json').write_text(json.dumps(result,indent=2)+'\n',encoding='utf-8')
    print(json.dumps(dict(stages=len(stages),dimensions=[(s['width'],s['height']) for s in stages],output=str(output))))


if __name__=='__main__':main()

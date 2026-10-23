"""Source-bound THPS1 sprite frames, upload ownership and retained native evidence.

Research only: structural table partitions do not prove every selector reachable,
and object scripts are not flattened into a guessed universal animation clock.
"""
from __future__ import annotations

import argparse
from collections import Counter
import csv
import json
from pathlib import Path
from gbc_sample_paths import build_dir
import struct

from PIL import Image

from extract_bizhawk_state import read_fields
import thps12_graphics as graphics
from thps1_levels import ROOT, SHA256, sha
from thps3_static_census import excerpt
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import gbc_rom  # noqa: E402

_DEFAULT_BUILD = "Tony Hawk's Pro Skater (2000-3, GBC - Final)"


def __getattr__(name):
    """Keep legacy explicit ROM_PATH access without resolving the corpus on ordinary import."""
    if name == "ROM_PATH":
        return gbc_rom(_DEFAULT_BUILD)
    raise AttributeError(f"module {__name__!r} has no attribute {name!r}")


# Explicit source partitions: first three frame regions end at the following
# table; shared final table ends at the independently consumed template table.
GROUP_TABLES = ((0x420B,50),(0x451C,66),(0x4B19,33),(0x4FAF,128),
                (0x5183,54),(0x5183,54),(0x5183,54),(0x5183,54))
OBJECTS = tuple(0x800+i*35 for i in range(27))
SOURCE_RANGES = (("cgb-assembler",0x8000,0x816F),
                 ("frame-loop",0x26C,0x307),
                 ("object-template-reader",0x3141,0x31D0),
                 ("script-dispatch-and-wait",0x2B95,0x2D24),
                 ("script-frame-and-upload-handlers",0x2D89,0x2E1C),
                 ("simple-timer",0x2FA3,0x3019),
                 ("dynamic-art-request",0x2896,0x2999),
                 ("dynamic-art-queue",0x738,0x7BC),
                 ("dynamic-art-dma",0x4A5,0x537),
                 ("object-palette-selection",0x2158,0x21AE),
                 ("large-skater-mode3-setup",0x16FA1,0x17011),
                 ("large-skater-mode2-request",0x177A0,0x177F8),
                 ("palette-repack-and-direct-copy",0x10710,0x107AA))


def u16(data: bytes, offset: int) -> int:
    return struct.unpack_from("<H",data,offset)[0]


def source(rom: bytes, bank: int, address: int, size: int) -> dict:
    assert size > 0
    if bank == 0:
        assert 0 <= address <= 0x4000-size
        at=address
    else:
        assert 0 < bank < len(rom)//0x4000 and 0x4000 <= address <= 0x8000-size
        at=bank*0x4000+address-0x4000
    return dict(bank=bank,address=address,romOffset=at,bytes=size,
                romEndExclusive=at+size,sha256=sha(rom[at:at+size]))


def frame(rom: bytes, group: int, selector_byte_offset: int) -> dict:
    assert 0 <= group < len(GROUP_TABLES) and selector_byte_offset%2==0
    table,count=GROUP_TABLES[group]
    assert selector_byte_offset//2 < count, "Outside structural source partition"
    assert u16(rom,0x81FB+group*2)==table
    address=u16(rom,0x4000+table+selector_byte_offset)
    count=rom[0x4000+address]
    assert 1 <= count <= 40, "Zero count has native byte-underflow behavior, not an empty frame"
    data=source(rom,2,address,1+count*5)
    raw=rom[data['romOffset']:data['romEndExclusive']]
    return dict(group=group,selector=selector_byte_offset//2,
                groupPointer=source(rom,2,0x41FB+group*2,2),
                framePointer=source(rom,2,table+selector_byte_offset,2),
                source=data,hex=raw.hex(),pieces=[dict(index=i,yOffset=y if y<128 else y-256,
                    xOffset=x if x<128 else x-256,tileOffset=t,flagsXor=f,attributesOr=a)
                    for i,(y,x,t,f,a) in enumerate(struct.iter_unpack('BBBBB',raw[1:]))])


def assemble(rom: bytes, obj: bytes, maximum_pieces: int = 40) -> tuple[list[bytes],dict]:
    """CGB 40DB path after any camera adjustment: native 8-bit arithmetic."""
    assert len(obj)==35 and 0 < maximum_pieces <= 40 and obj[0]&64
    group=obj[0]&15
    selector=2*(obj[3]+obj[4])&255
    record=frame(rom,group,selector)
    flags=obj[1]&240
    y=(obj[7]-(16 if flags&64 else 0))&255
    x=(obj[10]-(8 if flags&32 else 0))&255
    emitted=[]
    for piece in record['pieces']:
        sy=(y+(-piece['yOffset'] if flags&64 else piece['yOffset']))&255
        sx=(x+(-piece['xOffset'] if flags&32 else piece['xOffset']))&255
        if sy>=160 or sx>=168:
            continue
        tile=(piece['tileOffset']+obj[13])&255
        attributes=(((piece['flagsXor']^flags)|piece['attributesOr'])+obj[2])&255
        emitted.append(bytes((sy,sx,tile,attributes)))
        if len(emitted)==maximum_pieces:
            break
    return emitted,record


def dynamic_art(rom: bytes, slot: int, mode: int, applied_frame: int) -> dict:
    assert 0 <= slot < 4 and 0 <= mode < 4
    # ADD A,A at28ED truncates the byte selector before adding to the table.
    index=(applied_frame*2)&255
    table=u16(rom,0x29A9+mode*2)
    table_bound=0x2A1D if mode<2 else 0x2B1D
    assert table+index+2 <= table_bound
    address=u16(rom,0x2999+mode*2)+u16(rom,table+index)
    bank=16 if mode<2 else (0x1D if mode==2 else 0x1F)+(applied_frame>=64)
    size=192 if mode<2 else 256
    return dict(slot=slot,mode=mode,appliedFrame=applied_frame,
                tableByteOffset=index,destinationAddress=0x8000+u16(rom,0x29A1+slot*2),
                source=source(rom,bank,address,size),
                basePointer=source(rom,0,0x2999+mode*2,2),
                offsetPointer=source(rom,0,table+index,2),
                destinationPointer=source(rom,0,0x29A1+slot*2,2))


def palette(rom: bytes, wram: bytes) -> tuple[bytes,dict]:
    rows=[]
    for slot in range(4):
        appearance=wram[0x4D5+slot*8]
        assert appearance < 10
        rows.append(dict(slot=slot,appearance=appearance,
                         source=source(rom,4,0x58B1+appearance*8,8)))
    rows.append(dict(slot=4,source=source(rom,4,0x5901,32)))
    raw=b''.join(rom[x['source']['romOffset']:x['source']['romEndExclusive']] for x in rows)
    effective=b''.join(struct.pack('<H',word|((word>>8)&2)) for (word,) in struct.iter_unpack('<H',raw))
    return effective,dict(rawSha256=sha(raw),effectiveSha256=sha(effective),
                          rows=rows,policy='Four appearance selections + fixed last32 bytes, then native full-brightness repack')


def pixels(oam: bytes, vram: bytes, colors: bytes) -> tuple[Image.Image,dict[tuple[int,int],tuple[int,...]]]:
    image=Image.new('RGBA',(160,128))
    opaque={}
    for index in range(40):
        y,x,tile,attr=oam[index*4:index*4+4]
        x-=8; y-=16
        at=(8192 if attr&8 else 0)+(tile&254)*16
        for iy in range(16):
            for ix in range(8):
                pos=(x+ix,y+iy)
                if not (0 <= pos[0] < 160 and 0 <= pos[1] < 128) or pos in opaque:
                    continue
                sy=15-iy if attr&64 else iy
                bit=ix if attr&32 else 7-ix
                lo,hi=vram[at+sy*2:at+sy*2+2]
                color=(lo>>bit&1)|(hi>>bit&1)<<1
                if color==0:
                    continue
                word=u16(colors,(attr&7)*8+color*2)
                rgba=tuple([((word>>s&31)*255+15)//31 for s in (0,5,10)]+[255])
                opaque[pos]=rgba;image.putpixel(pos,rgba)
    return image,opaque


def capture(rom: bytes, directory: Path, stem: str, output: Path) -> dict:
    paths={kind:directory/f'{stem}_{kind}.bin' for kind in ('wram','vram','oam','io')}
    paths.update(state=directory/f'{stem}.State',png=directory/f'{stem}.png')
    wram,vram,oam=(paths[k].read_bytes() for k in ('wram','vram','oam'))
    assert len(wram)==32768 and len(vram)==16384 and len(oam)==160
    assert wram[0x25]==1 and wram[0x26]==1 and wram[0x27]==0
    generated=bytearray();objects=[]
    for at in OBJECTS:
        obj=wram[at:at+35]
        if not obj[0]&64: continue
        parts,record=assemble(rom,obj,40-len(generated)//4)
        objects.append(dict(wramAddress=0xC000+at,rawHex=obj.hex(),frame=record,
                            firstOamIndex=len(generated)//4,emittedPieces=len(parts)))
        generated.extend(b''.join(parts))
        if len(generated)==160:break
    assert generated==wram[0x1E00:0x1E00+len(generated)], (directory.name,stem,'shadow mismatch')
    assert all(wram[0x1E00+i]==240 for i in range(len(generated),160,4))
    # Shadow is the next DMA submission. At some retained frame boundaries the
    # previous hardware OAM is still displayed; preserve that distinction.
    hardware_prefix_matches=oam[:len(generated)]==generated
    source_vram=bytearray(16384);owners=[None]*16384
    for transfer_id in (4,5,15,16):
        transfer=graphics.descriptor(rom,0x1C01C,transfer_id)
        at=transfer['physical_source'];size=transfer['count']*16
        dst=transfer['destination_address']-0x8000+(8192 if transfer['bank_and_flag']&128 else 0)
        source_vram[dst:dst+size]=rom[at:at+size]
        owner=dict(kind='initialTransfer',index=transfer_id,
                   descriptor=source(rom,7,0x401C+transfer_id*6,6),
                   source=source(rom,transfer['source_bank'],transfer['source_address'],size))
        owners[dst:dst+size]=[owner]*size
    uploads=[]
    for slot in range(4):
        object_at=u16(rom,0x2B2D+slot*4)-0xC000
        art=dynamic_art(rom,slot,wram[0x435+slot*4],wram[object_at+4])
        at=art['source']['romOffset'];size=art['source']['bytes'];dst=art['destinationAddress']-0x8000
        data=rom[at:at+size]
        assert vram[dst:dst+size]==data, (directory.name,stem,slot,'dynamic upload mismatch')
        source_vram[dst:dst+size]=data
        owners[dst:dst+size]=[dict(kind='dynamicUpload',**art)]*size
        uploads.append(art)
    visible=[]
    for index in range(40):
        y,x,tile,attr=oam[index*4:index*4+4]
        if not 0 < y < 144 or not 0 < x < 168:continue
        at=(8192 if attr&8 else 0)+(tile&254)*16
        assert owners[at] is not None and all(owner==owners[at] for owner in owners[at:at+32])
        assert source_vram[at:at+32]==vram[at:at+32]
        visible.append(dict(oamIndex=index,rawHex=oam[index*4:index*4+4].hex(),
                            vramOffset=at,bytes=32,owner=owners[at]))
    colors,palette_source=palette(rom,wram)
    _,fields=read_fields(paths['state'])
    assert fields['p_->cpu/mem_/lcd_/objpData_']==colors
    image,opaque=pixels(oam,source_vram,colors)
    native=Image.open(paths['png']).convert('RGBA')
    assert len(opaque)>=100
    for pos,rgba in opaque.items():
        assert native.getpixel(pos)==rgba,(directory.name,stem,pos,rgba,native.getpixel(pos))
    output.mkdir(parents=True,exist_ok=True)
    image.save(output/f'{directory.name}_{stem}_sprites.png')
    return dict(capture=directory.name,stem=stem,objects=objects,
                generatedOamHex=generated.hex(),shadowOamPieces=len(generated)//4,
                hardwareOamPrefixMatchesShadow=hardware_prefix_matches,
                dynamicUploads=uploads,visiblePieces=visible,palette=palette_source,
                nontransparentFramebufferPixels=len(opaque),sourceSpriteRgbaSha256=sha(image.tobytes()),
                artifactHashes={key:sha(path.read_bytes()) for key,path in paths.items()})


def script_trace(rom: bytes, directory: Path) -> dict:
    """Validate the natural dispatcher trace; expectations come from its consumers."""
    run=json.loads((directory/'run.json').read_text())
    assert run['status']=='exited' and run['probeCompleted'] and run['originalsUnchanged']
    assert sha((directory/'input.gbc').read_bytes())==SHA256
    assert run.get('intervention') is None
    path=directory/'trace.tsv'
    rows=[]
    bindings={0x00:0x2CBF,0x02:0x2CC8,0x0E:0x2D1F,0x18:0x2D89,0x2E:0x2DFF,0x34:0x2E32}
    for item in csv.DictReader(path.open(),delimiter='\t'):
        row={key:int(value,10 if key in ('hit','frame','core_cycles') else 16) for key,value in item.items()}
        assert row['PC']==0x2CA2 and row['bus_C021']==2
        row['objectAddress']=row['D']*256+row['E'];row['scriptAddress']=row['H']*256+row['L']
        row['opcode']=rom[0x4000+row['scriptAddress']]
        assert row['opcode'] in bindings
        assert u16(rom,0x2F5B+row['opcode'])==bindings[row['opcode']]
        rows.append(row)
    assert len(rows)==717 and max(row['frame'] for row in rows)<3600
    selected=[row for row in rows if row['objectAddress']==0xC9A4]
    waits=[];requests=[];interrupted=[]
    for index,(before,after) in enumerate(zip(selected,selected[1:])):
        address=before['scriptAddress'];op=before['opcode']
        if op==2:
            duration=rom[0x4000+address+1]
            expected=((before['bus_C9B5'] or duration)-1)&255
            expected_address=address if expected else address+2
            if after['frame']!=before['frame']+1 or after['scriptAddress']!=expected_address:
                interrupted.append(dict(frame=before['frame'],source=source(rom,2,address,2),
                    nextFrame=after['frame'],nextAddress=after['scriptAddress'],
                    policy='External object/action replacement or unobserved update gap; not a proven wait transition'))
                continue
            assert after['bus_C9B5']==expected
            waits.append(dict(frame=before['frame'],nextFrame=after['frame'],
                source=source(rom,2,address,2),beforeCounter=before['bus_C9B5'],
                expectedCounter=expected,nativeCounter=after['bus_C9B5'],nextAddress=expected_address))
        elif op==0x2E:
            desired=rom[0x4000+address+1]
            assert after['frame']==before['frame'] and after['scriptAddress']==address+2
            assert after['bus_C43C']==desired and after['bus_C9A8']==before['bus_C9A8']
            expected_pending=1 if before['bus_C43C']!=desired else before['bus_C43B']
            assert after['bus_C43B']==expected_pending
            applied=next((row for row in selected[index+1:]
                          if row['bus_C9A8']==desired or row['opcode']==0x2E),None)
            latency=(applied['frame']-before['frame'] if applied and applied['bus_C9A8']==desired else None)
            requests.append(dict(frame=before['frame'],source=source(rom,2,address,2),
                desiredFrame=desired,previousAppliedFrame=before['bus_C9A8'],
                pendingAfter=expected_pending,observedApplyLatencyFrames=latency,
                nativeAppliedFrame=applied['bus_C9A8'] if latency is not None else None))
    # These complete source-rooted examples contain only request/wait/stop.
    clips=[]
    for start in (0x56AA,0x56B7,0x56D1,0x56FB,0x5710):
        roots=[i for i in range(88) if u16(rom,0x9479+i*2)==start]
        assert roots
        pos=start;commands=[];ticks=0
        while True:
            op=rom[pos+0x4000]
            assert op in (0,2,0x2E)
            size=1 if op==0 else 2
            item=dict(opcode=op,source=source(rom,2,pos,size))
            if op:
                value=rom[pos+0x4001];item['value']=value
                if op==2:ticks+=value or 256
            commands.append(item);pos+=size
            assert len(commands)<=32
            if op==0:break
        clips.append(dict(rootSelectors=roots,rootPointers=[source(rom,2,0x5479+i*2,2) for i in roots],
                          source=source(rom,2,start,pos-start),commands=commands,
                          waitUpdateCalls=ticks,
                          clockPolicy='One decrement per object-script invocation; queued artwork may apply later; external actions may replace this script'))
    complete=[]
    for index,row in enumerate(selected):
        if row['scriptAddress']!=0x5710:continue
        end=next((following for following in selected[index+1:]
                  if following['scriptAddress'] in (0x5710,0x5724)),None)
        if end and end['scriptAddress']==0x5724:
            assert end['frame']-row['frame']==54
            complete.append(dict(source=source(rom,2,0x5710,21),
                                 firstFrame=row['frame'],stopFrame=end['frame'],waitUpdateCalls=54))
    assert len(complete)==2 and len(waits)>100 and len(requests)>10
    # A separate one-record timer exists. Its source is retained, but this trace
    # observes the general script interpreter, not the 2FA3 timer path.
    assert rom[0x9BD6:0x9BDE]==bytes.fromhex('d85b040004fffeff')
    return dict(capture=directory.name,dispatcherCalls=len(rows),
        objectCounts={f'{obj:04X}':n for obj,n in Counter(row['objectAddress'] for row in rows).items()},
        opcodeCounts={f'{op:02X}':n for op,n in Counter(row['opcode'] for row in rows).items()},
        observedCommands=[dict(source=source(rom,2,address,1 if rom[address+0x4000] in (0,14) else 2),
                               nativeCalls=count) for address,count in sorted(Counter(row['scriptAddress'] for row in rows).items())],
        selectedObjectAddress=0xC9A4,selectedObjectCalls=len(selected),waitTransitions=waits,
        uploadRequests=requests,interruptedWaitContexts=interrupted,sourceClips=clips,
        completeNativeClips=complete,
        separateUnobservedTimer=dict(pointer=source(rom,2,0x5BD6,2),stream=source(rom,2,0x5BD8,6),
            operations=[dict(duration=4,frame=0),dict(duration=4,toggleVisibility=True),dict(loop=True)],
            policy='Source decoded only; no native 2FA3 timing comparison in this run'),
        artifacts={name:sha((directory/name).read_bytes()) for name in ('run.json','trace.tsv','probe.lua','probe-config.lua','probe.txt')})


def main() -> None:
    ap=argparse.ArgumentParser(description=__doc__)
    ap.add_argument('--rom',type=Path)
    ap.add_argument('--output',type=Path,default=ROOT/'TestOutput/gbc-thps1-sprites')
    ap.add_argument('--trace',type=Path,default=ROOT/'TestOutput/gbc-bizhawk/thps1-sprite-script-01')
    args=ap.parse_args();args.output=args.output.resolve()
    args.rom = args.rom or gbc_rom(_DEFAULT_BUILD)
    assert args.output.is_relative_to(ROOT/'TestOutput') and args.output!=ROOT/'TestOutput'
    rom=args.rom.read_bytes();assert sha(rom)==SHA256
    args.output.mkdir(parents=True,exist_ok=True)
    frames=[]
    for group,(_,count) in enumerate(GROUP_TABLES):
        frames.extend(frame(rom,group,index*2) for index in range(count))
    unique={row['source']['romOffset']:row for row in frames}
    raw_output=args.output/'raw-frames';raw_output.mkdir(exist_ok=True)
    for at,row in unique.items():
        (raw_output/f'{at:06x}.bin').write_bytes(bytes.fromhex(row['hex']))
    templates=[]
    for index in range(50):
        pointer=source(rom,2,0x51EF+index*2,2)
        address=u16(rom,pointer['romOffset'])
        assert address==0x5253+index*11
        data=source(rom,2,address,11);raw=rom[data['romOffset']:data['romEndExclusive']]
        assert raw[0]&15 < 8
        templates.append(dict(index=index,pointer=pointer,source=data,hex=raw.hex(),
            group=raw[0]&15,initialFlags=raw[0],initialFlagsAndCamera=raw[1],
            initialPaletteAdd=raw[2],initialFrameBase=raw[3],initialFrameOffset=raw[4],
            initialTileBase=raw[6],scriptState=raw[7],initialScriptSelector=raw[8],
            initialTimerSelector=raw[9],initialTimerState=raw[10]))
    assert templates[-1]['source']['romEndExclusive']==0x9479
    art_output=args.output/'raw-dynamic-art';art_output.mkdir(exist_ok=True)
    raw_art=[]
    for mode in range(4):
        for selector in range(54 if mode<2 else 128):
            art=dynamic_art(rom,0,mode,selector)
            at=art['source']['romOffset'];end=art['source']['romEndExclusive']
            (art_output/f'mode_{mode}_frame_{selector:02d}.bin').write_bytes(rom[at:end])
            record=frame(rom,4 if mode<2 else 3,selector*2)
            assert all((piece['tileOffset']&254)*16+32<=art['source']['bytes'] for piece in record['pieces'])
            raw_art.append(art)
    contexts=[]
    for name,indices in [('thps1-gameplay-02',(2700,3000,3300,3600))]+[
            (f'thps1-level-selector-{i:02d}',(2700,3000)) for i in range(5)]:
        directory=ROOT/'TestOutput/gbc-bizhawk'/name
        run=json.loads((directory/'run.json').read_text())
        assert run['status']=='exited' and run['originalsUnchanged']
        assert sha((directory/'input.gbc').read_bytes())==SHA256
        for number in indices:
            contexts.append(capture(rom,directory,f'frame_{number:06d}',args.output/'native-sprites'))
    evidence=[]
    for name,begin,end in SOURCE_RANGES:
        path=args.output/f'{name}.asm';path.write_text(excerpt(rom,begin,end))
        bank=begin//0x4000;address=begin if bank==0 else 0x4000+begin%0x4000
        evidence.append(dict(role=name,source=source(rom,bank,address,end-begin),excerptSha256=sha(path.read_bytes())))
    timeline=script_trace(rom,args.trace)
    report=dict(schemaVersion=1,sourceSha256=SHA256,
                scope='Source frame records, initial sprite transfers and observed dynamic uploads; no complete scene or universal animation clock',
                tableExtentPolicy='Structural source partitions with exact frame bounds; selector reachability remains separate',
                groupTables=[dict(group=i,count=n,source=source(rom,2,t,n*2)) for i,(t,n) in enumerate(GROUP_TABLES)],
                frames=frames,objectTemplates=templates,rawDynamicArtSources=raw_art,
                sourceEvidence=evidence,nativeContexts=contexts,nativeScriptTrace=timeline,
                totals=dict(structuralFrameSelectors=len(frames),uniqueFrames=len(unique),
                            uniquePieceRecords=sum(len(x['pieces']) for x in unique.values()),
                            sourceObjectTemplates=len(templates),rawDynamicArtSources=len(raw_art),
                            nativeContexts=len(contexts),shadowOamPieces=sum(x['shadowOamPieces'] for x in contexts),
                            hardwareOamPrefixMatches=sum(x['hardwareOamPrefixMatchesShadow'] for x in contexts),
                            dynamicUploads=sum(len(x['dynamicUploads']) for x in contexts),
                            dynamicUploadBytes=sum(a['source']['bytes'] for x in contexts for a in x['dynamicUploads']),
                            nativePaletteColors=len(contexts)*32,
                            sourceOwnedVisiblePieces=sum(len(x['visiblePieces']) for x in contexts),
                            nontransparentFramebufferPixels=sum(x['nontransparentFramebufferPixels'] for x in contexts),
                            nativeScriptDispatches=timeline['dispatcherCalls'],
                            verifiedWaitTransitions=len(timeline['waitTransitions']),
                            verifiedUploadRequests=len(timeline['uploadRequests']),
                            completeNativeScriptTimelines=len(timeline['completeNativeClips'])))
    (args.output/'sprites.json').write_text(json.dumps(report,indent=2)+'\n')
    assert sha(args.rom.read_bytes())==SHA256
    print(json.dumps(report['totals'],indent=2))


if __name__=='__main__':
    main()

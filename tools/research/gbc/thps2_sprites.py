"""Bounded source/native THPS2 CGB sprite and animation research.

Exact-cartridge, read-only source census. Generic piece assembly is separate
from graphics ownership and the actor script timeline; no production edits.
"""
from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
from gbc_sample_paths import gbc_rom
import subprocess
import sys
import time

from PIL import Image

from thps2_levels import ROOT, ROM_SHA256, capture_bytes, load_stage, read_fields, render, sha, source_offset, transfer, word
from thps12_audio_instruction_probe import Cpu

COMMANDS=[('stop',0),('wait',1),('call',2),('return',0),('jump',2),('loopBegin',1),('loopEnd',0),('deleteObject',0),
    ('timedVelocityY',3),('timedVelocityX',3),('timedVelocityXY',5),('stopVelocity',0),('setFrame',1),('incrementFrame',0),
    ('decrementFrame',0),('xorFlags',1),('toggleVisible',0),('selectFrameProgram',1),('selectMovementCallback',1),
    ('addY16',2),('addX16',2),('submitTransfer',1),('setFrameBase',1),('requestSkaterArt',1),('setObject22',1),
    ('setObject10',1),('requestSound',1),('clearVelocityYHigh',0),('show',0),('hide',0),('soundIfVisible',1),
    ('nullDispatch',None),('setPaletteAddend',1),('setSkaterArtMode',1),('flashObjectPalette',0),('restoreObjectPalette',0),
    ('selectFrameProgramFromFrame',1)]


def script_census(rom: bytes) -> dict:
    roots=[word(rom,0xCC3E+i*2) for i in range(248)]
    assert min(p for p in roots if p)==0x4E2E
    commands={};queue=[p for p in roots if p];edges=[]
    while queue:
        pc=queue.pop()
        if pc in commands:continue
        assert 0x4E2E<=pc<0x5E94,f'Animation target outside proven bytecode region: {pc:04X}'
        at=0x8000+pc;opcode=rom[at]
        assert opcode%2==0 and opcode<74
        name,operands=COMMANDS[opcode//2];assert operands is not None
        size=operands+1;raw=rom[at:at+size];targets=[]
        if opcode in(4,8):targets.append(word(raw,1))
        if opcode not in(0,6,8,14):targets.append(pc+size)
        commands[pc]=dict(address=pc,**region(rom,at,size),hex=raw.hex(),opcode=opcode,name=name)
        for target in targets:edges.append(dict(source=pc,target=target));queue.append(target)
    return dict(rootTable=region(rom,0xCC3E,496),roots=[dict(index=i,address=p,status='null' if not p else 'ROM') for i,p in enumerate(roots)],
        commands=[commands[p] for p in sorted(commands)],staticEdges=edges,
        commandTable=region(rom,0x2A5C,74),dispatch=[dict(opcode=i*2,name=name,operandBytes=length,handler=word(rom,0x2A5C+i*2))
            for i,(name,length) in enumerate(COMMANDS)],
        flowScope='Calls include target and continuation; return and counted-loop destinations reside in each object. This static union is not a timeline simulation.')


class TimelineCpu(Cpu):
    """Existing instruction subset with actual RST and source ROM-bank writes."""
    def __init__(self,rom: bytes):super().__init__(rom);self.rom=rom;self.command_visits=[]
    def write_mem(self,address: int,value: int) -> None:
        if 0x2000<=address<0x3000:
            assert value<128
            self.mem[0x4000:0x8000]=self.rom[value*16384:(value+1)*16384]
            return
        if 0x3000<=address<0x4000:assert value==0;return
        super().write_mem(address,value)
    def step(self) -> None:
        if self.pc==0x27DC:self.command_visits.append(dict(address=self.pair(2),opcode=self.mem[self.pair(2)]))
        opcode=self.mem[self.pc]
        if opcode&0xC7==0xC7:
            self.executed+=1;self.pc+=1;self.push(self.pc);self.pc=opcode&0x38
        else:super().step()


def instruction_call(rom: bytes, registers: list[int], wram: bytes, io: bytes) -> TimelineCpu:
    cpu=TimelineCpu(rom);cpu.pc,cpu.sp=registers[:2]
    cpu.r=[registers[3],registers[4],registers[5],registers[6],registers[8],registers[9],0,registers[2]];cpu.f=registers[7]
    cpu.mem[0xC000:0xD000]=wram;cpu.mem[0xFF00:]=io;cpu.write_mem(0x2000,wram[0x21])
    while cpu.pc!=0x275A:
        assert cpu.executed<10000
        cpu.step()
    return cpu


def timeline_model(rom: bytes, before: bytes, object_offset: int=0x911) -> tuple[bytes,list[dict]]:
    """Independent object timeline transcription; unsupported side effects fail.

    This model includes source branch/call/return/counted-loop and simple object
    properties. Art completion is an external native service; only its request
    contract is modeled here. It never calls the instruction interpreter.
    """
    state=bytearray(before);base=object_offset;visits=[]
    def put16(at,value):state[at:at+2]=(value&65535).to_bytes(2,'little')
    if state[base+18]==1:
        state[base+18]=2;put16(base+19,word(rom,0xCC3E+state[base+19]*2));state[base+21]=0
    pc=word(state,base+19)
    for _ in range(4096):
        assert 0x4E2E<=pc<0x5E94
        opcode=rom[0x8000+pc];name,size=COMMANDS[opcode//2];assert not opcode%2 and size is not None
        operand=rom[0x8001+pc:0x8001+pc+size];current=pc;pc+=1+size
        visit=dict(address=current,opcode=opcode,name=name);visits.append(visit)
        if opcode==0:state[base+18]=0;return bytes(state),visits
        if opcode==14:state[base]=0;return bytes(state),visits
        if opcode in(2,16,18,20):
            if not state[base+21]:
                if opcode in(16,20):state[base+5:base+7]=operand[:2]
                if opcode in(18,20):state[base+10:base+12]=operand[2:4] if opcode==20 else operand[:2]
            counter=state[base+21] or operand[-1];state[base+21]=(counter-1)&255
            put16(base+19,current if state[base+21] else pc);visit['outcome']='wait';return bytes(state),visits
        if opcode==4:put16(base+25,pc);pc=word(operand,0)
        elif opcode==6:pc=word(state,base+25)
        elif opcode==8:pc=word(operand,0)
        elif opcode==10:state[base+22]=operand[0];put16(base+23,pc)
        elif opcode==12:
            state[base+22]=(state[base+22]-1)&255
            if state[base+22]:pc=word(state,base+23)
        elif opcode==24:state[base+4]=operand[0]
        elif opcode==26:state[base+4]=(state[base+4]+1)&255
        elif opcode==28:state[base+4]=(state[base+4]-1)&255
        elif opcode==30:state[base+1]^=operand[0]
        elif opcode==32:state[base]^=64
        elif opcode in(34,72):
            if opcode==72:state[base+33]=(state[base+4]-1)&255
            if operand[0]==255:state[base+28]=0
            else:state[base+27]=operand[0];state[base+28]=1
        elif opcode==44:state[base+3]=operand[0]
        elif opcode==46:
            same=state[0x3FF]==operand[0]
            if same:visit['outcome']='sameRequestFastPath'
            elif state[0x3FE]&3:
                put16(base+19,current);visit['outcome']='artBusy';return bytes(state),visits
            else:
                state[0x3FF]=operand[0];state[0x3FE]=1;state[0x629]=0;visit['outcome']='artRequested'
        elif opcode==48:state[base+34]=operand[0]
        elif opcode==50:state[base+16]=operand[0]
        elif opcode==52:visit['externalSoundRequest']=operand[0]
        elif opcode==54:state[base+6]=0
        elif opcode==56:state[base]|=64
        elif opcode==58:state[base]&=191
        elif opcode==64:state[base+2]=operand[0]
        elif opcode==66:
            if state[0x3FE]:put16(base+19,current);visit['outcome']='artBusy';return bytes(state),visits
            state[0x400]=operand[0]
        else:raise ValueError(f'Unmodeled timeline side effect {opcode:02X} at {current:04X}')
    raise ValueError('Timeline model instruction bound exceeded')


def compare_timeline(rom: bytes,directory: Path) -> dict:
    manifest=json.loads((directory/'run.json').read_text());assert manifest['probeCompleted'] and manifest['originalsUnchanged']
    lines=(directory/'timeline.tsv').read_text().splitlines();assert len(lines)%2==0 and len(lines)<=1024
    steps=[];previous=None;opcodes={};outcomes={}
    # Native instructions additionally mutate scratch registers and bank
    # mirrors. The independent semantic model owns these explicit state fields.
    contract=list(range(0x911,0x938))+[0x3FE,0x3FF,0x400,0x629]
    for row in range(0,len(lines),2):
        before,after=[line.split('\t') for line in lines[row:row+2]]
        assert before[0]==after[0] and before[2]=='before' and after[2]=='after'
        values=[int(x,16) for x in before[3:13]];wram=bytes.fromhex(before[13]);native_after=bytes.fromhex(after[13])
        cpu=instruction_call(rom,values,wram,bytes.fromhex(before[14]))
        assert cpu.mem[0xC000:0xD000]==native_after
        model,visits=timeline_model(rom,wram)
        assert all(model[i]==native_after[i] for i in contract)
        assert [(x['address'],x['opcode']) for x in visits]==[(x['address'],x['opcode']) for x in cpu.command_visits]
        for visit in visits:
            opcodes[visit['name']]=opcodes.get(visit['name'],0)+1
            if 'outcome' in visit:outcomes[visit['outcome']]=outcomes.get(visit['outcome'],0)+1
        changes=[] if previous is None else [dict(address=0xC000+i,before=previous[i],after=wram[i]) for i in contract if previous[i]!=wram[i]]
        steps.append(dict(index=int(before[0]),frame=int(before[1]),instructionCount=cpu.executed,
            beforeFixedWramSha256=sha(wram),afterFixedWramSha256=sha(native_after),
            objectBeforeHex=wram[0x911:0x938].hex(),objectAfterHex=native_after[0x911:0x938].hex(),
            globalArtBeforeHex=bytes(wram[i] for i in(0x3FE,0x3FF,0x400,0x629)).hex(),
            globalArtAfterHex=bytes(native_after[i] for i in(0x3FE,0x3FF,0x400,0x629)).hex(),
            externalChangesSincePreviousCall=changes,commands=visits,nativeInstructionFixedWramBytesCompared=4096,
            semanticContractBytesCompared=len(contract)))
        previous=native_after
    return dict(directory=str(directory.relative_to(ROOT)),intervention=manifest['intervention'],
        vmControlRestorationCount=len(manifest.get('vmControlRestorations',[])),
        vmControlRestorations=manifest.get('vmControlRestorations',[]),
        traceSha256=sha((directory/'timeline.tsv').read_bytes()),calls=len(steps),instructions=sum(s['instructionCount'] for s in steps),
        nativeInstructionBytesCompared=len(steps)*4096,semanticContractBytesCompared=len(steps)*len(contract),
        commands=opcodes,outcomes=outcomes,steps=steps,
        scope='Each native timeline call independently starts from retained state; full4096 fixed WRAM bytes match source instructions, and43 object/art-contract bytes plus command visits match a separate semantic model. Between-call art drain and controller effects are recorded boundaries, not simulated.')


def source_instruction_cases(rom: bytes,scripts: dict,directory: Path) -> dict:
    """Every reachable source instruction plus explicit wait/art boundary states.

    These are synthetic WRAM initial states executed through original ROM code,
    separate from actual BizHawk capture comparisons. No cartridge bytes change.
    """
    row=(directory/'timeline.tsv').read_text().splitlines()[0].split('\t')
    registers=[int(x,16) for x in row[3:13]];registers[2]=2
    base=bytes.fromhex(row[13]);io=bytes.fromhex(row[14]);contract=list(range(0x911,0x938))+[0x3FE,0x3FF,0x400,0x629]
    cases=[dict(name=f"source-{c['address']:04X}",pc=c['address'],busy=0,oldFrame=255,timer=0) for c in scripts['commands']]
    for busy in(0,1,2,3,4):
        for same in(False,True):
            cases.append(dict(name=f'art-busy-{busy}-same-{same}',pc=0x5020,busy=busy,oldFrame=0 if same else 1,timer=0))
        cases.append(dict(name=f'mode-busy-{busy}',pc=0x501E,busy=busy,oldFrame=0,timer=0))
    for timer in(0,1,2,31,32,255):cases.append(dict(name=f'wait-counter-{timer}',pc=0x4E2F,busy=0,oldFrame=0,timer=timer))
    rows=[];outcomes={};kinds=set()
    for case in cases:
        before=bytearray(base);before[0x923]=2;before[0x924:0x926]=case['pc'].to_bytes(2,'little')
        before[0x926]=case['timer'];before[0x3FE]=case['busy'];before[0x3FF]=case['oldFrame'];before[0x400]=0;before[0x629]=0
        cpu=instruction_call(rom,registers,before,io);model,visits=timeline_model(rom,before)
        assert all(model[i]==cpu.mem[0xC000+i] for i in contract),case['name']
        assert [(x['address'],x['opcode']) for x in visits]==[(x['address'],x['opcode']) for x in cpu.command_visits],case['name']
        for visit in visits:
            kinds.add(visit['name'])
            if 'outcome' in visit:outcomes[visit['outcome']]=outcomes.get(visit['outcome'],0)+1
        rows.append(dict(**case,instructions=cpu.executed,commands=visits,
            beforeContractSha256=sha(bytes(before[i] for i in contract)),afterContractSha256=sha(bytes(model[i] for i in contract))))
    return dict(cases=len(rows),reachableCommandEntries=len(scripts['commands']),modeledObservedCommandKinds=sorted(kinds),
        instructions=sum(row['instructions'] for row in rows),contractBytesCompared=len(rows)*len(contract),outcomes=outcomes,rows=rows,
        scope='Original source instructions against separately transcribed43-byte object/art state contract, from synthetic bounded initial states. Sound requests are recorded external effects; no full gameplay or audio behavior is inferred.')


def signed(value: int) -> int:
    return value-256 if value&128 else value


def region(rom: bytes, at: int, size: int) -> dict:
    assert size>0 and at//16384==(at+size-1)//16384 and at+size<=len(rom)
    return dict(offset=at,bytes=size,sha256=sha(rom[at:at+size]))


def piece_frame(rom: bytes, address: int) -> tuple[dict,list[list[int]]]:
    at=source_offset(8,address,1);count=rom[at]
    assert count<=40
    size=1+count*5;source_offset(8,address,size)
    pieces=[list(rom[at+1+i*5:at+6+i*5]) for i in range(count)]
    return dict(address=address,**region(rom,at,size),pieceCount=count,pieces=pieces),pieces


def compressed_art(rom: bytes, at: int) -> tuple[bytes,dict]:
    # 2572 reads a four-byte per-frame record; its relative u16 offset points
    # directly to LSB-first token flags. Mode1 clears only D800..D9FF (512B),
    # unlike generic mode0's 2048B clear. Track uninitialized history explicitly.
    delta=word(rom,at);stored_length=word(rom,at+2);start=at+delta;pos=start
    assert at//16384==start//16384
    history=[0]*512+[None]*1536;cursor=0x7EE;output=[];unknown=[];flags=left=0;tokens=0
    def read():
        nonlocal pos
        assert pos//16384==at//16384
        value=rom[pos];pos+=1;return value
    while len(output)<512:
        if left==0:flags=read();left=8
        if flags&1:
            values=[read()]
            history[cursor]=values[0];cursor=(cursor+1)&2047
            output.extend(values)
        else:
            low,high=read(),read();source=((high&0xF0)<<4|low)&2047
            for i in range((high&15)+3):
                value=history[(source+i)&2047]
                if value is None:unknown.append(dict(outputOffset=len(output),historyOffset=(source+i)&2047));value=0
                output.append(value);history[cursor]=value;cursor=(cursor+1)&2047
        flags>>=1;left-=1;tokens+=1
    assert len(output)==512 and pos-start==stored_length
    assert all(0x7DC<=item['historyOffset']<0x7EE for item in unknown)
    return bytes(output),dict(header=region(rom,at,4),headerHex=rom[at:at+4].hex(),relativeOffset=delta,
        declaredStoredBytes=stored_length,tokenSource=region(rom,start,pos-start),decodedBytes=len(output),
        decodedSha256=sha(bytes(output)),uploadedBytes=512,uploadedSha256=sha(bytes(output[:512])),
        finalTokenExtraBytes=len(output)-512,tokens=tokens,outsideResetHistoryReads=unknown,
        historyPolicy='Outside the512-byte per-frame clear, every pre-write read is in07DC..07ED, initially zeroed by cartridge boot and untouched by this512-byte output schedule. No prior-frame tail07EE..07FF is read.')


def piece_census(rom: bytes) -> dict:
    roots=[word(rom,0x201C7+i*2) for i in range(18)];tables=[];frames={}
    for kind,start in enumerate(roots):
        end=0x46BF if kind==0 else 0x49FB if kind==1 else roots[kind+1] if kind<17 else 0x68D5
        assert (end-start)%2==0
        records=[]
        for index in range((end-start)//2):
            pointer=0x1C000+start+index*2;address=word(rom,pointer)
            if address>=0x8000:
                assert kind==0 and index==12 and address==0xC402
                records.append(dict(index=index,pointer=region(rom,pointer,2),address=address,status='runtimeFrame; not source-ROM assembly'))
            else:
                frame,_=piece_frame(rom,address);frames[address]=frame
                records.append(dict(index=index,pointer=region(rom,pointer,2),address=address,status='ROM'))
        tables.append(dict(kind=kind,rootPointer=region(rom,0x201C7+kind*2,2),table=region(rom,0x1C000+start,end-start),records=records))
    return dict(rootTable=region(rom,0x201C7,36),tables=tables,frames=[frames[a] for a in sorted(frames)],
        additionalUnboundFrame=dict(kind=8,index=56,status='Piece table has57 records; corresponding character3 mode3 art table has56. Final piece pointer is retained without invented graphics ownership.'))


def render_body(rom: bytes, pieces: list[list[int]], art: bytes, palette: bytes) -> tuple[Image.Image,dict]:
    assert len(pieces)==16 and len(art)==512
    min_y=min(signed(p[0]) for p in pieces);min_x=min(signed(p[1]) for p in pieces)
    width=max(signed(p[1])+8 for p in pieces)-min_x;height=max(signed(p[0])+16 for p in pieces)-min_y
    assert (width,height)==(32,32)
    image=Image.new('RGBA',(width,height));pixels=image.load()
    for dy,dx,tile,xor_flags,or_flags in reversed(pieces):
        attr=xor_flags|or_flags;assert tile<=30 and not tile&1 and attr&0x88==0
        for y in range(16):
            sy=15-y if attr&64 else y;at=tile*16+sy*2
            for x in range(8):
                bit=x if attr&32 else 7-x;color=(art[at]>>bit&1)|(art[at+1]>>bit&1)<<1
                if color:
                    rgb=word(palette,(attr&7)*8+color*2)
                    pixels[signed(dx)-min_x+x,signed(dy)-min_y+y]=tuple([((rgb>>shift&31)*255+15)//31 for shift in(0,5,10)]+[255])
    return image,dict(width=width,height=height,minimumOamOffsetX=min_x,minimumOamOffsetY=min_y,
        pixelAnchorOffsetX=min_x-8,pixelAnchorOffsetY=min_y-16,rgbaSha256=sha(image.tobytes()))


def body_frame_census(rom: bytes,contexts: list[dict],tables: dict[int,list[dict]],output: Path) -> list[dict]:
    rows=[];cache={}
    for context in contexts:
        palette,palette_info=body_palette(rom,context['character'],0)
        kind=context['spriteKind'];root=word(rom,0x201C7+kind*2);records=tables[context['tableAddress']]
        sheet=Image.new('RGBA',(512,((len(records)+15)//16)*32));frames=[]
        for index,record in enumerate(records):
            address=word(rom,0x1C000+root+index*2);source,pieces=piece_frame(rom,address)
            if record['kind']=='raw':at=record['source']['offset'];art=rom[at:at+512]
            else:art,_=compressed_art(rom,record['compression']['header']['offset'])
            key=(record['uploadedSha256'],address,sha(palette))
            if key not in cache:cache[key]=render_body(rom,pieces,art,palette)
            image,metadata=cache[key];sheet.paste(image,(index%16*32,index//16*32))
            frames.append(dict(index=index,pieceAddress=address,artDescriptorOffset=record['descriptor']['offset'],
                uploadedSha256=record['uploadedSha256'],**metadata))
        name=f"character_{context['character']:02}_mode_{context['mode']}_clothing_0.png";sheet.save(output/name)
        rows.append(dict(character=context['character'],mode=context['mode'],spriteKind=kind,palette=palette_info,
            sheet=name,sheetRgbaSha256=sha(sheet.tobytes()),frames=frames,
            orderPolicy='Source frame-index contact sheet; this order is not an animation timeline'))
    return rows


def compare_compressed_capture(rom: bytes,directory: Path) -> dict:
    manifest=json.loads((directory/'run.json').read_text());assert manifest['probeCompleted'] and manifest['originalsUnchanged']
    descriptor=0x1C258;raw=rom[descriptor:descriptor+4]
    assert raw.hex()=='00480050'
    at=source_offset(raw[1],word(raw,2),4);decoded,codec=compressed_art(rom,at);rows=[]
    for frame in(3220,3240):
        stem=directory/f'frame_{frame:06}';wram=capture_bytes(stem,'wram');vram=capture_bytes(stem,'vram')
        assert wram[0x3FE:0x401]==bytes([0,0,1]) and wram[0x629]==0
        assert wram[0x911]&31==3 and wram[0x915]==0
        assert wram[0x2000:0x2200]==vram[:512]==decoded
        assert wram[0x2FDC:0x2FEE]==bytes(18)
        rows.append(dict(frame=frame,stateSha256=sha(stem.with_suffix('.State').read_bytes()),
            sourceDecodedSha256=sha(decoded),nativeVramSha256=sha(vram[:512]),nativeWram2Sha256=sha(wram[0x2000:0x2200]),
            zeroHistorySeedHex=wram[0x2FDC:0x2FEE].hex()))
    return dict(directory=str(directory.relative_to(ROOT)),intervention=manifest['intervention'],
        descriptor=region(rom,descriptor,4),compression=codec,frames=rows)


def art_census(rom: bytes) -> tuple[list[dict],dict[int,list[dict]]]:
    roots=[word(rom,0x1C000+i*2) for i in range(52)];starts=sorted(set(roots));tables={}
    for start in starts:
        end=starts[starts.index(start)+1] if start!=starts[-1] else 0x71EC
        assert (end-start)%4==0
        records=[]
        for index in range((end-start)//4):
            at=0x18000+start+index*4;raw=rom[at:at+4];size=raw[0]*16
            bank=raw[1];address=word(raw,2);source=source_offset(bank,address,4 if size==0 else size)
            row=dict(index=index,descriptor=region(rom,at,4),descriptorHex=raw.hex(),bank=bank,address=address)
            if size:
                assert size==512
                row.update(kind='raw',source=region(rom,source,size),uploadedSha256=sha(rom[source:source+size]))
            else:
                decoded,codec=compressed_art(rom,source)
                row.update(kind='compressed',compression=codec,uploadedSha256=sha(decoded[:512]))
            records.append(row)
        tables[start]=records
    contexts=[]
    for character in range(13):
        for mode in range(4):
            at=0x1C000+(character*4+mode)*2;root=roots[character*4+mode]
            contexts.append(dict(character=character,mode=mode,pointer=region(rom,at,2),tableAddress=root,
                table=region(rom,0x18000+root,len(tables[root])*4),records=len(tables[root]),spriteKind=mode+2 if mode<3 else character+5))
    return contexts,tables


def body_palette(rom: bytes, character: int, clothing: int) -> tuple[bytes,dict]:
    # 6:5DDC..5E06 wraps the actual clothing selector through 0,1,2.
    # The fourth stored word is retained by palette_census as unbound metadata.
    assert 0<=character<13 and 0<=clothing<3
    skin=0x1116C+character*16;shared=0x1123C;selected=0x1126C+character*8+clothing*2
    palette=bytearray(rom[skin:skin+16]+rom[shared:shared+48]);palette[14:16]=rom[selected:selected+2]
    return bytes(palette),dict(character=character,clothing=clothing,skin=region(rom,skin,16),
        shared=region(rom,shared,48),clothingWord=region(rom,selected,2),replacementOffset=14,sha256=sha(palette))


def palette_census(rom: bytes) -> dict:
    return dict(skinTable=region(rom,0x1116C,13*16),shared=region(rom,0x1123C,48),
        clothingTable=region(rom,0x1126C,13*8),selectableClothingIndices=[0,1,2],
        consumer=region(rom,0x1CEA,0x1D35-0x1CEA),selector=region(rom,0x19DDC,0x19E24-0x19DDC),
        variants=[dict(**info,bytesHex=palette.hex()) for character in range(13) for clothing in range(3)
            for palette,info in [body_palette(rom,character,clothing)]],
        unboundFourthWords=[dict(character=c,**region(rom,0x1126C+c*8+6,2),value=word(rom,0x1126C+c*8+6)) for c in range(13)],
        policy='Three selectable clothing values; unlock bits may hide values1 and2. The fourth stored word is not promoted as an authored clothing selection.')


def emit_object(rom: bytes, object_bytes: bytes, skater: bool, wram: bytes) -> tuple[bytes,dict]:
    obj=object_bytes;kind=obj[0]&31;flags=obj[1]&0xF0
    assert kind<18
    frame_index=(obj[3]+obj[4])&127
    root=word(rom,0x201C7+kind*2);pointer=0x20000+root-0x4000+frame_index*2
    address=word(rom,pointer)
    if address>=0x8000:raise ValueError(f'Runtime piece pointer {address:04X}; not a ROM-owned frame')
    frame,pieces=piece_frame(rom,address)
    y=word(obj,8)-(16 if flags&64 else 0);x=word(obj,13)-(8 if flags&32 else 0)
    if skater:y+=signed(wram[0x467]);x+=signed(wram[0x468])
    result=bytearray()
    for dy,dx,tile,xor_flags,or_flags in pieces:
        py=(y+signed((-dy)&255 if flags&64 else dy))&65535
        px=(x+signed((-dx)&255 if flags&32 else dx))&65535
        if py>=160 or px>=168:continue
        result.extend((py,px,(tile+obj[17])&255,(((xor_flags^flags)|or_flags)+obj[2])&255))
    return bytes(result),dict(kind=kind,frameIndex=frame_index,pointer=region(rom,pointer,2),frame=frame,
        objectHex=obj.hex(),flags=flags,baseY=y,baseX=x,emittedPieces=len(result)//4)


def native_captures(rom: bytes, output: Path) -> list[dict]:
    rows=[];directory=ROOT/'TestOutput/gbc-bizhawk/thps2-level-natural-03'
    for frame_number in (3300,3600,3900,4200):
        stem=directory/f'frame_{frame_number:06}';wram=capture_bytes(stem,'wram');vram=capture_bytes(stem,'vram');oam=capture_bytes(stem,'oam')
        assert wram[0x25] and wram[0x26] and not wram[0x27]
        emitted=bytearray();objects=[]
        for index in range(20):
            obj=wram[0x800+index*39:0x800+(index+1)*39]
            if not obj[0]&64:continue
            pieces,info=emit_object(rom,obj,index==7,wram)
            available=40-len(emitted)//4;pieces=pieces[:available*4];emitted.extend(pieces)
            info.update(objectIndex=index,objectAddress=0xC800+index*39);objects.append(info)
        # The skater's assembly matches current WRAM; a moving secondary actor
        # can already be ahead of the OAM DMA snapshot. Preserve that difference.
        assert oam[:64]==emitted[:64] and all(oam[i]==0xF0 for i in range(len(emitted),160,4))
        character,mode,body_frame=wram[0x273],wram[0x400],wram[0x3FF]
        root=word(rom,0x1C000+(character*4+mode)*2);at=0x18000+root+body_frame*4;raw=rom[at:at+4]
        assert raw[0]==32
        art_at=source_offset(raw[1],word(raw,2),512);body=rom[art_at:art_at+512]
        assert vram[:512]==body
        assert wram[0x2FDC:0x2FEE]==bytes(18)
        palette,palette_info=body_palette(rom,character,wram[0x274]);_,fields=read_fields(stem.with_suffix('.State'))
        assert fields['p_->cpu/mem_/lcd_/objpData_']==palette
        pixels=bytearray(160*144*4)
        # Lower OAM index wins on CGB; the first16 pieces use8 entries per line.
        # Transparent index0 reveals the overlapping clothing layer underneath.
        for piece in range(15,-1,-1):
            py,px,tile,attr=emitted[piece*4:piece*4+4];top,left=py-16,px-8
            assert attr&0x88==0
            for y in range(16):
                sy=15-y if attr&64 else y;start=(tile&254)*16+sy*2
                for x in range(8):
                    if not (0<=top+y<144 and 0<=left+x<160):continue
                    sx=7-x if attr&32 else x;bit=7-sx
                    color=(body[start]>>bit&1)|(body[start+1]>>bit&1)<<1
                    if not color:continue
                    rgb=word(palette,(attr&7)*8+color*2);at_pixel=((top+y)*160+left+x)*4
                    pixels[at_pixel:at_pixel+4]=bytes([((rgb>>s&31)*255+15)//31 for s in(0,5,10)]+[255])
        actual=Image.open(stem.with_suffix('.png')).convert('RGBA').tobytes();source_visible=bytearray();native_visible=bytearray()
        for pixel in range(160*128):
            at_pixel=pixel*4
            if pixels[at_pixel+3]:source_visible.extend(pixels[at_pixel:at_pixel+4]);native_visible.extend(actual[at_pixel:at_pixel+4])
        assert source_visible==native_visible
        Image.frombytes('RGBA',(160,144),bytes(pixels)).save(output/f'natural-{frame_number:06}-source-skater.png')
        row=dict(frame=frame_number,stateSha256=sha(stem.with_suffix('.State').read_bytes()),
            sourceOamHex=emitted.hex(),emittedPieces=len(emitted)//4,objects=objects,
            bodyArtDescriptor=region(rom,at,4),bodyArt=region(rom,art_at,512),bodyFrame=body_frame,
            character=character,mode=mode,palette=palette_info,sourceSkaterOamMatchesNative=True,
            compressedBootZeroSeedHex=wram[0x2FDC:0x2FEE].hex(),
            allObjectOamDifferentBytes=[i for i,(a,b) in enumerate(zip(emitted,oam)) if a!=b],
            visibleSkaterPixels=len(source_visible)//4,sourceVisibleRgbaSha256=sha(source_visible),nativeVisibleRgbaSha256=sha(native_visible),
            sourceBodyArtMatchesNative=True,sourceObjectPaletteMatchesNative=True)
        rows.append(row)
    return rows


def native_art_probe(rom_path: Path, output: Path, *, timeline: bool=False, timeline_selector: int=48,
                     preserve_timeline: bool=False) -> None:
    """Private controlled mode1/frame0 request, after a natural level load."""
    assert os.name=='nt'
    last_frame=3600 if timeline else 3240
    command=[sys.executable,'-B',str(ROOT/'tools/research/gbc/run_bizhawk_probe.py'),str(rom_path),
        '--output',str(output),'--frames',str(last_frame),'--capture-every','20' if not timeline else '100',
        '--press','1200:Start:8','--press','1500:A:8','--press','1800:A:8',
        '--press','2100:Down:8','--press','2200:A:8','--press','2500:A:8',
        '--press','2800:A:8','--press','3100:A:8','--prepare-only']
    subprocess.run(command,check=True,cwd=ROOT)
    probe=output/'probe.lua';script=probe.read_text(encoding='utf-8')
    hook='''
local thps2_art_id = nil
local thps2_art_hits = 0
local function start_thps2_art()
  thps2_art_id = event.onmemoryexecute(function()
    if emu.framecount() < 3200 then return end
    assert(thps2_art_hits == 0,"THPS2 art intervention repeated")
    thps2_art_hits = 1
    local addresses = {0xC26D,0xC3FE,0xC3FF,0xC400}
    local selected = {1,1,0,1}
    local before = {}
    for i,address in ipairs(addresses) do
      before[i] = memory.read_u8(address,"System Bus")
      memory.write_u8(address,selected[i],"System Bus")
      assert(memory.read_u8(address,"System Bus") == selected[i],"THPS2 art selector failed")
    end
    write_log(string.format("thps2-art frame=%d before=%d,%d,%d,%d after=1,1,0,1",
      emu.framecount(),before[1],before[2],before[3],before[4]))
    assert(event.unregisterbyid(thps2_art_id),"THPS2 art unregister failed")
    thps2_art_id = nil
  end,0x2502,"nm-thps2-compressed-source-art","System Bus")
end
'''
    if timeline:
        hook='''
local thps2_art_hits = 0
local thps2_steps = 0
local thps2_active = nil
local thps2_timeline = assert(io.open(out .. "timeline.tsv","w"))
local function memory_hex(address,length)
  local bytes=memory.read_bytes_as_array(address,length,"System Bus")
  local parts={}
  for i,value in ipairs(bytes) do parts[i]=string.format("%02X",value) end
  return table.concat(parts)
end
local function timeline_row(phase)
  thps2_timeline:write(string.format("%d\\t%d\\t%s\\t%s\\t%s\\t%s\\n",thps2_steps,emu.framecount(),phase,
    registers(),memory_hex(0xC000,4096),memory_hex(0xFF00,256)))
  thps2_timeline:flush()
end
local function start_thps2_art()
  local selector_id=nil
  selector_id=event.onmemoryexecute(function()
    if emu.framecount()<3200 then return end
    assert(thps2_art_hits==0,"THPS2 timeline selector repeated")
    thps2_art_hits=1
    local before=memory_hex(0xC911,39)
    memory.write_u8(0xC923,1,"System Bus")
    memory.write_u8(0xC924,48,"System Bus")
    memory.write_u8(0xC926,0,"System Bus")
    write_log("thps2-art frame="..emu.framecount().." timeline-selector=48 before="..before.." after="..memory_hex(0xC911,39))
    assert(event.unregisterbyid(selector_id),"THPS2 timeline selector unregister failed")
  end,0x2718,"nm-thps2-timeline-selector","System Bus")
  event.onmemoryexecute(function()
    if emu.framecount()<3180 or emu.framecount()>3600 then return end
    local regs=emu.getregisters()
    if regs.D*256+regs.E~=0xC911 then return end
    assert(thps2_active==nil,"THPS2 timeline nested entry")
    thps2_steps=thps2_steps+1
    assert(thps2_steps<=512,"THPS2 timeline step bound exceeded")
    thps2_active=true
    timeline_row("before")
  end,0x27B6,"nm-thps2-timeline-before","System Bus")
  event.onmemoryexecute(function()
    if not thps2_active then return end
    timeline_row("after")
    thps2_active=nil
  end,0x275A,"nm-thps2-timeline-after","System Bus")
end
'''
        assert 0<=timeline_selector<248 and word(rom_path.read_bytes(),0xCC3E+timeline_selector*2)!=0
        hook=hook.replace('write_u8(0xC924,48,','write_u8(0xC924,'+str(timeline_selector)+',')
        hook=hook.replace('timeline-selector=48','timeline-selector='+str(timeline_selector))
        if preserve_timeline:
            hook=hook.replace('local thps2_active = nil','local thps2_active = nil\nlocal thps2_previous_vm = nil')
            hook=hook.replace('    thps2_active=nil','    thps2_previous_vm=memory.read_bytes_as_array(0xC923,9,"System Bus")\n    thps2_active=nil')
            old='    assert(event.unregisterbyid(selector_id),"THPS2 timeline selector unregister failed")'
            hook=hook.replace(old,'')
            hook=hook.replace('    assert(thps2_art_hits==0,"THPS2 timeline selector repeated")',
                '''    if thps2_art_hits~=0 then
      if thps2_previous_vm and emu.framecount()<=3600 then
        local before=memory_hex(0xC923,9)
        for i,value in ipairs(thps2_previous_vm) do memory.write_u8(0xC922+i,value,"System Bus") end
        write_log("thps2-timeline-restore frame="..emu.framecount().." before="..before.." after="..memory_hex(0xC923,9))
      end
      return
    end''')
    assert script.count('local function main()')==1 and script.count('  start_level_override()')==1
    script=script.replace('local function main()',hook+'\nlocal function main()').replace('  start_level_override()',
        '  start_level_override()\n  start_thps2_art()')
    script=script.replace('  stop_level_override()\n  write_log("complete frame=',
        '  stop_level_override()\n  assert(thps2_art_hits == 1,"THPS2 art intervention absent")\n  write_log("complete frame=')
    capture_condition='if frame % cfg.capture_every == 0 or frame == cfg.last_frame then capture() end'
    assert script.count(capture_condition)==1
    script=script.replace(capture_condition,'if frame >= 3180 and (frame % cfg.capture_every == 0 or frame == cfg.last_frame) then capture() end')
    probe.write_text(script,encoding='utf-8')
    manifest_path=output/'run.json';manifest=json.loads(manifest_path.read_text())
    manifest['intervention']=dict(kind='controlledCompressedSkaterArt',hookAddress=0x2502,firstEligibleFrame=3200,
        writes=[dict(address=a,value=v) for a,v in zip((0xC26D,0xC3FE,0xC3FF,0xC400),(1,1,0,1))],
        scope='Freeze gameplay actor-update gate; request native mode1/frame0 art. Natural animation scheduling is not claimed.',
        privateProbeSha256=sha(probe.read_bytes()))
    if timeline:
        manifest['intervention'].update(kind='controlledNativeAnimationSelector',hookAddress=0x2718,
            writes=[dict(address=a,value=v) for a,v in zip((0xC923,0xC924,0xC926),(1,timeline_selector,0))],
            scope=f'One original script selector{timeline_selector}; native controller and animation scheduling continue. Each skater timeline call records full before/after state; external changes remain explicit.')
        if preserve_timeline:manifest['intervention']['vmControlRestoration']=dict(firstAddress=0xC923,bytes=9,
            maximumFrames=400,source='previous original native timeline return',scope='Controlled VM timing independent of controller script replacement; no coordinates, art, ROM, PC or SP modified')
    startup=subprocess.STARTUPINFO();startup.dwFlags|=subprocess.STARTF_USESHOWWINDOW;startup.wShowWindow=subprocess.SW_HIDE
    start=time.monotonic()
    with (output/'stdout.txt').open('wb') as stdout,(output/'stderr.txt').open('wb') as stderr:
        process=subprocess.Popen(manifest['command'],cwd=output/'runtime',env=dict(os.environ,NM_GBC_PROBE_CONFIG=str(output/'probe-config.lua')),
            startupinfo=startup,creationflags=subprocess.CREATE_NO_WINDOW,stdout=stdout,stderr=stderr)
        manifest.update(status='running',pid=process.pid);manifest_path.write_text(json.dumps(manifest,indent=2))
        try:code=process.wait(timeout=180);manifest.update(status='exited',exitCode=code)
        except subprocess.TimeoutExpired:process.kill();process.wait();manifest.update(status='timeout',exitCode=process.returncode)
    log=(output/'probe.txt').read_text() if (output/'probe.txt').exists() else ''
    manifest['elapsedSeconds']=round(time.monotonic()-start,3)
    manifest['probeCompleted']=f'complete frame={last_frame} ' in log
    manifest['originalsUnchanged']=all(sha(Path(p).read_bytes())==value for p,value in manifest['originalHashes'].items())
    manifest['interventionApplications']=[line for line in log.splitlines() if line.startswith('thps2-art ')]
    if preserve_timeline:manifest['vmControlRestorations']=[line for line in log.splitlines() if line.startswith('thps2-timeline-restore ')]
    manifest['interventionAppliedExactlyOnce']=len(manifest['interventionApplications'])==1
    manifest_path.write_text(json.dumps(manifest,indent=2)+'\n',encoding='utf-8')
    assert all(manifest[k] for k in('probeCompleted','originalsUnchanged','interventionAppliedExactlyOnce'))
    print(json.dumps({k:manifest[k] for k in('status','probeCompleted','originalsUnchanged','interventionAppliedExactlyOnce')}))


def write_catalog_golden(rom: bytes, report: dict, path: Path) -> None:
    """Independent Python/ROM/native evidence; never reads production output."""
    tables=[]
    for table in report['uniqueArtTables']:
        rows=[]
        for record in table['records']:
            row={k:v for k,v in record.items() if k!='compression'}
            if 'compression' in record:
                codec=record['compression']
                row['compression']={k:v for k,v in codec.items() if k!='outsideResetHistoryReads'}
                row['compression']['bootZeroSeedReadCount']=len(codec['outsideResetHistoryReads'])
            rows.append(row)
        tables.append(dict(address=table['address'],records=rows))
    alternate=[]
    for context in report['artContexts']:
        record=next(t for t in report['uniqueArtTables'] if t['address']==context['tableAddress'])['records'][0]
        art=rom[record['source']['offset']:record['source']['offset']+512] if record['kind']=='raw' else compressed_art(rom,record['compression']['header']['offset'])[0]
        address=word(rom,0x1C000+word(rom,0x201C7+context['spriteKind']*2));_,pieces=piece_frame(rom,address)
        for clothing in(1,2):
            palette,_=body_palette(rom,context['character'],clothing);image,metadata=render_body(rom,pieces,art,palette)
            alternate.append(dict(contextIndex=context['character']*4+context['mode'],frameIndex=0,clothingIndex=clothing,**metadata))
    native=[]
    for capture in report['nativeComparisons']:
        stem=ROOT/'TestOutput/gbc-bizhawk/thps2-level-natural-03'/f"frame_{capture['frame']:06}"
        wram=capture_bytes(stem,'wram');oam=capture_bytes(stem,'oam');vram=capture_bytes(stem,'vram')
        _,fields=read_fields(stem.with_suffix('.State'));actual=Image.open(stem.with_suffix('.png')).convert('RGBA')
        obj=wram[0x911:0x938];source=capture['bodyArt'];art=rom[source['offset']:source['offset']+512]
        palette,_=body_palette(rom,capture['character'],0);pieces=capture['objects'][0]['frame']['pieces']
        canvas,metadata=render_body(rom,pieces,art,palette);retained=bytearray();count=0
        base_x=word(obj,13)+signed(wram[0x468]);base_y=word(obj,8)+signed(wram[0x467])
        for y in range(32):
            for x in range(32):
                color=canvas.getpixel((x,y))
                if not color[3]:continue
                px=base_x-9-metadata['minimumOamOffsetX']-x if obj[1]&32 else base_x+metadata['minimumOamOffsetX']-8+x
                py=base_y-17-metadata['minimumOamOffsetY']-y if obj[1]&64 else base_y+metadata['minimumOamOffsetY']-16+y
                assert 0<=px<160 and 0<=py<128
                observed=actual.getpixel((px,py));assert observed==color
                retained.extend(observed);count+=1
        assert count==capture['visibleSkaterPixels']
        native.append(dict(frame=capture['frame'],contextIndex=capture['character']*4+capture['mode'],frameIndex=capture['bodyFrame'],
            clothingIndex=0,stateSha256=capture['stateSha256'],nativeOamHex=oam[:64].hex(),objectHex=obj.hex(),
            nativeArtSha256=sha(vram[:512]),nativePaletteSha256=sha(fields['p_->cpu/mem_/lcd_/objpData_']),
            opaquePixelCount=count,nativeOpaqueCanvasOrderRgbaSha256=sha(retained),
            scope='Only source-opaque pixels; native framebuffer samples reordered into authored canvas coordinates using recorded object/global flip state. Transparency and whole-game object scheduling are not native framebuffer claims.'))
    golden=dict(romSha256=ROM_SHA256,provenance='Independent Python source census and retained native captures; no production catalog/export data consumed',
        artRootTable=report['artRootTable'],contexts=report['artContexts'],bodyFrames=report['bodyFrames'],
        artTables=tables,pieceCensus=report['pieceCensus'],palettes=report['palettes'],scripts=report['scripts'],
        alternateClothingFrames=alternate,nativeFrames=native,compressedNativeComparison=report['compressedNativeComparison'])
    path.parent.mkdir(parents=True,exist_ok=True);path.write_text(json.dumps(golden,indent=2)+'\n',encoding='utf-8')


def main() -> None:
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--rom',type=Path)
    parser.add_argument('--output',type=Path,default=ROOT/'TestOutput/gbc-thps2-sprites')
    parser.add_argument('--golden',type=Path,help='Write independent immutable-catalog reference data to this JSON path')
    parser.add_argument('--native-art-probe',action='store_true')
    parser.add_argument('--native-timeline-probe',action='store_true')
    parser.add_argument('--preserve-timeline-state',action='store_true')
    parser.add_argument('--timeline-selector',type=int,default=48);args=parser.parse_args()
    output=args.output.resolve();assert output.is_relative_to(ROOT/'TestOutput') and output!=ROOT/'TestOutput'
    rom_path=args.rom or gbc_rom("Tony Hawk's Pro Skater 2 (2000-11, GBC - Final)")
    rom=rom_path.read_bytes();assert len(rom)==2097152 and sha(rom)==ROM_SHA256
    if args.native_art_probe or args.native_timeline_probe:
        native_art_probe(rom_path.resolve(),output,timeline=args.native_timeline_probe,timeline_selector=args.timeline_selector,
            preserve_timeline=args.preserve_timeline_state);return
    output.mkdir(parents=True,exist_ok=True)
    contexts,tables=art_census(rom);records=[record for table in tables.values() for record in table]
    native=native_captures(rom,output)
    scripts=script_census(rom)
    timelines=[compare_timeline(rom,ROOT/'TestOutput/gbc-bizhawk'/name) for name in
        ('thps2-sprites-timeline-01','thps2-sprites-timeline-loop-01','thps2-sprites-timeline-loop-02')]
    cases=source_instruction_cases(rom,scripts,ROOT/'TestOutput/gbc-bizhawk/thps2-sprites-timeline-01')
    result=dict(romSha256=ROM_SHA256,artRootTable=region(rom,0x1C000,104),artContexts=contexts,
        uniqueArtTables=[dict(address=at,records=table) for at,table in tables.items()],
        compressedBootZeroSeedRecords=sum(bool(r['compression']['outsideResetHistoryReads']) for r in records if r['kind']=='compressed'),
        rawRecords=sum(r['kind']=='raw' for r in records),compressedRecords=sum(r['kind']=='compressed' for r in records),
        pieceCensus=piece_census(rom),bodyFrames=body_frame_census(rom,contexts,tables,output),
        palettes=palette_census(rom),
        nativeComparisons=native,compressedNativeComparison=compare_compressed_capture(rom,ROOT/'TestOutput/gbc-bizhawk/thps2-sprites-compressed-01'),
        scripts=scripts,nativeTimelineComparisons=timelines,sourceInstructionCases=cases,
        unsupported='Complete generic sprite graphics ownership, actor/controller simulation and timed playback integration remain open; this source/native research does not claim a full gameplay sequencer')
    (output/'sprites.json').write_text(json.dumps(result,indent=2)+'\n',encoding='utf-8')
    if args.golden:write_catalog_golden(rom,result,args.golden)
    print(json.dumps({k:result[k] for k in ('rawRecords','compressedRecords','compressedBootZeroSeedRecords')}))


if __name__=='__main__':main()

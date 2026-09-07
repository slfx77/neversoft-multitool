"""Independent native sprite oracle: ROM inputs, recorded WRAM changes, OAM and pixels.

Controlled poses verify assembly, not authored scene combinations. Natural menu
and group3 contexts separately establish actual art/palette ownership. This does
not implement sprite/BG composition or a universal animation clock.
"""
from __future__ import annotations

import argparse
from collections import Counter
import csv
import json
from pathlib import Path
import struct

from thps1_sprite_cases import cases
from thps1_sprites import (OBJECTS, ROM_PATH, ROOT, SHA256, assemble, dynamic_art,
                          graphics, pixels, read_fields, sha, source)


def rows(path: Path) -> list[dict]:
    with path.open() as handle:
        return list(csv.DictReader(handle, delimiter='\t'))


def repack(raw: bytes) -> bytes:
    return b''.join(struct.pack('<H',word | ((word >> 8) & 2))
                    for (word,) in struct.iter_unpack('<H',raw))


def snapshot(directory: Path, stem: str) -> dict:
    from PIL import Image
    data = {name:(directory/f'{stem}_{name}.bin').read_bytes()
            for name in ('wram','vram','oam','io')}
    assert tuple(len(data[name]) for name in data) == (32768,16384,160,256)
    _,fields = read_fields(directory/f'{stem}.State')
    data['palette'] = fields['p_->cpu/mem_/lcd_/objpData_']
    data['image'] = Image.open(directory/f'{stem}.png').convert('RGBA')
    return data


def check_run(directory: Path) -> dict:
    run = json.loads((directory/'run.json').read_text())
    assert run['status']=='exited' and run['probeCompleted'] and run['originalsUnchanged']
    assert sha((directory/'input.gbc').read_bytes()) == SHA256
    assert sha((directory/'probe.lua').read_bytes()) == run['probeSource']['sha256']
    return run


def check_pixels(data: dict, output: Path, oam: bytes | None = None) -> int:
    image,opaque = pixels(oam if oam is not None else data['oam'],data['vram'],data['palette'])
    assert opaque, 'Need actual visible evidence'
    for pos,value in opaque.items():
        assert data['image'].getpixel(pos)==value, (output.name,pos,value,data['image'].getpixel(pos))
    image.save(output)
    return len(opaque)


def controlled(rom: bytes, directory: Path, suite: str, output: Path) -> dict:
    run=check_run(directory);expected=cases(rom,suite)
    assert run['intervention']['cases']==expected and run['interventionValid']
    assert [row['id'] for row in run['spriteCasesCompleted']]==[case['id'] for case in expected]
    changes=rows(directory/'interventions.tsv');trace=rows(directory/'sprite-trace.tsv')
    before_rows=[row for row in trace if row['phase'].endswith('-before')]
    after_rows=[row for row in trace if row['phase'].endswith('-after')]
    assert len(before_rows)==len(after_rows)<=len(expected)*48
    registers=('PC','SP','A','B','C','D','E','F','H','L','frame','core_cycles','case')
    total_changed=0
    for number,(before,after) in enumerate(zip(before_rows,after_rows),1):
        assert all(before[key]==after[key] for key in registers), 'Intervention changed CPU state'
        case=next(case for case in expected if case['id']==before['case'])
        phase=before['phase'].removesuffix('-before')
        assert after['phase']==phase+'-after'
        if phase=='pose':
            allowed=set(range(case['objectAddress']-0xC000,case['objectAddress']-0xC000+35))
            allowed.update(OBJECTS);allowed.update((0xBB1,0xBD4,0x25,0x26,0x27))
            if suite=='art':allowed.remove(case['objectAddress']-0xC000+4)
            assert before['PC']=='02FB'
        else:
            assert phase=='request' and suite=='art' and before['PC']=='28B2'
            allowed={0x433,0x434,0x435,0x437,0x43B,0x43F}
        stem=directory/f'intervention_{number:04d}'
        a=Path(str(stem)+'_before_wram.bin').read_bytes()
        b=Path(str(stem)+'_after_wram.bin').read_bytes()
        actual={i:(x,y) for i,(x,y) in enumerate(zip(a,b)) if x!=y}
        assert len(a)==len(b)==32768 and set(actual)<=allowed
        records=[row for row in changes if int(row['application'])==number]
        recorded={int(row['address'],16)-0xC000:(int(row['before'],16),int(row['after'],16)) for row in records}
        assert recorded==actual and len(records)==len(actual)
        assert all(row['case']==before['case'] and row['frame']==before['frame'] for row in records)
        total_changed+=len(actual)
    assert total_changed==len(changes)
    results=[]
    for case in expected:
        expected_oam=bytes.fromhex(case['expectedOamHex']);contexts=[]
        for phase in ('assembled','display'):
            stem=case['id']+'_'+phase;data=snapshot(directory,stem)
            w=data['wram'];at=case['objectAddress']-0xC000
            assert w[at:at+35]==bytes.fromhex(case['objectHex'])
            assert w[0x25:0x28]==bytes((1,1,0))
            actual,frame=assemble(rom,w[at:at+35]);assert b''.join(actual)==expected_oam and frame==case['frame']
            assert w[0x1E00:0x1E00+len(expected_oam)]==expected_oam
            assert all(w[0x1E00+i]==240 for i in range(len(expected_oam),160,4))
            if phase=='display':
                assert data['oam'][:len(expected_oam)]==expected_oam
                assert all(data['oam'][i]==240 for i in range(len(expected_oam),160,4))
            upload=None
            if suite=='art':
                art=dynamic_art(rom,0,w[0x435],w[at+4]);assert art==case['art']
                assert data['vram'][:256]==rom[art['source']['romOffset']:art['source']['romEndExclusive']]
                native_descriptor=bytes((art['source']['bank'],0,1,0,0x80))+struct.pack('<H',art['source']['address'])
                assert w[0x33:0x3A]==native_descriptor
                upload=dict(art=art,nativeDescriptorHex=native_descriptor.hex())
            checked=check_pixels(data,output/f'{directory.name}_{stem}.png') if phase=='display' else 0
            contexts.append(dict(phase=phase,oamPieces=len(expected_oam)//4,opaquePixels=checked,
                                 upload=upload,hardwareMatchesShadow=data['oam'][:len(expected_oam)]==expected_oam))
        results.append(dict(id=case['id'],scope=case['scope'],contexts=contexts,
                            frame=case['frame'],template=case['template']))
    return dict(capture=directory.name,suite=suite,cases=results,
                interventionApplications=len(before_rows),recordedChangedBytes=total_changed,
                originalRomUnchanged=True,cpuRegistersUnchanged=True,
                writePolicy='Only exact documented WRAM inputs; applied-frame byte is never written by art probe',
                artifacts={name:sha((directory/name).read_bytes()) for name in
                           ('run.json','probe.lua','probe-config.lua','probe.txt','sprite-trace.tsv','interventions.tsv')})


def natural(rom: bytes, directory: Path, number: int, group: int, output: Path, *, transfer: int | None = None,
            binding_index: int | None = None, palette_mode: str = 'repack') -> dict:
    run=check_run(directory);assert run['intervention'] is None
    stem=f'frame_{number:06d}';data=snapshot(directory,stem);w=data['wram']
    generated=bytearray();selected=bytearray();objects=[]
    for at in OBJECTS:
        obj=w[at:at+35]
        if not obj[0]&64:continue
        pieces,frame=assemble(rom,obj,40-len(generated)//4)
        if frame['group']==group:
            selected.extend(b''.join(pieces))
            objects.append(dict(address=at+0xC000,hex=obj.hex(),frame=frame))
        generated.extend(b''.join(pieces))
        if len(generated)==160:break
    assert generated==w[0x1E00:0x1E00+len(generated)] and generated==data['oam'][:len(generated)]
    assert selected and all(w[0x1E00+i]==240 for i in range(len(generated),160,4))
    assert w[0x25:0x28]==bytes((1,1,0))
    if group==1:
        assert transfer is not None and binding_index is not None
        map_id,map_command,transfer_command,palette_command=graphics.THPS1_BINDINGS[binding_index]
        transfers=list(rom[transfer_command+2:transfer_command+2+rom[transfer_command+1]])
        assert transfer in transfers and rom[transfer_command]==14 and rom[palette_command]==18
        record=graphics.descriptor(rom,0x1C01C,transfer);size=record['count']*16
        start=record['physical_source'];dst=record['destination_address']-0x8000+(8192 if record['bank_and_flag']&128 else 0)
        assert data['vram'][dst:dst+size]==rom[start:start+size]
        art=source(rom,record['source_bank'],record['source_address'],size)
        palette_id=rom[palette_command+5];assert palette_id==w[0x117]
        palette_record=graphics.thps1_palettes(rom)['records'][palette_id]
        raw=bytes.fromhex(palette_record['source_hex'])
        effective=repack(raw) if palette_mode=='repack' else raw
        assert data['palette']==effective
        palette_source=dict(index=palette_id,source=source(rom,4,palette_record['address'],64),policy=palette_mode)
        binding=dict(mapIndex=map_id,transferIndex=transfer,transferCommandOffset=transfer_command,
                     transferCommandHex=rom[transfer_command:transfer_command+2+len(transfers)].hex(),
                     paletteCommandOffset=palette_command,paletteCommandHex=rom[palette_command:palette_command+6].hex())
        owned_palettes=range(8)
    else:
        assert group==3
        art_record=dynamic_art(rom,0,w[0x435],w[0x93F]);art=art_record['source'];dst=0;size=256
        assert data['vram'][:256]==rom[art['romOffset']:art['romEndExclusive']]
        appearance=w[0x4D5];assert appearance<10
        palette_source=dict(appearance=appearance,source=source(rom,5,0x781C+appearance*8,8),policy='repack')
        raw=rom[palette_source['source']['romOffset']:palette_source['source']['romEndExclusive']]
        assert w[0x198:0x1A0]==raw and data['palette'][:8]==repack(raw)
        # Only palette0 is used by the selected group3 object. Setup leaves
        # C1B0..C1B7 inherited; never fill that source gap with invented colors.
        binding=dict(setup=source(rom,5,0x6FA1,0x70),art=art_record,
                     inheritedPaletteBytes='C1B0..C1B7 are not assigned by this setup')
        owned_palettes=range(1)
    for y,x,tile,attr in struct.iter_unpack('BBBB',selected):
        at=(8192 if attr&8 else 0)+(tile&254)*16
        assert dst<=at and at+32<=dst+size and (attr&7) in owned_palettes
    selected.extend(bytes((240,0,0,0))*((160-len(selected))//4))
    checked=check_pixels(data,output/f'{directory.name}_{stem}_group{group}.png',bytes(selected))
    return dict(capture=directory.name,frame=number,group=group,objects=objects,
                selectedPieces=sum(len(obj['frame']['pieces']) for obj in objects),
                art=art,palette=palette_source,binding=binding,opaquePixels=checked,
                scope='Actual naturally initialized template/frame/art/palette context; selected source-owned object pixels match native framebuffer')


def main() -> None:
    ap=argparse.ArgumentParser(description=__doc__)
    ap.add_argument('--rom',type=Path,default=ROM_PATH)
    ap.add_argument('--output',type=Path,default=ROOT/'TestOutput/gbc-thps1-sprites/extended-native')
    ap.add_argument('--assembly',type=Path,default=ROOT/'TestOutput/gbc-bizhawk/thps1-sprite-assembly-01')
    ap.add_argument('--art',type=Path,default=ROOT/'TestOutput/gbc-bizhawk/thps1-sprite-art-02')
    args=ap.parse_args();rom=args.rom.read_bytes();assert sha(rom)==SHA256
    args.output=args.output.resolve();assert args.output.is_relative_to(ROOT/'TestOutput') and args.output!=ROOT/'TestOutput'
    args.output.mkdir(parents=True,exist_ok=True)
    controlled_runs=[controlled(rom,args.assembly,'assembly',args.output),controlled(rom,args.art,'art',args.output)]
    base=ROOT/'TestOutput/gbc-bizhawk'
    contexts=[natural(rom,base/'thps1-gameplay-02',n,1,args.output,transfer=t,binding_index=b,palette_mode=p)
              for n,t,b,p in ((600,70,1,'repack'),(900,25,5,'raw'),(2400,72,6,'raw'))]
    contexts.extend(natural(rom,base/'thps1-sprite-default-mode-02',n,3,args.output) for n in (2190,2250,2370,2460))
    all_cases=[case for run in controlled_runs for case in run['cases']]
    totals=dict(controlledCases=len(all_cases),controlledOamPieces=sum(case['contexts'][1]['oamPieces'] for case in all_cases),
                controlledOpaquePixels=sum(case['contexts'][1]['opaquePixels'] for case in all_cases),
                nativeUploadCases=sum(case['contexts'][1]['upload'] is not None for case in all_cases),
                nativeUploadBytes=sum(case['contexts'][1]['upload']['art']['source']['bytes'] for case in all_cases if case['contexts'][1]['upload']),
                interventionApplications=sum(run['interventionApplications'] for run in controlled_runs),
                recordedChangedBytes=sum(run['recordedChangedBytes'] for run in controlled_runs),
                naturalContexts=len(contexts),naturalSourceOwnedPieces=sum(row['selectedPieces'] for row in contexts),
                naturalOpaquePixels=sum(row['opaquePixels'] for row in contexts))
    report=dict(schemaVersion=1,sourceSha256=SHA256,totals=totals,controlledRuns=controlled_runs,naturalContexts=contexts,
                scope='Verified bounded CGB frame assembly and source upload contracts; geometry-only controlled templates are distinct from natural artwork bindings; no full scene or universal timing simulation')
    (args.output/'verification.json').write_text(json.dumps(report,indent=2)+'\n')
    assert sha(args.rom.read_bytes())==SHA256
    print(json.dumps(totals,indent=2))


if __name__=='__main__':main()

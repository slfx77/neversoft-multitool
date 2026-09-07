"""THPS3 structural sprite census and bounded native OAM/art comparison.

Frame-table bounds follow independently referenced source owners. Individual
frame reachability and gameplay animation ownership remain separate questions.
"""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path

from PIL import Image
from extract_bizhawk_state import read_fields

from thps3_graphics_reference import gb
from thps3_static_census import SHA, excerpt


def sha(data): return hashlib.sha256(data).hexdigest()
def word(data, at): return int.from_bytes(data[at:at+2], 'little')
def signed(value):return value if value<128 else value-256


def palette_words(raw):
    if len(raw)%9:raise ValueError('Palette triple extent differs')
    colors=[]
    for start in range(0,len(raw),9):
        palette=[0]
        for at in range(start,start+9,3):
            r,g,b=raw[at:at+3]
            assert max(r,g,b)<32
            palette.append(r|g<<5|b<<10)
        colors.append(palette)
    return colors


def render_source_frame(info,art,colors,flip=0):
    """One isolated object: source OAM priority, signed unwrapped canvas offsets."""
    if art is None:raise ValueError('No source artwork owner')
    offsets=[(24-signed(p['x']) if flip&32 else signed(p['x']),p['y']^16 if flip&64 else p['y'])
        for p in info['pieces']]
    left=min(p[0] for p in offsets);top=min(p[1] for p in offsets)
    width=max(p[0]+8 for p in offsets)-left;height=max(p[1]+16 for p in offsets)-top
    assert 0<width<=64 and 0<height<=32
    rgba=bytearray(width*height*4)
    for index,(piece,(x,y)) in enumerate(zip(info['pieces'],offsets)):
        palette=colors[piece['paletteSelector']&1]
        for py in range(16):
            sy=15-py if flip&64 else py
            low,high=art[index*32+sy*2:index*32+sy*2+2]
            for px in range(8):
                shift=px if flip&32 else 7-px
                color=(low>>shift&1)|(high>>shift&1)<<1
                at=((y-top+py)*width+x-left+px)*4
                if color==0 or rgba[at+3]!=0:continue
                raw=palette[color]
                rgba[at:at+4]=bytes([((raw>>shift&31)*255+15)//31 for shift in (0,5,10)]+[255])
    return dict(width=width,height=height,minimumOamOffsetX=left+8,minimumOamOffsetY=top+16,
        pixelOriginOffsetX=left,pixelOriginOffsetY=top,objectAnchorX=-left,objectAnchorY=-top),bytes(rgba)


def source_raster_golden(rom,census):
    contexts=[];pixels=0;cases=0
    for group in census['groups'][:5]:
        palette=bytes.fromhex(group['palette']['hex'])[1:];colors=palette_words(palette)
        frames=[]
        for record in group['frames']:
            info,art=frame(rom,group['index'],record['index']);rasters=[]
            for flip in (0,32,64,96):
                layout,rgba=render_source_frame(info,art,colors,flip)
                rasters.append(dict(flip=flip,**layout,rgbaSha256=sha(rgba)))
                cases+=1;pixels+=len(rgba)//4
            frames.append(dict(index=record['index'],bank=record['bank'],address=record['address'],
                bytes=record['bytes'],sha256=record['sha256'],pieceCount=record['pieceCount'],art=record['art'],rasters=rasters))
        contexts.append(dict(index=group['index'],paletteHex=palette.hex(),frames=frames))
    # Group 5 deliberately keeps zero per-frame art pointers in frame(). Its
    # renderer binding comes from the independently proven initializer upload.
    from thps3_runtime_sprites import source_census as runtime_census
    balance = runtime_census(rom)['balance']
    frames=[]
    for binding in balance['frames']:
        record=binding['frame']
        frames.append(dict(index=record['index'],bank=record['bank'],address=record['address'],
            bytes=record['bytes'],sha256=record['sha256'],pieceCount=record['pieceCount'],art=None,
            sharedUploadSlice={key:binding[key] for key in ('decodedOffset','decodedBytes','decodedSha256','nativeTileBase')},
            rasters=binding['rasters']))
        cases+=len(binding['rasters']);pixels+=sum(row['width']*row['height'] for row in binding['rasters'])
    contexts.append(dict(index=5,paletteHex=read(rom,2,0x7873,18).hex(),frames=frames))
    players=[]
    for level in range(9):
        root=word(read(rom,3,0x4FCF+level*2,2),0)
        for character in range(15):
            address=root+character*18;raw=read(rom,3,address,18);colors=palette_words(raw)
            rasters=[]
            for group in (0,1):
                info,art=frame(rom,group,0);layout,rgba=render_source_frame(info,art,colors)
                rasters.append(dict(group=group,frame=0,**layout,rgbaSha256=sha(rgba)))
                cases+=1;pixels+=len(rgba)//4
            players.append(dict(menuLevel=level,characterIndex=character,bank=3,address=address,
                rawHex=raw.hex(),sha256=sha(raw),rasters=rasters))
    return dict(schemaVersion=1,romSha256=SHA,provenance='Independent source/native Python sprite reference; never generated from C# output',
        rasterPolicy='Isolated single object, source OAM order and color-zero transparency; unwrapped signed canvas offsets; no gameplay reachability, scanline quota or dynamic display-span reordering inferred',
        contexts=contexts,playerPaletteVariants=players,rasterCases=cases,independentPixels=pixels)


def read(rom, bank, address, count):
    if not 0 <= bank < 64 or not 0x4000 <= address < address+count <= 0x8000:
        raise ValueError('Source crosses its selected ROM bank')
    at=bank*16384+address-0x4000
    return rom[at:at+count]


def sparse(source, count):
    """1D3F: each LSB-first flag covers8 bytes, zero bits emit literal zero."""
    if not 1 <= count <= 64: raise ValueError('Frame count exceeds inspected upload buffer')
    output,at=bytearray(),0
    for _ in range(count*4):
        flags=source[at];at+=1
        for bit in range(8):
            if flags>>bit&1:
                output.append(source[at]);at+=1
            else:
                output.append(0)
    return bytes(output),at


def sparse_registers(source,count):
    """Separate native loop form, including zero-flag fast path and A wrapping."""
    a=count*4&255;de=0;out=bytearray()
    while True:
        c=source[de];de+=1
        if c==0:
            out.extend(b'\0'*8)
        else:
            b=8
            while b:
                carry=c&1;c>>=1
                value=0
                if carry: value=source[de];de+=1
                out.append(value);b-=1
        a=(a-1)&255
        if not a:return bytes(out),de


def frame(rom, group, index, wram=None):
    if not 0<=group<7 or not 0<=index<4096: raise ValueError('Unsupported group/frame bounds')
    root=0x378D+group*3
    table_bank,table_address=rom[root],word(rom,root+1)
    pointer_address=table_address+index*3
    pointer=read(rom,table_bank,pointer_address,3)
    bank,address=pointer[0],word(pointer,1)
    dynamic=bank==0 and address==0xD74B
    if dynamic:
        if wram is None: raise ValueError('This frame is constructed in WRAM')
        header=wram[address-0xC000:address-0xC000+8]
    else:
        header=read(rom,bank,address,8)
    count=header[4]
    if not 1<=count<=64: raise ValueError('Frame extent outside inspected count range')
    data=wram[address-0xC000:address-0xC000+8+count*3] if dynamic else read(rom,bank,address,8+count*3)
    info=dict(group=group,index=index,rootOffset=root,tableBank=table_bank,tableAddress=table_address,
        pointerAddress=pointer_address,pointerHex=pointer.hex(),bank=bank,address=address,
        sourceKind='runtime-wram-frame' if dynamic else 'rom-frame',bytes=len(data),sha256=sha(data),
        boundsBytes=list(data[:4]),pieceCount=count,pieces=[dict(x=data[i],y=data[i+1],paletteSelector=data[i+2])
            for i in range(8,len(data),3)],art=None)
    art=None
    if group<5:
        art_bank,art_address=header[5],word(header,6)
        source=read(rom,art_bank,art_address,0x8000-art_address)
        compressed=bool(rom[0x37A2+group])
        if compressed:
            art,consumed=sparse(source,count)
            assert (art,consumed)==sparse_registers(source,count)
        else:
            consumed=count*32;art=source[:consumed];assert len(art)==consumed
        info['art']=dict(bank=art_bank,address=art_address,romOffset=art_bank*16384+art_address-0x4000,
            compressed=compressed,storedBytes=consumed,decodedBytes=len(art),
            storedSha256=sha(source[:consumed]),decodedSha256=sha(art))
    return info,art


def source_census(rom):
    # Prefix ends are independently referenced source owners: first referenced
    # art for group0, group palettes1..4, first frame5, and code at2:78C1 for
    # the single WRAM pointer6. These are structural bounds, not reachability.
    ends=(0x7C46,0x6048,0x4066,0x417D,0x42BD,0x788E,0x78C1)
    groups=[]
    for group,end in enumerate(ends):
        root=0x378D+group*3;bank,address=rom[root],word(rom,root+1)
        assert (end-address)%3==0
        count=(end-address)//3
        table=read(rom,bank,address,count*3)
        palette_root=0x3778+group*3
        pb,pa=rom[palette_root],word(rom,palette_root+1)
        palette=dict(rootOffset=palette_root,bank=pb,address=pa,sourceKind='runtime-wram' if group==6 else 'rom')
        if group!=6:
            pc=read(rom,pb,pa,1)[0]
            assert pc in (1,2)
            raw=read(rom,pb,pa,1+pc*9)
            palette.update(count=pc,bytes=len(raw),hex=raw.hex(),sha256=sha(raw))
        frames=[]
        for index in range(count):
            if group==6:
                assert table==bytes.fromhex('004bd7')
                frames.append(dict(group=6,index=0,sourceKind='runtime-wram-frame',bank=0,address=0xD74B))
            else:
                info,_=frame(rom,group,index)
                frames.append(info)
        if group in (1,2,3,4): assert pb==bank and pa==end
        if group==0: assert frames[0]['art']['bank']==bank and frames[0]['art']['address']==end
        if group==5: assert frames[0]['bank']==bank and frames[0]['address']==end
        groups.append(dict(index=group,rootOffset=root,tableBank=bank,tableAddress=address,tableBytes=len(table),
            tableSha256=sha(table),framePointerCount=count,structuralEndAddress=end,palette=palette,frames=frames))
    return dict(scope='Structurally bounded frame-pointer tables; individual gameplay reachability and animation ownership remain separate',
        groups=groups,framePointers=sum(g['framePointerCount'] for g in groups),
        sourceFrames=sum(f['sourceKind']=='rom-frame' for g in groups for f in g['frames']),
        pieceCount=sum(f.get('pieceCount',0) for g in groups for f in g['frames']),
        compressedArtRecords=sum(bool(f.get('art') and f['art']['compressed']) for g in groups for f in g['frames']),
        rawArtRecords=sum(bool(f.get('art') and not f['art']['compressed']) for g in groups for f in g['frames']))


def instruction_census(rom,census):
    from thps12_audio_instruction_probe import Cpu
    cpu=Cpu(rom)
    instructions=0
    def check(source,count,address=0x4000,bank=1):
        nonlocal instructions
        expected,consumed=sparse(source,count)
        assert (expected,consumed)==sparse_registers(source,count)
        cpu.mem[0x4000:0x8000]=rom[bank*16384:(bank+1)*16384]
        cpu.mem[address:address+len(source)]=source
        cpu.mem[0xD0F0:0xD910]=b'\xA5'*(0xD910-0xD0F0)
        cpu.writes.clear();cpu.r[7]=count
        cpu.set_pair(1,address);cpu.set_pair(2,0xD100)
        instructions+=cpu.call(0x1D3F,20000)
        assert cpu.pair(1)==address+consumed and cpu.pair(2)==0xD100+len(expected)
        assert cpu.mem[0xD100:0xD100+len(expected)]==expected
        assert cpu.mem[0xD0F0:0xD100]==b'\xA5'*16
        assert cpu.mem[0xD100+len(expected):0xD110+len(expected)]==b'\xA5'*16
        assert all(0xC7FA<=at<0xC7FE or 0xD100<=at<0xD100+len(expected) for at,_ in cpu.writes)
        return sha(expected)
    unique={}
    for group in census['groups']:
        for f in group['frames']:
            art=f.get('art')
            if art and art['compressed']:
                unique[(art['bank'],art['address'],f['pieceCount'])]=art
    cases=[]
    for (bank,address,count),art in sorted(unique.items()):
        source=read(rom,bank,address,art['storedBytes'])
        assert check(source,count,address,bank)==art['decodedSha256']
        cases.append(dict(bank=bank,address=address,pieceCount=count,storedBytes=len(source),
            decodedSha256=art['decodedSha256']))
    for flags in range(256):
        source=bytearray()
        for group in range(4):
            source.append(flags)
            source.extend((bit*31+group)&255 for bit in range(8) if flags>>bit&1)
        check(bytes(source),1)
    for flags in (0,255):
        source=bytes([flags]+list(range(8)) if flags else [0])*256
        check(source,64)
    return dict(scope='Original fixed1D3F instructions with explicit mapped source bank and output canaries; no cycle/interrupt emulation',
        uniqueSourceCases=len(cases),logicalSourceRecords=census['compressedArtRecords'],syntheticCases=258,
        instructions=instructions,cases=cases)


def assemble(obj,frame,height_limit,prior_count):
    x,y=(obj[8]+8)&255,(obj[9]+16)&255
    flip=obj[0]&0x60
    attr0,attr1=obj[15]|obj[14]|flip,obj[16]|obj[14]|flip
    result=bytearray()
    for index,piece in enumerate(frame['pieces']):
        px=(x+24-piece['x'] if flip&0x20 else x+piece['x'])&255
        py=(y+(piece['y']^0x10) if flip&0x40 else y+piece['y'])&255
        if px==0 or px>=168 or py==0 or py>((height_limit+15)&255):continue
        if prior_count+len(result)//4>=40:continue
        result.extend((py,px,(obj[13]+index*2)&255,attr1 if piece['paletteSelector']&1 else attr0))
    return bytes(result)


def assembly_instruction_census(rom,census):
    from thps12_audio_instruction_probe import Cpu
    class MappedCpu(Cpu):
        def write_mem(self,address,value):
            if address==0x2150:
                assert 0<=value<64
                self.mem[0x4000:0x8000]=rom[value*16384:(value+1)*16384]
            else:super().write_mem(address,value)
    cpu=MappedCpu(rom);instructions=0;cases=0;pieces=0
    def check(info,flip,x=72,y=56,prior=0,height=144):
        nonlocal instructions,cases,pieces
        obj=bytearray(27);obj[0]=flip;obj[8]=x;obj[9]=y
        obj[10:12]=info['index'].to_bytes(2,'little');obj[12]=info['group']
        obj[13]=0x30;obj[14]=8;obj[15]=2;obj[16]=3
        expected=assemble(obj,info,height,prior)
        cpu.mem[0xC000:0xC200]=b'\xA5'*512
        cpu.mem[0xD4BA:0xD4D5]=obj;cpu.mem[0xD6EB]=prior
        cpu.mem[0xFF92]=0xC0;cpu.mem[0xFFA2]=height
        cpu.writes.clear();cpu.set_pair(2,0xD4BA)
        instructions+=cpu.call(0x1898,10000)
        assert cpu.mem[0xD6EB]==prior+len(expected)//4
        assert cpu.mem[0xC000+prior*4:0xC000+prior*4+len(expected)]==expected
        assert cpu.mem[0xC000:0xC000+prior*4]==b'\xA5'*(prior*4)
        assert cpu.mem[0xC000+prior*4+len(expected):0xC200]==b'\xA5'*(512-prior*4-len(expected))
        cases+=1;pieces+=len(expected)//4
    for group in census['groups']:
        for info in group['frames']:
            if info['sourceKind']!='rom-frame':continue
            for flip in (0,32,64,96):check(info,flip)
    edge_frame=census['groups'][0]['frames'][0]
    for flip in (0,32,64,96):
        for x,y in ((0,0),(248,240),(160,144),(159,143),(255,255)):
            for prior in (0,39,40):check(edge_frame,flip,x,y,prior)
    return dict(scope='Original1898 assembler and1D66 banked frame resolver, source inputs, native byte clipping and40-entry cap; no clock/interrupt emulation',
        sourceFrames=census['sourceFrames'],sourceFlipCases=census['sourceFrames']*4,
        edgeCases=60,cases=cases,emittedPieces=pieces,instructions=instructions)


def pending_uploads(wram):
    # Native C918 lock,C919 count,C91A read cursor,C91B write cursor. Eight
    # bytes per record; INC L wraps within the C9 page in the consumer.
    count,cursor=wram[0x919],wram[0x91A]
    if count>32:raise ValueError('DMA ring exceeds bounded inspection')
    result=[]
    for _ in range(count):
        raw=bytes(wram[0x900+((cursor+n)&255)] for n in range(8))
        result.append(dict(recordHex=raw.hex(),bytes=((raw[0]&127)+1)*16,
            wramBank=raw[1]&7,romBank=raw[2],vramBank=raw[3]&1,
            source=word(raw,4)&0xFFF0,destination=0x8000|(word(raw,6)&0x1FF0)))
        cursor=(cursor+8)&255
    return result


def display_oam(rom,wram,objects,assembled):
    """166B: display copy with source-bound rectangle ordering and piece reversal."""
    spans=[];offset=0;rectangles=[]
    for objinfo in objects:
        count=objinfo['oamPieces'];spans.append((offset,count));offset+=count
        obj=bytes.fromhex(objinfo['objectHex'])
        info,_=frame(rom,obj[12],word(obj,10),wram)
        left,right,top,bottom=info['boundsBytes']
        if obj[0]&64:top,bottom=(31-bottom)&255,(31-top)&255
        if obj[0]&32:left,right=(31-right)&255,(31-left)&255
        x,y=(obj[8]+32)&255,(obj[9]+32)&255
        rectangles.append(tuple((a+b)&255 for a,b in ((left,x),(right,x),(top,y),(bottom,y))))
    if offset<11 or len(objects)<2:return bytes(assembled),spans
    if len(objects)>2:
        def overlap(previous,current):
            return not (previous[1]<current[0] or (previous[0]-1)&255>=current[1]
                or previous[3]<current[2] or (previous[2]-1)&255>=current[3])
        for index in range(1,len(objects)):
            current=index
            while current>0:
                if overlap(rectangles[current-1],rectangles[current]):break
                rectangles[current-1],rectangles[current]=rectangles[current],rectangles[current-1]
                spans[current-1],spans[current]=spans[current],spans[current-1]
                current-=1
        expected_rectangles=bytes(value for rect in rectangles for value in rect)
        assert wram[0x16AB:0x16AB+len(expected_rectangles)]==expected_rectangles
    assert wram[0x168B:0x168B+len(spans)*2]==bytes(value for span in spans for value in span)
    return b''.join(assembled[i*4:i*4+4] for start,count in spans
        for i in range(start+count-1,start-1,-1)),spans


def object_palettes(rom,obj,wram):
    if obj[0]&8:
        character,level=wram[0x1775],wram[0x1B47]
        if character>=15 or level>=9:raise ValueError('Unbound player palette selection')
        pointer=read(rom,3,0x4FCF+level*2,2)
        address=word(pointer,0)+character*18
        raw=read(rom,3,address,18)
        assert raw==wram[0x1776:0x1788]
        info=dict(kind='player-by-menu-level',bank=3,address=address,character=character,menuLevel=level,sourceHex=raw.hex())
    else:
        group=obj[12];root=0x3778+group*3;bank,address=rom[root],word(rom,root+1)
        if group==6:return None,None
        count=read(rom,bank,address,1)[0]
        raw=read(rom,bank,address+1,count*9)
        info=dict(kind='group-palette',bank=bank,address=address+1,sourceHex=raw.hex())
    words=[]
    for start in range(0,len(raw),9):
        palette=[0]
        for offset in range(start,start+9,3):
            r,g,b=raw[offset:offset+3]
            assert r<32 and g<32 and b<32
            palette.append(r|g<<5|b<<10)
        words.append(palette)
    return info,words


def check_pixels(rom,wram,contexts,directory,stem):
    if wram[0x14B4]!=0:
        return dict(sourcePaletteColors=0,opaquePixelComparisons=0,
            excluded='Native D4B4 palette transition active; source full-brightness raster comparison does not apply',
            nativePaletteTransitionState=wram[0x14B4])
    hram=(directory/(stem+'_hram.bin')).read_bytes()
    _,fields=read_fields(directory/(stem+'.State'))
    with Image.open(directory/(stem+'.png')) as image:
        native=image.convert('RGBA').tobytes()
    opaque=0;palettes=0
    for objinfo in contexts:
        if objinfo['sourceKind']!='rom-frame' or not objinfo['nativeArtMatches']:continue
        obj=bytes.fromhex(objinfo['objectHex'])
        info,art=frame(rom,obj[12],word(obj,10),wram)
        if art is None:continue
        source,colors=object_palettes(rom,obj,wram)
        if colors is None:continue
        objinfo['paletteSource']=source
        for selector,palette in enumerate(colors):
            slot=obj[15+selector]&7
            # Only colors1..3 belong to this source triple table. Color0 is
            # transparent for OBJ and later full-palette uploads retain an
            # unrelated clear/fade value there.
            assert fields['p_->cpu/mem_/lcd_/objpData_'][slot*8+2:slot*8+8]==b''.join(c.to_bytes(2,'little') for c in palette[1:]),(stem,info['group'],info['index'],slot,source,fields['p_->cpu/mem_/lcd_/objpData_'][slot*8:slot*8+8].hex())
            palettes+=3
        for i,piece in enumerate(info['pieces']):
            flip=obj[0]&0x60
            x=(obj[8]+8+24-piece['x'] if flip&32 else obj[8]+8+piece['x'])&255
            y=(obj[9]+16+(piece['y']^16) if flip&64 else obj[9]+16+piece['y'])&255
            if x==0 or x>=168 or y==0 or y>((hram[0x22]+15)&255):continue
            attr=obj[14]|obj[15+(piece['paletteSelector']&1)]|flip
            for py in range(16):
                sy=15-py if attr&64 else py
                low,high=art[i*32+sy*2:i*32+sy*2+2]
                for px in range(8):
                    sx=px if attr&32 else 7-px
                    color=(low>>sx&1)|(high>>sx&1)<<1
                    nx,ny=x-8+px,y-16+py
                    if color==0 or not (0<=nx<160 and 0<=ny<144):continue
                    raw=colors[piece['paletteSelector']&1][color]
                    rgba=bytes([((raw>>shift&31)*255+15)//31 for shift in (0,5,10)]+[255])
                    offset=(ny*160+nx)*4
                    assert native[offset:offset+4]==rgba,(stem,objinfo['frameIndex'],nx,ny,rgba.hex(),native[offset:offset+4].hex())
                    opaque+=1
    return dict(sourcePaletteColors=palettes,opaquePixelComparisons=opaque)


def compare(rom, directory):
    run=json.loads((directory/'run.json').read_text())
    assert run['probeCompleted'] and run['originalsUnchanged']
    if (run.get('intervention') or {}).get('kind')=='nativeSpriteOrientationInput':
        from run_thps3_sprite_flip_probe import audit_intervention
        assert audit_intervention(directory,run)==run['interventionAudit']
    if (run.get('intervention') or {}).get('kind')=='nativeSpriteGroupInput':
        from run_thps3_sprite_group_probe import audit_intervention
        assert audit_intervention(directory,run)==run['interventionAudit']
    records,contexts=[],[]
    for path in sorted(directory.glob('frame_*_wram.bin')):
        wram=path.read_bytes()
        if len(wram)!=32768 or wram[0x16EF]!=0:continue
        count=wram[0x166A]
        if not 0<count<=16:continue
        stem=path.name.removesuffix('_wram.bin')
        hram=(directory/(stem+'_hram.bin')).read_bytes()
        vram=(directory/(stem+'_vram.bin')).read_bytes()
        oam=(directory/(stem+'_oam.bin')).read_bytes()
        io=(directory/(stem+'_io.bin')).read_bytes()
        if io[0x70]&7!=1:continue
        predicted=bytearray();objects=[];pending=pending_uploads(wram)
        for order in range(count):
            address=word(wram,0x166B+order*2)
            if not 0xD4BA<=address<=0xD4BA+15*27 or (address-0xD4BA)%27:
                raise ValueError('Draw list is not at the completed assembler boundary')
            obj=wram[address-0xC000:address-0xC000+27]
            info,art=frame(rom,obj[12],word(obj,10),wram)
            records.append(info)
            part=assemble(obj,info,hram[0x22],len(predicted)//4)
            predicted.extend(part)
            native_art=None;pending_art=False
            if art is not None:
                start=(obj[14]>>3&1)*8192+obj[13]*16
                native_art=vram[start:start+len(art)]==art
                pending_art=any(p['source']==0xD100 and p['wramBank']==1 and
                    p['bytes']==len(art) and p['vramBank']==obj[14]>>3&1 and
                    p['destination']==0x8000+obj[13]*16 for p in pending) and wram[0x1100:0x1100+len(art)]==art
            objects.append(dict(address=address,objectHex=obj.hex(),group=info['group'],frameIndex=info['index'],
                sourceKind=info['sourceKind'],oamPieces=len(part)//4,artBytes=0 if art is None else len(art),
                nativeArtMatches=native_art,pendingUploadMatches=pending_art,
                artState='static-or-runtime-owner-unresolved' if art is None else
                    'applied-vram' if native_art else 'prepared-pending-dma' if pending_art else 'unresolved'))
        shadow_offset=(hram[0x12]-0xC0)*256
        assert 0<=shadow_offset<4096
        native=wram[shadow_offset:shadow_offset+wram[0x16EB]*4]
        display,spans=display_oam(rom,wram,objects,predicted)
        native_display=wram[shadow_offset+256:shadow_offset+256+len(display)]
        contexts.append(dict(stem=stem,drawCount=count,objects=objects,predictedOamHex=predicted.hex(),
            shadowOamHex=native.hex(),nativePieceCount=wram[0x16EB],assemblyMatches=predicted==native,
            displayOamHex=display.hex(),displayCopyMatches=display==native_display,displaySpans=spans,
            hardwarePrefixMatches=oam[:len(display)]==display,pendingUploads=pending))
        if contexts[-1]['hardwarePrefixMatches']:
            contexts[-1]['pixelComparison']=check_pixels(rom,wram,objects,directory,stem)
    unique={(r['group'],r['index'],r['sha256']):r for r in records}
    return sorted(unique.values(),key=lambda r:(r['group'],r['index'],r['sha256'])),contexts


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('rom')
    parser.add_argument('--capture',type=Path,action='append',required=True)
    parser.add_argument('--output',type=Path,required=True)
    parser.add_argument('--require-parity',action='store_true')
    parser.add_argument('--instructions',action='store_true')
    parser.add_argument('--golden',type=Path)
    args=parser.parse_args()
    rom,_=gb.load(args.rom)
    assert len(rom)==1048576 and sha(rom)==SHA
    args.output.mkdir(parents=True,exist_ok=True)
    results=[]
    for directory in args.capture:
        frames,contexts=compare(rom,directory)
        if args.require_parity:
            assert contexts and all(c['assemblyMatches'] and c['displayCopyMatches'] for c in contexts)
            assert all(o['artState']!='unresolved' for c in contexts for o in c['objects'])
        results.append(dict(directory=str(directory),frames=frames,contexts=contexts,
            assemblyMatches=sum(c['assemblyMatches'] for c in contexts),contextsExamined=len(contexts),
            comparedSourceArtBytes=sum(o['artBytes'] for c in contexts for o in c['objects'] if o['nativeArtMatches']),
            pendingArtBytes=sum(o['artBytes'] for c in contexts for o in c['objects'] if o['artState']=='prepared-pending-dma')))
    census=source_census(rom)
    if args.golden:
        golden=source_raster_golden(rom,census)
        args.golden.write_text(json.dumps(golden,indent=2)+'\n')
        print(json.dumps(dict(rasterCases=golden['rasterCases'],independentPixels=golden['independentPixels'])))
    report=dict(schemaVersion=1,romSha256=SHA,scope=__doc__,sourceCensus=census,captures=results)
    if args.instructions:
        report['instructionOracle']=instruction_census(rom,census)
        print(json.dumps({k:v for k,v in report['instructionOracle'].items() if k!='cases'}))
        report['assemblyInstructionOracle']=assembly_instruction_census(rom,census)
        print(json.dumps(report['assemblyInstructionOracle']))
    (args.output/'sprites.json').write_text(json.dumps(report,indent=2)+'\n')
    for name,start,end in (('assembler',0x1898,0x19A4),('art-loader',0x1B5C,0x1D89),('palette-cache',0x1A0D,0x1AD2)):
        (args.output/f'{name}.txt').write_text(excerpt(rom,start,end))
    print(json.dumps([dict(directory=r['directory'],assemblyMatches=r['assemblyMatches'],contexts=r['contextsExamined'],
        sourceArtBytes=r['comparedSourceArtBytes'],pendingArtBytes=r['pendingArtBytes'],frames=len(r['frames'])) for r in results],indent=2))
    print(json.dumps({k:v for k,v in census.items() if k!='groups'}))


if __name__=='__main__':main()

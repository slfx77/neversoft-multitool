"""Verify actual THPS3 sprite animation exports with original SM83 and source RGBA.

Expected object states are produced only by original37A9/37BE instructions.
Expected artwork is produced by the independent sparse decoder/source sprite
renderer. No production/C# output is used to construct expected values.
"""
from __future__ import annotations
import argparse
import json
from pathlib import Path
from gbc_sample_paths import build_dir

from PIL import Image
from thps3_sprite_clip_census import census
from thps3_sprite_timeline import MappedCpu
from thps3_sprites import SHA, frame, palette_words, read, render_source_frame, sha, word
from validate_audio_streams_export import header
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import gbc_rom  # noqa: E402

ROOT=Path(__file__).resolve().parents[3]
_DEFAULT_BUILD = "Tony Hawk's Pro Skater 3 (2001-11, GBC - Final)"


def __getattr__(name):
    """Resolve the legacy source path only when it is explicitly requested."""
    if name == "ROM":
        return gbc_rom(_DEFAULT_BUILD)
    raise AttributeError(f"module {__name__!r} has no attribute {name!r}")


def source(rom,bank,address,count):
    assert count>0 and 0<=bank<64 and (0 if bank==0 else 0x4000)<=address<address+count<=(0x4000 if bank==0 else 0x8000)
    offset=address if bank==0 else bank*16384+address-0x4000
    return dict(bank=bank,address=address,romOffset=offset,bytes=count,sha256=sha(rom[offset:offset+count]))


def state(actual,expected,ordinal):
    assert actual==dict(bytes=27,hex=expected.hex(),sha256=sha(expected),slopeRootShadow=0,commandOrdinal=ordinal)


def validate(directory,rom_path=None):
    directory=directory.resolve()
    rom_path=(rom_path or gbc_rom(_DEFAULT_BUILD)).resolve()
    rom=rom_path.read_bytes();mtime=rom_path.stat().st_mtime_ns
    assert len(rom)==1048576 and sha(rom)==SHA
    manifest_path=directory/'gbc-sprite-animation-manifest.json'
    manifest=json.loads(manifest_path.read_text())
    assert manifest['schemaVersion']==1 and manifest['titleId']=='thps3-gbc' and manifest['sourceSha256']==SHA
    assert manifest['sourceName']==rom_path.name and manifest['header']==header(rom)
    assert 'every other input byte zero' in manifest['inputPolicy']
    assert 'not a native controller default' in manifest['inputPolicy']
    assert 'no frame duration' in manifest['timingPolicy'] and 'default 256' in manifest['timingPolicy']
    assert 'union' in manifest['canvasPolicy'] and 'deduplicated' in manifest['canvasPolicy']
    selection=manifest['selection'];group=selection['contextIndex'];address=selection['clipAddress'];rate=selection['rate'];steps=selection['steps']
    assert 0<=group<5 and 0<=rate<=65535 and 1<=steps<=4096
    assert manifest['maximumSteps']==4096 and manifest['maximumOutputBytes']==32*1024*1024 and manifest['maximumRasterBytes']==128*1024*1024
    static=census(rom)
    clip=next(item for item in static['clips'] if item['address']==address)
    actual_clip=manifest['clip']
    assert actual_clip['source']==source(rom,5,address,clip['bytes']) and actual_clip['loop']==clip['loop']
    assert len(actual_clip['frames'])==clip['frameCount']
    for actual,expected in zip(actual_clip['frames'],clip['frames']):
        assert actual==dict(index=expected['index'],rawWord=expected['rawWord'],sourceFrameIndex=expected['sourceFrame'],
            orientation=expected['orientation'],uninterpretedBit12=expected['unusedBit12'])
    expected_owners=set()
    for owner in clip['owners']:
        if 'tableAddress' in owner:expected_owners.add((5,owner['tableAddress']+owner['index']*2,2))
        else:expected_owners.add((2,owner['instructionAddress'],3))
    assert {(o['source']['bank'],o['source']['address'],o['source']['bytes']) for o in actual_clip['owners']}==expected_owners
    for owner in actual_clip['owners']:
        item=owner['source'];assert item==source(rom,item['bank'],item['address'],item['bytes'])
    files={'clip.bin':bytes.fromhex(clip['rawHex'])}
    palette_root=0x3778+group*3;palette_bank=rom[palette_root];palette_address=word(rom,palette_root+1)
    palette_count=read(rom,palette_bank,palette_address,1)[0]
    colors=palette_words(read(rom,palette_bank,palette_address+1,palette_count*9))
    packed=b''.join(color.to_bytes(2,'little') for row in colors for color in row)
    assert manifest['palette']==dict(storedSource=source(rom,palette_bank,palette_address,1+palette_count*9),
        path='palette.rgb555.bin',bytes=len(packed),sha256=sha(packed),hex=packed.hex())
    files['palette.rgb555.bin']=packed
    obj=0xD4BA;cpu=MappedCpu(rom);cpu.write_mem(0x2150,2);cpu.mem[0xFF8B]=2
    initial=bytearray(27);initial[12]=group;cpu.mem[obj:obj+27]=initial
    state(manifest['initialState'],bytes(initial),0);files['initial-state.bin']=bytes(initial)
    cpu.set_pair(0,rate);cpu.set_pair(1,address);cpu.set_pair(2,obj);cpu.sp=0xC7FE
    instructions=cpu.call(0x37A9,4096)
    initialized=bytes(cpu.mem[obj:obj+27]);state(manifest['initializedState'],initialized,1)
    files['initialized-state.bin']=initialized
    updates=manifest['updates'];assert len(updates)==steps
    rendered={};end_addresses=(0x7C46,0x6048,0x4066,0x417D,0x42BD)
    group_root=0x378D+group*3;table_bank=rom[group_root];table_address=word(rom,group_root+1)
    maximum_frames=(end_addresses[group]-table_address)//3
    for index,update in enumerate(updates):
        before=bytes(cpu.mem[obj:obj+27]);old_index=before[22]
        raw_word=word(rom,0x10000+address+1+old_index*2)
        assert old_index<clip['frameCount']
        cpu.set_pair(2,obj);cpu.sp=0xC7FE
        instructions+=cpu.call(0x37BE,4096)
        after=bytes(cpu.mem[obj:obj+27]);carry=bool(cpu.f&16);frame_id=word(after,10);flip=after[0]&0x60
        assert cpu.bank==cpu.mem[0xFF8B]==2 and after[12]==group
        assert 0<=frame_id<maximum_frames
        path=f'frames/frame_{frame_id:04d}_flip_{flip:02x}.png'
        assert {key:value for key,value in update.items() if key!='after'}==dict(index=index,clipFrameIndex=old_index,
            rawWord=raw_word,sourceFrameIndex=frame_id,orientation=flip,previousAccumulator=word(before,21),
            accumulator=word(after,21),counterWrapped=word(before,21)+word(before,19)>65535,carry=carry,
            looped=carry and clip['loop'],clamped=carry and not clip['loop'],rasterPath=path)
        state(update['after'],after,index+2)
        if (frame_id,flip) not in rendered:
            info,art=frame(rom,group,frame_id)
            layout,rgba=render_source_frame(info,art,colors,flip)
            rendered[(frame_id,flip)]=(info,layout,rgba,path)
    final=bytes(cpu.mem[obj:obj+27]);files['final-state.bin']=final
    state(manifest['finalState'],final,steps+1)
    left=min(item[1]['pixelOriginOffsetX'] for item in rendered.values())
    top=min(item[1]['pixelOriginOffsetY'] for item in rendered.values())
    right=max(item[1]['pixelOriginOffsetX']+item[1]['width'] for item in rendered.values())
    bottom=max(item[1]['pixelOriginOffsetY']+item[1]['height'] for item in rendered.values())
    width,height=right-left,bottom-top
    assert manifest['canvas']==dict(width=width,height=height,pixelOriginOffsetX=left,pixelOriginOffsetY=top,objectAnchorX=-left,objectAnchorY=-top)
    assert 0<width<=512 and 0<height<=512
    assert manifest['plannedRasterBytes']==width*height*4*len(rendered)<=128*1024*1024
    rasters=manifest['rasters'];assert len(rasters)==len(rendered)
    pixels=0
    for actual,((frame_id,flip),(info,layout,small,path)) in zip(rasters,sorted(rendered.items())):
        assert (actual['sourceFrameIndex'],actual['orientation'],actual['groupIndex'],actual['path'])==(frame_id,flip,group,path)
        expected_layout=dict(flip=flip,pixelWidth=layout['width'],pixelHeight=layout['height'],
            **{key:value for key,value in layout.items() if key not in ('width','height')})
        assert {key:value for key,value in actual['originalLayout'].items() if key!='coordinatePolicy'}==expected_layout
        x,y=layout['pixelOriginOffsetX']-left,layout['pixelOriginOffsetY']-top
        assert (actual['canvasX'],actual['canvasY'])==(x,y)
        source_info=actual['source'];art=info['art']
        assert source_info['pointer']==source(rom,table_bank,table_address+frame_id*3,3)
        assert source_info['template']==source(rom,info['bank'],info['address'],info['bytes'])
        assert source_info['boundsBytes']==info['boundsBytes']
        assert len(source_info['pieces'])==len(info['pieces'])
        for ap,ep in zip(source_info['pieces'],info['pieces']):
            assert ap==dict(x=ep['x'],y=ep['y'],paletteSelector=ep['paletteSelector'],
                signedX=ep['x'] if ep['x']<128 else ep['x']-256,paletteIndex=ep['paletteSelector']&1)
        assert source_info['art']==source(rom,art['bank'],art['address'],art['storedBytes'])
        assert source_info['isCompressed']==art['compressed'] and source_info['decodedBytes']==art['decodedBytes']
        assert source_info['decodedSha256']==art['decodedSha256'] and actual['isolatedRgbaSha256']==sha(small)
        rgba=bytearray(width*height*4)
        for row in range(layout['height']):
            at=((y+row)*width+x)*4
            rgba[at:at+layout['width']*4]=small[row*layout['width']*4:(row+1)*layout['width']*4]
        png=(directory/path).read_bytes()
        with Image.open(directory/path) as image:
            assert image.size==(width,height) and image.convert('RGBA').tobytes()==rgba
        assert actual['canvasRgbaSha256']==sha(rgba) and actual['pngSha256']==sha(png)
        files[path]=png;pixels+=width*height
    assert len(manifest['artifacts'])==len(files)
    assert {item['path'] for item in manifest['artifacts']}==set(files)
    kinds={'clip.bin':'originalCountAndFrameWords','palette.rgb555.bin':'packedDefaultGroupPalette',
        'initial-state.bin':'explicitIsolatedInput','initialized-state.bin':'original37A9State','final-state.bin':'finalOriginal37BEState'}
    for artifact in manifest['artifacts']:
        name=artifact['path'];data=files[name]
        assert (directory/name).read_bytes()==data and artifact['bytes']==len(data) and artifact['sha256']==sha(data)
        assert artifact['kind']==kinds.get(name,'sourceFrameOnUnionCanvas')
    expected_names=set(files)|{'gbc-sprite-animation-manifest.json'}
    actual_names={path.relative_to(directory).as_posix() for path in directory.rglob('*') if path.is_file()}
    assert actual_names==expected_names
    total=sum((directory/name).stat().st_size for name in actual_names);assert total<=32*1024*1024
    assert rom_path.read_bytes()==rom and rom_path.stat().st_mtime_ns==mtime
    return dict(passed=True,romSha256=SHA,clipAddress=address,groupIndex=group,rate=rate,updates=steps,
        originalInstructions=instructions,uniqueRasters=len(rendered),canvasPixelsCompared=pixels,files=len(actual_names),outputBytes=total,
        manifestSha256=sha(manifest_path.read_bytes()),scope='Original37A9/37BE state and independent source sprite RGBA; no timing or natural controller claim')


def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('directory',type=Path)
    parser.add_argument('--rom',type=Path);parser.add_argument('--report',type=Path)
    args=parser.parse_args()
    args.rom = args.rom or gbc_rom(_DEFAULT_BUILD)
    result=validate(args.directory,args.rom)
    report=args.report or args.directory.with_name(args.directory.name+'-source-validation.json')
    if report.resolve()==args.rom.resolve() or (report.exists() and report.samefile(args.rom)) or args.directory.resolve() in report.resolve().parents:
        raise ValueError('Validation report must be outside the export and source')
    report.parent.mkdir(parents=True,exist_ok=True);report.write_text(json.dumps(result,indent=2)+'\n')
    print(json.dumps(result))


if __name__=='__main__':main()

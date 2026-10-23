"""Independently verify an actual THPS2 gbc-sprites export.

Expected paths, source ownership, raw bytes, decoded art and raster pixels are
derived anew from the exact cartridge by Python research code. The production
manifest never supplies reference offsets or raster content. No emulator or
production assembly is used, and this verifier never modifies the export.
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path
from gbc_sample_paths import gbc_rom

from PIL import Image

from thps2_sprites import (ROOT, ROM_SHA256, art_census, body_palette, compressed_art,
                          palette_census, piece_census, piece_frame, region, render_body,
                          script_census, sha, signed, word)

MAX_BYTES=128*1024*1024
EVIDENCE=[('spriteAssembler',0x20000,0x1C7),('artConsumerAndTemplateBinding',0x2502,0x10F),
    ('paletteComposition',0x1CEA,0x4B),('clothingSelectorDomain',0x19DDC,0x48),
    ('spriteHistoryInitialization',0x32C8,0x5D),('spriteTokenDecoder',0x3325,0xE3),
    ('animationDispatch',0x27B6,0x33)]


def check(condition: bool,message: str) -> None:
    if not condition:raise ValueError(message)


def reference(rom: bytes) -> dict:
    check(len(rom)==2097152 and sha(rom)==ROM_SHA256,'Unverified THPS2 cartridge')
    contexts,tables=art_census(rom);pieces=piece_census(rom);scripts=script_census(rom);palettes=palette_census(rom)
    raw={};decoded={};source_tables=[]
    def source(at,size):raw[(at,size)]=region(rom,at,size)
    def collect(item):source(item['offset'],item['bytes'])
    def table(role,at,stride,count):
        source(at,stride*count);source_tables.append(dict(role=role,offset=at,recordBytes=stride,recordCount=count))
    for values in [('artRoots',0x1C000,2,52),('pieceRoots',0x201C7,2,18),('skinPalettes',0x1116C,16,13),
        ('sharedObjectPalettes',0x1123C,8,6),('clothingWords',0x1126C,8,13),('scriptRoots',0xCC3E,2,248),
        ('commandDispatch',0x2A5C,2,37)]:table(*values)
    for _,at,size in EVIDENCE:source(at,size)
    for context in contexts:collect(context['pointer'])
    for address,records in tables.items():
        table(f'artTable_{address:04x}',0x18000+address,4,len(records))
        for record in records:
            collect(record['descriptor'])
            if record['kind']=='raw':
                collect(record['source']);at=record['source']['offset'];data=rom[at:at+512]
            else:
                codec=record['compression'];collect(codec['header']);collect(codec['tokenSource'])
                data,_=compressed_art(rom,codec['header']['offset'])
            decoded[record['descriptor']['offset']]=data
    for piece_table in pieces['tables']:
        collect(piece_table['rootPointer'])
        table(f"pieceTable_{piece_table['kind']:02}",piece_table['table']['offset'],2,len(piece_table['records']))
        for record in piece_table['records']:collect(record['pointer'])
    for frame in pieces['frames']:collect(frame)
    for palette in palettes['variants']:
        for key in('skin','shared','clothingWord'):collect(palette[key])
    for value in palettes['unboundFourthWords']:collect(value)
    for i in range(248):source(0xCC3E+i*2,2)
    for command in scripts['commands']:collect(command)
    for i in range(37):source(0x2A5C+i*2,2)
    return dict(contexts=contexts,tables=tables,pieces=pieces,scripts=scripts,palettes=palettes,
        raw=raw,decoded=decoded,sourceTables=source_tables)


def source_record(rom: bytes,at: int,size: int) -> dict:
    bank=at//16384
    return dict(bank=bank,address=at if not bank else 0x4000+at%16384,romOffset=at,bytes=size,
        sha256=sha(rom[at:at+size]),romEndExclusive=at+size)


def verify(rom: bytes,ref: dict,export: Path,source_name: str,context_id: int|None,frame_id: int|None,clothing: int) -> dict:
    check(frame_id is None or context_id is not None,'--frame requires --context')
    check(context_id is None or 0<=context_id<52,'Context out of range')
    check(0<=clothing<3,'Clothing out of range')
    if frame_id is not None:check(0<=frame_id<ref['contexts'][context_id]['records'],'Frame out of source range')
    path=export/'gbc-sprites-manifest.json';check(path.stat().st_size<MAX_BYTES,'Manifest exceeds bound')
    manifest=json.loads(path.read_text(encoding='utf-8'))
    check((manifest['schemaVersion'],manifest['titleId'],manifest['sourceName'],manifest['sourceSha256'])==
        (1,'thps2-gbc',source_name,ROM_SHA256),'Manifest identity mismatch')
    check(manifest['selection']==dict(contextIndex=context_id,frameIndex=frame_id,clothingIndex=clothing),'Selection mismatch')
    check((manifest['sourceContextCount'],manifest['sourceBoundFrameCount'],manifest['maximumOutputBytes'])==(52,5275,MAX_BYTES),'Scope count/bound mismatch')
    check('metadata only' in manifest['scope'] and 'regardless of selection' in manifest['scope'],'Source subset policy missing')
    check('not simulated' in manifest['timelinePolicy'] and 'world position' in manifest['anchorPolicy'],'Coordinate/timeline limitation missing')
    check('transparent 32x32' in manifest['rasterPolicy'],'Authored raster policy missing')
    header=manifest['header']
    expected_header=dict(title=rom[0x134:0x13F].decode('ascii').rstrip('\0 '),manufacturerCode=rom[0x13F:0x143].decode('ascii'),
        cgbFlag=rom[0x143],cartridgeType=rom[0x147],romSizeCode=rom[0x148],romBytes=len(rom),romBanks=128,
        ramSizeCode=rom[0x149],ramBytes={0:0,2:8192,3:32768,4:131072,5:65536}[rom[0x149]],
        newLicenseeCode=rom[0x144:0x146].decode('ascii'),oldLicenseeCode=rom[0x14B],sgbFlag=rom[0x146],
        destinationCode=rom[0x14A],revision=rom[0x14C],headerChecksum=rom[0x14D],
        globalChecksum=int.from_bytes(rom[0x14E:0x150],'big'),headerHex=rom[0x100:0x150].hex())
    check(header==expected_header,'Header differs from original ROM')
    artifacts={a['path']:a for a in manifest['artifacts']};check(len(artifacts)==len(manifest['artifacts']),'Duplicate artifact')
    seen=set();total=0;pixels=0;source_metadata=set()
    def file(relative,kind,expected=None):
        nonlocal total
        check(relative not in seen,'Duplicate reference path');seen.add(relative)
        actual=artifacts[relative];check(actual['kind']==kind,f'Artifact kind mismatch: {relative}')
        member=export/relative;check(member.stat().st_size<=MAX_BYTES,'Oversized artifact')
        data=member.read_bytes();total+=len(data);check(total<=MAX_BYTES,'Export exceeds bound')
        check((actual['bytes'],actual['sha256'])==(len(data),sha(data)),f'Artifact extent/hash mismatch: {relative}')
        if expected is not None:check(data==expected,f'Independent bytes mismatch: {relative}')
        return data
    def source(actual,expected):
        key=(expected['offset'],expected['bytes']);check(key in ref['raw'],'Unregistered independent source')
        check(actual==source_record(rom,*key),f'Source metadata mismatch: {key}')
        source_metadata.add(key)
    def values(actual,expected,role):
        for key,value in expected.items():check(actual[key]==value,f'{role}: {key} mismatch')
    raw_actual={(s['romOffset'],s['bytes']):s for s in manifest['rawSources']}
    check(len(raw_actual)==len(manifest['rawSources']) and set(raw_actual)==set(ref['raw']),'Raw source membership mismatch')
    for (at,size),item in sorted(ref['raw'].items()):
        relative=f'raw/rom_{at:06x}_{size:04x}.bin'
        check(raw_actual[(at,size)]==dict(romOffset=at,bytes=size,path=relative,sha256=item['sha256']),'Raw source locator mismatch')
        file(relative,'sourceRomRegion',rom[at:at+size])
    decoded_actual={item['descriptorOffset']:item for item in manifest['decodedArt']}
    check(len(decoded_actual)==len(manifest['decodedArt']) and set(decoded_actual)==set(ref['decoded']),'Decoded art membership mismatch')
    for at,data in sorted(ref['decoded'].items()):
        relative=f'art/art_{at:06x}.2bpp.bin'
        check(decoded_actual[at]==dict(descriptorOffset=at,path=relative,bytes=512,sha256=sha(data)),'Decoded art locator mismatch')
        file(relative,'decodedArtPhysicalRecord',data)
    check(len(manifest['composedPalettes'])==39,'Palette output census mismatch')
    for index,entry in enumerate(manifest['composedPalettes']):
        character,choice=divmod(index,3);data,_=body_palette(rom,character,choice)
        relative=f'palettes/character_{character:02}/clothing_{choice}.rgb555.bin'
        check(entry==dict(characterIndex=character,clothingIndex=choice,path=relative,bytes=64,sha256=sha(data),contextIndex=None),'Palette locator mismatch')
        file(relative,'composedObjectPalette',data)

    catalog=manifest['catalog'];check(catalog['romSha256']==ROM_SHA256,'Title metadata hash mismatch')
    check('only history 0000..01FF' in catalog['historyPolicy'],'Partial history-clear policy missing')
    check(len(catalog['contexts'])==52 and len(catalog['artTables'])==34,'Context/art table census mismatch')
    for table_index,(address,records) in enumerate(ref['tables'].items()):
        actual=catalog['artTables'][table_index]
        values(actual,dict(index=table_index,address=address),'Art table')
        source(actual['source'],region(rom,0x18000+address,len(records)*4))
        check(len(actual['records'])==len(records),'Art record extent mismatch')
        for row,expected in zip(actual['records'],records,strict=True):
            source(row['descriptor'],expected['descriptor']);compressed=expected['kind']=='compressed'
            stored=expected['compression']['tokenSource'] if compressed else expected['source']
            source(row['storedSource'],stored)
            values(row,dict(index=expected['index'],descriptorHex=expected['descriptorHex'],tileCount=0 if compressed else 32,
                bank=expected['bank'],address=expected['address'],decodedSha256=expected['uploadedSha256'],
                isCompressed=compressed,storedKind='compressedTokens' if compressed else 'rawTiles',decodedBytes=512,
                uploadedBytes=512,vramBank=0,vramAddress=0x8000),'Art record')
            if compressed:
                codec=expected['compression'];source(row['compressedHeader'],codec['header'])
                values(row,dict(relativeTokenOffset=codec['relativeOffset'],declaredStoredBytes=codec['declaredStoredBytes'],
                    bootZeroSeedReadCount=len(codec['outsideResetHistoryReads'])),'Compressed art')
            else:values(row,dict(compressedHeader=None,relativeTokenOffset=0,declaredStoredBytes=0,bootZeroSeedReadCount=0),'Raw art')
    raster_actual={(r['contextIndex'],r['frameIndex']):r for r in manifest['rasters']}
    check(len(raster_actual)==len(manifest['rasters']),'Duplicate raster owner')
    selected=set();cache={}
    for index,(actual,expected) in enumerate(zip(catalog['contexts'],ref['contexts'],strict=True)):
        name=f"character_{expected['character']:02}_mode_{expected['mode']}"
        values(actual,dict(index=index,name=name,characterIndex=expected['character'],artMode=expected['mode'],
            spriteKind=expected['spriteKind'],artTableAddress=expected['tableAddress']),'Context')
        source(actual['artRootPointer'],expected['pointer'])
        records=ref['tables'][expected['tableAddress']];check(len(actual['frames'])==len(records),'Frame ownership count mismatch')
        palette,_=body_palette(rom,expected['character'],clothing)
        template_table=ref['pieces']['tables'][expected['spriteKind']]
        for row,record in zip(actual['frames'],records,strict=True):
            frame=record['index'];template_ref=template_table['records'][frame]
            template,pieces=piece_frame(rom,template_ref['address']);min_x=min(signed(p[1]) for p in pieces);min_y=min(signed(p[0]) for p in pieces)
            values(row,dict(index=frame,name=f'frame_{frame:03}',templateAddress=template['address'],
                artDescriptorOffset=record['descriptor']['offset'],pixelWidth=32,pixelHeight=32,
                minimumOamOffsetX=min_x,minimumOamOffsetY=min_y,pixelOriginOffsetX=min_x-8,pixelOriginOffsetY=min_y-16,
                objectAnchorX=8-min_x,objectAnchorY=16-min_y),'Frame binding')
            source(row['piecePointer'],template_ref['pointer'])
            if context_id is not None and index!=context_id or frame_id is not None and frame!=frame_id:continue
            selected.add((index,frame));relative=f'frames/{name}/clothing_{clothing}/frame_{frame:03}.png'
            png=file(relative,'authoredBodyFrame')
            key=(record['uploadedSha256'],template['address'],sha(palette))
            if key not in cache:cache[key]=render_body(rom,pieces,ref['decoded'][record['descriptor']['offset']],palette)[0].tobytes()
            with Image.open(export/relative) as image:
                check(image.size==(32,32),'Raster size mismatch');rgba=image.convert('RGBA').tobytes()
            check(rgba==cache[key],f'Independent source pixels mismatch: {relative}');pixels+=1024
            check(raster_actual[(index,frame)]==dict(contextIndex=index,frameIndex=frame,clothingIndex=clothing,path=relative,
                width=32,height=32,pixelOriginOffsetX=min_x-8,pixelOriginOffsetY=min_y-16,objectAnchorX=8-min_x,objectAnchorY=16-min_y,
                rgbaSha256=sha(rgba),pngSha256=sha(png),sourceFrameIndex=frame),'Raster metadata mismatch')
    check(set(raster_actual)==selected and manifest['selectedRasterCount']==len(selected),'Raster selection mismatch')
    check(len(catalog['templateTables'])==18 and len(catalog['templates'])==132,'Template metadata count mismatch')
    for actual,expected in zip(catalog['templateTables'],ref['pieces']['tables'],strict=True):
        kind=expected['kind'];check(actual['kind']==kind,'Template kind mismatch')
        source(actual['rootPointer'],expected['rootPointer']);source(actual['source'],expected['table'])
        check(len(actual['references'])==len(expected['records']),'Template pointer extent mismatch')
        for row,record in zip(actual['references'],expected['records'],strict=True):
            source(row['pointer'],record['pointer']);runtime=record['address']==0xC402
            values(row,dict(index=record['index'],address=record['address'],templateAddress=None if runtime else record['address']),'Template reference')
            status='runtimeFrame; metadata only' if runtime else 'ROM template; generic art ownership unresolved' if kind<2 else \
                'ROM template; no corresponding source art record' if kind==8 and record['index']==56 else 'source-bound skater template'
            check(row['status']==status,'Template support status mismatch')
    for actual,expected in zip(catalog['templates'],ref['pieces']['frames'],strict=True):
        source(actual['source'],expected)
        values(actual,dict(address=expected['address'],pieceCount=expected['pieceCount'],pieces=[dict(y=signed(p[0]),x=signed(p[1]),tile=p[2],xorFlags=p[3],orFlags=p[4]) for p in expected['pieces']]),'Piece template')
    check(len(catalog['palettes'])==39 and len(catalog['unboundPaletteWords'])==13,'Palette metadata count mismatch')
    for actual,expected in zip(catalog['palettes'],ref['palettes']['variants'],strict=True):
        values(actual,dict(characterIndex=expected['character'],clothingIndex=expected['clothing'],bytes=64,replacementOffset=14,sha256=expected['sha256']),'Palette owner')
        for key in('skin','shared','clothingWord'):source(actual[key],expected[key])
    for actual,expected in zip(catalog['unboundPaletteWords'],ref['palettes']['unboundFourthWords'],strict=True):
        values(actual,dict(characterIndex=expected['character'],value=expected['value']),'Unbound palette word');source(actual['source'],expected)
        check('not a source-selectable' in actual['status'],'Unbound clothing status lost')
    check(len(catalog['sourceTables'])==len(ref['sourceTables']) and len(catalog['evidence'])==len(EVIDENCE),'Source table/evidence census mismatch')
    for actual,expected in zip(catalog['sourceTables'],ref['sourceTables'],strict=True):
        values(actual,{key:expected[key] for key in('role','recordBytes','recordCount')},'Source table')
        source(actual['source'],region(rom,expected['offset'],expected['recordBytes']*expected['recordCount']))
    for actual,(role,at,size) in zip(catalog['evidence'],EVIDENCE,strict=True):
        check(actual['role']==role,'Source evidence role mismatch');source(actual['source'],region(rom,at,size))
    scripts=ref['scripts'];check(len(catalog['scriptRoots'])==248 and len(catalog['scriptCommands'])==2191 and len(catalog['commandHandlers'])==37,'Script metadata census mismatch')
    for actual,expected in zip(catalog['scriptRoots'],scripts['roots'],strict=True):
        values(actual,dict(index=expected['index'],address=expected['address'],isNull=expected['address']==0),'Script root')
        source(actual['pointer'],region(rom,0xCC3E+expected['index']*2,2))
    for actual,expected in zip(catalog['scriptCommands'],scripts['commands'],strict=True):
        values(actual,dict(address=expected['address'],opcode=expected['opcode'],name=expected['name'],
            staticTargets=[e['target'] for e in scripts['staticEdges'] if e['source']==expected['address']]),'Script command')
        source(actual['source'],expected)
    observed={command['opcode'] for command in scripts['commands']}
    for actual,expected in zip(catalog['commandHandlers'],scripts['dispatch'],strict=True):
        values(actual,dict(opcode=expected['opcode'],name=expected['name'],operandBytes=expected['operandBytes'],handlerAddress=expected['handler'],
            observedInSourceScripts=expected['opcode'] in observed),'Command handler')
        source(actual['pointer'],region(rom,0x2A5C+expected['opcode'],2))
    check(source_metadata==set(ref['raw']),'Raw region has no verified metadata owner')
    actual_files={member.relative_to(export).as_posix() for member in export.rglob('*') if member.is_file()}
    check(set(artifacts)==seen and actual_files==seen|{'gbc-sprites-manifest.json'},'Extra, missing or unchecked output file')
    check(total+path.stat().st_size<=MAX_BYTES,'Complete export exceeds bound')
    return dict(passed=True,romSha256=ROM_SHA256,selection=manifest['selection'],rawSourcesVerified=len(ref['raw']),
        decodedArtRecordsVerified=len(ref['decoded']),composedPalettesVerified=39,rastersVerified=len(selected),
        independentPixelsCompared=pixels,filesVerified=len(actual_files),artifactBytes=total,manifestBytes=path.stat().st_size,
        manifestSha256=sha(path.read_bytes()),scope='All actual export membership, source ownership, raw bytes, decoded art and selected pixels checked against independent ROM/Python data')


def main() -> None:
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--rom',type=Path);parser.add_argument('--export',type=Path)
    parser.add_argument('--context',type=int);parser.add_argument('--frame',type=int);parser.add_argument('--clothing',type=int,default=0)
    parser.add_argument('--output',type=Path,default=ROOT/'TestOutput/gbc-integration/thps2-sprite-export-validation.json');args=parser.parse_args()
    rom_path=args.rom or gbc_rom("Tony Hawk's Pro Skater 2 (2000-11, GBC - Final)")
    rom=rom_path.read_bytes();ref=reference(rom);output=args.output.resolve()
    check(output.is_relative_to(ROOT/'TestOutput') and output!=ROOT/'TestOutput','Report must be under TestOutput')
    if args.export:
        export=args.export.resolve(strict=True);check(not output.is_relative_to(export),'Report must remain outside export')
        report=verify(rom,ref,export,rom_path.name,args.context,args.frame,args.clothing)
    else:
        report=dict(romSha256=ROM_SHA256,rawSources=len(ref['raw']),decodedArtRecords=len(ref['decoded']),composedPalettes=39,
            defaultRasters=5275,defaultFiles=len(ref['raw'])+len(ref['decoded'])+39+5275+1,
            rawBytes=sum(size for _,size in ref['raw']),decodedArtBytes=sum(len(data) for data in ref['decoded'].values()),
            source='Independent ROM/Python census only; actual export not yet supplied')
    original_after=sha(rom_path.read_bytes())
    check(original_after==ROM_SHA256,'Original source cartridge changed')
    report.update(knownOriginalSha256=ROM_SHA256,sourceSha256After=original_after,originalSourcePreserved=True)
    output.parent.mkdir(parents=True,exist_ok=True);output.write_text(json.dumps(report,indent=2)+'\n',encoding='utf-8');print(json.dumps(report))


if __name__=='__main__':main()

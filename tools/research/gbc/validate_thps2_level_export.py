"""Validate an actual THPS2 gbc-levels export against independent ROM data.

Expected membership, bounds, raw bytes and pixels come from the source research
loader and Pillow renderer. Production manifest offsets never construct the
reference. The verifier only reads the export; reports stay under TestOutput.
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path
from gbc_sample_paths import gbc_rom

from PIL import Image

from thps2_levels import ROOT, ROM_SHA256, load_stage, render, sha

TABLES = [
    ('globalLevelToGroupAndStage',0x18BBB,2,7),('stageToMapIndex',0x1DEF,1,4),
    ('group0ScrollingDescriptors',0x22A3D,8,4),('group1ScrollingDescriptors',0x22A5D,8,5),
    ('group0ChunkFarTables',0x22AB5,2,3),('group1ChunkFarTables',0x22ABB,2,4),
    ('group0Transfers',0x1DD3,4,3),('group1Transfers',0x1DDF,4,4),
    ('group0PalettePairs',0x1DFA,2,3),('group1PalettePairs',0x1E00,2,4)]


def check(condition: bool, message: str) -> None:
    if not condition:raise ValueError(message)


def references(rom: bytes) -> list[tuple]:
    check(len(rom)==2097152 and sha(rom)==ROM_SHA256,'Unverified THPS2 GBC cartridge')
    return [load_stage(rom,i) for i in range(7)]


def ui_reference(sources: list[tuple]) -> dict:
    levels=[]
    for stage,tiles,attrs,vram,palette in sources:
        image=render(stage,tiles,attrs,vram,palette)
        levels.append(dict(name=f"level_{stage['globalIndex']:02}",pixelWidth=image.width,
            pixelHeight=image.height,backgroundRgbaSha256=sha(image.tobytes())))
    return dict(romSha256=ROM_SHA256,provenance='Independent source Python renderer; production output was not used',levels=levels)


def verify(rom: bytes, export: Path, sources: list[tuple], source_name: str) -> dict:
    manifest_path=export/'gbc-levels-manifest.json'
    check(manifest_path.stat().st_size<2*1024*1024,'Manifest exceeds bound')
    manifest=json.loads(manifest_path.read_text(encoding='utf-8'))
    check(manifest['sourceSha256']==ROM_SHA256 and manifest['schemaVersion']==1 and manifest['titleId']=='thps2-gbc',
        'Manifest cartridge or schema mismatch')
    check(manifest['sourceName']==source_name,'Manifest input basename mismatch')
    check('collision' in manifest['scope'] and 'outside' in manifest['scope'],'Missing export scope limitation')
    check('raw RGB555' in manifest['rasterPolicy'] and 'copies that palette directly' in manifest['rasterPolicy'],
        'Missing direct-copy palette policy')
    check('trailing' in manifest['dictionaryExtentPolicy'],'Missing dictionary prefix extent limitation')
    header=manifest['header']
    header_expected=dict(title=rom[0x134:0x13F].decode('ascii').rstrip('\0 '),manufacturerCode=rom[0x13F:0x143].decode('ascii'),
        cgbFlag=rom[0x143],cartridgeType=rom[0x147],romSizeCode=rom[0x148],romBytes=len(rom),romBanks=128,
        ramSizeCode=rom[0x149],ramBytes={0:0,2:8192,3:32768,4:131072,5:65536}[rom[0x149]],
        newLicenseeCode=rom[0x144:0x146].decode('ascii'),oldLicenseeCode=rom[0x14B],sgbFlag=rom[0x146],
        destinationCode=rom[0x14A],revision=rom[0x14C],headerChecksum=rom[0x14D],
        globalChecksum=int.from_bytes(rom[0x14E:0x150],'big'),headerHex=rom[0x100:0x150].hex())
    check(header==header_expected,'Header metadata differs from raw cartridge')
    catalog=manifest['catalog']
    check(catalog['romSha256']==ROM_SHA256 and len(catalog['levels'])==7,'Catalog identity/level count mismatch')
    artifacts={a['path']:a for a in manifest['artifacts']}
    check(len(artifacts)==len(manifest['artifacts'])==305,'Artifact count or duplicate path mismatch')
    check(len(manifest['rasters'])==7,'Unexpected raster count')
    seen=set();total_bytes=0;compared_pixels=0;chunk_count=0;rows=[]

    def file(relative: str, kind: str, index: int|None=None, slot: int|None=None, expected: bytes|None=None) -> bytes:
        nonlocal total_bytes
        check(relative not in seen,'Duplicate independently generated path');seen.add(relative)
        actual=artifacts[relative]
        check((actual['kind'],actual['levelIndex'],actual['streamSlot'])==(kind,index,slot),f'Artifact ownership mismatch: {relative}')
        path=export/relative
        check(path.stat().st_size==actual['bytes'] and actual['bytes']<=32*1024*1024,f'Artifact extent mismatch: {relative}')
        data=path.read_bytes();total_bytes+=len(data)
        check(total_bytes<=32*1024*1024,'Export exceeds 32 MiB')
        check(sha(data)==actual['sha256'],f'Artifact hash mismatch: {relative}')
        if expected is not None:check(data==expected,f'Independent raw source mismatch: {relative}')
        return data

    def source(actual: dict, offset: int, size: int) -> None:
        bank=offset//16384;address=offset if bank==0 else 0x4000+offset%16384
        expected=dict(bank=bank,address=address,romOffset=offset,bytes=size,sha256=sha(rom[offset:offset+size]),romEndExclusive=offset+size)
        check(actual==expected,f'Source metadata mismatch at physical {offset:06X}')
        check(offset//16384==(offset+size-1)//16384,'Independent reference crossed a source bank')

    for index,((expected,tiles,attrs,vram,palette),actual) in enumerate(zip(sources,catalog['levels'],strict=True)):
        folder=f'level_{index:02}'
        fields=dict(index=index,name=folder,group=expected['group'],stageSelector=expected['selector'],mapIndex=expected['mapIndex'],
            descriptorOffset=expected['descriptorOffset'],descriptorHex=expected['descriptorHex'],
            widthChunks=expected['widthChunks'],heightChunks=expected['heightChunks'],widthTiles=expected['widthTiles'],
            heightTiles=expected['heightTiles'],pixelWidth=expected['width'],pixelHeight=expected['height'],
            chunkPointerOffset=expected['chunkPointerOffset'],tilesSha256=sha(tiles),attributesSha256=sha(attrs),
            mapMode=1,destinationSelector=0,tileNumberAddend=0,referencedTransferIndices=expected['referencedTransferIndices'])
        for key,value in fields.items():check(actual[key]==value,f'Level {index} metadata mismatch: {key}')
        source(actual['grid'],expected['gridOffset'],expected['gridBytes'])
        source(actual['chunkFarPointers'],expected['chunkFarTableOffset'],expected['chunkFarTableBytes'])
        dictionary=actual['metatileDictionary'];prefix=expected['metatilePrefixBytes']//8
        referenced=sorted({i for c in expected['chunks'] for i in c['metatileIds']})
        source(dictionary['source'],expected['metatilePrefixOffset'],expected['metatilePrefixBytes'])
        check(dictionary['recordBytes']==8 and dictionary['referencedPrefixRecords']==prefix,'Metatile record extent mismatch')
        check(dictionary['referencedIndices']==referenced and dictionary['unreferencedIndicesWithinPrefix']==sorted(set(range(prefix))-set(referenced)),
            'Metatile dictionary referenced prefix semantics mismatch')
        check('trailing' in dictionary['extentEvidence'],'Metatile allocation limitation lost')
        selected_palette=actual['palette']
        for key,value in dict(index=expected['paletteIndex'],selectorOffset=(0x1DFA if expected['group']==0 else 0x1E00)+2*expected['selector'],
            pointerOffset=expected['palettePointerOffset'],objectPaletteIndex=2).items():
            check(selected_palette[key]==value,f'Palette selector metadata mismatch: {key}')
        source(selected_palette['source'],expected['paletteSourceOffset'],64)
        check('runtime C136' in selected_palette['objectPalettePolicy'] and 'not applied' in selected_palette['colorPolicy'],
            'Palette source applicability lost')
        for name,kind,data in [
            ('descriptor.bin','scrollingMapDescriptor',bytes.fromhex(expected['descriptorHex'])),
            ('chunk-grid.bin','rowMajorChunkGrid',rom[expected['gridOffset']:expected['gridOffset']+expected['gridBytes']]),
            ('chunk-far-pointers.bin','chunkFarPointerPrefix',rom[expected['chunkFarTableOffset']:expected['chunkFarTableOffset']+expected['chunkFarTableBytes']]),
            ('metatile-dictionary-prefix.bin','metatileDictionaryRequiredPrefix',rom[expected['metatilePrefixOffset']:expected['metatilePrefixOffset']+expected['metatilePrefixBytes']]),
            ('tiles.bin','expandedTileIndices',tiles),('attributes.bin','expandedAttributes',attrs),
            ('palette-rgb555.bin','nativeDirectCopyPalette',palette)]:file(folder+'/'+name,kind,index,expected=data)
        check(len(actual['chunks'])==len(expected['chunks']),'Chunk count mismatch')
        for actual_chunk,chunk in zip(actual['chunks'],expected['chunks'],strict=True):
            for key,value in dict(index=chunk['index'],pointerOffset=chunk['pointerOffset'],pointerHex=chunk['pointerHex'],metatileIndices=chunk['metatileIds']).items():
                check(actual_chunk[key]==value,f'Chunk metadata mismatch {index}/{chunk["index"]}: {key}')
            at,size=chunk['sourceOffset'],chunk['bytes'];source(actual_chunk['source'],at,size)
            file(f"{folder}/chunk_{chunk['index']:02}.bin",'splitPlaneMetatileChunk',index,chunk['index'],rom[at:at+size]);chunk_count+=1
        check(len(actual['uploads'])==5,'Ordered upload count mismatch')
        for order,(actual_upload,upload) in enumerate(zip(actual['uploads'],expected['uploads'],strict=True)):
            for key,value in dict(order=order,transferIndex=upload['index'],descriptorOffset=upload['descriptorOffset'],descriptorHex=upload['descriptorHex'],
                vramBank=upload['vramBank'],vramAddress=upload['vramAddress']).items():check(actual_upload[key]==value,f'Upload metadata mismatch: {key}')
            at,size=upload['sourceOffset'],upload['bytes'];source(actual_upload['source'],at,size)
            file(f"{folder}/upload_{order:02}_transfer_{upload['index']:03}.bin",'orderedTileUpload',index,order,rom[at:at+size])
        expected_evidence=expected['evidence']+[dict(role=role,offset=at,bytes=size,hex=rom[at:at+size].hex(),sha256=sha(rom[at:at+size]))
            for role,at,size in [('direct-palette-copy-submit',0x10428,16),('direct-palette-copy-branch',0x10663,5),('direct-palette-copy-consumer',0x106FA,25)]]
        check(len(actual['evidence'])==len(expected_evidence),'Source evidence count mismatch')
        for excerpt,independent in zip(actual['evidence'],expected_evidence,strict=True):
            check(excerpt==dict(role=independent['role'],romOffset=independent['offset'],hex=independent['hex'],sha256=independent['sha256']),
                'Source selector/consumer evidence mismatch')
        relative=folder+'/background.png';png=file(relative,'initialBackground',index)
        with Image.open(export/relative) as image:
            check(image.size==(expected['width'],expected['height']),'PNG dimensions mismatch')
            rgba=image.convert('RGBA').tobytes()
        independent_image=render(expected,tiles,attrs,vram,palette)
        check(rgba==independent_image.tobytes(),f'Independent RGBA pixel mismatch for level {index}')
        rasters=[r for r in manifest['rasters'] if r['levelIndex']==index]
        check(len(rasters)==1,'Duplicate or missing raster owner')
        check(rasters[0]==dict(levelIndex=index,kind='initialBackground',path=relative,width=expected['width'],height=expected['height'],
            rgbaSha256=sha(rgba),pngSha256=sha(png)),'Raster metadata mismatch')
        compared_pixels+=len(rgba)//4;rows.append(dict(index=index,name=folder,pixels=len(rgba)//4,rgbaSha256=sha(rgba),chunks=len(expected['chunks']),uploads=5))
    check(len(catalog['selectorTables'])==10,'Selector table count mismatch')
    for actual,(role,at,stride,count) in zip(catalog['selectorTables'],TABLES,strict=True):
        check((actual['role'],actual['recordBytes'],actual['recordCount'])==(role,stride,count),'Selector table shape mismatch')
        source(actual['source'],at,stride*count)
        file(f'tables/{role}.bin','nativeSelectorTable',expected=rom[at:at+stride*count])
    check(len(catalog['nullDescriptors'])==2,'Null descriptor count mismatch')
    for group,at in ((0,0x22A3D),(1,0x22A5D)):
        actual=catalog['nullDescriptors'][group];source(actual['source'],at,8)
        check((actual['group'],actual['mapIndex'],actual['hex'])==(group,0,'0101000001000001'),'Null descriptor metadata mismatch')
        check('no source background inferred' in actual['status'],'Null descriptor status lost')
    actual_files={p.relative_to(export).as_posix() for p in export.rglob('*') if p.is_file()}
    check(set(artifacts)==seen and actual_files==seen|{'gbc-levels-manifest.json'},'Extra, missing or unchecked export member')
    check(total_bytes+manifest_path.stat().st_size<=32*1024*1024,'Complete export exceeds 32 MiB')
    return dict(schemaVersion=1,passed=True,sourceSha256=ROM_SHA256,levelsVerified=7,chunksVerified=chunk_count,
        orderedUploadsVerified=35,selectorTablesVerified=10,pngsVerified=7,independentPixelsCompared=compared_pixels,
        artifactHashesVerified=len(seen),exportFilesVerified=len(actual_files),artifactBytes=total_bytes,
        manifestSha256=sha(manifest_path.read_bytes()),levels=rows,
        scope='Actual CLI membership, raw bytes, pixels and source metadata match independent ROM-derived data; native comparison is retained separately')


def main() -> None:
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--rom',type=Path)
    parser.add_argument('--export',type=Path,help='Actual CLI export directory; omit to create only the independent UI reference')
    parser.add_argument('--output',type=Path,default=ROOT/'TestOutput/gbc-integration/thps2-level-export-validation.json')
    parser.add_argument('--ui-golden',type=Path,default=ROOT/'TestOutput/gbc-integration/thps2-level-ui-golden.json')
    args=parser.parse_args();test_root=(ROOT/'TestOutput').resolve()
    output=args.output.resolve();ui=args.ui_golden.resolve()
    for path in (output,ui):check(path.is_relative_to(test_root) and path!=test_root,'Generated output must be under TestOutput')
    if args.export:
        export=args.export.resolve(strict=True)
        check(not output.is_relative_to(export) and not ui.is_relative_to(export),'Validator output must be outside actual export')
    rom_path=args.rom or gbc_rom("Tony Hawk's Pro Skater 2 (2000-11, GBC - Final)")
    rom=rom_path.read_bytes();sources=references(rom)
    ui.parent.mkdir(parents=True,exist_ok=True);ui.write_text(json.dumps(ui_reference(sources),indent=2)+'\n',encoding='utf-8')
    if args.export:
        result=verify(rom,export,sources,rom_path.name);output.parent.mkdir(parents=True,exist_ok=True)
        output.write_text(json.dumps(result,indent=2)+'\n',encoding='utf-8')
        print(json.dumps({key:value for key,value in result.items() if key!='levels'}))
    else:print(json.dumps(dict(uiGolden=str(ui),levels=7)))


if __name__=='__main__':main()

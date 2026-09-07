"""Verify actual THPS1 CLI sprite files against ROM/Python/native evidence.

The expected source inventory and pixels do not come from the C# manifest.
Every exported metadata source, raw region, effective palette and selected PNG
must agree with the independent source model and exact expected path set.
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path

from PIL import Image

from make_thps1_sprites_golden import contexts, render
from thps1_sprites import GROUP_TABLES, ROM_PATH, ROOT, SHA256, frame, sha, source


def at(rom: bytes, offset: int, size: int) -> dict:
    return source(rom,offset//16384,offset if offset<16384 else 0x4000+offset%16384,size)


def source_inventory(rom: bytes, source_contexts: list[dict]) -> dict[tuple[int,int],dict]:
    sources={}
    def collect(row: dict) -> None:
        key=(row['romOffset'],row['bytes'])
        assert key not in sources or sources[key]==row
        sources[key]=row
    for offset,size in ((0x81FB,16),(0x91EF,100),(0x9253,550),(0x118B1,80),(0x1781C,80),
        (0x8000,0x16F),(0x26C,0x307-0x26C),(0x3179,0x31D0-0x3179),(0x16FA1,0x70),
        (0x177A0,0x58),(0x10710,0x9A),(0x2C7C,0x2D24-0x2C7C)):
        collect(at(rom,offset,size))
    for group,(address,count) in enumerate(GROUP_TABLES):
        collect(at(rom,0x81FB+group*2,2));collect(source(rom,2,address,count*2))
        for selector in range(count):
            record=frame(rom,group,selector*2)
            collect(record['framePointer']);collect(record['source'])
    census=json.loads((ROOT/'TestOutput/gbc-thps1-sprites/sprites.json').read_text())
    for template in census['objectTemplates']:
        collect(template['pointer']);collect(template['source'])
    for context in source_contexts:
        index=context['index']
        if index<4:
            for offset,size in ((0x2999+index*2,2),(0x29A9+index*2,2),(0x29A1,2),(0x28B2,0x2999-0x28B2),
                (0x2173,0x219F-0x2173) if index<2 else (0x16FCA,0x1700F-0x16FCA),
                (0x29B1,108) if index<2 else (0x2A1D,256)):
                collect(at(rom,offset,size))
            for row in context['frames']:
                art=row['dynamicArt']
                for name in ('source','basePointer','offsetPointer','destinationPointer'):collect(art[name])
        else:
            transfer_command,palette_command,transfer=((0x18D2D,0x18D38,70),(0x18DD7,0x18DE1,25),(0x193DC,0x193E6,72))[index-4]
            collect(at(rom,transfer_command,2+rom[transfer_command+1]))
            collect(at(rom,palette_command,6))
            collect(at(rom,0x1C01C+transfer*6,6))
            collect(at(rom,0x107B5+rom[palette_command+5]*2,2))
            for row in context['frames']:collect(row['art']['source'])
        for palette in context['palettes']:collect(palette['source'])
    for clip in census['nativeScriptTrace']['sourceClips']:
        collect(clip['source'])
        for pointer in clip['rootPointers']:collect(pointer)
        for command in clip['commands']:collect(command['source'])
    for (offset,size),row in sources.items():
        assert row==at(rom,offset,size)
    return dict(sorted(sources.items()))


def metadata_sources(value) -> list[dict]:
    result=[]
    if isinstance(value,dict):
        if {'bank','address','romOffset','bytes','sha256','romEndExclusive'}<=value.keys():result.append(value)
        for child in value.values():result.extend(metadata_sources(child))
    elif isinstance(value,list):
        for child in value:result.extend(metadata_sources(child))
    return result


def verify(rom_path: Path, output: Path, context: int | None, selector: int | None, clothing: int) -> dict:
    rom=rom_path.read_bytes();assert sha(rom)==SHA256
    source_contexts=contexts(rom);raw=source_inventory(rom,source_contexts)
    manifest_path=output/'gbc-sprites-manifest.json';manifest=json.loads(manifest_path.read_text())
    assert manifest['sourceName']==rom_path.name and manifest['sourceSha256']==SHA256 and manifest['titleId']=='thps-gbc'
    assert manifest['selection']==dict(contextIndex=context,frameIndex=selector,clothingIndex=clothing)
    assert manifest['sourceContextCount']==7 and manifest['sourceBoundFrameCount']==386
    assert manifest['maximumOutputBytes']==128*1024*1024
    assert 'Group2 is inspection-only' in manifest['scope'] and 'asynchronous' in manifest['timelinePolicy']
    assert manifest['decodedArt']==[]
    catalog=manifest['catalog']
    assert catalog['romSha256']==SHA256 and len(catalog['contexts'])==7
    assert sum(len(group['frames'])for group in catalog['groups'])==493
    assert len(catalog['templates'])==156 and sum(row['pieceCount']for row in catalog['templates'])==650
    assert len(catalog['objectTemplates'])==50 and len(catalog['scriptClips'])==5
    assert all(row['characterIndex'] is None for row in catalog['contexts'])
    for expected_context,actual_context in zip(source_contexts,catalog['contexts']):
        assert actual_context['index']==expected_context['index'] and actual_context['name']==expected_context['name']
        assert actual_context['artMode']==expected_context['artMode'] and actual_context['spriteKind']==expected_context['group']
        assert actual_context['clothingCount']==len(expected_context['palettes'])
        assert len(actual_context['frames'])==len(expected_context['frames'])
        for expected_frame,actual_frame in zip(expected_context['frames'],actual_context['frames']):
            assert actual_frame['index']==expected_frame['index'] and actual_frame['sourceFrameIndex']==expected_frame['selector']
            assert actual_frame['group']==expected_frame['group'] and actual_frame['paletteAdd']==expected_frame['paletteAdd']
            assert actual_frame['piecePointer']==expected_frame['record']['framePointer']
            assert actual_frame['template']['source']==expected_frame['record']['source']
            assert actual_frame['art']['storedSource']==expected_frame['art']['source']
            assert actual_frame['art']['vramBank']==expected_frame['art']['vramBank']
            assert actual_frame['art']['vramAddress']==0x8000+expected_frame['art']['vramOffset']
            _,layout=render(rom,expected_frame['record'],expected_frame['art'],
                bytes.fromhex(expected_context['palettes'][0]['effectiveHex']),expected_frame['paletteAdd'])
            assert actual_frame['pixelWidth']==layout['width'] and actual_frame['pixelHeight']==layout['height']
            for name in ('minimumOamOffsetX','minimumOamOffsetY','pixelOriginOffsetX','pixelOriginOffsetY','objectAnchorX','objectAnchorY'):
                assert actual_frame[name]==layout[name]
    for group,(address,count) in enumerate(GROUP_TABLES):
        actual=catalog['groups'][group]
        assert actual['index']==group and actual['source']==source(rom,2,address,count*2)
        assert len(actual['frames'])==count
        for index,entry in enumerate(actual['frames']):
            expected=frame(rom,group,index*2)
            assert entry['index']==index and entry['pointer']==expected['framePointer'] and entry['template']['source']==expected['source']
            assert entry['template']['pieces']==[dict(y=p['yOffset'],x=p['xOffset'],tile=p['tileOffset'],xorFlags=p['flagsXor'],orFlags=p['attributesOr']) for p in expected['pieces']]
    actual_sources={}
    for row in metadata_sources(catalog):
        expected=at(rom,row['romOffset'],row['bytes']);assert row==expected
        actual_sources[(row['romOffset'],row['bytes'])]=row
    assert actual_sources==raw, ('metadata raw regions',set(actual_sources)^set(raw))
    expected_files={};source_exports=[]
    for (offset,size),row in raw.items():
        path=f'raw/rom_{offset:06x}_{size:04x}.bin'
        expected_files[path]=dict(kind='sourceRomRegion',bytes=rom[offset:offset+size])
        source_exports.append(dict(romOffset=offset,bytes=size,path=path,sha256=row['sha256']))
    assert manifest['rawSources']==source_exports
    expected_palettes=[]
    for row in source_contexts:
        for palette in row['palettes']:
            path=f"palettes/context_{row['index']:02d}/clothing_{palette['index']}.effective-rgb555.bin"
            data=bytes.fromhex(palette['effectiveHex'])
            expected_files[path]=dict(kind='nativeEffectiveObjectPalette',bytes=data)
            expected_palettes.append(dict(characterIndex=None,clothingIndex=palette['index'],path=path,bytes=len(data),sha256=sha(data),contextIndex=row['index']))
    assert manifest['composedPalettes']==expected_palettes
    selected=[];pixels=0
    for row in source_contexts:
        if context is not None and context!=row['index']:continue
        assert 0<=clothing<len(row['palettes'])
        for f in row['frames']:
            if selector is not None and selector!=f['selector']:continue
            rgba,layout=render(rom,f['record'],f['art'],bytes.fromhex(row['palettes'][clothing]['effectiveHex']),f['paletteAdd'])
            name=f"group{f['group']}_frame{f['selector']:03d}_palette{f['paletteAdd']}"
            path=f"frames/{row['name']}/clothing_{clothing}/{name}.png"
            expected_files[path]=dict(kind='sourceBoundSpriteFrame',rgba=rgba,layout=layout)
            selected.append(dict(contextIndex=row['index'],frameIndex=f['index'],clothingIndex=clothing,path=path,
                width=layout['width'],height=layout['height'],pixelOriginOffsetX=layout['pixelOriginOffsetX'],pixelOriginOffsetY=layout['pixelOriginOffsetY'],
                objectAnchorX=layout['objectAnchorX'],objectAnchorY=layout['objectAnchorY'],rgbaSha256=sha(rgba),sourceFrameIndex=f['selector']))
            pixels+=layout['width']*layout['height']
    assert selected and len(selected)==manifest['selectedRasterCount']==len(manifest['rasters'])
    actual_files={path.relative_to(output).as_posix() for path in output.rglob('*') if path.is_file()}
    assert actual_files==set(expected_files)|{'gbc-sprites-manifest.json'}, ('file set',actual_files^(set(expected_files)|{'gbc-sprites-manifest.json'}))
    hashes={};binary_bytes=0
    for path,expected in expected_files.items():
        full=(output/path).resolve();assert full.is_relative_to(output.resolve())
        data=full.read_bytes();hashes[path]=sha(data)
        if 'bytes' in expected:
            assert data==expected['bytes'],path
            binary_bytes+=len(data)
        else:
            image=Image.open(full).convert('RGBA')
            assert image.size==(expected['layout']['width'],expected['layout']['height'])
            assert image.tobytes()==expected['rgba'],path
    for expected,actual in zip(selected,manifest['rasters']):
        assert actual==dict(**expected,pngSha256=hashes[expected['path']])
    artifacts=manifest['artifacts'];assert len(artifacts)==len(expected_files)
    assert len({row['path']for row in artifacts})==len(artifacts)
    for row in artifacts:
        expected=expected_files[row['path']]
        assert row['kind']==expected['kind'] and row['sha256']==hashes[row['path']]
        assert row['bytes']==(output/row['path']).stat().st_size
    total_bytes=sum((output/path).stat().st_size for path in actual_files)
    assert total_bytes<manifest['maximumOutputBytes']
    assert sha(rom_path.read_bytes())==SHA256
    return dict(schemaVersion=1,sourceSha256=SHA256,export=str(output),selection=manifest['selection'],
        totals=dict(files=len(actual_files),rawSourceRegions=len(raw),effectivePalettes=len(expected_palettes),rasters=len(selected),
                    pixels=pixels,binaryBytes=binary_bytes,totalBytes=total_bytes,artifactHashes=len(artifacts),
                    sourceMetadataReferences=len(metadata_sources(catalog))),
        manifestSha256=sha(manifest_path.read_bytes()),
        nativeEvidenceSha256=sha((ROOT/'TestOutput/gbc-thps1-sprites/extended-native/verification.json').read_bytes()),
        policy='Actual exported bytes/pixels compared to independent ROM/Python/native source evidence; no exported manifest is used as its own expected source inventory')


def main() -> None:
    ap=argparse.ArgumentParser(description=__doc__)
    ap.add_argument('--rom',type=Path,default=ROM_PATH)
    ap.add_argument('--export',type=Path,default=ROOT/'TestOutput/gbc-integration/thps1-sprite-export')
    ap.add_argument('--report',type=Path,default=ROOT/'TestOutput/gbc-thps1-sprites/production-export-verification.json')
    ap.add_argument('--context',type=int);ap.add_argument('--frame',type=int);ap.add_argument('--clothing',type=int,default=0)
    args=ap.parse_args()
    report=verify(args.rom,args.export.resolve(),args.context,args.frame,args.clothing)
    args.report=args.report.resolve();assert args.report.is_relative_to(ROOT/'TestOutput')
    assert not args.report.is_relative_to(args.export.resolve()), 'Report must stay outside the verified export'
    args.report.parent.mkdir(parents=True,exist_ok=True);args.report.write_text(json.dumps(report,indent=2)+'\n')
    print(json.dumps(report['totals'],indent=2))


if __name__=='__main__':main()

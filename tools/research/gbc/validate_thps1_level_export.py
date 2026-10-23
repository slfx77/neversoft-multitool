#!/usr/bin/env python3
"""Independent ROM/renderer verification of actual THPS1 gbc-levels exports."""
import argparse
import json
from pathlib import Path
from gbc_sample_paths import build_dir

from PIL import Image
from thps1_levels import ROOT, SHA256, inspect, sha
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import gbc_rom  # noqa: E402


def guard(value,message):
    if not value:
        raise ValueError(message)


def main():
    ap=argparse.ArgumentParser(description=__doc__)
    ap.add_argument('--rom',type=Path)
    ap.add_argument('--export',type=Path,default=ROOT/'TestOutput/gbc-integration/thps1-level-export')
    ap.add_argument('--reference-output',type=Path,default=ROOT/'TestOutput/gbc-thps1-levels')
    ap.add_argument('--ui-golden',type=Path,default=ROOT/'TestOutput/gbc-integration/thps1-level-ui-golden.json')
    ap.add_argument('--output',type=Path,default=ROOT/'TestOutput/gbc-thps1-levels/production-export-verification.json')
    ap.add_argument('--references-only',action='store_true')
    args=ap.parse_args()
    args.rom = args.rom or gbc_rom("Tony Hawk's Pro Skater (2000-3, GBC - Final)")
    export=args.export.resolve(); reference=args.reference_output.resolve(); output=args.output.resolve(); ui=args.ui_golden.resolve()
    for path in (reference,output,ui):
        guard(path.is_relative_to(ROOT/'TestOutput') and path!=ROOT/'TestOutput' and not path.is_relative_to(export),
              'Verification/reference output must stay separate under TestOutput')
    rom=args.rom.read_bytes()
    guard(sha(rom)==SHA256,'Unverified cartridge')
    levels=inspect(rom,reference)
    ui.parent.mkdir(parents=True,exist_ok=True)
    ui.write_text(json.dumps(dict(sourceSha256=SHA256,levels=[dict(name=f'Level {row["levelIndex"]+1}',
        pixelWidth=row['width'],pixelHeight=row['height'],backgroundRgbaSha256=row['rgbaSha256']) for row in levels]),indent=2)+'\n')
    if args.references_only:
        print(json.dumps(dict(referenceLevels=len(levels),uiGolden=str(ui))))
        return
    manifest=json.loads((export/'gbc-levels-manifest.json').read_text())
    guard(manifest['sourceSha256']==SHA256 and manifest['titleId']=='thps-gbc','Export identity differs')
    guard(len(manifest['catalog']['levels'])==len(manifest['rasters'])==5,'Expected five source scrolling backgrounds')
    guard('initial' in manifest['scope'] and 'collision' in manifest['scope'],'Missing partial-background scope')
    paths=set(); pixels=chunks=uploads=evidence_count=source_ranges=0
    def check(relative,expected):
        guard(relative not in paths,'Duplicate expected artifact')
        paths.add(relative)
        actual=(export/relative).read_bytes()
        guard(actual==expected,f'Raw source/export differs: {relative}')
    def source_walk(node):
        nonlocal source_ranges
        if isinstance(node,list):
            for value in node: source_walk(value)
        elif isinstance(node,dict):
            if {'bank','address','romOffset','bytes','sha256'} <= node.keys():
                bank,address,offset,size=(node[key] for key in ('bank','address','romOffset','bytes'))
                start=0 if bank==0 else 0x4000; end=0x4000 if bank==0 else 0x8000
                guard(0<=bank<64 and size>0 and start<=address<=end-size,'Metadata source crosses bank')
                guard(offset==bank*16384+address-start and node['romEndExclusive']==offset+size,'Source physical/CPU extent differs')
                guard(sha(rom[offset:offset+size])==node['sha256'],'Source metadata hash differs')
                source_ranges+=1
            for value in node.values(): source_walk(value)
    source_walk(manifest['catalog'])
    for level in levels:
        index=level['levelIndex']; stem=f'level_{index:02d}'; local=reference/stem
        actual=manifest['catalog']['levels'][index]
        guard(actual['index']==index and actual['mapIndex']==level['mapIndex'] and actual['name']==f'Level {index+1}', 'Selected level differs')
        guard(actual['pixelWidth']==level['width'] and actual['pixelHeight']==level['height'],'Native map axes/dimensions differ')
        for key,offset,size in [('descriptor',level['descriptorOffset'],8),('grid',level['gridOffset'],level['gridBytes']),
                ('chunkPointerTable',level['chunkTableOffset'],level['chunkTablePrefixBytes']),
                ('metatileDictionary',level['dictionaryOffset'],level['dictionaryPrefixBytes']),
                ('scriptPointer',level['scriptPointerOffset'],2),('script',level['scriptOffset'],28)]:
            guard(actual[key]['romOffset']==offset and actual[key]['bytes']==size,f'Bounded level source differs: {key}')
        check(stem+'/descriptor.bin',bytes.fromhex(level['descriptorHex']))
        check(stem+'/chunk-grid.bin',(local/'grid.bin').read_bytes())
        check(stem+'/chunk-far-pointers.bin',rom[level['chunkTableOffset']:level['chunkTableOffset']+level['chunkTablePrefixBytes']])
        check(stem+'/metatile-dictionary-prefix.bin',(local/'metatile-prefix.bin').read_bytes())
        check(stem+'/tiles.bin',(local/'tiles.bin').read_bytes())
        check(stem+'/attributes.bin',(local/'attributes.bin').read_bytes())
        check(stem+'/palette-raw-rgb555.bin',bytes.fromhex(level['palette']['source_hex']))
        check(stem+'/palette-effective-rgb555.bin',(local/'palette.bin').read_bytes())
        check(stem+'/script.bin',rom[level['scriptOffset']:level['scriptOffset']+28])
        guard(actual['palette']['effectiveSha256']==level['effectivePaletteSha256']
              and actual['palette']['rawSource']['sha256']==level['palette']['source_sha256'],'Raw/effective palette metadata differs')
        guard(actual['referencedTransferIndices']==level['referencedTransfers'],'Referenced tile owners differ')
        guard(len(actual['chunks'])==len(level['chunks']),'Chunk count differs')
        for chunk,meta in zip(level['chunks'],actual['chunks'],strict=True):
            guard(meta['index']==chunk['index'] and meta['pointer']['romOffset']==chunk['pointerOffset']
                  and meta['data']['romOffset']==chunk['romOffset'] and meta['data']['bytes']==512,'Chunk/far-pointer metadata differs')
            check(f'{stem}/chunk_{chunk["index"]:02d}.bin',rom[chunk['romOffset']:chunk['romOffset']+512])
            chunks+=1
        guard(len(actual['transfers'])==len(level['orderedTransfers']),'Ordered upload count differs')
        for order,(upload,meta) in enumerate(zip(level['orderedTransfers'],actual['transfers'],strict=True)):
            guard(meta['index']==upload['index'] and meta['descriptor']['romOffset']==upload['offset']
                  and meta['data']['romOffset']==upload['physical_source'] and meta['vramAddress']==upload['destination_address']
                  and meta['vramBank']==upload['bank_and_flag']>>7,'Upload owner/order/source differs')
            offset,size=upload['physical_source'],upload['count']*16
            check(f'{stem}/upload_{order:02d}_transfer_{upload["index"]:03d}.bin',rom[offset:offset+size])
            uploads+=1
        proofs=[(0x200a,11),(0x211b,15),(0x213c,18),(0x220c+index,1),(0x21be,25),(0x21d7,33),
            (0x21f8+index*4,4),(0x2211+index*2,2),(0x2158,19),(0x1c5a1+index*2,2),(0x22d3,10),(0x10770,5)]
        guard(len(actual['selectorEvidence'])==len(proofs),'Selector proof count differs')
        for order,((offset,size),proof) in enumerate(zip(proofs,actual['selectorEvidence'],strict=True)):
            guard(proof['source']['romOffset']==offset and proof['source']['bytes']==size
                  and proof['hex']==rom[offset:offset+size].hex(),'Selector proof source differs')
            check(f'{stem}/evidence_{order:02d}.bin',rom[offset:offset+size])
            evidence_count+=1
        relative=stem+'/background.png'; paths.add(relative)
        png=(export/relative).read_bytes()
        with Image.open(export/relative) as image:
            rgba=image.convert('RGBA').tobytes()
            guard(image.size==(level['width'],level['height']) and sha(rgba)==level['rgbaSha256'],'Independent full raster differs')
        raster=manifest['rasters'][index]
        guard(raster['path']==relative and raster['levelIndex']==index and raster['rgbaSha256']==level['rgbaSha256']
              and raster['pngSha256']==sha(png),'Raster manifest differs')
        pixels+=level['width']*level['height']
    artifacts=manifest['artifacts']
    guard({row['path'] for row in artifacts}==paths and len(artifacts)==len(paths),'Manifest artifact inventory differs')
    for artifact in artifacts:
        data=(export/artifact['path']).read_bytes()
        guard(len(data)==artifact['bytes'] and sha(data)==artifact['sha256'],'Artifact length/hash differs')
    actual_paths={path.relative_to(export).as_posix() for path in export.rglob('*') if path.is_file()}
    guard(actual_paths==paths|{'gbc-levels-manifest.json'},'Actual export has missing or extra files')
    guard(sha(args.rom.read_bytes())==SHA256,'Source changed')
    result=dict(validationPassed=True,sourceSha256=SHA256,files=len(actual_paths),rasters=5,pixels=pixels,
        chunks=chunks,orderedUploads=uploads,selectorEvidence=evidence_count,sourceRanges=source_ranges,
        artifactHashes=len(artifacts),uiGolden=str(ui),scope='Full source-derived initial maps; retained native proof covers all five contexts and selected cameras, not every full-map framebuffer pixel')
    output.parent.mkdir(parents=True,exist_ok=True);output.write_text(json.dumps(result,indent=2)+'\n')
    print(json.dumps(result))


if __name__=='__main__':
    main()

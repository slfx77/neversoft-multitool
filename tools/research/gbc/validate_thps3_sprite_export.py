"""Independent THPS3 gbc-sprites source inventory and actual export verifier.

All expected ownership, raw ranges, sparse artwork, palette packing, frame
layouts and pixels come from ROM/Python/native evidence, never C# output.
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path
from gbc_sample_paths import build_dir

from PIL import Image
from thps3_sprites import SHA, frame, palette_words, read, render_source_frame, sha, source_census, word
from thps3_runtime_sprites import source_census as runtime_census
from thps3_graphics_reference import tokens
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import gbc_rom  # noqa: E402

ROOT = Path(__file__).resolve().parents[3]
_DEFAULT_BUILD = "Tony Hawk's Pro Skater 3 (2001-11, GBC - Final)"


def __getattr__(name):
    """Resolve the legacy source path only when it is explicitly requested."""
    if name == "ROM_PATH":
        return gbc_rom(_DEFAULT_BUILD)
    raise AttributeError(f"module {__name__!r} has no attribute {name!r}")
GOLDEN = ROOT / 'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps3SpriteExport.json'


def source(rom: bytes, offset: int, size: int) -> dict:
    assert size > 0 and 0 <= offset < offset + size <= len(rom)
    assert offset // 16384 == (offset + size - 1) // 16384
    bank = offset // 16384
    return dict(bank=bank, address=offset % 16384 + (0x4000 if bank else 0), romOffset=offset,
                bytes=size, sha256=sha(rom[offset:offset + size]), romEndExclusive=offset + size)


def far(rom: bytes, bank: int, address: int, size: int) -> dict:
    assert bank > 0 and 0x4000 <= address < address + size <= 0x8000
    return source(rom, bank * 16384 + address - 0x4000, size)


def packed(raw: bytes) -> bytes:
    return b''.join(color.to_bytes(2, 'little') for colors in palette_words(raw) for color in colors)


def inventory(rom: bytes) -> tuple[dict, dict, dict]:
    assert len(rom) == 1048576 and sha(rom) == SHA
    census = source_census(rom); regions = {}; files = {}; tables = []; evidence = []
    balance=runtime_census(rom)['balance']
    upload,consumed,_=tokens(read(rom,0x32,0x7F56,0xAA),160)
    assert consumed==86 and sha(upload)==balance['decodedSha256']
    files['art/shared/balance_upload.2bpp.bin']=dict(kind='decodedSharedInitializerUpload',data=upload)
    decoded = []; packed_palettes = []
    def collect(row: dict) -> dict:
        key = row['romOffset'], row['bytes']
        assert key not in regions or regions[key] == row
        regions[key] = row
        return row
    def at(offset: int, size: int) -> dict:
        return collect(source(rom, offset, size))
    def banked(bank: int, address: int, size: int) -> dict:
        return collect(far(rom, bank, address, size))
    def table(role: str, offset: int, stride: int, count: int) -> None:
        tables.append(dict(role=role, source=at(offset, stride * count), recordBytes=stride, recordCount=count))
    for role, offset, stride, count in [('groupPaletteRoots', 0x3778, 3, 7), ('groupFrameRoots', 0x378D, 3, 7),
                                       ('sourceArtCompressionFlags', 0x37A2, 1, 5), ('playerPaletteRoots', 0xCFCF, 2, 9),
                                       ('initialPlayerGroupsForKnownCharacters',0x8000,1,15)]:
        table(role, offset, stride, count)
    for role, offset, size in [('nativeSparseDecoder',0x1D3F,0x27),('nativeAssemblerEntry',0x1898,32),
                              ('nativeFrameResolverEntry',0x1D66,32),('nativeArtConsumerEntry',0x1B5C,32),
                              ('nativePlayerPaletteLoaderEntry',0x2AA2,32),('nativeDisplaySpanCopyEntry',0x166B,32),
                              ('runtimeFrameTableEndCode',0xB8C1,16),('nativeInitialPlayerGroupConsumer',0x80CD,12),
                              ('balanceSharedUploadLoader',0xB72E,0x13),('balanceActorInitializer',0xB6FA,0x34),
                              ('balanceActorConstructor',0xB754,0x19),('balanceBackReferenceDecoder',0x0E17,0x8D)]:
        evidence.append(dict(role=role, source=at(offset,size)))
    for group in census['groups']:
        index = group['index']; at(group['rootOffset'], 3)
        table_source = banked(group['tableBank'],group['tableAddress'],group['tableBytes'])
        tables.append(dict(role=f'groupFrames_{index}',source=table_source,recordBytes=3,recordCount=group['framePointerCount']))
        palette = group['palette']; at(palette['rootOffset'], 3)
        if index < 5: at(0x37A2 + index, 1)
        if index != 6:
            palette_source = banked(palette['bank'],palette['address'],palette['bytes'])
            if index < 6:
                data = packed(bytes.fromhex(palette['hex'])[1:])
                path = f'palettes/groups/group_{index:02d}.default-rgb555.bin'
                packed_palettes.append(dict(kind='defaultGroup',groupIndex=index,menuLevelIndex=None,characterIndex=None,
                                            storedSource=palette_source,path=path,bytes=len(data),sha256=sha(data)))
                files[path] = dict(kind='packedDefaultGroupPalette',data=data)
        for record in group['frames']:
            pointer = banked(group['tableBank'],group['tableAddress'] + record['index'] * 3,3)
            if index == 6: continue
            template = banked(record['bank'],record['address'],record['bytes'])
            if index==5:
                binding=balance['frames'][record['index']]
                banked(0x32,0x7F56,86)
                data=upload[binding['decodedOffset']:binding['decodedOffset']+binding['decodedBytes']]
            else:
                art = record['art']; banked(art['bank'],art['address'],art['storedBytes'])
                _, data = frame(rom,index,record['index'])
            path = f"art/group_{index:02d}/frame_{record['index']:04d}.2bpp.bin"
            decoded.append(dict(contextIndex=index,frameIndex=record['index'],templateOffset=template['romOffset'],
                                path=path,bytes=len(data),sha256=sha(data)))
            files[path] = dict(kind='decodedSequentialPieceArt',data=data)
    players = []
    for level in range(9):
        at(0xCFCF + level * 2,2); address = word(rom,0xCFCF + level * 2)
        table(f'playerPalettes_{level}',3 * 16384 + address - 0x4000,18,15)
        for character in range(15):
            at(0x8000 + character,1)
            raw_source = banked(3,address + character * 18,18)
            data = packed(read(rom,3,address + character * 18,18))
            path = f'palettes/players/level_{level:02d}/character_{character:02d}.rgb555.bin'
            players.append(dict(kind='playerSourceVariant',groupIndex=None,menuLevelIndex=level,characterIndex=character,
                                storedSource=raw_source,path=path,bytes=len(data),sha256=sha(data)))
            files[path] = dict(kind='packedPlayerSourcePalette',data=data)
    # Production order is player palettes followed by five default group palettes.
    packed_palettes = players + packed_palettes
    raw_exports = []
    for (offset,size), record in sorted(regions.items()):
        path = f'raw/rom_{offset:06x}_{size:04x}.bin'
        raw_exports.append(dict(romOffset=offset,bytes=size,path=path,sha256=record['sha256']))
        files[path] = dict(kind='sourceRomRegion',data=rom[offset:offset+size])
    return (dict(schemaVersion=1,romSha256=SHA,
                 provenance='Independent native/source Python inventory, sparse decoder and palette packing; never C# output',
                 rawSources=raw_exports,decodedFrames=decoded,packedPalettes=packed_palettes,sourceTables=tables,evidence=evidence,
                 sharedBalanceUpload=dict(path='art/shared/balance_upload.2bpp.bin',bytes=160,sha256=sha(upload)),
                 balanceSource=balance,
                 rawSourceBytes=sum(row['bytes'] for row in raw_exports),binaryBytes=sum(len(row['data']) for row in files.values())),
            files,census)


def sources_in(value):
    if isinstance(value,dict):
        if {'bank','address','romOffset','bytes','sha256'} <= value.keys(): yield value
        else:
            for child in value.values(): yield from sources_in(child)
    elif isinstance(value,list):
        for child in value: yield from sources_in(child)


def verify(rom_path: Path, output: Path, context: int | None, selector: int | None) -> dict:
    rom = rom_path.read_bytes(); expected, files, census = inventory(rom)
    manifest_path = output/'gbc-sprites-manifest.json'; manifest = json.loads(manifest_path.read_bytes())
    assert manifest['schemaVersion'] == 1 and manifest['sourceSha256'] == SHA and manifest['titleId'] == 'thps3-gbc'
    assert manifest['selection'] == dict(contextIndex=context,frameIndex=selector,clothingIndex=0)
    assert manifest['sourceContextCount'] == 6 and manifest['sourceBoundFrameCount'] == 3392
    assert manifest['rawSources'] == expected['rawSources'] and manifest['composedPalettes'] == []
    assert manifest['decodedArt'] == [dict(descriptorOffset=row['templateOffset'],path=row['path'],bytes=row['bytes'],sha256=row['sha256'])
                                      for row in expected['decodedFrames']]
    catalog = manifest['catalog']
    for key in ('decodedFrames','packedPalettes','sourceTables','evidence'): assert catalog[key] == expected[key], key
    assert 'default source group palette' in catalog['selectionPolicy'] and '--clothing must be 0' in catalog['selectionPolicy']
    assert 'Group 5 instead owns one shared native 0E2A' in catalog['compressionPolicy']
    assert len(catalog['contexts']) == 6 and len(catalog['groups']) == 7 and len(catalog['templates']) == 3392
    shared=catalog['balanceUpload']; balance=expected['balanceSource']
    assert {key:shared[key] for key in ('path','bytes','sha256')}==expected['sharedBalanceUpload']
    shared_source=shared['source']
    assert shared_source['codec']=='thps3-0e2a' and shared_source['decodedBytes']==160
    assert shared_source['decodedSha256']==balance['decodedSha256']
    assert shared_source['vramBank']==1 and shared_source['vramAddress']==0x8760
    for key in ('loader','initializer','actorConstructor','storedSource'):
        row=balance[key];assert shared_source[key]==source(rom,row['romOffset'],row['bytes'])
    assert shared_source['decoder']==source(rom,0xE17,0x8D)
    assert len(catalog['playerPaletteTables']) == 9 and len(catalog['playerPaletteVariants']) == 135
    for variant in catalog['playerPaletteVariants']:
        character=variant['characterIndex'];level=variant['menuLevelIndex']
        assert variant['initialPlayerGroupIndex'] == rom[0x8000+character]
        assert variant['initialPlayerGroupSelectorSource'] == source(rom,0x8000+character,1)
        address=word(rom,0xCFCF+level*2)+character*18
        assert variant['source'] == far(rom,3,address,18)
        assert variant['packedSha256'] == sha(packed(read(rom,3,address,18)))
    raw_metadata = {}
    for row in sources_in(catalog):
        assert row == source(rom,row['romOffset'],row['bytes'])
        raw_metadata[row['romOffset'],row['bytes']] = row
    assert set(raw_metadata) == {(row['romOffset'],row['bytes']) for row in expected['rawSources']}
    for actual_group, group in zip(catalog['groups'],census['groups']):
        index = group['index']; assert actual_group['index'] == index
        assert actual_group['rootPointer'] == source(rom,group['rootOffset'],3)
        assert actual_group['table'] == far(rom,group['tableBank'],group['tableAddress'],group['tableBytes'])
        assert actual_group['structuralEndAddress'] == group['structuralEndAddress']
        assert actual_group['framePointerCount'] == group['framePointerCount'] == len(actual_group['frames'])
        assert actual_group['isRenderable'] == (index < 6)
        for actual, record in zip(actual_group['frames'],group['frames']):
            assert actual['index'] == record['index'] and actual['bank'] == record['bank'] and actual['address'] == record['address']
            assert actual['pointer'] == far(rom,group['tableBank'],group['tableAddress'] + record['index']*3,3)
            if index == 6:
                assert actual['template'] is None and actual['art'] is None and actual['isRuntime']
                continue
            template = actual['template']; assert template['source'] == far(rom,record['bank'],record['address'],record['bytes'])
            assert template['boundsBytes'] == record['boundsBytes']
            assert template['pieces'] == [dict(**piece,signedX=piece['x'] if piece['x'] < 128 else piece['x']-256,
                                                   paletteIndex=piece['paletteSelector']&1) for piece in record['pieces']]
            if index == 5:
                binding=balance['frames'][record['index']];art=actual['art'];slice=art['sharedSlice']
                assert template['artBank']==template['artAddress']==0
                assert art['codec']=='thps3-0e2a' and art['storedKind']=='sharedInitializerUploadStream'
                assert art['storedSource']==shared_source['storedSource'] and art['isCompressed'] and art['flagGroups']==0
                assert art['decodedBytes']==binding['decodedBytes'] and art['decodedSha256']==binding['decodedSha256']
                assert slice['upload']==shared_source and slice['decodedOffset']==binding['decodedOffset']
                assert slice['decodedBytes']==binding['decodedBytes'] and slice['decodedEndExclusive']==binding['decodedOffset']+binding['decodedBytes']
                assert slice['nativeInitialTileBase']==binding['nativeTileBase']
                assert slice['nativeInitialObjectFlip']==(32 if record['index']==1 else 0)
            else:
                art=record['art']; assert actual['art']['storedSource'] == far(rom,art['bank'],art['address'],art['storedBytes'])
                assert actual['art']['isCompressed'] == art['compressed']
                assert actual['art']['decodedBytes'] == art['decodedBytes'] and actual['art']['decodedSha256'] == art['decodedSha256']
    # Retain exact source selectors and default anchors even when only one raster is selected.
    selected=[]; pixels=0
    for group in census['groups'][:6]:
        index=group['index']; actual_context=catalog['contexts'][index]
        assert actual_context['index'] == actual_context['groupIndex'] == index and actual_context['name'] == f'group_{index:02d}'
        assert actual_context['supportsPlayerPalette'] == (index < 2)
        assert len(actual_context['frames']) == group['framePointerCount']
        colors=palette_words(bytes.fromhex(group['palette']['hex'])[1:])
        for record, actual_frame in zip(group['frames'],actual_context['frames']):
            info,art=frame(rom,index,record['index'])
            if index==5: art=files[f"art/group_05/frame_{record['index']:04d}.2bpp.bin"]['data']
            layout,rgba=render_source_frame(info,art,colors)
            assert actual_frame['index'] == actual_frame['sourceFrameIndex'] == record['index']
            assert actual_frame['reference'] == catalog['groups'][index]['frames'][record['index']]
            assert actual_frame['pixelWidth'] == layout['width'] and actual_frame['pixelHeight'] == layout['height']
            for name in ('minimumOamOffsetX','minimumOamOffsetY','pixelOriginOffsetX','pixelOriginOffsetY','objectAnchorX','objectAnchorY'):
                assert actual_frame[name] == layout[name]
            if context is not None and index != context: continue
            if selector is not None and record['index'] != selector: continue
            path=f"frames/group_{index:02d}/default_palette/frame_{record['index']:04d}.png"
            files[path]=dict(kind='sourceBoundSpriteFrame',rgba=rgba,layout=layout)
            selected.append(dict(contextIndex=index,frameIndex=record['index'],clothingIndex=0,path=path,
                                 width=layout['width'],height=layout['height'],pixelOriginOffsetX=layout['pixelOriginOffsetX'],
                                 pixelOriginOffsetY=layout['pixelOriginOffsetY'],objectAnchorX=layout['objectAnchorX'],objectAnchorY=layout['objectAnchorY'],
                                 rgbaSha256=sha(rgba),sourceFrameIndex=record['index']))
            pixels+=len(rgba)//4
    assert selected and len(selected) == manifest['selectedRasterCount'] == len(manifest['rasters'])
    actual_files={path.relative_to(output).as_posix() for path in output.rglob('*') if path.is_file()}
    assert actual_files == set(files)|{'gbc-sprites-manifest.json'}, ('path membership',actual_files ^ (set(files)|{'gbc-sprites-manifest.json'}))
    hashes={}
    for path, wanted in files.items():
        full=(output/path).resolve(); assert full.is_relative_to(output.resolve())
        data=full.read_bytes(); hashes[path]=sha(data)
        if 'data' in wanted: assert data == wanted['data'], path
        else:
            with Image.open(full) as image:
                assert image.size == (wanted['layout']['width'],wanted['layout']['height'])
                assert image.convert('RGBA').tobytes() == wanted['rgba'], path
    for actual,wanted in zip(manifest['rasters'],selected): assert actual == dict(**wanted,pngSha256=hashes[wanted['path']])
    artifacts=manifest['artifacts']; assert len(artifacts) == len(files) == len({row['path'] for row in artifacts})
    for artifact in artifacts:
        path=artifact['path']; assert artifact['kind'] == files[path]['kind'] and artifact['sha256'] == hashes[path]
        assert artifact['bytes'] == (output/path).stat().st_size
    total_bytes=sum((output/path).stat().st_size for path in actual_files)
    assert total_bytes < manifest['maximumOutputBytes'] == 128 * 1024 * 1024
    assert sha(rom_path.read_bytes()) == SHA
    return dict(schemaVersion=1,passed=True,sourceSha256=SHA,export=str(output),selection=manifest['selection'],
                manifestSha256=sha(manifest_path.read_bytes()),
                provenance='Every file, raw owner, decoded art, palette, source frame/anchor and PNG verified against independent ROM/Python/native source semantics',
                totals=dict(files=len(actual_files),rawSourceRegions=len(expected['rawSources']),decodedFrames=len(expected['decodedFrames']),
                            packedPalettes=len(expected['packedPalettes']),playerPaletteVariants=135,rasters=len(selected),pixels=pixels,
                            artifactHashes=len(artifacts),binaryBytes=expected['binaryBytes'],totalBytes=total_bytes))


def main() -> None:
    ap=argparse.ArgumentParser(description=__doc__)
    ap.add_argument('--rom',type=Path);ap.add_argument('--golden',type=Path)
    ap.add_argument('--export',type=Path);ap.add_argument('--context',type=int);ap.add_argument('--frame',type=int)
    ap.add_argument('--report',type=Path,default=ROOT/'TestOutput/gbc-thps3-sprites/production-export-verification.json')
    args=ap.parse_args()
    if args.golden or args.export:
        args.rom = args.rom or gbc_rom(_DEFAULT_BUILD)
    if args.golden:
        golden,_,_=inventory(args.rom.read_bytes());args.golden.write_text(json.dumps(golden,separators=(',',':'))+'\n')
        print(json.dumps(dict(rawSourceRegions=len(golden['rawSources']),decodedFrames=len(golden['decodedFrames']),
                             packedPalettes=len(golden['packedPalettes']),rawSourceBytes=golden['rawSourceBytes'],binaryBytes=golden['binaryBytes'])))
    if args.export:
        report=verify(args.rom,args.export.resolve(),args.context,args.frame)
        report_path=args.report.resolve();assert report_path.is_relative_to(ROOT/'TestOutput') and not report_path.is_relative_to(args.export.resolve())
        report_path.parent.mkdir(parents=True,exist_ok=True);report_path.write_text(json.dumps(report,indent=2)+'\n')
        print(json.dumps(report['totals'],indent=2))
    assert args.golden or args.export, 'Pass --golden or --export'


if __name__=='__main__':main()

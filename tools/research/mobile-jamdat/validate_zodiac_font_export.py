"""Verify the real Zodiac font CLI against independent original-byte atlases."""
import argparse
import base64
import json
from pathlib import Path
import subprocess

from PIL import Image, ImageDraw

from zodiac_font_export_reference import ROOT, create, decode_stream, sha


def validate_assets(assets, source, reference, prior):
    """Construct every serialized field from independent original-byte records."""
    arm = source['arm']
    checked = 0
    def raw_source(raw, offset, size):
        nonlocal checked
        assert 0 <= offset <= len(raw) and 0 <= size <= len(raw)-offset
        data = raw[offset:offset+size]
        checked += 1
        return dict(offset=offset,size=size,sha256=sha(data),data=base64.b64encode(data).decode('ascii'))

    fonts = []
    for row in reference['fonts']:
        raw = source['members'][row['name']]['raw']
        split = row['split']
        meta, _ = decode_stream(raw[4:split])
        pixels, _ = decode_stream(raw[split:])
        fonts.append(dict(name=row['name'],source=raw_source(raw,0,len(raw)),secondStreamOffset=split,
            metadataStream=dict(stored=raw_source(raw,4,split-4),decoded=raw_source(meta,0,len(meta))),
            pixelStream=dict(stored=raw_source(raw,split,len(raw)-split),decoded=raw_source(pixels,0,len(pixels))),
            header=raw_source(meta,0,8),opaqueHeaderTail=raw_source(meta,4,4),glyphStride=row['glyphStride'],
            glyphCount=row['glyphCount'],width=16,height=16,
            codes=[dict(code=index,glyphIndex=row['characterMap'][index],rawAdvance=row['rawAdvances'][index],
                nativeAdvance=row['nativeAdvances'][index]) for index in range(256)],
            glyphs=[dict(index=glyph['index'],source=raw_source(pixels,glyph['offset'],128),width=16,height=16,
                codes=glyph['mappedCodes']) for glyph in row['glyphs']],nativeSpaceAdvance=row['spaceAdvance']))
    icon_bytes = source['members']['icons.fnt']['raw']
    icon_source = raw_source(icon_bytes,0,len(icon_bytes))
    icons = [dict(index=index,source=raw_source(icon_bytes,index*512,512),width=16,height=16) for index in range(18)]
    palettes = []
    for row in prior['textPalettes']:
        colors = [dict(rgb555=row['rawRgb555'][i],rgb565=row['rgb565'][i],r=value[0],g=value[1],b=value[2],a=value[3])
            for i,value in enumerate(row['rgba'])]
        palettes.append(dict(index=row['index'],source=raw_source(arm,row['offset'],32),colors=colors))
    selectors = []
    names = [font['name'] for font in fonts]
    for row in prior['fontSelectors']:
        index = row['index']
        selectors.append(dict(index=index,fontIndex=names.index(row['name']),name=row['name'],path=row['path'],
            pointer=raw_source(arm,0x186ED4+index*4,4),
            pathSource=raw_source(arm,row['pathOffset'],len(row['path'].encode('ascii'))+1),
            iconFamilySource=raw_source(arm,0x186E84+index*4,4),iconMappingFamily=row['iconMappingFamily']))
    mappings = [dict(family=row['family'],source=raw_source(arm,row['offset'],120),
        codes=[dict(code=entry['code'],iconIndex=entry['icon']) for entry in row['entries']]) for row in prior['iconMappings']]
    arm_sources = [dict(name=proof['name'],source=raw_source(arm,proof['offset'],proof['length'])) for proof in prior['proofs']]
    arm_sources.extend([dict(name='rle-veneer',source=raw_source(arm,0x8E660,4)),
        dict(name='level-descriptors',source=raw_source(arm,0xA39D0,540))])
    expected = dict(armSha256=reference['armSha256'],armResourceOffset=reference['armOffset'],
        armResourceSize=reference['armStoredSize'],fonts=fonts,iconSource=icon_source,icons=icons,
        palettes=palettes,fontSelectors=selectors,iconMappings=mappings,armSources=arm_sources)
    compare_json(assets,expected,'assets')
    return checked


def compare_json(actual, expected, path):
    if isinstance(expected,dict):
        assert isinstance(actual,dict) and actual.keys()==expected.keys(), (path,'property names')
        for key,value in expected.items():
            compare_json(actual[key],value,path+'.'+key)
    elif isinstance(expected,list):
        assert isinstance(actual,list) and len(actual)==len(expected),(path,'array length')
        for index,(left,right) in enumerate(zip(actual,expected)):
            compare_json(left,right,f'{path}[{index}]')
    else:
        assert actual==expected,(path,actual,expected)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dll', required=True, type=Path)
    parser.add_argument('--output', type=Path, default=ROOT/'output/mobile-zodiac-font-cli-smoke')
    parser.add_argument('--skip-cli', action='store_true')
    args = parser.parse_args()
    source, reference, atlases, binaries, prior = create()
    output = args.output.resolve()
    directories = {source['prcPath'].parent, source['archivePath'].parent}
    before = {path:sha(path.read_bytes()) for directory in directories for path in directory.iterdir() if path.is_file()}
    dll = args.dll.resolve()
    if not args.skip_cli:
        result = subprocess.run(['dotnet',str(dll),'zodiac-fonts',str(source['prcPath']),str(source['archivePath']),'-o',str(output)],
            cwd=ROOT,capture_output=True,text=True,encoding='utf-8',errors='replace',timeout=300)
        (ROOT/'output/mobile-zodiac-font-cli-smoke.log').write_text(result.stdout+result.stderr,encoding='utf-8')
        assert result.returncode == 0, result.stdout+result.stderr
    manifest = json.loads((output/'zodiac-fonts-manifest.json').read_text(encoding='utf-8-sig'))
    assert set(manifest)=={'schemaVersion','prc','archive','members','rasterPolicy','atlasPolicy','assets','atlases'}
    assert manifest['schemaVersion'] == 1
    for field, path, raw in [('prc',source['prcPath'],source['prc']),('archive',source['archivePath'],source['archive'])]:
        assert manifest[field] == dict(name=path.name,sha256=sha(raw),bytes=len(raw))
    assert len(manifest['members']) == 6
    for item in manifest['members']:
        original = source['members'][item['name'].lower()]
        assert item == dict(name=original['name'],offset=original['offset'],storedBytes=original['length'],sha256=sha(original['raw']))
    assert 'export convention' in manifest['atlasPolicy'] and 'logical advances' in manifest['atlasPolicy']
    assert 'RGB555-to-RGB565 green low bit zero' in manifest['rasterPolicy'] and 'F81F' in manifest['rasterPolicy']
    source_records = validate_assets(manifest['assets'],source,reference,prior)

    output_paths = {p.relative_to(output).as_posix().lower():p for p in output.rglob('*') if p.is_file()}
    expected_paths = {name.lower() for name in atlases} | {name.lower() for name in binaries} | {'zodiac-fonts-manifest.json'}
    assert set(output_paths) == expected_paths and len(output_paths) == 43
    for name, expected in binaries.items():
        assert output_paths[name.lower()].read_bytes() == expected, name
    assert len(manifest['atlases']) == len(atlases) == 26
    actual_names = set()
    glyph_crops = 0
    for record in manifest['atlases']:
        key = record['outputName'].lower()
        assert key not in actual_names
        actual_names.add(key)
        expected_key = next(name for name in atlases if name.lower()==key)
        expected = atlases[expected_key]
        raw_png = output_paths[key].read_bytes()
        with Image.open(output_paths[key]) as image:
            actual = image.convert('RGBA')
        assert actual.size == expected.size == (record['width'],record['height'])
        assert actual.tobytes() == expected.tobytes(), record['outputName']
        assert record['rgbaSha256'] == sha(expected.tobytes())
        assert record['pngSha256'] == sha(raw_png)
        if key=='icons.png':
            assert record['sourceName'].lower()=='icons.fnt' and record['paletteIndex'] is None
            glyphs = reference['icons']
        else:
            font = next(font for font in reference['fonts'] if font['name']==record['sourceName'].lower())
            glyphs = font['glyphs']
            assert key==f"{Path(font['originalName']).stem}/palette_{record['paletteIndex']}.png".lower()
        assert len(record['rectangles']) == len(glyphs)
        used = Image.new('1', expected.size)
        mark = ImageDraw.Draw(used)
        for rectangle, glyph in zip(record['rectangles'],glyphs):
            assert rectangle==dict(index=glyph['index'],x=glyph['atlasX'],y=glyph['atlasY'],width=16,height=16)
            x,y = rectangle['x'],rectangle['y']
            crop = actual.crop((x,y,x+16,y+16)).tobytes()
            wanted_hash = glyph['rgbaSha256'] if key=='icons.png' else glyph['paletteHashes'][record['paletteIndex']]
            assert sha(crop)==wanted_hash
            mark.rectangle((x,y,x+15,y+15),fill=1)
            glyph_crops += 1
        assert all(pixel==(0,0,0,0) for pixel,marked in zip(actual.getdata(),used.getdata()) if not marked)
    assert actual_names == {name.lower() for name in atlases}
    assert glyph_crops == 1803
    assert all(sha(path.read_bytes())==digest for path,digest in before.items())

    selected = [record for record in manifest['atlases'] if record['paletteIndex'] in (None,0)]
    contact = Image.new('RGB',(272,sum(record['height']+24 for record in selected)+8),(40,40,44))
    draw=ImageDraw.Draw(contact); y=8
    for record in selected:
        draw.text((8,y),record['sourceName'],fill='white')
        with Image.open(output_paths[record['outputName'].lower()]) as image:
            contact.paste(image,(8,y+20),image)
        y += record['height']+24
    contact.save(ROOT/'output/mobile-zodiac-font-cli-contact.png')
    report=dict(status='passed',fonts=5,physicalGlyphs=357,icons=18,atlases=26,individualCropComparisons=glyph_crops,
        outputFiles=43,atlasPixels=reference['atlasPixels'],authoredPixels=reference['allAuthoredPixels'],
        paddingPixels=reference['atlasPixels']-reference['allAuthoredPixels'],
        exactSourceByteRecords=source_records,allOriginalAndDecodedBinariesExact=True,
        allMetricsMappingsAndPalettesExact=True,allRgbaExact=True,allPaddingTransparent=True,
        unchangedOriginalFiles=len(before),sourceHashes={str(path.relative_to(ROOT)):digest for path,digest in before.items()},
        cli=str(dll.relative_to(ROOT)),cliSha256=sha(dll.read_bytes()))
    (ROOT/'output/mobile-zodiac-font-cli-validation.json').write_text(json.dumps(report,indent=2)+'\n')
    print(json.dumps({key:value for key,value in report.items() if key!='sourceHashes'},indent=2))


if __name__=='__main__':
    main()

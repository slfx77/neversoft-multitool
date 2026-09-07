"""Independent native Zodiac font atlas reference for real CLI verification.

Uses only original PRC/THSL bytes. The font stream decoder is independently
written from ARM 0x14F0's byte-at-a-time loops, including final-token clipping.
No game code runs. Output atlas pixels preserve all unused cells as RGBA zero.
"""
import hashlib
import json
from pathlib import Path
import struct
import sys

from PIL import Image

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / 'tools/research/mobile-native'))
from inspect_zodiac_lvc import zodiac_contents
from inspect_zodiac_native import arm_resource, ARM_SHA


def sha(raw):
    return hashlib.sha256(raw).hexdigest()


def expand(value):
    r, g, b = (value >> 11) & 31, (value >> 5) & 63, value & 31
    return bytes((r * 8 + r // 4, g * 4 + g // 16, b * 8 + b // 4, 255))


def decode_stream(raw):
    assert raw[0] == 64 and len(raw) >= 4
    remaining = int.from_bytes(raw[1:4], 'little')
    assert 0 < remaining < 1 << 24
    result = bytearray(remaining)
    out_at, source_at, tokens = 0, 4, []
    while remaining:
        token_at = source_at
        control = raw[source_at]
        source_at += 1
        count = control & 127
        emitted = 0
        if control < 128:
            count += 1
            while emitted < count and remaining:
                result[out_at] = raw[source_at]
                source_at += 1
                out_at += 1
                remaining -= 1
                emitted += 1
        else:
            value = raw[source_at]
            source_at += 1
            while emitted < count and remaining:
                result[out_at] = value
                out_at += 1
                remaining -= 1
                emitted += 1
        tokens.append(dict(offset=token_at, opcode=control, inputBytes=source_at-token_at,
            outputOffset=out_at-emitted, declaredCount=count, writtenCount=emitted))
    assert source_at == len(raw)
    return bytes(result), tokens


def originals():
    contents = zodiac_contents(ROOT / 'Sample/Builds/mobile-catalog.json')
    prc_path = next(contents.rglob('*.prc'))
    archive_path = next(contents.rglob('THSL.dat'))
    raw_prc, raw_archive = prc_path.read_bytes(), archive_path.read_bytes()
    arm, offset, stored_size = arm_resource(raw_prc)
    assert sha(arm) == ARM_SHA
    members = {}
    count, = struct.unpack_from('<I', raw_archive)
    for index in range(count):
        name, opaque, at, length = struct.unpack_from('<64sIII', raw_archive, 4 + index * 76)
        name = name.split(b'\0')[0].decode('ascii')
        basename = name.rsplit('\\', 1)[-1]
        if not basename.lower().endswith('.fnt'):
            continue
        assert 0 <= at <= len(raw_archive) and length <= len(raw_archive)-at
        assert basename.lower() not in members
        members[basename.lower()] = dict(name=basename, raw=raw_archive[at:at+length],
            offset=at, length=length, tableIndex=index, tableOffset=4+index*76, opaque=opaque)
    assert len(members) == 6
    return dict(prcPath=prc_path, archivePath=archive_path, prc=raw_prc, archive=raw_archive,
        arm=arm, armOffset=offset, armStoredSize=stored_size, members=members)


def create(output=None):
    source = originals()
    arm = source['arm']
    root = output or ROOT / 'output/mobile-zodiac-font-atlas-reference'
    root.mkdir(parents=True, exist_ok=True)
    prior = json.loads((ROOT / 'output/mobile-zodiac-font-research/reference.json').read_text())
    palette_raw = arm[0x92198:0x92198+160]
    palettes = []
    for style in range(5):
        colors = []
        for index in range(16):
            word, = struct.unpack_from('<H', palette_raw, style*32+index*2)
            target = ((word & 31) * 2048) + (((word // 32) & 31) * 64) + ((word // 1024) & 31)
            colors.append(bytes(4) if index == 0 else expand(target))
        assert [list(color) for color in colors] == prior['textPalettes'][style]['rgba']
        palettes.append(colors)
    fonts, atlases, binaries = [], {}, {}
    for name, item in sorted(source['members'].items()):
        raw = item['raw']
        binaries[f'source/{item["name"]}'] = raw
        if name == 'icons.fnt':
            continue
        split, = struct.unpack_from('<I', raw)
        meta, metadata_tokens = decode_stream(raw[4:split])
        packed, pixel_tokens = decode_stream(raw[split:])
        assert len(meta) == 520
        stride, count, width, height = meta[:4]
        assert stride == 128 and width == height == 16 and len(packed) == count*stride
        lookup, advances = list(meta[8:264]), list(meta[264:520])
        assert max(lookup) < count
        native = [min(value//2, 8) for value in advances]
        prior_font = next(f for f in prior['fonts'] if f['member']['name'].lower().endswith('\\'+name))
        assert metadata_tokens == prior_font['streams'][0]['tokens']
        assert pixel_tokens == prior_font['streams'][1]['tokens']
        assert native == prior_font['nativeAdvances']
        glyphs = []
        stem = Path(item['name']).stem
        for index in range(count):
            indices = bytearray(256)
            for y in range(16):
                for x in range(16):
                    value = packed[index*128+y*8+x//2]
                    indices[y*16+x] = (value // (16 if x & 1 else 1)) & 15
            assert sha(indices) == prior_font['glyphs'][index]['indicesSha256']
            glyphs.append(dict(index=index, offset=index*128, size=128, atlasX=(index%16)*16,
                atlasY=(index//16)*16, width=16, height=16,
                indicesSha256=sha(indices), mappedCodes=[i for i, value in enumerate(lookup) if value==index],
                paletteHashes=[]))
            for style, colors in enumerate(palettes):
                key = f'{stem}/palette_{style}.png'
                if key not in atlases:
                    atlases[key] = Image.new('RGBA', (256, ((count+15)//16)*16))
                pixels = b''.join(colors[value] for value in indices)
                expected_hash = prior_font['glyphs'][index]['paletteRgbaSha256'][style]
                assert sha(pixels) == expected_hash
                glyphs[-1]['paletteHashes'].append(expected_hash)
                atlases[key].paste(Image.frombytes('RGBA', (16,16), pixels), ((index%16)*16,(index//16)*16))
        binaries[f'{stem}/metadata.bin'] = meta
        binaries[f'{stem}/pixels.bin'] = packed
        fonts.append(dict(name=name, originalName=item['name'], originalBytes=len(raw), originalSha256=sha(raw),
            archiveOffset=item['offset'], split=split, metadataSha256=sha(meta), pixelsSha256=sha(packed),
            metadataHeader=meta[:8].hex(), glyphStride=stride, glyphCount=count,
            characterMap=lookup, rawAdvances=advances, nativeAdvances=native, spaceAdvance=native[32]//2,
            glyphs=glyphs))
    raw = source['members']['icons.fnt']['raw']
    assert len(raw) == 18*512
    icon_atlas = Image.new('RGBA', (96,48))
    icons = []
    for index in range(18):
        words = struct.unpack_from('<256H', raw, index*512)
        rgba = b''.join(bytes(4) if value==0xF81F else expand(value) for value in words)
        assert sha(rgba) == prior['icons'][index]['rgbaSha256']
        icon_atlas.paste(Image.frombytes('RGBA',(16,16),rgba),((index%6)*16,(index//6)*16))
        icons.append(dict(index=index,offset=index*512,size=512,atlasX=(index%6)*16,
            atlasY=(index//6)*16,width=16,height=16,rgbaSha256=sha(rgba)))
    atlases['icons.png'] = icon_atlas
    for name, image in atlases.items():
        path = root/name
        path.parent.mkdir(parents=True, exist_ok=True)
        image.save(path)
    result = dict(fonts=fonts, icons=icons, atlasCount=len(atlases), physicalGlyphs=sum(f['glyphCount'] for f in fonts),
        atlasPixels=sum(i.width*i.height for i in atlases.values()),
        allAuthoredPixels=357*5*256+18*256,
        atlases=[dict(name=name,width=image.width,height=image.height,rgbaSha256=sha(image.tobytes())) for name,image in atlases.items()],
        sourceHashes={str(source['prcPath'].relative_to(ROOT)):sha(source['prc']),
            str(source['archivePath'].relative_to(ROOT)):sha(source['archive'])},
        armSha256=sha(arm),armOffset=source['armOffset'],armStoredSize=source['armStoredSize'])
    assert len(atlases) == 26 and result['physicalGlyphs'] == 357
    (root/'reference.json').write_text(json.dumps(result,indent=2)+'\n')
    return source, result, atlases, binaries, prior


if __name__ == '__main__':
    _, result, _, _, _ = create()
    print(json.dumps({key:result[key] for key in ('atlasCount','physicalGlyphs','atlasPixels','allAuthoredPixels')},indent=2))

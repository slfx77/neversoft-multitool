"""Compare all nine original N-Gage FNTs with the real font CLI.

The independent decoder consumes every stored metric, CLUT word, pixel and
alignment byte. RGBA follows the existing declared PS1 font export policy;
this does not infer N-Gage character maps or a native text-compositing oracle.
Only inspection outputs are written. No game code is executed.
"""
import argparse
import hashlib
import json
from pathlib import Path
import struct
import subprocess
import sys

from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / 'tools/research/mobile-native'))
from inspect_ngage_scene import load


def sha(raw):
    return hashlib.sha256(raw).hexdigest()


def rgba(word):
    if word == 0:
        return (0, 0, 0, 0)
    return tuple(((word >> shift) & 31) * 255 // 31 for shift in (0, 5, 10)) + (255,)


def reference(name, raw):
    count, = struct.unpack_from('<I', raw)
    assert 0 < count <= 4096
    clut_offset = 4 + 16 * count
    palette = struct.unpack_from('<16H', raw, clut_offset)
    colors = [rgba(word) for word in palette]
    cursor = clut_offset + 32
    glyphs = []
    planes = []
    padding = []
    for index in range(count):
        units, height, baseline, advance = struct.unpack_from('<Iiii', raw, 4 + 16 * index)
        assert 0 < units <= 4096 and 0 < height <= 4096
        width = units * 4
        packed_count = units * height * 2
        stored_count = (packed_count + 3) & ~3
        assert cursor + stored_count <= len(raw)
        packed = raw[cursor:cursor + packed_count]
        indices = bytes(nibble for value in packed for nibble in (value & 15, value >> 4))
        pixels = bytes(component for value in indices for component in colors[value])
        assert len(pixels) == width * height * 4
        planes.append(Image.frombytes('RGBA', (width, height), pixels))
        glyphs.append(dict(index=index, character=None, width=width, height=height,
            baseline=baseline, advanceWidth=advance, widthUnits=units,
            pixelDataOffset=cursor, pixelDataLength=stored_count))
        padding.append(dict(index=index, offset=cursor + packed_count,
            hex=raw[cursor + packed_count:cursor + stored_count].hex(),
            indicesSha256=sha(indices), rgbaSha256=sha(pixels)))
        cursor += stored_count
    assert cursor == len(raw), (name, cursor, len(raw))

    atlas_width = max(512, max(g['width'] for g in glyphs) + 2)
    x, y, height = 1, 1, 0
    for glyph in glyphs:
        if x > 1 and x + glyph['width'] + 1 > atlas_width:
            x, y, height = 1, y + height + 1, 0
        glyph['atlasX'], glyph['atlasY'] = x, y
        x += glyph['width'] + 1
        height = max(height, glyph['height'])
    atlas = Image.new('RGBA', (atlas_width, y + height + 1))
    for glyph, plane in zip(glyphs, planes):
        atlas.paste(plane, (glyph['atlasX'], glyph['atlasY']))
    manifest = dict(schema='neversoft.bitmapFont', schemaVersion=1, source=name,
        byteOrder='littleEndian', serializedSize=len(raw), serializedSha256=sha(raw).upper(),
        layout='palettedWithAdvance', pixelFormat='clut4', pixelNibbleOrder='lowNibbleFirst',
        pixelInterpretation='paletteIndex', glyphCount=count,
        characterMapStatus='notApplied', characterMapMode=None,
        atlas=dict(file=Path(name).stem + '.fnt.png', width=atlas.width, height=atlas.height, padding=1),
        palette=[dict(index=i, raw=f'0x{word:04X}', red=colors[i][0], green=colors[i][1],
            blue=colors[i][2], alpha=colors[i][3], semiTransparentFlag=bool(word & 0x8000))
            for i, word in enumerate(palette)], glyphs=glyphs)
    return manifest, atlas, dict(name=name, bytes=len(raw), sha256=sha(raw),
        glyphCount=count, metricsOffset=4, metricsBytes=count * 16,
        paletteOffset=clut_offset, paletteBytes=32,
        glyphPixelBytes=sum(g['pixelDataLength'] for g in glyphs),
        finalCursor=cursor, glyphPixels=sum(g['width'] * g['height'] for g in glyphs),
        atlasWidth=atlas.width, atlasHeight=atlas.height,
        atlasRgbaSha256=sha(atlas.tobytes()), storedGlyphs=padding,
        nativeMetricsAndPalette=manifest)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dll', default='output/mobile-pg-render-animation-smoke-bin/NeversoftMultitool.dll')
    parser.add_argument('--skip-cli', action='store_true')
    args = parser.parse_args()
    catalog_path = ROOT / 'Sample/Builds/mobile-catalog.json'
    catalog = json.loads(catalog_path.read_text(encoding='utf-8-sig'))
    variant = next(v for v in catalog['variants'] if v.get('title', {}).get('id') == 'thps-ngage'
                   and v['status'] == 'imported')
    originals = catalog_path.parent / variant['outputPath'] / 'Contents'
    carrier_paths = [next(originals.rglob(name)) for name in ('tonyhawk.exe', 'game_data.dz')]
    carrier_before = {str(path.relative_to(ROOT)): sha(path.read_bytes()) for path in carrier_paths}
    _, _, members = load()
    fonts = {name: raw for name, raw in members.items() if name.lower().endswith('.fnt')}
    assert len(fonts) == 9
    source = ROOT / 'output/mobile-wiring-smoke/thps-ngage/game_data'
    source_paths = {path.name: path for path in source.glob('*.fnt')}
    assert set(source_paths) == set(fonts)
    assert all(source_paths[name].read_bytes() == raw for name, raw in fonts.items())
    actual = ROOT / 'output/mobile-ngage-font-smoke'
    expected_dir = ROOT / 'output/mobile-ngage-font-reference'
    actual.mkdir(parents=True, exist_ok=True)
    expected_dir.mkdir(parents=True, exist_ok=True)
    dll = Path(args.dll).resolve()
    if not args.skip_cli:
        result = subprocess.run(['dotnet', str(dll), 'fnt', str(source), '-o', str(actual), '-v'],
            cwd=ROOT, capture_output=True, text=True, encoding='utf-8', errors='replace', timeout=300)
        (ROOT / 'output/mobile-ngage-font-smoke.log').write_text(result.stdout + result.stderr, encoding='utf-8')
        assert result.returncode == 0, result.stdout + result.stderr
    records = []
    expected_files = set()
    for name, raw in sorted(fonts.items()):
        expected, atlas, record = reference(name, raw)
        stem = Path(name).stem + '.fnt'
        actual_manifest = json.loads((actual / (stem + '.json')).read_text(encoding='utf-8-sig'))
        for key, value in expected.items():
            assert actual_manifest[key] == value, (name, key, actual_manifest[key], value)
        assert actual_manifest['characterMapNote'] and len(actual_manifest['characterMapCandidates']) == 3
        assert all(glyph['character'] is None for glyph in actual_manifest['glyphs'])
        # The generic fallback is explicitly derived; it is not another stored glyph.
        first = expected['glyphs'][0]
        assert actual_manifest['fallbackGlyph'] == dict(index=expected['glyphCount'],
            width=first['width'], height=first['height'], baseline=first['baseline'],
            advanceWidth=first['advanceWidth'], fillByte='0x12',
            derivation='synthesizedByLoaderFromGlyph0; not stored in the file')
        with Image.open(actual / (stem + '.png')) as rendered:
            assert rendered.size == atlas.size
            assert rendered.convert('RGBA').tobytes() == atlas.tobytes(), name
        atlas.save(expected_dir / (stem + '.png'))
        (expected_dir / (stem + '.json')).write_text(json.dumps(record, indent=2) + '\n', encoding='utf-8')
        expected_files.update({stem + '.json', stem + '.png'})
        record['actualRgbaExact'] = True
        record['actualMetricsPaletteAndExtentsExact'] = True
        records.append(record)
    assert {p.name for p in actual.iterdir() if p.is_file()} == expected_files
    assert all(source_paths[name].read_bytes() == raw for name, raw in fonts.items())
    assert carrier_before == {str(path.relative_to(ROOT)): sha(path.read_bytes()) for path in carrier_paths}

    height = sum(row['atlasHeight'] + 24 for row in records) + 8
    contact = Image.new('RGB', (528, height), (42, 42, 46))
    draw = ImageDraw.Draw(contact)
    y = 8
    for row in records:
        draw.text((8, y), f"{row['name']} - {row['glyphCount']} stored glyphs", fill='white')
        with Image.open(actual / (Path(row['name']).stem + '.fnt.png')) as atlas:
            contact.paste(atlas, (8, y + 20), atlas)
        y += row['atlasHeight'] + 24
    contact.save(ROOT / 'output/mobile-ngage-font-contact.png')
    report = dict(status='passed', fonts=len(records), storedGlyphs=sum(r['glyphCount'] for r in records),
        originalBytes=sum(r['bytes'] for r in records), glyphPixels=sum(r['glyphPixels'] for r in records),
        atlasPixels=sum(r['atlasWidth'] * r['atlasHeight'] for r in records), outputFiles=len(expected_files),
        actualMetricsPaletteAndExtentsExact=True, actualRgbaExact=True, originalSourcesUnchanged=True,
        originalCarriers=carrier_before, cli=str(dll.relative_to(ROOT)), cliSha256=sha(dll.read_bytes()),
        renderingPolicy='Existing PS1 font export: low-nibble-first CLUT4; 0x0000 transparent; RGB555 floor(c*255/31); other entries opaque and bit15 retained as metadata. This verifies asset reuse, not native N-Gage text compositing or character-map selection. Generic fallback metadata is PS1-loader-derived, not stored.',
        fontsDetailed=records)
    (ROOT / 'output/mobile-ngage-font-validation.json').write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
    print(json.dumps({k: v for k, v in report.items() if k != 'fontsDetailed'}, indent=2))


if __name__ == '__main__':
    main()

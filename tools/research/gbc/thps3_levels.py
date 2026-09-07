#!/usr/bin/env python3
"""Source-derived THPS3 GBC level census and research rasters, without execution.

Requires the exact user-supplied ROM (or ZIP) and Pillow. Writes only research
artifacts. Dictionary extents are the complete prefix needed by authored maps;
unreferenced records beyond those extents are not declared absent. Rendering is
an initial static background, not a complete gameplay scene or emulator oracle.
"""
import argparse
from collections import Counter
import csv
import hashlib
import json
from pathlib import Path
import struct

from thps3_static_census import SHA, excerpt, gb
from thps3_graphics_reference import tokens, sentinel


def u16(data, offset=0):
    return struct.unpack_from('<H', data, offset)[0]


def digest(data):
    return hashlib.sha256(data).hexdigest()


def source(rom, bank, address, size, descriptor_offset=None):
    offset = gb.rom_offset(bank, address)
    if not 0 <= size <= 0x4000 or offset + size > (offset // 0x4000 + 1) * 0x4000:
        raise ValueError('Source crosses a cartridge bank')
    data = rom[offset:offset + size]
    if len(data) != size:
        raise ValueError('Truncated source')
    return {'bank': bank, 'cpuAddress': address, 'romOffset': offset,
            'romEndExclusive': offset + size, 'bytes': size,
            'sha256': digest(data), 'descriptorOffset': descriptor_offset}, data


def pointer(rom, descriptor_offset, size):
    return source(rom, rom[descriptor_offset], u16(rom, descriptor_offset + 1),
                  size, descriptor_offset)


def compressed(rom, descriptor_offset):
    bank, address = rom[descriptor_offset], u16(rom, descriptor_offset + 1)
    offset = gb.rom_offset(bank, address)
    stored = rom[offset:(bank + 1) * 0x4000]
    data, used, events = tokens(stored, maximum=4096)
    independent, second_used = sentinel(stored, maximum=4096)
    if (data, used) != (independent, second_used):
        raise ValueError('Independent decompression forms disagree')
    meta, raw = source(rom, bank, address, used, descriptor_offset)
    meta.update(decodedBytes=len(data), decodedSha256=digest(data),
                independentDecoderMatched=True,
                tokenKinds=dict(Counter(event[0] for event in events)))
    return meta, data, raw


def dictionary(rom, field, indices):
    """Bound the prefix needed by actual logical map references, not next pointer."""
    count = max(indices) + 1
    meta, data = pointer(rom, field, count * 8)
    meta.update(recordBytes=8, referencedPrefixRecords=count,
                referencedDistinctRecords=len(set(indices)),
                unreferencedIndicesWithinPrefix=sorted(set(range(count)) - set(indices)),
                extentEvidence='max index in authored logical map + 1; trailing records unresolved')
    return meta, data


def names(rom):
    result = {}
    for menu_index in range(9):
        offset = 0x7709 + menu_index * 18
        selector = rom[offset]
        address = u16(rom, offset + 1)
        end = rom.index(0, address, min(address + 64, 0x8000))
        result[selector] = {'menuIndex': menu_index, 'menuRecordOffset': offset,
                            'nameOffset': address, 'name': rom[address:end].decode('ascii')}
    if sorted(result) != list(range(9)):
        raise ValueError('Source-proven nine menu selectors changed')
    return result


def placements(rom, selector):
    offset = u16(rom, 0x2c4c + selector * 2)
    if rom[offset] != selector:
        raise ValueError('Level setup pointer selector mismatch')
    cursor = offset + 33
    records = []
    while cursor < 0x2e68 and rom[cursor] != 255:
        if cursor + 6 > 0x2e68:
            raise ValueError('Placement record crosses setup data region')
        records.append({'romOffset': cursor, 'rawHex': rom[cursor:cursor + 6].hex(),
                        'selectorByte': rom[cursor], 'variantByte': rom[cursor + 1],
                        'xStored': u16(rom, cursor + 2), 'yStored': u16(rom, cursor + 4)})
        cursor += 6
    if cursor >= 0x2e68 or rom[cursor] != 255:
        raise ValueError('Missing source-proven FF placement terminator')
    return {'pointerTableOffset': 0x2c4c + selector * 2,
            'romOffset': offset, 'romEndExclusive': cursor + 1,
            'rawHeader33Hex': rom[offset:offset + 33].hex(),
            'spawnXStored': u16(rom, offset + 1), 'spawnYStoredBeforeAdd13': u16(rom, offset + 3),
            'records': records, 'terminatorOffset': cursor,
            'scope': 'conditional six-byte placements consumed by 2B3E/2BCA; other object scripts unresolved'}


def palette_rgb(raw):
    return [tuple((((u16(raw, i) >> shift) & 31) * 255 + 15) // 31
                  for shift in (0, 5, 10)) for i in range(0, 64, 2)]


def tile_image(raw, palette, tile, attributes):
    from PIL import Image
    address = tile * 16
    if address + 16 > len(raw):
        raise ValueError('Map references a tile not uploaded by the native level loader')
    colors = palette[(attributes & 7) * 4:((attributes & 7) + 1) * 4]
    pixels = []
    for y in range(8):
        sy = 7 - y if attributes & 64 else y
        low, high = raw[address + sy * 2:address + sy * 2 + 2]
        for x in range(8):
            bit = x if attributes & 32 else 7 - x
            pixels.append(colors[((low >> bit) & 1) | (((high >> bit) & 1) << 1)])
    image = Image.new('RGB', (8, 8))
    image.putdata(pixels)
    return image


def render(tiles, palette, dictionary_bytes, values, width, height, collision=False):
    from PIL import Image
    palette_colors = palette_rgb(palette)
    cache = {}
    image = Image.new('RGB', (width * 16, height * 16))
    for i, value in enumerate(values):
        if value not in cache:
            index = value if collision else value & 0x7ff
            flip_x = not collision and bool(value & 0x2000)
            flip_y = not collision and bool(value & 0x4000)
            record = dictionary_bytes[index * 8:index * 8 + 8]
            if len(record) != 8:
                raise ValueError('Metatile dictionary record outside proven source')
            metatile = Image.new('RGB', (16, 16))
            for corner in range(4):
                tile, attributes = record[corner * 2:corner * 2 + 2]
                bank = (attributes >> 3) & 1
                metatile.paste(tile_image(tiles[bank], palette_colors, tile, attributes),
                               ((corner % 2) * 8, (corner // 2) * 8))
            if flip_x:
                metatile = metatile.transpose(Image.Transpose.FLIP_LEFT_RIGHT)
            if flip_y:
                metatile = metatile.transpose(Image.Transpose.FLIP_TOP_BOTTOM)
            cache[value] = metatile
        image.paste(cache[value], ((i % width) * 16, (i // width) * 16))
    return image


def census(rom, output):
    if digest(rom) != SHA:
        raise ValueError('Unverified THPS3 cartridge')
    output.mkdir(parents=True, exist_ok=True)
    title_names = names(rom)
    levels = []
    roles = ['tilesVram0', 'tilesVram1', 'visualMapLow0', 'visualMapHigh0',
             'visualMapLow1', 'visualMapHigh1', 'collisionMap0', 'collisionMap1']
    debug_palette = rom[0x35bd:0x35fd]
    debug_tiles = rom[0x3ab4:0x3ab4 + 62 * 16]
    # Native diagnostic mode 3554..35BC uploads these same 62 masks and palette.
    for selector in range(9):
        descriptor = 0x3610 + selector * 40
        tile_count, height, width = struct.unpack_from('<HHH', rom, descriptor)
        if not 256 <= tile_count <= 384 or not 0 < width * height <= 8192:
            raise ValueError('Unsupported native level dimensions/tile allocation')
        folder = output / f'level_{selector:02d}'
        folder.mkdir(exist_ok=True)
        streams, data = [], []
        for slot, role in enumerate(roles):
            meta, decoded, stored = compressed(rom, descriptor + 9 + slot * 3)
            if len(decoded) != ((tile_count - 256) * 16 if slot == 1 else 4096):
                raise ValueError('Native tile/map upload length mismatch')
            meta.update(slot=slot, role=role,
                        wramBank=7 if slot < 2 else slot,
                        wramAddress=0xd000)
            streams.append(meta)
            data.append(decoded)
            (folder / f'{role}.decoded.bin').write_bytes(decoded)
            (folder / f'{role}.stored.bin').write_bytes(stored)
        low, high = data[2] + data[4], data[3] + data[5]
        visual = [lo | (hi << 8) for lo, hi in zip(low[:width * height], high[:width * height])]
        collision = (data[6] + data[7])[:width * height]
        visual_meta, visual_dict = dictionary(rom, descriptor + 33, [v & 0x7ff for v in visual])
        collision_meta, collision_dict = dictionary(rom, descriptor + 36, collision)
        pal_meta, pal = pointer(rom, descriptor + 6, 64)
        visual_bytes = struct.pack(f'<{len(visual)}H', *visual)
        (folder / 'visual-map-u16le.bin').write_bytes(visual_bytes)
        (folder / 'collision-map-u8.bin').write_bytes(collision)
        (folder / 'visual-dictionary.bin').write_bytes(visual_dict)
        (folder / 'collision-dictionary.bin').write_bytes(collision_dict)
        (folder / 'palette-rgb555.bin').write_bytes(pal)
        (folder / 'descriptor.bin').write_bytes(rom[descriptor:descriptor + 40])
        background = render(data[:2], pal, visual_dict, visual, width, height)
        background.save(folder / 'background.png')
        diagnostic = render([debug_tiles, b''], debug_palette, collision_dict,
                            collision, width, height, collision=True)
        diagnostic.save(folder / 'collision-native-diagnostic.png')
        levels.append({'selector': selector, **title_names[selector],
                       'descriptorOffset': descriptor, 'descriptorBytes': 40,
                       'descriptorHex': rom[descriptor:descriptor + 40].hex(),
                       'unconsumedByte39': rom[descriptor + 39],
                       'tileCount': tile_count, 'widthMetatiles': width,
                       'heightMetatiles': height, 'pixelWidth': width * 16, 'pixelHeight': height * 16,
                       'streams': streams, 'palette': pal_meta,
                       'visualDictionary': visual_meta, 'collisionDictionary': collision_meta,
                       'visualMapSha256': digest(visual_bytes), 'collisionMapSha256': digest(collision),
                       'visualMapHighBitCounts': {str(bit): sum(bool(v & (1 << bit)) for v in visual)
                                                  for bit in range(11, 16)},
                       'collisionShapeIds': sorted(set(collision_dict[::2])),
                       'collisionPlaneValues': sorted(set(collision_dict[1::2])),
                       'setup': placements(rom, selector),
                       'backgroundRgbSha256': digest(background.tobytes()),
                       'backgroundRgbaSha256': digest(background.convert('RGBA').tobytes()),
                       'diagnosticRgbSha256': digest(diagnostic.tobytes()),
                       'diagnosticRgbaSha256': digest(diagnostic.convert('RGBA').tobytes())})
    return {'romSha256': SHA, 'levelCount': 9,
            'scope': 'initial source-derived backgrounds/collision data and conditional placement records',
            'runtimeValidation': 'pending exact native level-load capture; no runtime pixel match claimed',
            'sourceCountEvidence': ['001:5D46..5D56', '001:5F87..5F95', '000:2AE5..2B3A', '000:35FD..360F'],
            'dictionaryExtents': 'required referenced prefixes; no claim of complete trailing authored allocation',
            'collisionMaskSource': {'romOffset': 0x3ab4, 'bytes': 62 * 16,
                                    'debugPaletteOffset': 0x35bd, 'debugPaletteBytes': 64},
            'levels': levels}


def validate_native_load(report, output, stem):
    """Compare an exact 2EE7 callback capture, never a nearby-frame substitute."""
    run = json.loads((stem.parent / 'run.json').read_text())
    if not (run['status'] == 'exited' and run['exitCode'] == 0 and run['probeCompleted']
            and run['originalsUnchanged'] and run['captureOnWatch']
            and run['originalHashes'][run['originalRom']] == SHA):
        raise ValueError('Capture did not finish with the verified original intact')
    with (stem.parent / 'trace.tsv').open() as file:
        hits = list(csv.DictReader(file, delimiter='\t'))
    hit = next(row for row in hits if stem.name == f"watch_{int(row['hit']):06d}_frame_{int(row['frame']):06d}")
    if hit['PC'] != '2EE7' or hit['registered_address'] != '2EE7':
        raise ValueError('Capture does not stop at the exact native level-load hook')
    wram = Path(str(stem) + '_wram.bin').read_bytes()
    vram = Path(str(stem) + '_vram.bin').read_bytes()
    io = Path(str(stem) + '_io.bin').read_bytes()
    if (len(wram), len(vram), len(io)) != (32768, 16384, 256):
        raise ValueError('Truncated native memory-domain capture')
    selector = wram[0x9b3]
    intervention = run.get('intervention')
    if intervention is not None:
        if not (intervention['kind'] == 'firstNativeLevelSelectorOverride'
                and intervention['address'] == 0x2e68 and intervention['register'] == 'A'
                and intervention['value'] == selector and run['interventionAppliedExactlyOnce']):
            raise ValueError('Unverified native level selector intervention')
    level = report['levels'][selector]
    descriptor = bytes.fromhex(level['descriptorHex'])
    folder = output / f'level_{selector:02d}'
    checks = []
    def check(name, expected, actual):
        checks.append({'name': name, 'bytes': len(expected), 'matched': expected == actual,
                       'expectedSha256': digest(expected), 'actualSha256': digest(actual)})
    check('runtime descriptor fields C9A7..C9B3', descriptor[:6] + descriptor[33:39] + bytes((selector,)),
          wram[0x9a7:0x9b4])
    for slot in range(2, 8):
        role = level['streams'][slot]['role']
        check(role, (folder / f'{role}.decoded.bin').read_bytes(), wram[slot * 4096:(slot + 1) * 4096])
    tiles0 = (folder / 'tilesVram0.decoded.bin').read_bytes()
    tiles1 = (folder / 'tilesVram1.decoded.bin').read_bytes()
    check('VRAM0 positive signed tiles', tiles0[:2048], vram[4096:6144])
    check('VRAM0 negative signed tiles', tiles0[2048:], vram[2048:4096])
    check('VRAM1 signed tiles', tiles1, vram[12288:12288 + len(tiles1)])
    palette = (folder / 'palette-rgb555.bin').read_bytes()
    engine = bytes(value for color in struct.unpack('<32H', palette)
                   for value in (1, color & 31, (color >> 5) & 31, (color >> 10) & 31))
    check('engine palette C600', engine, wram[0x600:0x680])
    check('WRAM bank mirror FF70', b'\1', bytes((io[0x70] & 7,)))
    check('VRAM bank mirror FF4F', b'\0', bytes((io[0x4f] & 1,)))
    check('ROM bank mirror FF8B', bytes((descriptor[30],)), io[0x8b:0x8c])
    result = {'passed': all(item['matched'] for item in checks), 'levelIndex': selector,
              'levelName': level['name'], 'captureStem': str(stem), 'frame': int(hit['frame']),
              'intervention': intervention,
              'naturalMenuSelection': intervention is None,
              'hookAddress': '000:2EE7', 'checks': checks,
              'comparedBytes': sum(item['bytes'] for item in checks),
              'scope': 'Loaded source buffers, uploaded tiles and engine palette; screenshot and collision behavior not compared'}
    path = output / f'level_{selector:02d}_native-load-verification.json'
    path.write_text(json.dumps(result, indent=2), encoding='utf-8')
    if not result['passed']:
        raise ValueError(f'Native source comparison failed; see {path}')
    return result


def validate_native_background(report, output, stem):
    """Compare the 21x19 loaded tilemap ring to the source map at the native camera.

    FF9E is the engine's map selector; instantaneous LCDC may select the HUD map
    during the captured scanline and must not be substituted. Check only cells
    within logical map dimensions, retaining the count of excluded overscan.
    """
    run = json.loads((stem.parent / 'run.json').read_text())
    if not (run['status'] == 'exited' and run['exitCode'] == 0 and run['probeCompleted']
            and run['originalsUnchanged'] and run['originalHashes'][run['originalRom']] == SHA):
        raise ValueError('Native background run did not complete with the verified original intact')
    wram = Path(str(stem) + '_wram.bin').read_bytes()
    vram = Path(str(stem) + '_vram.bin').read_bytes()
    io = Path(str(stem) + '_io.bin').read_bytes()
    if (len(wram), len(vram), len(io)) != (32768, 16384, 256):
        raise ValueError('Truncated native memory-domain capture')
    level = report['levels'][wram[0x9b3]]
    intervention = run.get('intervention')
    if intervention is not None and not (intervention['kind'] == 'firstNativeLevelSelectorOverride'
            and intervention['value'] == level['selector'] and run['interventionAppliedExactlyOnce']):
        raise ValueError('Unverified selector intervention')
    folder = output / f"level_{level['selector']:02d}"
    raw = (folder / 'visual-map-u16le.bin').read_bytes()
    grid = struct.unpack(f'<{len(raw) // 2}H', raw)
    dictionary_bytes = (folder / 'visual-dictionary.bin').read_bytes()
    width, height = level['widthMetatiles'], level['heightMetatiles']
    x, y = struct.unpack_from('<HH', wram, 0x9b7)
    base = 0x1c00 if io[0x9e] else 0x1800
    expected, actual, differences = bytearray(), bytearray(), []
    skipped = 0
    for row in range(19):
        for column in range(21):
            tx, ty = x // 8 + column, y // 8 + row
            if tx >= width * 2 or ty >= height * 2:
                skipped += 1
                continue
            value = grid[(ty // 2) * width + tx // 2]
            corner_x = tx % 2 ^ int(bool(value & 0x2000))
            corner_y = ty % 2 ^ int(bool(value & 0x4000))
            source = (value & 0x7ff) * 8 + (corner_y * 2 + corner_x) * 2
            native = base + (ty % 32) * 32 + tx % 32
            a = bytes((dictionary_bytes[source], dictionary_bytes[source + 1] ^ ((value >> 8) & 0x60)))
            b = bytes((vram[native], vram[8192 + native]))
            expected += a
            actual += b
            if a != b:
                differences.append({'column': column, 'row': row, 'expected': a.hex(), 'actual': b.hex()})
    if not expected:
        raise ValueError('No logical background cells available to compare')
    result = {'passed': expected == actual, 'levelIndex': level['selector'], 'captureStem': str(stem),
              'intervention': intervention, 'cameraX': x, 'cameraY': y,
              'engineMapAddress': base + 0x8000, 'tileAttributePairsCompared': len(expected) // 2,
              'overscanCellsOutsideLogicalMap': skipped, 'expectedSha256': digest(expected),
              'actualSha256': digest(actual), 'differences': differences,
              'scope': 'Native post-draw background tile/attribute ring; no complete framebuffer or sprite composition claim'}
    path = output / f"level_{level['selector']:02d}_native-background-verification.json"
    path.write_text(json.dumps(result, indent=2), encoding='utf-8')
    if not result['passed']:
        raise ValueError(f'Native background comparison failed; see {path}')
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('rom')
    parser.add_argument('--output', type=Path, default=Path('TestOutput/gbc-thps3/levels'))
    parser.add_argument('--golden', type=Path, help='Optional metadata/hash-only C# test reference')
    parser.add_argument('--native-load', type=Path, action='append', default=[],
                        help='Exact 2EE7 watch capture stem (without _wram.bin); may be repeated')
    parser.add_argument('--native-background', type=Path, action='append', default=[],
                        help='Post-draw capture stem for source map versus native tile/attribute ring; may be repeated')
    args = parser.parse_args()
    rom, member = gb.load(args.rom)
    report = census(rom, args.output)
    report['romMember'] = member
    regions = {'loader': (0x2e68, 0x301d), 'visual-map-renderer': (0x3209, 0x33db),
               'collision-grid-and-pixel-selection': (0x33db, 0x34da),
               'map-mutation': (0x34da, 0x354c), 'native-collision-debug': (0x354c, 0x35bd),
               'level-descriptor-selector': (0x35fd, 0x3610),
               'setup-and-placements': (0x2ae5, 0x2c16),
               'menu-selector': (0x5d34, 0x5d96), 'menu-record-selector': (0x5f87, 0x5f96),
               'menu-name-consumer': (0x5d99, 0x5db1),
               'collision-shape-test': (0xa619, 0xa6e8)}
    for name, (start, end) in regions.items():
        (args.output / f'{name}.txt').write_text(excerpt(rom, start, end), encoding='utf-8')
    (args.output / 'levels.json').write_text(json.dumps(report, indent=2), encoding='utf-8')
    if args.golden:
        args.golden.parent.mkdir(parents=True, exist_ok=True)
        args.golden.write_text(json.dumps(report, indent=2), encoding='utf-8')
    native = [validate_native_load(report, args.output, stem) for stem in args.native_load]
    backgrounds = [validate_native_background(report, args.output, stem) for stem in args.native_background]
    native_report = {'sourceSha256': SHA, 'passed': True,
                     'nativeLoadMatchedLevels': sorted(item['levelIndex'] for item in native),
                     'naturalMenuSelections': sorted(item['levelIndex'] for item in native if item['naturalMenuSelection']),
                     'controlledSelectors': sorted(item['levelIndex'] for item in native if not item['naturalMenuSelection']),
                     'totalComparedBytes': sum(item['comparedBytes'] for item in native),
                     'comparisons': native, 'backgroundComparisons': backgrounds}
    if native or backgrounds:
        (args.output / 'native-verification.json').write_text(json.dumps(native_report, indent=2), encoding='utf-8')
    print(json.dumps({'levels': 9, 'independentlyDecodedStreams': 72,
                      'placements': sum(len(x['setup']['records']) for x in report['levels']),
                      'output': str(args.output), 'nativeLoadMatchedLevels': [item['levelIndex'] for item in native],
                      'nativeComparedBytes': sum(item['comparedBytes'] for item in native),
                      'nativeBackgroundPairs': sum(item['tileAttributePairsCompared'] for item in backgrounds)}))


if __name__ == '__main__':
    main()

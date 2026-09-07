#!/usr/bin/env python3
"""Verify actual gbc-levels exports against independent ROM-derived level data.

The source census reruns both Python decompression forms and its Pillow renderer.
No C# decoder, CLI export bytes or manifest offsets construct the reference.
Generated reference files and the result are restricted to repository TestOutput.
"""
import argparse
import json
from pathlib import Path

from PIL import Image

from thps3_levels import SHA, census, digest, gb


def check(condition, message):
    if not condition:
        raise ValueError(message)


def verify(rom, export, reference_output):
    expected = census(rom, reference_output)
    manifest_path = export / 'gbc-levels-manifest.json'
    check(manifest_path.stat().st_size < 2 * 1024 * 1024, 'Manifest exceeds its bound')
    manifest = json.loads(manifest_path.read_text())
    check(manifest['sourceSha256'] == SHA == digest(rom), 'Cartridge identity mismatch')
    check(manifest['titleId'] == 'thps3-gbc' and manifest['schemaVersion'] == 1, 'Unexpected export profile')
    check('initial' in manifest['scope'] and 'not a collision simulation' in manifest['collisionPolicy'],
          'Export must retain the initial-level and collision limitations')
    check('trailing' in manifest['dictionaryExtentPolicy'], 'Missing dictionary extent limitation')
    check(len(manifest['levels']) == 9 and len(manifest['rasters']) == 18, 'Wrong level/raster count')
    artifacts = {entry['path']: entry for entry in manifest['artifacts']}
    check(len(artifacts) == len(manifest['artifacts']) == 227, 'Wrong or duplicate artifact count')
    seen = set()
    total_bytes, stream_count, compared_pixels = 0, 0, 0
    rows = []

    def file(relative, kind, level=None, slot=None, raw=None):
        nonlocal total_bytes
        check(relative not in seen, f'Duplicate verification path {relative}')
        seen.add(relative)
        meta = artifacts[relative]
        check((meta['kind'], meta['levelIndex'], meta['streamSlot']) == (kind, level, slot),
              f'Artifact ownership/kind mismatch: {relative}')
        # All paths passed here are constructed locally from bounded selectors,
        # never taken from the untrusted manifest's free-form artifact paths.
        path = export / relative
        size = path.stat().st_size
        check(size == meta['bytes'] and size <= 32 * 1024 * 1024, f'Artifact extent mismatch: {relative}')
        total_bytes += size
        check(total_bytes <= 32 * 1024 * 1024, 'Artifact batch exceeds 32 MiB')
        data = path.read_bytes()
        check(digest(data) == meta['sha256'], f'Artifact hash mismatch: {relative}')
        if raw is not None:
            check(data == raw, f'Independent source mismatch: {relative}')
        return data

    def source(actual, independent):
        for a, b in [('descriptorOffset', 'descriptorOffset'), ('bank', 'bank'), ('address', 'cpuAddress'),
                     ('romOffset', 'romOffset'), ('romEndExclusive', 'romEndExclusive'),
                     ('bytes', 'bytes'), ('sha256', 'sha256')]:
            check(actual[a] == independent[b], f'ROM source metadata mismatch: {a}')
        start, size = actual['romOffset'], actual['bytes']
        check(start >= 0 and size >= 0 and start + size <= len(rom), 'Source range outside ROM')
        check(start // 16384 == (start + size - 1) // 16384, 'Source range crosses a ROM bank')
        check(digest(rom[start:start + size]) == actual['sha256'], 'Raw ROM source hash mismatch')

    for index, (level, independent) in enumerate(zip(manifest['levels'], expected['levels'], strict=True)):
        check(level['index'] == independent['selector'] == index, 'Level order mismatch')
        for field in ['name', 'menuIndex', 'menuRecordOffset', 'descriptorOffset', 'descriptorHex',
                      'unconsumedByte39', 'tileCount', 'widthMetatiles', 'heightMetatiles', 'pixelWidth', 'pixelHeight']:
            check(level[field] == independent[field], f'Level {index} metadata mismatch: {field}')
        name_offset = independent['nameOffset']
        name_bytes = independent['name'].encode('ascii') + b'\0'
        source(level['nameSource'], dict(descriptorOffset=independent['menuRecordOffset'] + 1,
            bank=1, cpuAddress=name_offset, romOffset=name_offset, romEndExclusive=name_offset + len(name_bytes),
            bytes=len(name_bytes), sha256=digest(name_bytes)))
        folder = f'level_{index:02d}'
        reference = reference_output / folder
        descriptor = bytes.fromhex(independent['descriptorHex'])
        check(descriptor == rom[independent['descriptorOffset']:independent['descriptorOffset'] + 40], 'Descriptor source mismatch')
        file(folder + '/descriptor.bin', 'levelDescriptor', index, raw=descriptor)
        source(level['palette'], independent['palette'])
        file(folder + '/palette-rgb555.bin', 'backgroundPalette', index,
             raw=(reference / 'palette-rgb555.bin').read_bytes())
        for prefix, kind in [('visual', 'visualDictionaryRequiredPrefix'), ('collision', 'collisionDictionaryRequiredPrefix')]:
            actual_dict, expected_dict = level[prefix + 'Dictionary'], independent[prefix + 'Dictionary']
            source(actual_dict['source'], expected_dict)
            for field in ['recordBytes', 'referencedPrefixRecords', 'referencedDistinctRecords', 'unreferencedIndicesWithinPrefix']:
                check(actual_dict[field] == expected_dict[field], f'{prefix} dictionary extent mismatch')
            check('trailing' in actual_dict['extentEvidence'], 'Dictionary must not claim an unproven complete allocation')
            file(f'{folder}/{prefix}-dictionary-prefix.bin', kind, index,
                 raw=(reference / f'{prefix}-dictionary.bin').read_bytes())
        for relative, kind in [('visual-map-u16le.bin', 'logicalVisualMapLittleEndian'), ('collision-map-u8.bin', 'logicalCollisionMap')]:
            file(f'{folder}/{relative}', kind, index, raw=(reference / relative).read_bytes())
        setup, setup_ref = level['setup'], independent['setup']
        for a, b in [('pointerTableOffset', 'pointerTableOffset'), ('romOffset', 'romOffset'),
                     ('header33Hex', 'rawHeader33Hex'), ('spawnXStored', 'spawnXStored'),
                     ('spawnYStoredBeforeAdd13', 'spawnYStoredBeforeAdd13'), ('terminatorOffset', 'terminatorOffset')]:
            check(setup[a] == setup_ref[b], f'Setup metadata mismatch: {a}')
        check(setup['romOffset'] + setup['bytes'] == setup_ref['romEndExclusive'], 'Setup extent mismatch')
        check(setup['placements'] == setup_ref['records'], 'Conditional placement fields mismatch')
        check('D4B7' in setup['applicability'], 'Missing conditional placement applicability')
        file(folder + '/setup.bin', 'nativeSetupAndConditionalPlacements', index,
             raw=rom[setup_ref['romOffset']:setup_ref['romEndExclusive']])
        check(len(level['streams']) == 8, 'Wrong per-level stream count')
        for slot, (stream, stream_ref) in enumerate(zip(level['streams'], independent['streams'], strict=True)):
            for a, b in [('slot', 'slot'), ('role', 'role'), ('descriptorOffset', 'descriptorOffset'),
                         ('wramBank', 'wramBank'), ('wramAddress', 'wramAddress'), ('bank', 'bank'),
                         ('address', 'cpuAddress'), ('romOffset', 'romOffset'), ('romEndExclusive', 'romEndExclusive'),
                         ('storedBytes', 'bytes'), ('decodedBytes', 'decodedBytes'),
                         ('storedSha256', 'sha256'), ('decodedSha256', 'decodedSha256')]:
                check(stream[a] == stream_ref[b], f'Level {index} stream {slot} metadata mismatch: {a}')
            counts = stream_ref['tokenKinds']
            check((stream['literalCount'], stream['shortCopyCount'], stream['longCopyCount'], stream['extendedCopyCount'])
                  == (counts.get('literal', 0), counts.get('short', 0), counts.get('long', 0) + counts.get('extended', 0),
                      counts.get('extended', 0)), 'Token count mismatch')
            for suffix, kind in [('stored', 'storedStream'), ('decoded', 'decodedStreamIncludingPadding')]:
                raw = (reference / f"{stream_ref['role']}.{suffix}.bin").read_bytes()
                file(f'{folder}/stream_{slot}.{suffix}.bin', kind, index, slot, raw)
            stream_count += 1
        for collision in [False, True]:
            kind = 'nativeCollisionDiagnostic' if collision else 'initialBackground'
            relative = f"{folder}/{'collision-diagnostic' if collision else 'background'}.png"
            raster = [r for r in manifest['rasters'] if r['levelIndex'] == index and r['kind'] == kind]
            check(len(raster) == 1 and raster[0]['path'] == relative, 'Wrong or duplicate raster owner')
            raster = raster[0]
            png = file(relative, kind, index)
            with Image.open(export / relative) as image:
                check(image.size == (independent['pixelWidth'], independent['pixelHeight']), 'Raster dimensions mismatch')
                rgba = image.convert('RGBA').tobytes()
            expected_hash = independent['diagnosticRgbaSha256' if collision else 'backgroundRgbaSha256']
            check(digest(rgba) == raster['rgbaSha256'] == expected_hash, 'Independent rendered pixel mismatch')
            check(digest(png) == raster['pngSha256'], 'Raster PNG hash mismatch')
            check((raster['width'], raster['height']) == (independent['pixelWidth'], independent['pixelHeight']), 'Raster metadata dimensions mismatch')
            compared_pixels += len(rgba) // 4
        rows.append(dict(index=index, name=independent['name'], streamsVerified=8, rastersVerified=2))
    for field, path, kind, offset, size in [
            ('collisionMasks', 'shared/collision-masks-2bpp.bin', 'nativeCollisionMaskTiles', 0x3ab4, 992),
            ('collisionDiagnosticPalette', 'shared/collision-diagnostic-palette-rgb555.bin', 'nativeCollisionDiagnosticPalette', 0x35bd, 64)]:
        raw = rom[offset:offset + size]
        source(manifest[field], dict(descriptorOffset=None, bank=0, cpuAddress=offset, romOffset=offset,
                                    romEndExclusive=offset + size, bytes=size, sha256=digest(raw)))
        file(path, kind, raw=raw)
    check(seen == set(artifacts), 'Unchecked or missing manifest artifacts')
    actual_files = {path.relative_to(export).as_posix() for path in export.rglob('*') if path.is_file()}
    check(actual_files == seen | {'gbc-levels-manifest.json'}, 'Unexpected or missing exported files')
    check(total_bytes + manifest_path.stat().st_size <= 32 * 1024 * 1024, 'Complete export exceeds 32 MiB')
    return dict(schemaVersion=1, passed=True, sourceSha256=SHA, levelsVerified=9, streamsVerified=stream_count,
                pngsVerified=18, independentPixelsCompared=compared_pixels, artifactHashesVerified=len(seen),
                exportFilesVerified=len(actual_files), artifactBytes=total_bytes, levels=rows,
                scope='Actual CLI bytes and pixels match independent ROM-derived data; native loader/frame evidence is separate')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('rom', type=Path)
    parser.add_argument('--export', type=Path, required=True)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--reference-output', type=Path)
    args = parser.parse_args()
    test_root = (Path(__file__).resolve().parents[3] / 'TestOutput').resolve()
    output = args.output.resolve()
    reference = (args.reference_output or output.parent / 'thps3-level-export-reference').resolve()
    export = args.export.resolve(strict=True)
    check(output.is_relative_to(test_root) and reference.is_relative_to(test_root) and reference != test_root,
          'Generated verifier artifacts must remain under repository TestOutput')
    check(not reference.is_relative_to(export) and not export.is_relative_to(reference)
          and not output.is_relative_to(export), 'Reference/report output must be separate from the actual CLI export')
    rom, _ = gb.load(args.rom)
    result = verify(rom, export, reference)
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(result, indent=2), encoding='utf-8')
    print(json.dumps({key: value for key, value in result.items() if key != 'levels'}))


if __name__ == '__main__':
    main()

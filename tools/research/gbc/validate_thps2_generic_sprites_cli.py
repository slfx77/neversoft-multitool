"""Verify actual generic-sprite CLI files, source ownership and independent pixels.

Uses the frozen source/original-helper fixture and Python CGB compositor. No
compiled catalog is an oracle; no emulator, original-call rerun or build occurs.
The optional reference-only mode checks all200 expectations without a CLI run.
"""
from __future__ import annotations

import argparse
import io
import json
import os
from pathlib import Path
import subprocess

from PIL import Image

from thps2_generic_art_audit import ROOT, ROM, SHA256
from thps2_oam_composition import compose
from thps2_sprites import body_palette, emit_object
from thps12_graphics import decode_lzss
from thps3_audio import require, sha
from validate_audio_events_export import unique_object, write_report

GOLDEN = ROOT / 'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps2GenericSprites.json'
REFERENCE = ROOT / 'TestOutput/gbc-thps2-generic-sprite-proof-01/proof.json'
GOLDEN_SHA = '0e6cb1b18163ab25bb2ddd014d80df19f3ccc03fba8c892f364b4b845b2345b2'
MANIFEST = 'gbc-generic-sprites-manifest.json'
MAX_BYTES = 8 * 1024 * 1024
SOURCE_FIELDS = ('bank', 'address', 'romOffset', 'bytes', 'sha256')
EVIDENCE_ROLES = ('drawHelper', 'kind0Root', 'initializerConsumer', 'initializerPointerTable',
                  'menuScript', 'menuCreator', 'menuFrameSelection', 'gameplayCreator',
                  'gameplayUploads', 'gameplayPaletteBuilder', 'frameProgramConsumer',
                  'frameProgramPointerTable', 'frameProgram0', 'frameProgram1',
                  'menuCompressionDescriptor', 'menuPalettePointer', 'characterSelector', 'clothingSelector')


def source(row):
    return {key: row[key] for key in SOURCE_FIELDS}


def source_name(row):
    return f'sources/rom-{row["bank"]:02x}-{row["address"]:04x}-{row["bytes"]}.bin'


def bounds(row):
    return dict(row, sourceAnchorX=-row['left'], sourceAnchorY=-row['top'])


def reference(rom, golden):
    require(len(rom) == 2097152 and sha(rom) == SHA256 and golden['romSha256'] == SHA256,
            'Unknown generic-sprite cartridge identity')
    require(len(golden['sources']) == 102 and len(golden['frames']) == 10
            and len(golden['paletteContexts']) == 39 and len(golden['rasters']) == 200,
            'Frozen generic sprite ownership domain differs')
    by_role = {}
    raw_sources = {}
    for row in golden['sources']:
        at, size, bank = row['romOffset'], row['bytes'], row['bank']
        require(type(at) is int and type(size) is int and 0 <= at < len(rom) and size > 0
                and at + size <= len(rom) and at // 16384 == (at + size - 1) // 16384 == bank,
                'Source range leaves its physical bank')
        require(row['address'] == (at if bank == 0 else 0x4000 + at % 0x4000), 'Source CPU address differs')
        raw = rom[at:at + size]
        require(raw.hex() == row['sourceHex'] and sha(raw) == row['sha256'], 'Source bytes/hash differ from frozen reference')
        name = source_name(row)
        require(name not in raw_sources, 'Duplicate physical source artifact')
        raw_sources[name] = raw
        for role in row['roles']:
            require(role not in by_role, 'Duplicate source ownership role')
            by_role[role] = row
    compressed = by_role['menuCompressedSource']
    menu_tiles, decode = decode_lzss(rom, compressed['romOffset'], 960)
    require(decode['consumed_size'] == compressed['bytes'] == 493, 'Menu compressed extent differs')
    require(menu_tiles.hex() == golden['menuTileUploadHex'], 'Independent menu decode differs')
    hud_tiles = raw_sources[source_name(by_role['hudTileSource'])]
    menu_palette = raw_sources[source_name(by_role['menuPalette'])]
    require(hud_tiles.hex() == golden['hudTileUploadHex'] and menu_palette.hex() == golden['menuPaletteHex'],
            'Original HUD/menu palette input differs')
    palettes, palette_metadata = {}, []
    for row in golden['paletteContexts']:
        key = row['character'], row['clothing']
        require(key not in palettes and key == (len(palettes) // 3, len(palettes) % 3), 'Palette domain/order differs')
        palette, ownership = body_palette(rom, *key)
        require(palette.hex() == row['rawHex'] and sha(palette) == row['sha256'], 'Independent palette expression differs')
        for role in ('skin', 'shared', 'clothingWord'):
            require(ownership[role]['offset'] == row[role]['romOffset'], 'Palette source ownership differs')
            require(rom[row[role]['romOffset']:row[role]['romOffset'] + row[role]['bytes']].hex() == row[role]['sourceHex'],
                    'Palette owner bytes differ')
        palettes[key] = palette
        palette_metadata.append(dict(character=key[0], clothing=key[1], skin=source(row['skin']),
                                     shared=source(row['shared']), clothingWord=source(row['clothingWord']), sha256=sha(palette)))
    frames, frame_metadata = {}, []
    original_calls = {row['frameIndex']: row for row in golden['originalCalls']}
    for frame in golden['frames']:
        index = frame['frameIndex']
        initializer = by_role[f'initializer{frame["initializer"]}']
        raw = bytes.fromhex(initializer['sourceHex'])
        pointer = by_role[f'initializer{frame["initializer"]}Pointer']
        require(int.from_bytes(bytes.fromhex(pointer['sourceHex']), 'little') == initializer['address'],
                'Initializer pointer ownership differs')
        require(raw[6] == frame['tileAddend'] and raw[2] == frame['paletteAddend'], 'Initializer addends differ')
        piece_raw = bytes.fromhex(frame['pieceSource']['sourceHex'])
        require(piece_raw[0] == len(frame['pieces']) and piece_raw[1:] == bytes(value for piece in frame['pieces'] for value in piece),
                'Piece count/bytes differ')
        require(int.from_bytes(bytes.fromhex(frame['pointer']['sourceHex']), 'little') == frame['pieceSource']['address'],
                'Frame pointer ownership differs')
        emitted, _ = emit_object(rom, bytes.fromhex(original_calls[index]['objectHex']), False, bytes(8192))
        oam = bytearray(160)
        oam[::4] = bytes([0xF0] * 40)
        oam[:len(emitted)] = emitted
        require(oam.hex() == frame['normalizedOamHex'] == original_calls[index]['normalizedOamHex'],
                'Independent normalized OAM differs from original helper fixture')
        require(frame['sourceAnchor'] == dict(x=-frame['sourceBounds']['left'], y=-frame['sourceBounds']['top']),
                'Signed source origin differs')
        menu = frame['family'] == 'menuIcons'
        # The frozen reference's family names are artwork-binding names; the
        # public enum uses MenuIcons/GameplayHud without changing ownership.
        require(frame['family'] in ('menuIcons', 'gameplayHud'), 'Unknown generic family')
        frames[index] = frame
        frame_metadata.append(dict(frameIndex=index, family='MenuIcons' if menu else 'GameplayHud',
                                   initializerIndex=frame['initializer'], initializerPointer=source(pointer),
                                   initializerSource=source(initializer), frameBase=raw[3], frameOffset=index - raw[3],
                                   frameProgram=None if menu else raw[9], tileAddend=raw[6], paletteAddend=raw[2],
                                   pointer=source(frame['pointer']), pieceSource=source(frame['pieceSource']),
                                   pieceCount=len(frame['pieces']), sourceBounds=bounds(frame['sourceBounds']),
                                   isEmpty=frame['isEmpty'], previewWidth=frame['previewWidth'], previewHeight=frame['previewHeight']))
    require(list(frames) == [0, 1, 3, 4, 6, 7, 8, 9, 10, 11], 'Frame domain/order differs')
    contexts = []
    for index, raster in enumerate(golden['rasters']):
        frame = frames[raster['frameIndex']]
        menu = frame['family'] == 'menuIcons'
        require((raster['character'] is None and raster['clothing'] is None) if menu
                else (type(raster['character']) is int and type(raster['clothing']) is int), 'Context palette ownership differs')
        palette = menu_palette if menu else palettes[(raster['character'], raster['clothing'])]
        tiles = menu_tiles if menu else hud_tiles
        oam = bytes.fromhex(frame['normalizedOamHex'])
        if frame['isEmpty']:
            pixels = bytes(4)
        else:
            vram = bytearray(16384)
            at = 0 if menu else 512
            vram[at:at + len(tiles)] = tiles
            plane = compose(oam, bytes(vram), palette)[0]
            pixels = b''.join(plane[y * 160 * 4:(y * 160 + raster['width']) * 4] for y in range(raster['height']))
        require(sha(pixels) == raster['rgbaSha256'] and len(pixels) == raster['width'] * raster['height'] * 4
                and sum(pixels[offset] != 0 for offset in range(3, len(pixels), 4)) == raster['opaquePixels'],
                'Independent cropped sprite pixels differ from the frozen fixture')
        require(sha(palette) == raster['paletteSha256'] and sha(tiles) == raster['tileUploadSha256'],
                'Context palette or tile upload differs')
        contexts.append(dict(index=index, frame=frame, raster=raster, palette=palette, tiles=tiles, oam=oam, pixels=pixels))
    metadata = dict(frames=frame_metadata, paletteContexts=palette_metadata,
                    sourceEvidence=[dict(role=role, source=source(by_role[role])) for role in EVIDENCE_ROLES],
                    menuCompressedSource=source(compressed), menuTransfer=source(by_role['menuTransfer']),
                    menuPalette=source(by_role['menuPalette']), hudTileSource=source(by_role['hudTileSource']),
                    hudTransfer=source(by_role['hudTransfer']), menuDecodedSha256=sha(menu_tiles))
    ordered_sources = sorted(golden['sources'], key=lambda row: (row['romOffset'], row['bytes']))
    return dict(catalog=metadata, contexts=contexts, rawSources=raw_sources,
                sources=[dict(source=source(row), path=source_name(row)) for row in ordered_sources])


def validate(output, expected, rom_path, selected):
    require(output.is_dir() and not output.is_symlink(), 'Expected a real export directory')
    chosen = expected['contexts'] if selected is None else [expected['contexts'][selected]]
    raw_files = dict(expected['rawSources'])
    kinds = {name: 'originalCartridgeRange' for name in raw_files}
    pngs = {}
    for item in chosen:
        prefix = f'context_{item["index"]:03d}'
        menu = item['frame']['family'] == 'menuIcons'
        for suffix, raw, kind in (('palette-rgb555.bin', item['palette'], 'fixedMenuPalette' if menu else 'composedHudPalette'),
                                  ('tile-upload.bin', item['tiles'], 'decodedMenuTileUpload' if menu else 'originalHudTileUpload'),
                                  ('normalized-oam.bin', item['oam'], 'isolatedPreviewOam')):
            raw_files[prefix + '/' + suffix] = raw
            kinds[prefix + '/' + suffix] = kind
        pngs[prefix + '/sprite.png'] = item
        kinds[prefix + '/sprite.png'] = 'emptyGeometryPreview' if item['frame']['isEmpty'] else 'normalizedSpritePreview'
    names = set(raw_files) | set(pngs) | {MANIFEST}
    members = list(output.rglob('*'))
    require(len(members) <= 2048 and all(not path.is_symlink()
            and not (getattr(path.lstat(), 'st_file_attributes', 0) & 0x400) for path in members), 'Export contains excess or linked members')
    require({path.relative_to(output).as_posix() for path in members if path.is_file()} == names,
            'Source/context artifact membership differs')
    allowed_directories = {'sources'} | {f'context_{item["index"]:03d}' for item in chosen}
    require({path.relative_to(output).as_posix() for path in members if path.is_dir()} == allowed_directories,
            'Unexpected export directory membership')
    files = {}
    total = 0
    for name in sorted(names):
        path = output / name
        require(path.stat().st_size <= MAX_BYTES - total, 'Export exceeds total byte bound')
        files[name] = path.read_bytes()
        total += len(files[name])
    for name, raw in raw_files.items():
        require(files[name] == raw, f'Exact original/generated source bytes differ: {name}')
    for name, item in pngs.items():
        with Image.open(io.BytesIO(files[name])) as image:
            require(image.format == 'PNG' and image.size == (item['raster']['width'], item['raster']['height']),
                    'PNG dimensions/format differ')
            require(image.convert('RGBA').tobytes() == item['pixels'], f'Independent RGBA pixels differ: {name}')
    manifest = json.loads(files[MANIFEST], object_pairs_hook=unique_object)
    require(set(manifest) == {'schemaVersion', 'titleId', 'inputName', 'romSha256', 'selectedContext', 'scope',
            'contextPolicy', 'previewPolicy', 'palettePolicy', 'visibilityPolicy', 'sourceContextCount', 'exportByteLimit',
            'catalog', 'sources', 'contexts', 'artifacts'}, 'Manifest schema fields differ')
    require(manifest['schemaVersion'] == 1 and manifest['titleId'] == 'thps2-gbc' and manifest['inputName'] == rom_path.name
            and manifest['romSha256'] == SHA256 and manifest['selectedContext'] == selected
            and manifest['sourceContextCount'] == 200 and manifest['exportByteLimit'] == MAX_BYTES, 'Manifest identity/bounds differ')
    require('runtime C402' in manifest['scope'] and 'outside' in manifest['scope']
            and 'null character/clothing' in manifest['contextPolicy'] and 'not a captured hardware frame' in manifest['contextPolicy']
            and 'transparent 1x1' in manifest['previewPolicy'] and 'clothing0..2' in manifest['palettePolicy']
            and 'No fourth clothing choice' in manifest['palettePolicy'] and 'initially have draw enable clear' in manifest['visibilityPolicy'],
            'Source/preview/visibility qualifications are missing')
    require(manifest['catalog'] == expected['catalog'] and manifest['sources'] == expected['sources'],
            'Full source/frame/palette ownership metadata differs')
    expected_contexts = []
    for item in chosen:
        frame, raster = item['frame'], item['raster']
        menu = frame['family'] == 'menuIcons'
        prefix = f'context_{item["index"]:03d}'
        expected_contexts.append(dict(index=item['index'], frameIndex=frame['frameIndex'],
                                      family='MenuIcons' if menu else 'GameplayHud', character=raster['character'], clothing=raster['clothing'],
                                      isEmpty=frame['isEmpty'], sourceBounds=bounds(frame['sourceBounds']),
                                      previewOamX=None if frame['isEmpty'] else 8 - frame['sourceBounds']['left'],
                                      previewOamY=None if frame['isEmpty'] else 16 - frame['sourceBounds']['top'],
                                      vramBank=0, vramAddress=0x8000 if menu else 0x8200, directory=prefix,
                                      width=raster['width'], height=raster['height'], paletteSha256=sha(item['palette']),
                                      tileUploadSha256=sha(item['tiles']), normalizedOamSha256=sha(item['oam']),
                                      rgbaSha256=sha(item['pixels']), pngSha256=sha(files[prefix + '/sprite.png'])))
    require(manifest['contexts'] == expected_contexts, 'Context selection/placement/pixel metadata differs')
    artifacts = manifest['artifacts']
    require(len(artifacts) == len(names) - 1 and len({row['path'] for row in artifacts}) == len(artifacts)
            and {row['path'] for row in artifacts} == names - {MANIFEST}, 'Artifact index membership differs')
    for row in artifacts:
        require(row == dict(path=row['path'], kind=kinds[row['path']], bytes=len(files[row['path']]), sha256=sha(files[row['path']])),
                'Artifact role/size/hash differs')
    return dict(matched=True, selectedContext=selected, contexts=len(chosen), sources=len(expected['sources']),
                files=len(names), bytes=total, rgbaPixels=sum(len(item['pixels']) // 4 for item in chosen),
                opaquePixels=sum(item['raster']['opaquePixels'] for item in chosen),
                originalSourceBytes=sum(len(raw) for raw in expected['rawSources'].values()),
                manifestSha256=sha(files[MANIFEST]), nativeFramebufferClaim=False)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--cli', type=Path)
    parser.add_argument('--expected-cli-sha256')
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--rom', type=Path, default=ROM)
    parser.add_argument('--reference-only', action='store_true')
    args = parser.parse_args()
    protected = {}

    def identity(path):
        stat = path.stat()
        return stat.st_size, stat.st_mtime_ns, sha(path.read_bytes())

    def read(path, limit=MAX_BYTES):
        path = path.resolve(strict=True)
        require(path.stat().st_size <= limit, 'Input exceeds its size bound')
        raw = path.read_bytes()
        protected[path] = identity(path)
        return raw

    root = args.output.resolve()
    require(root.is_relative_to((ROOT / 'TestOutput').resolve()) and not root.exists(), 'Use a fresh TestOutput directory')
    rom_path = args.rom.resolve(strict=True)
    rom = read(rom_path, 2097152)
    golden_raw = read(GOLDEN)
    require(sha(golden_raw) == GOLDEN_SHA and read(REFERENCE) == golden_raw, 'Frozen golden/reference identity differs')
    for name in ('thps2_oam_composition.py', 'thps2_sprites.py', 'thps12_graphics.py', 'make_thps2_generic_sprite_reference.py'):
        read(Path(__file__).parent / name)
    expected = reference(rom, json.loads(golden_raw, object_pairs_hook=unique_object))
    cli = None
    if not args.reference_only:
        require(args.cli is not None and args.expected_cli_sha256 is not None, 'Actual validation requires an immutable CLI and expected hash')
        cli = args.cli.resolve(strict=True)
        require(sha(read(cli, 32 * 1024 * 1024)) == args.expected_cli_sha256.lower(), 'CLI identity differs')
    root.mkdir(parents=True)
    (root / '.keep').write_text('Retain generic sprite actual export verification and independent source/pixel evidence.\n')
    results = []

    def invoke(label, context, destination):
        command = ['dotnet', str(cli), 'gbc-generic-sprites', str(rom_path), '--output', str(destination)]
        if context is not None:
            command.extend(['--context', str(context)])
        process = subprocess.run(command, capture_output=True, text=True, timeout=120,
                                 creationflags=subprocess.CREATE_NO_WINDOW if os.name == 'nt' else 0)
        (root / (label + '-stdout.txt')).write_text(process.stdout)
        (root / (label + '-stderr.txt')).write_text(process.stderr)
        return command, process

    if cli is not None:
        for label, context in (('all-contexts', None), ('hud-first', 0), ('hud-clothing2', 2),
                               ('empty-frame', 39), ('fixed-menu', 78), ('hud-last-clothing2', 199)):
            destination = root / label
            command, actual = invoke(label, context, destination)
            require(actual.returncode == 0, f'{label}: CLI failed: {actual.stdout} {actual.stderr}')
            checked = validate(destination, expected, rom_path, context)
            results.append(dict(name=label, command=command, exitCode=0, verification=checked))
        for label, context in (('negative-context-rejected', -1), ('excess-context-rejected', 200)):
            destination = root / label
            command, actual = invoke(label, context, destination)
            require(actual.returncode == 1 and not destination.exists(), 'Invalid context published partial output')
            results.append(dict(name=label, command=command, exitCode=1, noPartialExport=True))
        destination = root / 'alias-rejected'
        destination.mkdir()
        alias = destination / MANIFEST
        alias.write_bytes(rom)
        before = identity(alias)
        command, actual = invoke('alias-rejected', 78, destination)
        require(actual.returncode == 1 and identity(alias) == before and list(destination.iterdir()) == [alias],
                'Existing byte-identical source alias was modified')
        results.append(dict(name='alias-rejected', command=command, exitCode=1, preexistingDestinationUnchanged=True))
    for path, before in protected.items():
        require(identity(path) == before, 'An original input, reference, tool or immutable CLI changed')
    report = dict(schemaVersion=1, matched=True, referenceOnly=args.reference_only, originalsUnchanged=True,
                  scope='Independent ROM/source/helper fixture and Python CGB compositor. Potential isolated source-owned assets; no live visibility, native framebuffer or timing inference.',
                  romSha256=SHA256, goldenSha256=GOLDEN_SHA,
                  reference=dict(contexts=200, sourceRanges=102, sourceBytes=sum(len(raw) for raw in expected['rawSources'].values()),
                                 rgbaPixels=sum(len(item['pixels']) // 4 for item in expected['contexts']),
                                 opaquePixels=sum(item['raster']['opaquePixels'] for item in expected['contexts']),
                                 retainedOriginalCalls=10, retainedOriginalInstructions=2934, newOriginalCalls=0, nativeCalls=0),
                  runs=results, inputHashes={str(path): value[2] for path, value in protected.items()})
    write_report(root / 'verification.json', report, protected)
    print(json.dumps(dict(matched=True, reference=report['reference'],
                         successfulExports=sum(row['exitCode'] == 0 for row in results),
                         preservedRejections=sum(row['exitCode'] != 0 for row in results))))


if __name__ == '__main__':
    main()

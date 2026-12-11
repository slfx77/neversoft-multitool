"""Validate multi-title generic sprite exports from independent frozen fixtures.

The original 200-context THPS2 verifier and its artifacts remain unchanged.
This verifier adds four THPS1 effects and two THPS2 kind-1 widgets. It does not
execute original instructions, invoke an emulator, or use compiled pixels as
an oracle. Actual execution requires an explicitly pinned CLI and fresh output.
"""
from __future__ import annotations

import argparse
import io
import json
import os
from pathlib import Path
import subprocess

from PIL import Image

from thps1_sprites import ROM_PATH as THPS1_ROM, SHA256 as THPS1_SHA, assemble
from thps2_generic_art_audit import ROOT, ROM as THPS2_ROM, SHA256 as THPS2_SHA
from thps2_oam_composition import compose
from thps2_sprites import emit_object
from thps3_audio import require, sha
from validate_audio_events_export import unique_object, write_report
from validate_thps2_generic_sprites_cli import (
    GOLDEN as KIND0_GOLDEN, REFERENCE as KIND0_REFERENCE, GOLDEN_SHA as KIND0_SHA,
    reference as kind0_reference, source, source_name, bounds,
)

THPS1_GOLDEN = ROOT / 'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps1GenericSprites.json'
THPS1_REFERENCE = ROOT / 'TestOutput/gbc-thps1-generic-sprite-proof-02/proof.json'
THPS1_GOLDEN_SHA = '153c420740b2cfc8b21f7dd174edfe0e98060ea003c909952ea92a971117d079'
WIDGET_GOLDEN = ROOT / 'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps2Kind1Widgets.json'
WIDGET_REFERENCE = ROOT / 'TestOutput/gbc-thps2-kind1-widget-proof-01/proof.json'
WIDGET_SHA = 'ab242d7736b271289a881bbe8d04ed068b2863944417d7fbd9b809f8b22b0214'
MANIFEST = 'gbc-generic-sprites-manifest.json'
MAX_BYTES = 8 * 1024 * 1024
THPS1_EVIDENCE = (
    'controllerStateSelector', 'controllerTemplate4Creator', 'controllerFrame3CompletionGate', 'controllerEnable',
    'allocator', 'initializer', 'initializerPointer', 'initializer4', 'levelScriptSelector', 'levelScriptPointers',
    'commonSpriteTransfers', 'perLevelTransfers', 'perLevelTransferIds', 'finalUiTransfer', 'gameplayPaletteSetup',
    'paletteSelectionPairs', 'palette2Pointer', 'fixedPaletteCopy', 'fixedPalette4Through7', 'palette7', 'paletteRepack',
    'script13Pointer', 'script13', 'frameGroup0Pointer', 'frameGroup0SelectedPointers', 'cgbObjectHelper',
    'spriteTransfer5', 'spriteTransfer5Artwork', 'mapperSelectAndScratch', 'mapperSelectOnly',
    'level0SetupScript', 'level1SetupScript', 'level2SetupScript', 'level3SetupScript', 'level4SetupScript',
)
WIDGET_EVIDENCE = ('displayScript', 'palettePointer', 'palette', 'followingMapUpload', 'scriptStarter',
                   'widgetCreator', 'mapUploadAfterWidgets', 'initializer', 'drawHelper', 'kind1Root')


def physical_sources(rom, rows):
    """Independently validate and deduplicate exact physical ranges."""
    unique, roles = {}, {}
    for row in rows:
        at, size, bank = row['romOffset'], row['bytes'], row['bank']
        require(type(at) is int and type(size) is int and size > 0 and at >= 0
                and at + size <= len(rom) and at // 16384 == (at + size - 1) // 16384 == bank,
                'Source extent leaves its physical cartridge bank')
        require(row['address'] == (at if bank == 0 else 0x4000 + at % 16384), 'Source CPU address differs')
        raw = rom[at:at + size]
        require(raw.hex() == row['sourceHex'] and sha(raw) == row['sha256'], 'Frozen source bytes/hash differ')
        key = at, size
        if key in unique:
            require(source(unique[key]) == source(row), 'Conflicting physical source metadata')
        else:
            unique[key] = row
        for role in row['roles']:
            require(role not in roles or source(roles[role]) == source(row), 'Conflicting source role')
            roles[role] = row
    ordered = [unique[key] for key in sorted(unique)]
    return dict(sources=[dict(source=source(row), path=source_name(row)) for row in ordered],
                rawSources={source_name(row): bytes.fromhex(row['sourceHex']) for row in ordered}, roles=roles)


def normalized_oam(emitted):
    require(len(emitted) <= 160 and len(emitted) % 4 == 0, 'Invalid normalized piece extent')
    result = bytearray(bytes([240, 0, 0, 0]) * 40)
    result[:len(emitted)] = emitted
    return bytes(result)


def raster(oam, tiles, palette, destination, expected):
    require(len(oam) == 160 and len(palette) == 64 and destination >= 0x8000
            and destination + len(tiles) <= 0xA000, 'Asset inputs leave the source allocation')
    vram = bytearray(16384)
    at = destination - 0x8000
    vram[at:at + len(tiles)] = tiles
    plane = compose(oam, vram, palette)[0]
    width, height = expected['width'], expected['height']
    require(0 < width <= 160 and 0 < height <= 144, 'Source crop leaves the isolated plane')
    pixels = b''.join(plane[y * 640:y * 640 + width * 4] for y in range(height))
    require(sha(pixels) == expected['rgbaSha256']
            and sum(pixels[i] != 0 for i in range(3, len(pixels), 4)) == expected['opaquePixels'],
            'Independent raster differs from original/source fixture')
    if 'rgbaHex' in expected:
        require(pixels.hex() == expected['rgbaHex'], 'Independent full RGBA bytes differ')
    return pixels


def thps1_metadata(golden, sources):
    roles = sources['roles']
    frames = []
    for frame in golden['frames']:
        pieces = [dict(index=p['index'], sourceX=p['xOffset'], sourceY=p['yOffset'], storedTile=p['tileOffset'],
                       tile=p['finalTile'], attributes=p['finalAttributes'], tileSource=source(p['artworkSource']))
                  for p in frame['pieces']]
        frames.append(dict(group=frame['group'], frameIndex=frame['frameIndex'], initializerIndex=frame['initializerIndex'],
            frameBase=golden['initializer']['initialFrameBase'], frameOffset=frame['frameOffset'],
            tileAddend=golden['initializer']['initialTileBase'], paletteAddend=golden['initializer']['initialPaletteAdd'],
            pointer=source(frame['framePointer']), pieceSource=source(frame['pieceSource']), pieces=pieces,
            sourceBounds=bounds(frame['sourceBounds']), retainedNativeObservationCount=frame['nativeObservationCount'],
            pieceCount=len(pieces), previewOamX=frame['objectAnchor']['x'], previewOamY=frame['objectAnchor']['y'],
            previewWidth=frame['sourceBounds']['width'], previewHeight=frame['sourceBounds']['height']))
    commands = []
    for row in golden['frameProgram']['commandRecords']:
        raw = bytes.fromhex(row['hex'])
        require(len(raw) in (1, 2) and raw[0] == row['opcode'], 'Frame-program command source differs')
        commands.append(dict(address=row['address'], opcode=row['opcode'], operand=raw[1] if len(raw) == 2 else None,
                             name=row['name']))
    setups = [dict(level=row['level'], script=source(row['script']), orderedTransfers=row['orderedTransfers'],
                   finalTileOwner=row['finalTileOwner'], objPaletteSelector=row['objPaletteSelector'])
              for row in golden['setupContexts']]
    return dict(romSha256=THPS1_SHA, frames=frames, sources=[row['source'] for row in sources['sources']],
                sourceEvidence=[dict(role=role, source=source(roles[role])) for role in THPS1_EVIDENCE],
                setupContexts=setups, frameProgramCommands=commands,
                initializerPointer=source(golden['initializer']['pointer']), initializerSource=source(golden['initializer']['source']),
                frameProgramPointer=source(golden['frameProgram']['pointer']), frameProgramSource=source(roles['script13']),
                tileTransfer=source(golden['tileTransfer']), tileSource=source(golden['tileArtwork']),
                paletteSource=source(roles['palette7']))


def widget_metadata(golden, sources):
    frames = []
    for frame in golden['records']:
        raw = bytes.fromhex(frame['initializerSource']['sourceHex'])
        piece_raw = bytes.fromhex(frame['frame']['sourceHex'])
        pieces = [dict(index=index, sourceX=p['sourceX'], sourceY=p['sourceY'], storedTile=piece_raw[3 + index * 5],
                       tile=p['tile'], attributes=p['attributes'], tileSource=source(p['tileSource']))
                  for index, p in enumerate(frame['pieces'])]
        frames.append(dict(kind=frame['kind'], frameIndex=frame['frameIndex'], initializerIndex=frame['initializer'],
            initializerPointer=source(frame['initializerPointer']), initializerSource=source(frame['initializerSource']),
            initial=dict(objectAddress=frame['objectAddress'], objectX=frame['objectX'], objectY=frame['objectY'],
                         status=raw[0], flags=raw[1], frameBase=raw[3], frameOffset=raw[4], objectDrawEnabled=bool(raw[0] & 64)),
            tileAddend=frame['tileAddend'], paletteAddend=frame['paletteAddend'], pointer=source(frame['pointer']),
            pieceSource=source(frame['frame']), pieces=pieces, transferIndex=frame['transferIndex'],
            transfer=source(frame['transfer']), tileUpload=source(frame['tileUpload']),
            destinationBank=frame['destinationBank'], destinationAddress=frame['destinationAddress'],
            sourceBounds=bounds(frame['bounds']), previewOamX=frame['previewOamOrigin']['x'], previewOamY=frame['previewOamOrigin']['y']))
    roles = sources['roles']
    return dict(romSha256=THPS2_SHA, frames=frames, sources=[row['source'] for row in sources['sources']],
                sourceEvidence=[dict(role=role, source=source(roles[role])) for role in WIDGET_EVIDENCE],
                palette=source(roles['palette']), palettePointer=source(roles['palettePointer']))


def thps1_reference(rom, golden):
    require(len(rom) == 1048576 and sha(rom) == golden['romSha256'] == THPS1_SHA,
            'Unknown THPS1 generic cartridge identity')
    require([f['frameIndex'] for f in golden['frames']] == [7, 8, 9, 10], 'THPS1 source frame order differs')
    sources = physical_sources(rom, golden['sources'])
    require(len(sources['sources']) == 53, 'THPS1 source ownership count differs')
    tiles = bytes.fromhex(golden['tileArtwork']['sourceHex'])
    descriptor = bytes.fromhex(golden['tileTransfer']['sourceHex'])
    require(descriptor == bytes.fromhex('14112045c084') and len(tiles) == 320,
            'THPS1 complete artwork upload differs')
    raw_palette = bytes.fromhex(sources['roles']['palette7']['sourceHex'])
    require(raw_palette.hex() == golden['palette7RawHex'] == golden['palette7EffectiveHex'],
            'THPS1 fixed full-brightness palette expression differs')
    palette = bytes(56) + raw_palette
    initializer = bytes.fromhex(golden['initializer']['hex'])
    require(initializer == bytes.fromhex('8000070700004c010d0000'), 'THPS1 source initializer differs')
    contexts = []
    for index, (frame, call, expected) in enumerate(zip(golden['frames'], golden['originalCalls'], golden['rasters'])):
        frame_index = frame['frameIndex']
        require(frame['group'] == call['group'] == expected['group'] == 0
                and frame_index == call['frameIndex'] == expected['frameIndex'], 'THPS1 group/frame ownership differs')
        obj = bytes.fromhex(call['objectHex'])
        require(len(obj) == 35 and obj[:5] == bytes([192, 0, 7, 7, index])
                and obj[7] == 16 - frame['sourceBounds']['top'] and obj[10] == 8 - frame['sourceBounds']['left']
                and obj[13:16] == initializer[6:9], 'THPS1 normalized helper inputs differ')
        pieces, _ = assemble(rom, obj)
        emitted = b''.join(pieces)
        require(emitted.hex() == call['independentEmittedHex']
                and bytes.fromhex(call['originalOamHex'])[:len(emitted)] == emitted,
                'THPS1 independent emitter differs from original helper output')
        oam = normalized_oam(emitted)
        require(oam.hex() == frame['normalizedOamHex'] and call['returnedCapacity'] == 40 - len(pieces),
                'THPS1 normalized tail/capacity differs')
        require(frame['nativeObservationCount'] == (6 if frame_index == 8 else 0)
                and expected['nativeObservationCount'] == frame['nativeObservationCount'],
                'THPS1 native observations assigned to an unobserved frame')
        pixels = raster(oam, tiles, palette, 0x84C0, expected)
        contexts.append(dict(index=index, nativeGroup=0, nativeKind=None, family='SourceEffect',
            frame=frame, raster=expected, palette=palette, tiles=tiles, oam=oam, pixels=pixels,
            frameIndex=frame_index, character=None, clothing=None, isEmpty=False,
            sourceBounds=bounds(frame['sourceBounds']), previewOamX=frame['objectAnchor']['x'],
            previewOamY=frame['objectAnchor']['y'], vramBank=0, vramAddress=0x84C0,
            paletteKind='fixedEffectPalette', tileKind='originalEffectTileUpload'))
    require(len(contexts) == 4 and sum(len(c['pixels']) // 4 for c in contexts) == 1280,
            'THPS1 context domain differs')
    return dict(titleId='thps1-gbc', romSha256=THPS1_SHA, contexts=contexts,
                catalog=thps1_metadata(golden, sources),
                policyFragments=dict(
                    scope=('group-0 effect frames7..10', 'initializer4 and script13', 'outside'),
                    contextPolicy=('Contexts0..3', 'null character/clothing', 'NativeGroup'),
                    previewPolicy=('OAM (8-left, 16-top)', 'frame 8 only', 'frames 7, 9 and 10', 'without native framebuffer claims'),
                    palettePolicy=('Only palette 7 is source-owned', 'other slots zero', 'not a complete game palette'),
                    visibilityPolicy=('draw enable clear', 'toggles visibility', 'controller timing remain external')),
                **sources)


def widget_reference(rom, golden):
    require(sha(rom) == golden['romSha256'] == THPS2_SHA, 'Unknown THPS2 widget cartridge')
    require([r['frameIndex'] for r in golden['records']] == [40, 39] and golden['paletteIndex'] == 22,
            'Widget kind/frame/palette selection differs')
    sources = physical_sources(rom, golden['sources'])
    require(len(sources['sources']) == 25, 'Widget source ownership count differs')
    palette = bytes.fromhex(golden['paletteHex'])
    require(palette == bytes.fromhex(sources['roles']['palette']['sourceHex']), 'Widget palette bytes differ')
    contexts = []
    for offset, (frame, call, expected) in enumerate(zip(golden['records'], golden['originalCalls'], golden['rasters'])):
        require(frame['kind'] == call['kind'] == expected['kind'] == 1
                and frame['frameIndex'] == call['frameIndex'] == expected['frameIndex'], 'Widget identity differs')
        obj = bytes.fromhex(call['normalizedInputObjectHex'])
        initial = bytes.fromhex(frame['initializerSource']['sourceHex'])
        require(len(obj) == 39 and obj[:5] == initial[:5] and obj[8:10] == bytes([16, 0])
                and obj[13:15] == bytes([8, 0]) and obj[17] == initial[6], 'Widget normalized helper fields differ')
        emitted, _ = emit_object(rom, obj, False, bytes(8192))
        oam = normalized_oam(emitted)
        require(emitted.hex() == call['independentEmittedHex']
                and oam.hex() == frame['normalizedOamHex'] == call['normalizedOamHex'],
                'Widget independent normalized helper output differs')
        tiles = bytes.fromhex(frame['tileUpload']['sourceHex'])
        require(tiles.hex() == frame['tileUploadHex'], 'Widget complete upload differs')
        for piece in frame['pieces']:
            require(piece['tileSource']['romOffset'] == frame['tileUpload']['romOffset']
                    + 0x8000 + (piece['tile'] & 254) * 16 - frame['destinationAddress'],
                    'Widget consumed subrange leaves the original upload')
        pixels = raster(oam, tiles, palette, frame['destinationAddress'], expected)
        contexts.append(dict(index=200 + offset, nativeGroup=None, nativeKind=1, family='MenuWidgets',
            frame=frame, raster=expected, palette=palette, tiles=tiles, oam=oam, pixels=pixels,
            frameIndex=frame['frameIndex'], character=None, clothing=None, isEmpty=False,
            sourceBounds=bounds(frame['bounds']), previewOamX=8, previewOamY=16,
            vramBank=0, vramAddress=frame['destinationAddress'],
            paletteKind='fixedWidgetPalette', tileKind='originalWidgetTileUpload'))
    return dict(contexts=contexts, catalog=widget_metadata(golden, sources), **sources)


def thps2_reference(rom, golden, widgets):
    expected = kind0_reference(rom, golden)
    for item in expected['contexts']:
        frame, result = item['frame'], item['raster']
        menu = frame['family'] == 'menuIcons'
        item.update(nativeGroup=None, nativeKind=0, family='MenuIcons' if menu else 'GameplayHud',
            frameIndex=frame['frameIndex'], character=result['character'], clothing=result['clothing'],
            isEmpty=frame['isEmpty'], sourceBounds=bounds(frame['sourceBounds']),
            previewOamX=None if frame['isEmpty'] else 8 - frame['sourceBounds']['left'],
            previewOamY=None if frame['isEmpty'] else 16 - frame['sourceBounds']['top'],
            vramBank=0, vramAddress=0x8000 if menu else 0x8200,
            paletteKind='fixedMenuPalette' if menu else 'composedHudPalette',
            tileKind='decodedMenuTileUpload' if menu else 'originalHudTileUpload')
    pair = widget_reference(rom, widgets)
    expected['contexts'].extend(pair['contexts'])
    expected['catalog']['widgets'] = pair['catalog']
    expected.update(physical_sources(rom, golden['sources'] + widgets['sources']))
    expected.update(titleId='thps2-gbc', romSha256=THPS2_SHA)
    expected['policyFragments'] = dict(
        scope=('kind-0 frames', 'kind-1 widgets', 'runtime C402 text', 'outside'),
        contextPolicy=('Contexts0..199 retain', 'Contexts200/201 append kind1 frames40/39', 'NativeKind', 'null character/clothing'),
        previewPolicy=('OAM(8-left,16-top)', 'transparent 1x1', 'do not imply a captured framebuffer'),
        palettePolicy=('clothing0..2', 'No fourth clothing choice', 'fixed OBJ palette22', 'no current fade state'),
        visibilityPolicy=('initially have draw enable clear', 'Global renderer enables', 'zero filler', 'not captured full post-initializer objects'))
    require(len(expected['contexts']) == 202, 'THPS2 appended context domain differs')
    return expected


def validate(output, expected, rom_path, selected):
    require(output.is_dir() and not output.is_symlink(), 'Expected a real export directory')
    chosen = expected['contexts'] if selected is None else [expected['contexts'][selected]]
    raw_files = dict(expected['rawSources'])
    kinds = {name: 'originalCartridgeRange' for name in raw_files}
    pngs = {}
    for item in chosen:
        prefix = f'context_{item["index"]:03d}'
        for suffix, raw, kind in (('palette-rgb555.bin', item['palette'], item['paletteKind']),
                                  ('tile-upload.bin', item['tiles'], item['tileKind']),
                                  ('normalized-oam.bin', item['oam'], 'isolatedPreviewOam')):
            raw_files[prefix + '/' + suffix] = raw
            kinds[prefix + '/' + suffix] = kind
        pngs[prefix + '/sprite.png'] = item
        kinds[prefix + '/sprite.png'] = 'emptyGeometryPreview' if item['isEmpty'] else 'normalizedSpritePreview'
    names = set(raw_files) | set(pngs) | {MANIFEST}
    members = list(output.rglob('*'))
    require(len(members) <= 2048 and all(not path.is_symlink()
            and not (getattr(path.lstat(), 'st_file_attributes', 0) & 0x400) for path in members),
            'Export contains excess or linked members')
    require({path.relative_to(output).as_posix() for path in members if path.is_file()} == names,
            'Source/context artifact membership differs')
    directories = {'sources'} | {f'context_{item["index"]:03d}' for item in chosen}
    require({path.relative_to(output).as_posix() for path in members if path.is_dir()} == directories,
            'Unexpected export directory membership')
    files, total = {}, 0
    for name in sorted(names):
        path = output / name
        require(path.stat().st_size <= MAX_BYTES - total, 'Export exceeds total byte bound')
        files[name] = path.read_bytes()
        total += len(files[name])
    for name, raw in raw_files.items():
        require(files[name] == raw, f'Exact original/generated bytes differ: {name}')
    for name, item in pngs.items():
        with Image.open(io.BytesIO(files[name])) as image:
            require(image.format == 'PNG' and image.size == (item['raster']['width'], item['raster']['height']),
                    'PNG dimensions or format differ')
            require(image.convert('RGBA').tobytes() == item['pixels'], f'Independent RGBA pixels differ: {name}')
    manifest = json.loads(files[MANIFEST], object_pairs_hook=unique_object)
    require(set(manifest) == {'schemaVersion', 'titleId', 'inputName', 'romSha256', 'selectedContext', 'scope',
            'contextPolicy', 'previewPolicy', 'palettePolicy', 'visibilityPolicy', 'sourceContextCount', 'exportByteLimit',
            'catalog', 'sources', 'contexts', 'artifacts'}, 'Manifest schema fields differ')
    require(manifest['schemaVersion'] == 1 and manifest['titleId'] == expected['titleId']
            and manifest['inputName'] == rom_path.name and manifest['romSha256'] == expected['romSha256']
            and manifest['selectedContext'] == selected and manifest['sourceContextCount'] == len(expected['contexts'])
            and manifest['exportByteLimit'] == MAX_BYTES, 'Manifest identity or bounds differ')
    require(manifest['catalog'] == expected['catalog'] and manifest['sources'] == expected['sources'],
            'Full source/frame/palette ownership metadata differs')
    for key, fragments in expected['policyFragments'].items():
        require(all(fragment in manifest[key] for fragment in fragments), f'Missing {key} evidence qualification')
    context_fields = ('index', 'frameIndex', 'nativeGroup', 'nativeKind', 'family', 'character', 'clothing',
                      'isEmpty', 'sourceBounds', 'previewOamX', 'previewOamY', 'vramBank', 'vramAddress')
    expected_contexts = []
    for item in chosen:
        prefix = f'context_{item["index"]:03d}'
        row = {key: item[key] for key in context_fields}
        row.update(directory=prefix, width=item['raster']['width'], height=item['raster']['height'],
                   paletteSha256=sha(item['palette']), tileUploadSha256=sha(item['tiles']),
                   normalizedOamSha256=sha(item['oam']), rgbaSha256=sha(item['pixels']),
                   pngSha256=sha(files[prefix + '/sprite.png']))
        expected_contexts.append(row)
    require(manifest['contexts'] == expected_contexts, 'Context group/kind/selection/placement/pixel metadata differs')
    artifacts = manifest['artifacts']
    require(len(artifacts) == len(names) - 1 and len({row['path'] for row in artifacts}) == len(artifacts)
            and {row['path'] for row in artifacts} == names - {MANIFEST}, 'Artifact index membership differs')
    for row in artifacts:
        require(row == dict(path=row['path'], kind=kinds[row['path']], bytes=len(files[row['path']]), sha256=sha(files[row['path']])),
                'Artifact role, size or hash differs')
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
    parser.add_argument('--thps1-rom', type=Path, default=THPS1_ROM)
    parser.add_argument('--thps2-rom', type=Path, default=THPS2_ROM)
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
    rom_paths = {1: args.thps1_rom.resolve(strict=True), 2: args.thps2_rom.resolve(strict=True)}
    roms = {title: read(path, 2 * 1024 * 1024) for title, path in rom_paths.items()}
    goldens = []
    for golden, reference, digest in ((THPS1_GOLDEN, THPS1_REFERENCE, THPS1_GOLDEN_SHA),
                                       (KIND0_GOLDEN, KIND0_REFERENCE, KIND0_SHA),
                                       (WIDGET_GOLDEN, WIDGET_REFERENCE, WIDGET_SHA)):
        raw = read(golden)
        require(sha(raw) == digest and read(reference) == raw, 'Frozen golden/reference identity differs')
        goldens.append(json.loads(raw, object_pairs_hook=unique_object))
    for name in ('validate_gbc_generic_sprites_cli.py', 'validate_thps2_generic_sprites_cli.py',
                 'thps1_sprites.py', 'thps2_sprites.py', 'thps2_oam_composition.py', 'thps12_graphics.py',
                 'make_thps1_generic_sprite_reference.py', 'make_thps2_generic_sprite_reference.py',
                 'make_thps2_kind1_widget_reference.py'):
        read(Path(__file__).parent / name)
    expected = {1: thps1_reference(roms[1], goldens[0]), 2: thps2_reference(roms[2], goldens[1], goldens[2])}
    cli = None
    if not args.reference_only:
        require(args.cli is not None and args.expected_cli_sha256 is not None,
                'Actual validation requires an immutable CLI and expected hash')
        cli = args.cli.resolve(strict=True)
        require(sha(read(cli, 32 * 1024 * 1024)) == args.expected_cli_sha256.lower(), 'CLI identity differs')
    root.mkdir(parents=True)
    (root / '.keep').write_text('Retain multi-title generic sprite export verification and independent source/pixel evidence.\n')
    results = []

    def invoke(title, label, context, destination):
        command = ['dotnet', str(cli), 'gbc-generic-sprites', str(rom_paths[title]), '--output', str(destination)]
        if context is not None:
            command.extend(['--context', str(context)])
        process = subprocess.run(command, capture_output=True, text=True, timeout=120,
                                 creationflags=subprocess.CREATE_NO_WINDOW if os.name == 'nt' else 0)
        (root / (label + '-stdout.txt')).write_text(process.stdout)
        (root / (label + '-stderr.txt')).write_text(process.stderr)
        return command, process

    if cli is not None:
        cases = {1: (('all-contexts', None), ('source-first', 0), ('observed-frame8', 1), ('source-largest', 3)),
                 2: (('all-contexts', None), ('hud-first', 0), ('hud-clothing2', 2), ('empty-frame', 39),
                     ('fixed-menu', 78), ('hud-last-clothing2', 199), ('widget-frame40', 200), ('widget-frame39', 201))}
        for title, rows in cases.items():
            for short_name, selected in rows:
                name = f'thps{title}-{short_name}'
                destination = root / name
                command, actual = invoke(title, name, selected, destination)
                require(actual.returncode == 0, f'{name}: CLI failed: {actual.stdout} {actual.stderr}')
                checked = validate(destination, expected[title], rom_paths[title], selected)
                results.append(dict(name=name, titleId=expected[title]['titleId'], command=command, exitCode=0, verification=checked))
            for short_name, selected in (('negative-context-rejected', -1),
                                          ('excess-context-rejected', len(expected[title]['contexts']))):
                name = f'thps{title}-{short_name}'
                destination = root / name
                command, actual = invoke(title, name, selected, destination)
                require(actual.returncode == 1 and not destination.exists(), 'Invalid context published partial output')
                results.append(dict(name=name, titleId=expected[title]['titleId'], command=command, exitCode=1, noPartialExport=True))
            name = f'thps{title}-alias-rejected'
            destination = root / name
            destination.mkdir()
            alias = destination / MANIFEST
            alias.write_bytes(roms[title])
            before = identity(alias)
            command, actual = invoke(title, name, 1 if title == 1 else 200, destination)
            require(actual.returncode == 1 and identity(alias) == before and list(destination.iterdir()) == [alias],
                    'Existing byte-identical source alias was modified')
            results.append(dict(name=name, titleId=expected[title]['titleId'], command=command,
                                exitCode=1, preexistingDestinationUnchanged=True))
    for path, before in protected.items():
        require(identity(path) == before, 'An original input, frozen reference, tool or immutable CLI changed')
    reference = {}
    for title, value in expected.items():
        reference[value['titleId']] = dict(contexts=len(value['contexts']), sourceRanges=len(value['sources']),
            sourceBytes=sum(len(raw) for raw in value['rawSources'].values()),
            rgbaPixels=sum(len(item['pixels']) // 4 for item in value['contexts']),
            opaquePixels=sum(item['raster']['opaquePixels'] for item in value['contexts']),
            retainedOriginalCalls=5 if title == 1 else 12, retainedOriginalInstructions=754 if title == 1 else 3255,
            retainedNativeFrame8Contexts=6 if title == 1 else 0, newOriginalCalls=0, newNativeCalls=0)
    report = dict(schemaVersion=1, matched=True, referenceOnly=args.reference_only, originalsUnchanged=True,
        scope='Independent cartridge/source/helper fixtures and Python CGB composition. THPS1 retained native observations apply only to frame8; all exports are isolated source-owned assets without live visibility, timing or native framebuffer inference.',
        reference=reference, runs=results, inputHashes={str(path): value[2] for path, value in protected.items()})
    write_report(root / 'verification.json', report, protected)
    print(json.dumps(dict(matched=True, reference=reference,
                         successfulExports=sum(row['exitCode'] == 0 for row in results),
                         preservedRejections=sum(row['exitCode'] != 0 for row in results))))


if __name__ == '__main__':
    main()

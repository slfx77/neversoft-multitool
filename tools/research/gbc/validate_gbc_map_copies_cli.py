"""Verify actual map-copy exports against original instructions and independent raster hashes.

Runs all21 contexts and two selected exports. Original34DA executes for every
exported step; this does not run a native game, task scheduler or LCD clock.
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path
import struct
import subprocess
import sys
import time

from PIL import Image

from thps3_map_copy import BINDINGS, catalog, initial_state, model, original, ROM, ROOT, SHA, sha
from thps3_levels import compressed, dictionary, pointer, u16

GOLDEN = ROOT / 'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps3MapCopy.json'
GOLDEN_SHA = '9d7e8add1ea3858b7796ee38e65faec8e1f835211622777b81ebf81fb600c1a7'


def identity(path):
    raw = path.read_bytes()
    return dict(path=str(path.resolve()), bytes=len(raw), sha256=sha(raw), mtimeNs=path.stat().st_mtime_ns)


def maps(wram, count):
    low = wram[0x2000:0x3000] + wram[0x4000:0x5000]
    high = wram[0x3000:0x4000] + wram[0x5000:0x6000]
    visual = [a | b << 8 for a, b in zip(low[:count], high[:count], strict=True)]
    return struct.pack(f'<{count}H', *visual), wram[0x6000:0x8000][:count]


def actions(events):
    result = []
    for row in events:
        if row[0] == 'bank':
            kind, pc, address, value = row
            bank = value
            name = 'SelectWramBank'
        else:
            kind, pc, bank, address, value = row
            name = 'ReadMapByte' if kind == 'read' else 'WriteMapByte'
        result.append(dict(kind=name, instructionAddress=pc, bank=bank, address=address, value=value))
    return result


def verify(output, selected, rom, golden):
    manifest_path = output / 'gbc-map-copies-manifest.json'
    assert manifest_path.stat().st_size < 32 * 1024 * 1024
    manifest = json.loads(manifest_path.read_text(encoding='utf-8'))
    assert manifest['schemaVersion'] == 1 and manifest['titleId'] == 'thps3-gbc'
    assert manifest['romSha256'] == sha(rom) == SHA and manifest['selectedContext'] == selected
    assert 'isolated' in manifest['scope'] and 'scheduler' in manifest['scope']
    assert 'source projection' in manifest['statePolicy'] and 'zero' in manifest['statePolicy']
    assert manifest['exportByteLimit'] == 32 * 1024 * 1024
    indices = list(range(21)) if selected is None else [selected]
    assert [row['index'] for row in manifest['contexts']] == indices
    inventory = {row['path']: row for row in manifest['artifacts']}
    assert len(inventory) == len(manifest['artifacts'])
    used_files = set()
    total_bytes = manifest_path.stat().st_size

    def file(name, kind, expected=None):
        nonlocal total_bytes
        assert name not in used_files
        used_files.add(name)
        meta = inventory[name]
        path = (output / name).resolve()
        assert path.is_relative_to(output.resolve())
        assert path.stat().st_size == meta['bytes'] <= 32 * 1024 * 1024
        raw = path.read_bytes()
        assert meta['kind'] == kind and sha(raw) == meta['sha256']
        if expected is not None:
            assert raw == expected, name
        total_bytes += len(raw)
        assert total_bytes <= manifest['exportByteLimit']
        return raw

    source_by_range = {}
    for source in manifest['sources']:
        offset, size = source['romOffset'], source['bytes']
        key = offset, size
        assert key not in source_by_range
        source_by_range[key] = source
        assert offset == (source['address'] if source['bank'] == 0
                          else source['bank'] * 16384 + source['address'] - 0x4000)
        assert 0 <= offset < offset + size <= len(rom)
        assert offset // 16384 == (offset + size - 1) // 16384
        raw = rom[offset:offset + size]
        assert sha(raw) == source['sha256']
        name = f"sources/rom-{source['bank']:02x}-{source['address']:04x}-{size}.bin"
        assert source['path'] == name
        file(name, 'originalCartridgeRange', raw)

    used_sources = set()

    def source(value, offset=None, size=None):
        key = value['romOffset'], value['bytes']
        actual = source_by_range[key]
        for field in ('bank', 'address', 'romOffset', 'bytes', 'sha256'):
            assert value[field] == actual[field], field
        if 'path' in value:
            assert value['path'] == actual['path']
        if offset is not None:
            assert key[0] == offset
        if size is not None:
            assert key[1] == size
        used_sources.add(key)
        return rom[key[0]:sum(key)]

    def walk(value):
        if isinstance(value, dict):
            if {'bank', 'address', 'romOffset', 'bytes', 'sha256'} <= value.keys():
                source(value)
            else:
                for child in value.values():
                    walk(child)
        elif isinstance(value, list):
            for child in value:
                walk(child)

    for field in ('sourceEvidence', 'descriptors', 'generatedProgram', 'generatedDescriptors',
                  'collisionMasks', 'collisionDiagnosticPalette', 'levelOwners'):
        walk(manifest[field])
    assert used_sources == set(source_by_range), 'Unreferenced exported source'
    entries = catalog(rom)
    assert len(manifest['descriptors']) == 20
    for actual, expected in zip(manifest['descriptors'], entries, strict=True):
        for field in ('index', 'rawHex', 'widthByte', 'heightByte', 'sourceX', 'sourceY', 'destinationX', 'destinationY'):
            assert actual[field] == expected[field], field
        assert actual['levelIndex'] == expected['levels'][0]
        source(actual['source'], expected['source']['romOffset'], 10)
        caller = expected['literalCallers'][0]
        task = actual['taskBinding']
        assert (task['levelIndex'], task['kind'], task['entry'], task['taskParameterB']) == (
            actual['levelIndex'], caller['taskKind'], caller['taskEntry'], 2)
        assert source(task['pointer'], 0x2C16 + actual['levelIndex'] * 3, 3) == bytes([3]) + struct.pack('<H', task['entry'])
        source(actual['selector'], caller['selector']['romOffset'], caller['selector']['bytes'])
        if 'triggerAlias' in expected:
            alias, reference = actual['triggerAlias'], expected['triggerAlias']
            assert alias['mask'] == reference['mask'] and alias['descriptorOffsetWithinRecord'] == 10
            assert source(alias['source'], reference['source']['romOffset'], 20)[10:] == bytes.fromhex(actual['rawHex'])
            assert source(alias['gate']).hex() == reference['gate']
            assert source(alias['conditionalCopyCall'], 0x8000 + reference['conditionalCopyCall'], 3) == b'\xcd\xda\x34'
        else:
            assert actual['triggerAlias'] is None
    program = manifest['generatedProgram']
    assert (program['levelIndex'], program['descriptorAddress'], program['count'], program['schedulerResumeAddress']) == (2, 0xC9D2, 53, 0x4258)
    source(program['producer'], 0x8000 + 0x4222)
    assert source(program['copyCall'], 0x8000 + 0x424E, 3) == b'\xcd\xda\x34'
    assert source(program['schedulerCall'], 0x8000 + 0x4255, 3) == b'\xcd\x1a\x14'
    assert len(manifest['generatedDescriptors']) == 53
    for ordinal, (actual, expected) in enumerate(zip(manifest['generatedDescriptors'], golden['dynamicProducer']['calls'], strict=True)):
        assert actual['ordinal'] == ordinal and actual['levelIndex'] == 2 and actual['descriptorAddress'] == 0xC9D2
        assert actual['rawHex'] == expected['descriptorHex']
        assert actual['producerSource'] == program['producer']
    source(manifest['collisionMasks'], 0x3AB4, 992)
    source(manifest['collisionDiagnosticPalette'], 0x35BD, 64)
    expected_levels = sorted({2 if i == 20 else entries[i]['levels'][0] for i in indices})
    assert [row['metadata']['index'] for row in manifest['levelOwners']] == expected_levels
    for owner in manifest['levelOwners']:
        level = owner['metadata']
        index = level['index']
        at = 0x3610 + index * 40
        assert source(owner['descriptor'], at, 40).hex() == level['descriptorHex']
        assert level['descriptorOffset'] == at
        width, height = u16(rom, at + 4), u16(rom, at + 2)
        assert (level['widthMetatiles'], level['heightMetatiles'], level['tileCount']) == (width, height, u16(rom, at))
        visual_raw, collision = maps(initial_state(rom, index), width * height)
        visual = [value[0] & 0x7FF for value in struct.iter_unpack('<H', visual_raw)]
        for field, values, offset in (('visualDictionary', visual, at + 33), ('collisionDictionary', collision, at + 36)):
            meta, raw = dictionary(rom, offset, values)
            assert source(owner[field], meta['romOffset'], len(raw)) == raw
            assert level[field]['referencedPrefixRecords'] == meta['referencedPrefixRecords']
        palette, raw = pointer(rom, at + 6, 64)
        assert source(owner['palette'], palette['romOffset'], 64) == raw
        assert source(owner['name']).decode('ascii') == level['name'] + '\0'
        source(owner['setup'], level['setup']['romOffset'], level['setup']['bytes'])
        assert len(owner['streams']) == len(level['streams']) == 8
        for slot, (stream, metadata) in enumerate(zip(owner['streams'], level['streams'], strict=True)):
            reference, decoded, _ = compressed(rom, at + 9 + slot * 3)
            assert stream['slot'] == metadata['slot'] == slot
            source(stream['source'], reference['romOffset'], reference['bytes'])
            assert metadata['storedSha256'] == reference['sha256']
            assert metadata['decodedSha256'] == sha(decoded) and metadata['decodedBytes'] == len(decoded)

    total_cells = total_instructions = total_actions = total_pixels = total_steps = 0
    for context in manifest['contexts']:
        index = context['index']
        generated = index == 20
        level = 2 if generated else entries[index]['levels'][0]
        reference = golden['resultingAuthoredRasters'][index]
        assert context['levelIndex'] == level == reference['level']
        assert context['kind'] == ('generatedDescriptorSequence' if generated else 'authoredDescriptor')
        width, height = reference['widthMetatiles'], reference['heightMetatiles']
        assert (context['widthMetatiles'], context['heightMetatiles']) == (width, height)
        prefix = f'context_{index:02d}'
        assert context['directory'] == prefix
        initial = initial_state(rom, level)
        assert context['initialWramSha256'] == sha(initial)
        file(prefix + '/initial-wram.bin', 'authoredMapProjection', initial)
        initial_visual, initial_collision = maps(initial, width * height)
        file(prefix + '/initial-visual-map-u16le.bin', 'initialLogicalVisualMap', initial_visual)
        file(prefix + '/initial-collision-map-u8.bin', 'initialLogicalCollisionMap', initial_collision)
        descriptor_rows = golden['dynamicProducer']['calls'] if generated else [dict(descriptorHex=entries[index]['rawHex'])]
        assert len(context['steps']) == len(descriptor_rows)
        state = initial
        descriptor_bytes = bytearray()
        for ordinal, (step, descriptor_row) in enumerate(zip(context['steps'], descriptor_rows, strict=True)):
            raw = bytes.fromhex(descriptor_row['descriptorHex'])
            address = 0xC9D2 if generated else entries[index]['source']['cpuAddress']
            descriptor_bytes.extend(raw)
            if generated:
                state = state[:0x9D2] + raw + state[0x9DC:]
            assert (step['ordinal'], step['descriptorAddress'], step['descriptorHex'], step['installsGeneratedDescriptor']) == (ordinal, address, raw.hex(), generated)
            assert step['beforeWramSha256'] == sha(state)
            expected_state, events, cells, registers = model(state, raw, address)
            cpu = original(rom, state, address)
            assert cpu.snapshot() == expected_state and cpu.events == events and cpu.registers() == registers
            assert step['afterWramSha256'] == sha(expected_state)
            assert step['cellCount'] == len(cells) and step['actions'] == actions(events)
            assert step['returnedRegisters'] == {key.lower(): value for key, value in registers.items()}
            assert (step['initialWramBank'], step['finalWramBank'], step['stackPointerDelta']) == (1, 1, 2)
            state = expected_state
            total_cells += len(cells)
            total_actions += len(events)
            total_instructions += cpu.executed
            total_steps += 1
        assert context['resultingWramSha256'] == sha(state)
        file(prefix + '/resulting-wram.bin', 'resultingMapProjection', state)
        file(prefix + '/descriptors.bin', 'sourceGeneratedDescriptors' if generated else 'authoredDescriptor', bytes(descriptor_bytes))
        visual, collision = maps(state, width * height)
        assert sha(visual) == reference['visualMapU16LeSha256'] and sha(collision) == reference['collisionMapSha256']
        file(prefix + '/visual-map-u16le.bin', 'resultingLogicalVisualMap', visual)
        file(prefix + '/collision-map-u8.bin', 'resultingLogicalCollisionMap', collision)
        assert len(context['rasters']) == 2
        for raster, (filename, kind, hash_field) in zip(context['rasters'], (
                ('background.png', 'resultingBackground', 'backgroundRgbaSha256'),
                ('collision-diagnostic.png', 'resultingCollisionDiagnostic', 'collisionDiagnosticRgbaSha256')), strict=True):
            name = prefix + '/' + filename
            assert raster['path'] == name and raster['kind'] == kind
            png = file(name, kind)
            with Image.open(output / name) as image:
                assert image.size == (width * 16, height * 16) == (raster['width'], raster['height'])
                rgba = image.convert('RGBA').tobytes()
            assert sha(rgba) == reference[hash_field] == raster['rgbaSha256']
            assert sha(png) == raster['pngSha256']
            total_pixels += len(rgba) // 4
    assert used_files == set(inventory)
    actual_files = {path.relative_to(output).as_posix() for path in output.rglob('*') if path.is_file()}
    assert actual_files == used_files | {'gbc-map-copies-manifest.json'}
    return dict(selectedContext=selected, contexts=len(indices), steps=total_steps, cells=total_cells,
                originalInstructions=total_instructions, orderedActions=total_actions,
                comparedPixels=total_pixels, pngs=len(indices) * 2, files=len(actual_files), bytes=total_bytes,
                sourceRanges=len(source_by_range), manifestSha256=sha(manifest_path.read_bytes()))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--cli', type=Path, required=True)
    parser.add_argument('--expected-cli-sha256', required=True)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    output = args.output.resolve()
    assert output.is_relative_to(ROOT / 'TestOutput') and output != ROOT / 'TestOutput'
    assert not output.exists(), 'Use a fresh evidence directory'
    helpers = {Path(module.__file__).resolve() for module in list(sys.modules.values())
               if getattr(module, '__file__', None)
               and Path(module.__file__).resolve().is_relative_to(ROOT / 'tools/research/gbc')}
    dependencies = {path.resolve() for path in args.cli.parent.iterdir()
                    if path.is_file() and (path.suffix == '.dll'
                       or path.name.endswith(('.deps.json', '.runtimeconfig.json')))}
    first = [args.cli.resolve(), ROM.resolve(), GOLDEN.resolve()]
    protected = first + sorted((helpers | dependencies | {Path(__file__).resolve(), BINDINGS.resolve()}) - set(first))
    before = [identity(path) for path in protected]
    assert before[0]['sha256'] == args.expected_cli_sha256.lower()
    assert before[2]['sha256'] == GOLDEN_SHA
    rom = ROM.read_bytes()
    assert sha(rom) == SHA
    golden = json.loads(GOLDEN.read_text(encoding='utf-8'))
    output.mkdir(parents=True)
    (output / '.keep').write_text('Actual map-copy exports, original-instruction and independent raster validation.\n', encoding='utf-8')
    started = time.monotonic()
    reports = []
    for selected in (None, 0, 20):
        export = output / ('all' if selected is None else f'context-{selected}')
        command = ['dotnet', str(args.cli.resolve()), 'gbc-map-copies', str(ROM), '-o', str(export)]
        if selected is not None:
            command += ['--context', str(selected)]
        run = subprocess.run(command, capture_output=True, text=True, encoding='utf-8', errors='replace', timeout=180)
        (output / f'{export.name}.log').write_text(run.stdout + run.stderr, encoding='utf-8')
        assert run.returncode == 0, (command, run.stdout, run.stderr)
        row = verify(export, selected, rom, golden)
        row['command'] = command
        reports.append(row)
    after = [identity(path) for path in protected]
    assert before == after, 'Protected original or validation input changed'
    report = dict(status='passed', seconds=round(time.monotonic() - started, 3), runs=reports,
                  totals={key: sum(row[key] for row in reports) for key in (
                      'contexts', 'steps', 'cells', 'originalInstructions', 'orderedActions', 'comparedPixels', 'pngs', 'files', 'bytes')},
                  scope='Actual CLI steps match unchanged original34DA instructions. Pixels match a hash-pinned independent renderer fixture. No native task scheduler or LCD timing is asserted.',
                  protectedBefore=before, protectedAfter=after)
    (output / 'verification.json').write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
    print(json.dumps({key: report[key] for key in ('status', 'seconds', 'totals')}))


if __name__ == '__main__':
    main()

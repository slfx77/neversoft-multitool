"""Verify actual terrain exports against original ROM owners, without invoking C# as an oracle.

Runs default THPS1/THPS2 catalogs and four selected-level exports. Reuses the
independent THPS2 ownership parsers; THPS1's map/chunk graph is traversed directly.
No emulator or build is launched, and completed output directories are preserved.
"""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path
import struct
import subprocess
import time

from thps1_sprites import ROM_PATH as THPS1_ROM
from thps2_art_service import ROM as THPS2_ROM
from thps2_terrain_grid import catalog as grid_catalog
from thps2_height_profiles import catalog as profile_catalog
from thps2_segments import catalog as segment_catalog

ROOT = Path(__file__).resolve().parents[3]
SEGMENT_GOLDEN = ROOT / 'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps2Segments.json'
SEGMENT_GOLDEN_SHA256 = '056ab2e2ab4a08373353e20fc3edaed9d8066661bea7c491d234e8797bf4339f'


def sha(data):
    return hashlib.sha256(data).hexdigest()


def identity(path):
    raw = path.read_bytes()
    return dict(path=str(path.resolve()), bytes=len(raw), sha256=sha(raw), mtimeNs=path.stat().st_mtime_ns)


def word(data, offset):
    return struct.unpack_from('<H', data, offset)[0]


def physical(bank, address):
    return address if bank == 0 else bank * 16384 + address - 0x4000


def check_source(source, rom, offset=None, count=None):
    assert source['romOffset'] == physical(source['bank'], source['address'])
    if offset is not None:
        assert source['romOffset'] == offset
    if count is not None:
        assert source['bytes'] == count
    raw = rom[source['romOffset']:source['romOffset'] + source['bytes']]
    assert len(raw) == source['bytes'] and sha(raw) == source['sha256']
    return raw


def compare_owner(actual, expected, rom):
    check_source(actual, rom, expected['romOffset'], expected['bytes'])
    for field in ('bank', 'address', 'romOffset', 'bytes', 'sha256'):
        assert actual[field] == expected[field], field


def check_thps1(level, rom):
    index = level['globalLevel']
    assert level['family'] == 'tileClassification'
    bindings = {value['role']: value['source'] for value in level['bindings']}
    assert len(bindings) == len(level['bindings'])
    check_source(bindings['classRootTable'], rom, 0x1D43C, 10)
    check_source(bindings['classPointer'], rom, 0x1D43C + index * 2, 2)
    check_source(bindings['levelProgressionStopsAt4'], rom, 0x200A, 11)
    check_source(bindings['mapSelector213C'], rom, 0x213C, 18)
    check_source(bindings['selectedMapIndex'], rom, 0x220C + index, 1)
    check_source(bindings['chunkTableSelector'], rom, 0x1C5A1 + index * 2, 2)
    descriptor_at = 0x1C522 + rom[0x220C + index] * 8
    descriptor = check_source(bindings['mapDescriptor'], rom, descriptor_at, 8)
    height, width = descriptor[:2]
    assert (level['mapWidthChunks'], level['mapHeightChunks']) == (width, height)
    grid_at = physical(descriptor[4], word(descriptor, 2))
    grid = check_source(bindings['mapGrid'], rom, grid_at, width * height)
    table_at = physical(7, word(rom, 0x1C5A1 + index * 2))
    check_source(bindings['chunkPointerTable'], rom, table_at, (max(grid) + 1) * 3)
    maximum = 0
    for chunk in sorted(set(grid)):
        pointer = check_source(bindings[f'chunk{chunk}Pointer'], rom, table_at + chunk * 3, 3)
        data = check_source(bindings[f'chunk{chunk}Data'], rom, physical(pointer[2], word(pointer, 0)), 512)
        maximum = max(maximum, *(data[at] | data[at + 256] << 8 for at in range(256)))
    check_source(bindings['metatileDictionary'], rom, physical(descriptor[7], word(descriptor, 5)), (maximum + 1) * 8)
    assert len(bindings) == 12 + 2 * len(set(grid))
    assert len(level['wordTables']) == 1
    table = level['wordTables'][0]
    assert (table['index'], table['width'], table['height']) == (0, 256, 2)
    check_source(table['source'], rom, physical(7, word(rom, 0x1D43C + index * 2)), 1024)


def check_thps2(level, rom, grids, profiles):
    index = level['globalLevel']
    bindings = {value['role']: value['source'] for value in level['bindings']}
    assert len(bindings) == len(level['bindings'])
    expected = (grids if index % 2 else profiles)[index]
    assert level['selector'] == expected['selector']
    compare_owner(bindings['globalSelection'], expected['selection'], rom)
    compare_owner(bindings['root'], expected['root'], rom)
    if index % 2:
        assert level['family'] == 'terrainGrid' and len(level['wordTables']) == 16
        compare_owner(bindings['columnPointerTable'], expected['columnsSource'], rom)
        for table, column in zip(level['wordTables'], expected['columns'], strict=True):
            assert (table['index'], table['width'], table['height']) == (column['index'], 32, 32)
            compare_owner(table['source'], column['source'], rom)
            compare_owner(bindings[f"column{column['index']}Pointer"], column['pointer'], rom)
        assert len(bindings) == 24
    else:
        assert level['family'] == 'heightProfile' and len(level['wordTables']) == 1
        table = level['wordTables'][0]
        assert (table['index'], table['width'], table['height']) == (0, expected['wordCount'], 1)
        compare_owner(table['source'], expected['profile'], rom)
        for name, key in (
            ('followingRecordPointer', 'boundaryPointer'), ('followingCountedRecord', 'followingCountedRecord'),
            ('oppositeDirectionPointer', 'followingPointer'), ('cameraScriptPointer', 'scriptPointer'),
            ('cameraScript', 'script'), ('cameraCommand', 'cameraCommand')):
            compare_owner(bindings[name], expected[key], rom)
        check_source(bindings['stageScriptSelector'], rom, 0x1E28, 28)
        check_source(bindings['cameraCommandDispatch'], rom, 0x1984, 2)
        assert len(bindings) == 15


def check_segments(manifest, game, selected, rom, sources, used):
    if game != 2 or selected is not None and selected % 2:
        assert 'thps2Segments' not in manifest
        return dict(segmentLevels=0, segmentBindings=0, countedLists=0, countedRecords=0, indexedPathRecords=0)
    actual = manifest['thps2Segments']
    assert actual['coordinatePolicy'] and actual['pathExtentPolicy']
    raw = SEGMENT_GOLDEN.read_bytes()
    assert sha(raw) == SEGMENT_GOLDEN_SHA256
    golden = json.loads(raw)
    families, path = segment_catalog(rom)
    assert families == golden['families'] and path == golden['indexedPath']
    assert golden['nativeHelperBoundaries'] == 0
    by_name = {family['name']: family for family in families}

    def bindings(values, expected):
        indexed = {value['role']: value['source'] for value in values}
        assert len(indexed) == len(values) and set(indexed) == set(expected)
        for role, source in expected.items():
            compare_owner(indexed[role], source, rom)

    bindings(actual['bindings'], {'consumer': golden['sourceConsumers'], 'mapper': golden['mapper'],
                                  'selectionTable': golden['selectionTable']})
    assert [value['name'] for value in actual['families']] == list(by_name)
    for family in actual['families']:
        reference = by_name[family['name']]
        compare_owner(family['root'], reference['root'], rom)
        assert family['slotsPerLevel'] == reference['slotsPerLevel']
        assert family['recordBytes'] == reference['lists'][0]['recordBytes']
        assert family['consumerEntries'] == reference['consumers']

    selected_levels = [0, 2, 4, 6] if selected is None else [selected]
    assert [value['globalLevel'] for value in actual['levels']] == selected_levels
    owner_indices, expected_owners = {}, []
    binding_count = 0
    for level in actual['levels']:
        selector = level['globalLevel'] // 2
        assert level['selector'] == selector
        assert check_source(level['selection'], rom, physical(6, 0x4BBB + level['globalLevel'] * 2), 2) == bytes([1, selector])
        expected_keys = {(family['name'], slot) for family in families for slot in range(family['slotsPerLevel'])}
        assert len(level['lists']) == len(expected_keys) == 25
        seen = set()
        for item in level['lists']:
            key = item['family'], item['slot']
            assert key in expected_keys and key not in seen
            seen.add(key)
            family = by_name[item['family']]
            reference = family['lists'][selector * family['slotsPerLevel'] + item['slot']]
            compare_owner(item['pointer'], reference['pointer'], rom)
            source = reference['data']
            physical_key = source['bank'], source['address'], source['bytes']
            if physical_key not in owner_indices:
                owner_indices[physical_key] = len(expected_owners)
                expected_owners.append(reference)
            assert item['countedListIndex'] == owner_indices[physical_key]
            binding_count += 1
    assert len(actual['countedLists']) == len(expected_owners) == 23 * len(selected_levels)
    record_count = 0
    for index, (owner, reference) in enumerate(zip(actual['countedLists'], expected_owners, strict=True)):
        assert owner['index'] == index and owner['count'] == reference['count']
        assert owner['recordBytes'] == reference['recordBytes']
        compare_owner(owner['source'], reference['data'], rom)
        assert check_source(owner['countSource'], rom, reference['data']['romOffset'], 1) == bytes([owner['count']])
        assert owner['source']['bytes'] == 1 + owner['count'] * owner['recordBytes']
        records = owner['pairs'] if owner['recordBytes'] == 4 else owner['triples']
        assert not (owner['triples'] if owner['recordBytes'] == 4 else owner['pairs'])
        assert len(records) == reference['count']
        for record, expected in zip(records, reference['records'], strict=True):
            assert record['index'] == expected['index']
            compare_owner(record['source'], expected['source'], rom)
            values = [record['firstWord'], record['secondWord']]
            if owner['recordBytes'] == 6:
                values.append(record['thirdWord'])
            assert values == expected['words']
            assert values == [value[0] for value in struct.iter_unpack('<H', check_source(record['source'], rom))]
            record_count += 1

    indexed_path = actual['indexedPath']
    if 4 not in selected_levels:
        assert indexed_path is None
        path_count = 0
    else:
        assert (indexed_path['globalLevel'], indexed_path['selector'], indexed_path['recordCount'], indexed_path['recordBytes']) == (4, 2, 543, 5)
        assert indexed_path['extentPolicy'] == actual['pathExtentPolicy']
        compare_owner(indexed_path['source'], path['source'], rom)
        bindings(indexed_path['bindings'], {role: path[role] for role in ('consumer', 'gate', 'anchors', 'caller', 'exitGate')})
        assert indexed_path['source']['address'] + indexed_path['source']['bytes'] == 0x6E69
        assert len(indexed_path['records']) == 543
        for record, expected in zip(indexed_path['records'], path['records'], strict=True):
            assert record['index'] == expected['index']
            compare_owner(record['source'], expected['source'], rom)
            assert (record['selectorByte'], record['firstWord'], record['secondWord']) == (expected['selectorByte'], expected['word0'], expected['word1'])
            assert check_source(record['source'], rom) == bytes([record['selectorByte']]) + struct.pack('<HH', record['firstWord'], record['secondWord'])
        path_count = 543

    # Every nested source uses an emitted, top-level indexed binary, including
    # exact duplicate owners shared with the older height-profile bindings.
    def use_sources(value):
        if isinstance(value, dict):
            if {'bank', 'address', 'romOffset', 'bytes', 'sha256', 'path'} <= value.keys():
                assert len(value) == 6 and value == sources[value['path']]
                used.add(value['path'])
            else:
                for child in value.values():
                    use_sources(child)
        elif isinstance(value, list):
            for child in value:
                use_sources(child)
    use_sources(actual)
    return dict(segmentLevels=len(selected_levels), segmentBindings=binding_count,
                countedLists=len(expected_owners), countedRecords=record_count, indexedPathRecords=path_count)


def verify(output, game, selected, rom):
    manifest = json.loads((output / 'gbc-terrain-manifest.json').read_text(encoding='utf-8'))
    assert manifest['schemaVersion'] == 1 and manifest['titleId'] == f'thps{game}-gbc'
    assert manifest['romSha256'] == sha(rom) and manifest['selectedLevel'] == selected
    levels = manifest['levels']
    assert [value['globalLevel'] for value in levels] == (list(range(5 if game == 1 else 7)) if selected is None else [selected])
    sources = {source['path']: source for source in manifest['sources']}
    assert len(sources) == len(manifest['sources'])
    files = {path.relative_to(output).as_posix() for path in output.rglob('*') if path.is_file()}
    assert files == set(sources) | {'gbc-terrain-manifest.json'}
    for name, source in sources.items():
        target = (output / name).resolve()
        assert target.is_relative_to(output.resolve())
        assert target.read_bytes() == check_source(source, rom)
    grids = {value['globalLevel']: value for value in grid_catalog(rom)} if game == 2 else {}
    profiles = {value['globalLevel']: value for value in profile_catalog(rom)} if game == 2 else {}
    total = 0
    used = set()
    for level in levels:
        if game == 1:
            check_thps1(level, rom)
        else:
            check_thps2(level, rom, grids, profiles)
        for binding in level['bindings']:
            assert binding['source'] == sources[binding['source']['path']]
            used.add(binding['source']['path'])
        for table in level['wordTables']:
            assert table['source'] == sources[table['source']['path']]
            used.add(table['source']['path'])
            raw = check_source(table['source'], rom)
            expected = [value[0] for value in struct.iter_unpack('<H', raw)]
            assert len(expected) == table['width'] * table['height']
            assert table['values'] == expected
            total += len(expected)
    segments = check_segments(manifest, game, selected, rom, sources, used)
    assert used == set(sources)
    return dict(game=game, selectedLevel=selected, levels=len(levels), words=total, sourceRanges=len(sources),
                files=len(files), bytes=sum((output / name).stat().st_size for name in files),
                manifestSha256=sha((output / 'gbc-terrain-manifest.json').read_bytes()), **segments)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--cli', type=Path, required=True)
    parser.add_argument('--expected-cli-sha256', required=True)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    assert not args.output.exists(), 'Use a fresh output directory'
    protected = [args.cli, THPS1_ROM, THPS2_ROM, SEGMENT_GOLDEN, ROOT / 'tools/research/gbc/thps2_segments.py']
    before = [identity(path) for path in protected]
    assert before[0]['sha256'] == args.expected_cli_sha256.lower()
    args.output.mkdir(parents=True)
    (args.output / '.keep').write_text('Actual terrain CLI exports and independent source verification.\n', encoding='utf-8')
    reports = []
    started = time.time()
    for game, selected in ((1, None), (2, None), (1, 4), (2, 2), (2, 3), (2, 4)):
        source = THPS1_ROM if game == 1 else THPS2_ROM
        output = args.output / f"thps{game}-{'all' if selected is None else selected}"
        command = ['dotnet', str(args.cli.resolve()), 'gbc-terrain', str(source), '-o', str(output.resolve())]
        if selected is not None:
            command += ['--level', str(selected)]
        run = subprocess.run(command, capture_output=True, text=True, encoding='utf-8', errors='replace', timeout=180)
        (args.output / f'{output.name}.log').write_text(run.stdout + run.stderr, encoding='utf-8')
        assert run.returncode == 0, (command, run.stdout, run.stderr)
        report = verify(output, game, selected, source.read_bytes())
        report['command'] = command
        reports.append(report)
    after = [identity(path) for path in protected]
    assert after == before, 'Original ROM or executing CLI changed'
    report = dict(status='passed', seconds=round(time.time() - started, 3), runs=reports,
                  totalFiles=sum(row['files'] for row in reports), totalBytes=sum(row['bytes'] for row in reports),
                  totalWords=sum(row['words'] for row in reports),
                  totalSegmentBindings=sum(row['segmentBindings'] for row in reports),
                  totalCountedRecords=sum(row['countedRecords'] for row in reports),
                  totalIndexedPathRecords=sum(row['indexedPathRecords'] for row in reports),
                  protectedBefore=before, protectedAfter=after)
    (args.output / 'verification.json').write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
    print(json.dumps({key: report[key] for key in ('status', 'seconds', 'totalFiles', 'totalBytes', 'totalWords')}))


if __name__ == '__main__':
    main()

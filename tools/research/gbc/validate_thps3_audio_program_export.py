"""Verify actual restored audio-program exports with original cartridge instructions.

Expectations start from the separately supplied state and operation inputs. The
production C# and translated arithmetic models are never used as oracles.
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path

from thps3_audio import DEFAULT_ROM, ROOT, SHA, require, sha, source, stream_records
from thps3_audio_program_observer import ENTRIES, ObservedProgramCpu, metadata
from validate_audio_events_export import unique_object, write_report
from validate_audio_streams_export import catalog_metadata, header, without_policies

MAX_OPERATIONS, MAX_EVENTS, MAX_INPUT, MAX_BYTES = 3600, 65536, 1024 * 1024, 32 * 1024 * 1024
NAMES = {'initial-state.bin', 'final-state.bin', 'operations-input.json', 'gbc-audio-program.json',
         'gbc-audio-program-manifest.json', 'sources/game-selectors.bin', 'sources/bank3d-primary.bin',
         'sources/bank3d-secondary.bin', 'sources/bank3f-primary.bin', 'sources/bank3f-secondary.bin',
         'sources/stream-descriptors.bin'}


def integer(value, low, high):
    require(type(value) is int and low <= value <= high, f'Expected integer {low}..{high}')
    return value


def requests(raw):
    require(1 <= len(raw) <= MAX_INPUT, 'Operations input exceeds byte bound')
    root = json.loads(raw, object_pairs_hook=unique_object)
    require(type(root) is dict and set(root) == {'schemaVersion', 'operations'} and root['schemaVersion'] == 1,
            'Unknown operations schema')
    integer(root['schemaVersion'], 1, 1)
    rows = root['operations']
    require(type(rows) is list and 1 <= len(rows) <= MAX_OPERATIONS, 'Invalid operation count')
    for row in rows:
        require(type(row) is dict and 'operation' in row and 'hardware' in row, 'Missing operation fields')
        operation = row['operation']
        require(type(operation) is str and operation in ENTRIES, 'Unknown operation name')
        extra = {'append': {'command', 'value'}, 'select': {'selector'}, 'switch': {'mode'}}.get(operation, set())
        require(set(row) == {'operation', 'hardware'} | extra, 'Missing or irrelevant operation operands')
        hardware = row['hardware']
        require(type(hardware) is dict and set(hardware) == {'nr51', 'interruptEnable', 'interruptFlags'},
                'Every operation must supply all three hardware bytes')
        for value in hardware.values():
            integer(value, 0, 255)
        if operation == 'append':
            integer(row['command'], 0, 255)
            integer(row['value'], 0, 255)
        elif operation == 'select':
            integer(row['selector'], 0, 42)
        elif operation == 'switch':
            require(row['mode'] in ('3d', '3f'), 'Unknown switch mode')
    return rows


def validate(directory, rom_path, state_path, operations_path, mapped_bank, ordinal,
             *, observer_type=ObservedProgramCpu, request_reader=requests):
    directory = directory.resolve(strict=True)
    require(directory.is_dir(), 'Expected an export directory')
    integer(mapped_bank, 0, 63)
    integer(ordinal, 0, 0xFFFFFFFFFFFFFFFF)
    protected = {}

    def read(path, limit):
        path = path.resolve(strict=True)
        stat = path.stat()
        require(path.is_file() and stat.st_size <= limit, 'Input extent exceeds bound')
        raw = path.read_bytes()
        require(len(raw) == stat.st_size, 'Input changed while reading')
        protected[path] = (stat.st_size, stat.st_mtime_ns, sha(raw))
        return raw

    members = list(directory.rglob('*'))
    require(len(members) == 12 and {path.relative_to(directory).as_posix() for path in members if path.is_file()} == NAMES,
            'Fixed export membership differs')
    require(all(not path.is_symlink() and not (getattr(path.lstat(), 'st_file_attributes', 0) & 0x400)
                for path in members), 'Export contains a linked/reparse member')
    files = {}
    total = 0
    for name in sorted(NAMES):
        raw = read(directory/name, MAX_BYTES - total)
        files[name] = raw
        total += len(raw)
    rom = read(rom_path, 1048576)
    state = read(state_path, 154)
    raw_requests = read(operations_path, MAX_INPUT)
    require(len(rom) == 1048576 and sha(rom) == SHA and len(state) == 154, 'Unknown ROM or incomplete restored state')
    declared = request_reader(raw_requests)
    require(files['initial-state.bin'] == state and files['operations-input.json'] == raw_requests,
            'Exported original inputs differ from separately supplied sources')
    manifest = json.loads(files['gbc-audio-program-manifest.json'], object_pairs_hook=unique_object)
    exported = json.loads(files['gbc-audio-program.json'], object_pairs_hook=unique_object)
    expected_manifest_keys = {'schemaVersion', 'sourceSha256', 'titleId', 'header', 'inputs', 'executionPolicy',
        'statePolicy', 'sourcePolicy', 'stateSegments', 'operations', 'eventCount', 'maximumOperations',
        'maximumEvents', 'maximumOperationsInputBytes', 'maximumOutputBytes', 'initialState', 'finalState', 'catalog', 'artifacts'}
    require(set(manifest) == expected_manifest_keys and set(exported) == {'schemaVersion', 'sourceSha256', 'executionPolicy', 'operations'},
            'Export schema fields differ')
    require(manifest['schemaVersion'] == exported['schemaVersion'] == 1 and manifest['sourceSha256'] == exported['sourceSha256'] == SHA
            and manifest['titleId'] == 'thps3-gbc', 'Export identity differs')
    require(manifest['header'] == header(rom), 'Cartridge header metadata differs')
    expected_inputs = [dict(role=role, name=path.name, bytes=len(raw), sha256=sha(raw)) for role, path, raw in
                       (('cartridge', rom_path, rom), ('restoredState', state_path, state), ('operations', operations_path, raw_requests))]
    require(manifest['inputs'] == expected_inputs, 'Input provenance differs')
    require(manifest['maximumOperations'] == MAX_OPERATIONS and manifest['maximumEvents'] == MAX_EVENTS
            and manifest['maximumOperationsInputBytes'] == MAX_INPUT and manifest['maximumOutputBytes'] == MAX_BYTES,
            'Export bounds differ')
    require(manifest['executionPolicy'] == exported['executionPolicy'] and 'no implicit initialization' in manifest['executionPolicy']
            and 'explicit NR51/IE/IF' in manifest['executionPolicy'] and 'untimed actions' in manifest['executionPolicy'],
            'Explicit hardware/operation policy missing')
    require('No cold default' in manifest['statePolicy'] and 'cartridge-control' in manifest['statePolicy']
            and 'not consumed or exclusive' in manifest['sourcePolicy'], 'State/source ownership policies differ')
    require(manifest['stateSegments'] == [dict(offset=0, address=0xC400, bytes=111), dict(offset=111, address=0xC974, bytes=43)],
            'Native state layout differs')
    require(manifest['operations'] == len(declared) == len(exported['operations']), 'Operation count differs')
    artifacts = manifest['artifacts']
    require(len(artifacts) == 10 and {row['path'] for row in artifacts} == NAMES - {'gbc-audio-program-manifest.json'},
            'Artifact index differs')
    for artifact in artifacts:
        raw = files[artifact['path']]
        require(set(artifact) == {'path', 'kind', 'bytes', 'sha256'} and artifact['bytes'] == len(raw)
                and artifact['sha256'] == sha(raw), 'Artifact extent/hash differs')
    independent = catalog_metadata(rom, stream_records(rom))
    expected_sources = []
    tables = [('gameSelectors', 'sources/game-selectors.bin', source(rom, 0, 0x2140, 86)),
              ('bank3dPrimary', 'sources/bank3d-primary.bin', source(rom, 0x3D, 0x485A, 448)),
              ('bank3dSecondary', 'sources/bank3d-secondary.bin', source(rom, 0x3D, 0x4850, 4)),
              ('bank3fPrimary', 'sources/bank3f-primary.bin', source(rom, 0x3F, 0x4A07, 98)),
              ('bank3fSecondary', 'sources/bank3f-secondary.bin', source(rom, 0x3F, 0x4987, 128)),
              ('streamDescriptors', 'sources/stream-descriptors.bin', source(rom, 0x3D, 0x54BE, 48))]
    for role, name, extent in tables:
        require(files[name] == rom[extent['romOffset']:extent['romOffset'] + extent['bytes']], 'Catalog table bytes differ')
        expected_sources.append(dict(role=role, source=extent, artifact=dict(path=name, kind='originalCatalogTable',
                                                                           bytes=len(files[name]), sha256=sha(files[name]))))
    expected_catalog = dict(gameSelectors=independent['gameSelectors'], drivers=independent['drivers'], streams=independent['streams'],
        allowedImmutableRanges=[source(rom, bank, 0 if bank == 0 else 0x4000, 0x4000)
                                for bank in ((0, 0x3D, 0x3E, 0x3F) if any(row['operation'] == 'timer' for row in declared)
                                             else (0, 0x3D, 0x3F))],
        sourceArtifacts=expected_sources)
    require(without_policies(manifest['catalog']) == without_policies(expected_catalog), 'Catalog/source metadata differs')
    require(manifest['initialState'] == metadata(state, mapped_bank, ordinal), 'Initial restored metadata differs')
    instructions = 0
    event_count = 0
    details = []
    for index, request in enumerate(declared):
        cpu = observer_type(rom, state, mapped_bank, ordinal, request)
        expected = cpu.operation(index)
        actual = exported['operations'][index]
        require(actual == expected, f'Operation{index}/{request["operation"]}: original full-state, hardware, disposition, nested boundary or ordered event differs')
        state, mapped_bank = cpu.state(), cpu.bank
        ordinal += len(cpu.events)
        event_count += len(cpu.events)
        instructions += cpu.executed
        require(event_count <= MAX_EVENTS and instructions <= 50_000_000, 'Original replay exceeded its global bound')
        details.append(dict(index=index, operation=request['operation'], originalInstructions=cpu.executed,
                            writes=len(cpu.events), driverCalls=len(cpu.observed_calls), afterSha256=sha(state)))
    require(files['final-state.bin'] == state and manifest['finalState'] == metadata(state, mapped_bank, ordinal),
            'Final native state or mapping differs')
    require(manifest['eventCount'] == event_count, 'Final event count differs')
    for path, expected in protected.items():
        stat = path.stat()
        require((stat.st_size, stat.st_mtime_ns, sha(path.read_bytes())) == expected, 'Verification input changed')
    result = dict(schemaVersion=1, romSha256=SHA, matched=True, originalsUnchanged=True,
        scope='Actual CLI artifacts checked against original SM83 calls from separately supplied154 bytes, mapping, ordinal and per-operation hardware. No translated model, fabricated cold input, timer schedule or PCM.',
        artifacts=len(files), outputBytes=total, operations=len(declared), writes=event_count,
        originalInstructions=instructions, details=details,
        inputHashes={str(path): identity[2] for path, identity in protected.items()})
    return result, protected


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('directory', type=Path)
    parser.add_argument('--rom', type=Path, default=DEFAULT_ROM)
    parser.add_argument('--state', type=Path, required=True)
    parser.add_argument('--operations', type=Path, required=True)
    parser.add_argument('--mapped-bank', type=lambda value: int(value, 0), required=True)
    parser.add_argument('--write-ordinal', type=int, default=0)
    parser.add_argument('--report', type=Path)
    args = parser.parse_args()
    result, protected = validate(args.directory, args.rom, args.state, args.operations, args.mapped_bank, args.write_ordinal)
    report = args.report or args.directory.resolve().with_name(args.directory.name + '-source-validation.json')
    require(report.resolve().is_relative_to((ROOT/'TestOutput').resolve()), 'Research report must stay under TestOutput')
    write_report(report, result, protected)
    print(json.dumps({key: result[key] for key in ('matched', 'artifacts', 'outputBytes', 'operations', 'writes', 'originalInstructions')}))


if __name__ == '__main__':
    main()

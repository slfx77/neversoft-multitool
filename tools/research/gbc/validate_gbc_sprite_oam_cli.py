"""Run five small OAM CLI exports against retained original/native evidence.

Does not launch an emulator, build C#, or repeat a static asset census. Expected
state and writes come from existing original-instruction fixtures; sprite planes
come from the independent pinned-rule Python compositor. Native hardware pixel
claims remain restricted to the retained comparison indices.
"""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import time

from PIL import Image

from thps1_sprites import ROM_PATH as THPS1_ROM
from thps2_oam import ROM as THPS2_ROM
from thps2_oam_composition import compose

ROOT = Path(__file__).resolve().parents[3]
GOLDEN = ROOT / 'tests/NeversoftMultitool.Tests/GoldenFiles'


def sha(data):
    return hashlib.sha256(data).hexdigest()


def record(path):
    raw = path.read_bytes()
    return dict(path=str(path.resolve()), bytes=len(raw), sha256=sha(raw), mtimeNs=path.stat().st_mtime_ns)


def changes(seed, rows, pairs=False):
    data = bytearray(seed)
    for row in rows:
        if pairs:
            data[row[0]] = row[1]
        else:
            raw = bytes.fromhex(row['hex'])
            data[row['offset']:row['offset'] + len(raw)] = raw
    return bytes(data)


def expand(addresses, compact):
    wram = bytearray((index * 37 + 11) & 255 for index in range(8192))
    hram = bytearray(5)
    for address, value in zip(addresses, compact, strict=True):
        if address >= 0xFFFA:
            hram[address - 0xFFFA] = value
        else:
            wram[address - 0xC000] = value
    return bytes(wram), bytes(hram)


def expected_full(wram, hram, addresses, compact):
    mapped, scratch = bytearray(wram), bytearray(hram)
    for address, value in zip(addresses, compact, strict=True):
        if address >= 0xFFFA:
            scratch[address - 0xFFFA] = value
        else:
            mapped[address - 0xC000] = value
    return bytes(mapped), bytes(scratch)


def cases():
    one = json.loads((GOLDEN / 'GbcThps1OamRuntime.json').read_text())
    pixels = json.loads((GOLDEN / 'GbcThps1OamPixels.json').read_text())
    native = pixels['cases'][0]
    addresses = [address + delta for _, address, count in
                 [(segment['name'], segment['address'], segment['bytes']) for segment in one['segments']]
                 for delta in range(count)]
    vram = changes(bytes.fromhex(pixels['vramSeedHex']), native['vramChangesFromSeed'])
    for row in (one['cases'][0], next(row for row in one['cases'] if row['name'] == 'first_pool_exact40')):
        before = changes(bytes.fromhex(one['seedControlHex']), row['beforeChangesFromSeed'])
        after = changes(before, row['nativeChanges'])
        wram, hram = expand(addresses, before)
        packed = bytes.fromhex(row['originalContractWritesHex'])
        writes = [[int.from_bytes(packed[at:at + 2], 'little'), int.from_bytes(packed[at + 2:at + 4], 'little'), packed[at + 4]]
                  for at in range(0, len(packed), 5)]
        yield dict(name='thps1-' + row['name'], title=1, addresses=addresses, before=before, after=after,
                   wram=wram, hram=hram, vram=vram, palette=bytes.fromhex(native['paletteHex']),
                   hardware=bytes.fromhex(native['oamHex']), writes=writes, object=None, cursor=0xDE00,
                   returnAddress=row['afterRegisters']['PC'], stackDelta=row['afterRegisters']['SP'] - row['beforeRegisters']['SP'],
                   instructions=row['originalInstructions'], sourceCase=row['name'], sourcePieces=row['pieces'],
                   nativePlaneSha256=native['expected']['rgbaSha256'])
    two = json.loads((GOLDEN / 'GbcThps2Oam.json').read_text())
    for name in ('groups-1-1-1', 'runtime-1-0'):
        row = next(row for row in two['cases'] if row['name'] == name)
        before = changes(bytes.fromhex(two['baseContractHex']), row['initialChanges'], True)
        after = changes(before, row['expectedChanges'], True)
        wram, hram = expand(two['contractAddresses'], before)
        if row['runtimeFrameHex'] is not None:
            raw = bytes.fromhex(row['runtimeFrameHex'])
            wram = wram[:0x402] + raw + wram[0x402 + len(raw):]
        yield dict(name='thps2-' + name, title=2, addresses=two['contractAddresses'], before=before, after=after,
                   wram=wram, hram=hram, vram=bytes(16384), palette=bytes(64), hardware=None,
                   writes=row['orderedWrites'], object=0xC800 if row['options'].get('entry') == 0x40A6 else None,
                   cursor=0xDE00, returnAddress=None, stackDelta=None, instructions=row['instructions'], sourceCase=name)
    plane = json.loads((GOLDEN / 'GbcSpritePlane.json').read_text())
    native = next(row for row in plane['native'] if row['frame'] == 3900)
    helper = native['helperCalls'][1]
    before, after = bytes.fromhex(helper['inputContractHex']), bytes.fromhex(helper['outputContractHex'])
    wram, hram = expand(plane['contractAddresses'], before)
    yield dict(name='thps2-native3900-helper8', title=2, addresses=plane['contractAddresses'], before=before, after=after,
               wram=wram, hram=hram, vram=bytes.fromhex(native['vramHex']), palette=bytes.fromhex(native['objectPaletteHex']),
               hardware=bytes.fromhex(native['hardwareOamHex']), writes=helper['orderedWrites'],
               object=helper['objectAddress'], cursor=helper['cursor'], returnAddress=None, stackDelta=None,
               instructions=helper['instructions'], sourceCase='native3900/helper8', nativePlaneSha256=native['spritePlaneRgbaSha256'],
               nativeOpaqueIndices=native['nativeOpaquePixelIndices'], nativeOpaqueSha256=native['nativeOpaqueRgbaSha256'])


def validate(output, case, rom):
    manifest_path = output / 'gbc-sprite-oam-manifest.json'
    manifest = json.loads(manifest_path.read_text())
    assert manifest['schemaVersion'] == 1 and manifest['titleId'] == f"thps{case['title']}-gbc"
    assert manifest['sourceSha256'] == sha(rom) and manifest['wramBank'] == 1
    assert manifest['contractAddresses'] == case['addresses']
    assert manifest['before']['contractHex'] == case['before'].hex()
    assert manifest['after']['contractHex'] == case['after'].hex()
    assert manifest['before']['contractSha256'] == sha(case['before'])
    assert manifest['after']['contractSha256'] == sha(case['after'])
    assert manifest['nativeReturnAddress'] == case['returnAddress'] and manifest['stackPointerDelta'] == case['stackDelta']
    if case['returnAddress'] == 0xC027:
        assert manifest['outcome'] == 'FirstPoolCapacityReturnsThroughSavedC027'
    assert [[row['instructionAddress'], row['address'], row['value']] for row in manifest['orderedWrites']] == case['writes']
    after_wram, after_hram = expected_full(case['wram'], case['hram'], case['addresses'], case['after'])
    expected = {'before-wram.bin': case['wram'], 'before-hram.bin': case['hram'],
                'after-wram.bin': after_wram, 'after-hram.bin': after_hram,
                'before-shadow-oam.bin': case['wram'][0x1E00:0x1EA0], 'after-shadow-oam.bin': after_wram[0x1E00:0x1EA0],
                'physical-vram.bin': case['vram'], 'object-palette.bin': case['palette']}
    if case['hardware'] is not None:
        expected['supplied-hardware-oam.bin'] = case['hardware']
    for name, data in expected.items():
        assert (output / name).read_bytes() == data, (case['name'], name)
    for source in [manifest['routine']] + [draw[key] for draw in manifest['draws'] for key in ('rootPointer', 'framePointer', 'template')]:
        original = rom if source['storage'] == 'rom' else case['wram']
        artifact = source['artifact']
        at = source['storageOffset']
        assert (output / artifact['path']).read_bytes() == original[at:at + artifact['bytes']]
    for index, emission in enumerate(manifest['emissions']):
        at = emission['writeOrdinal']
        assert [row[2] for row in case['writes'][at:at + 4]] == [emission[key] for key in ('y', 'x', 'tile', 'attributes')]
        assert case['writes'][at][1] == 0xDE00 + 4 * emission['oamIndex']
        if case['title'] == 1:
            source = case['sourcePieces'][index]
            assert emission['owner']['objectAddress'] == source['objectAddress']
            assert emission['owner']['pieceAddress'] == source['sourceAddress']
    raster_records = []
    for raster in manifest['rasters']:
        oam = after_wram[0x1E00:0x1EA0] if raster['label'] == 'assembledShadow' else case['hardware']
        assert oam is not None and sha(oam) == raster['oamSha256']
        expected_rgba = compose(oam, case['vram'], case['palette'])[0]
        actual_image = Image.open(output / raster['artifact']['path']).convert('RGBA')
        assert actual_image.size == (160, 144) and actual_image.tobytes() == expected_rgba
        assert raster['rgbaSha256'] == sha(expected_rgba)
        if raster['label'] == 'suppliedHardware':
            assert raster['rgbaSha256'] == case['nativePlaneSha256']
            if 'nativeOpaqueIndices' in case:
                opaque = b''.join(expected_rgba[index * 4:index * 4 + 4] for index in case['nativeOpaqueIndices'])
                assert sha(opaque) == case['nativeOpaqueSha256']
        raster_records.append(dict(label=raster['label'], rgbaSha256=sha(expected_rgba), pixels=160 * 144))
    listed = {artifact['path'] for artifact in manifest['artifacts']} | {manifest_path.name}
    assert {str(path.relative_to(output)).replace('\\', '/') for path in output.rglob('*') if path.is_file()} == listed
    for artifact in manifest['artifacts']:
        raw = (output / artifact['path']).read_bytes()
        assert len(raw) == artifact['bytes'] and sha(raw) == artifact['sha256']
    size = sum(path.stat().st_size for path in output.rglob('*') if path.is_file())
    assert size <= manifest['maximumOutputBytes'] == 4 * 1024 * 1024
    return dict(name=case['name'], sourceCase=case['sourceCase'], originalInstructions=case['instructions'],
                files=len(listed), bytes=size, orderedWrites=len(case['writes']), emissions=len(manifest['emissions']),
                rasters=raster_records, nativeOpaquePixels=len(case.get('nativeOpaqueIndices', [])), manifest=record(manifest_path))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--cli', required=True, type=Path)
    parser.add_argument('--expected-cli-sha256', required=True)
    parser.add_argument('--output', required=True, type=Path, help='New directory; existing output is rejected')
    parser.add_argument('--thps1-rom', type=Path, default=THPS1_ROM)
    parser.add_argument('--thps2-rom', type=Path, default=THPS2_ROM)
    args = parser.parse_args()
    cli = args.cli.resolve()
    assert record(cli)['sha256'] == args.expected_cli_sha256.lower()
    fixture_paths = [GOLDEN / name for name in ('GbcThps1OamRuntime.json', 'GbcThps1OamPixels.json', 'GbcThps2Oam.json', 'GbcSpritePlane.json')]
    protected = [cli, args.thps1_rom.resolve(), args.thps2_rom.resolve(), *fixture_paths]
    originals = [record(path) for path in protected]
    output = args.output.resolve()
    output.mkdir(parents=True, exist_ok=False)
    results = []
    for case in cases():
        print(json.dumps(dict(status='starting', case=case['name'])), flush=True)
        directory = output / case['name']
        inputs = directory / 'inputs'
        inputs.mkdir(parents=True)
        paths = {}
        for key in ('wram', 'hram', 'vram', 'palette', 'hardware'):
            if case[key] is not None:
                paths[key] = inputs / f'{key}.bin'
                paths[key].write_bytes(case[key])
        input_records = [record(path) for path in paths.values()]
        rom_path = args.thps1_rom if case['title'] == 1 else args.thps2_rom
        command = (['dotnet', str(cli)] if cli.suffix.lower() == '.dll' else [str(cli)])
        command += ['-n', 'gbc-sprite-oam', str(rom_path), '--wram-bank', '1', '-o', str(directory / 'export'), '--cursor', hex(case['cursor'])]
        for key, path in paths.items():
            command += ['--hardware-oam' if key == 'hardware' else '--' + key, str(path)]
        if case['object'] is not None:
            command += ['--object', hex(case['object'])]
        started = time.monotonic()
        completed = subprocess.run(command, cwd=ROOT, capture_output=True, timeout=180, check=False)
        (directory / 'stdout.txt').write_bytes(completed.stdout)
        (directory / 'stderr.txt').write_bytes(completed.stderr)
        assert completed.returncode == 0, (case['name'], completed.stdout.decode(errors='replace'), completed.stderr.decode(errors='replace'))
        result = validate(directory / 'export', case, rom_path.read_bytes())
        assert input_records == [record(path) for path in paths.values()]
        result.update(command=command, elapsedSeconds=time.monotonic() - started, inputs=input_records)
        results.append(result)
        print(json.dumps(dict(status='verified', case=case['name'], files=result['files'], bytes=result['bytes'])), flush=True)
    assert originals == [record(path) for path in protected]
    report = dict(status='PASS', policy=__doc__, cli=originals[0], protectedSources=originals[1:], cases=results,
                  totals=dict(cases=len(results), files=sum(row['files'] for row in results), bytes=sum(row['bytes'] for row in results),
                              rasters=sum(len(row['rasters']) for row in results), pixels=sum(raster['pixels'] for row in results for raster in row['rasters']),
                              originalInstructions=sum(row['originalInstructions'] for row in results)))
    (output / 'verification.json').write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
    print(json.dumps(dict(status='PASS', totals=report['totals'])), flush=True)


if __name__ == '__main__':
    main()

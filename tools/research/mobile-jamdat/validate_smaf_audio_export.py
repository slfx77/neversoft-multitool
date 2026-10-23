"""Run actual SMAF CLI exports and compare them to independent original-data/PCM references.

Uses only our tool, never game code. Original JAR is read/hash-checked; scratch
inputs are exact MMF copies. Both dedicated and generic audio commands must emit
complete two-file outputs with unchanged inputs and metadata at every field.
"""
import argparse
import base64
import hashlib
import json
import pathlib
import struct
import subprocess
import zipfile
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402


PACKAGE = '7a90c4a5d373366ef7cf6d2f503d70e26cb4593bb4fe10babd3c2ffec761b8e1'
ROOT = pathlib.Path(__file__).resolve().parents[3]


def sha(data): return hashlib.sha256(data).hexdigest()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--dll', type=pathlib.Path, required=True)
    parser.add_argument('--output', type=pathlib.Path, default=ROOT / 'TestOutput/mobile-smaf-cli-smoke')
    args = parser.parse_args()
    dll = args.dll.resolve(); destination = args.output.resolve()
    reference = json.loads((ROOT / 'output/mobile-smaf-reference/verified.json').read_text())
    metadata = json.loads((ROOT / 'output/mobile-smaf-stage/MobileSmafMetadata.json').read_text())
    source = mobile_package(PACKAGE)
    assert sha(source.read_bytes()) == PACKAGE
    with zipfile.ZipFile(source) as jar:
        assert jar.testzip() is None
        bank = jar.read('res5.raw')
    assert struct.unpack_from('>I', bank)[0] == len(bank) - 4
    body = 5 + 10 * bank[4]
    scores = {}
    for index in range(bank[4]):
        rid, kind, offset, size = struct.unpack_from('>BBII', bank, 5 + 10 * index)
        if 70 <= rid <= 74:
            assert kind == 6 and body + offset + size <= len(bank)
            scores[rid] = bank[body + offset:body + offset + size]
    assert len(scores) == 5
    input_directory = destination / 'input'; input_directory.mkdir(parents=True, exist_ok=True)
    for rid, data in scores.items(): (input_directory / f'resource_{rid:03}.mmf').write_bytes(data)
    runs = []

    def execute(arguments):
        process = subprocess.run(['dotnet', str(dll), *map(str, arguments)], cwd=ROOT,
                                 capture_output=True, text=True, timeout=300)
        runs.append(dict(arguments=list(map(str, arguments)), exitCode=process.returncode, stdout=process.stdout, stderr=process.stderr))
        assert process.returncode == 0, runs[-1]

    def verify(rid, directory):
        raw = scores[rid]; stem = f'resource_{rid:03}'
        expected = next(row for row in reference['renders'] if row['name'] == f'resource-{rid}')
        independent = next(row for row in metadata['scores'] if row['resource'] == rid)
        wave = (directory / (stem + '.wav')).read_bytes()
        actual = json.loads((directory / (stem + '.json')).read_text())
        assert wave[:4] == b'RIFF' and wave[8:16] == b'WAVEfmt '
        assert struct.unpack_from('<IHHIIHH', wave, 16) == (16, 1, 2, 48000, 192000, 4, 16)
        assert wave[36:40] == b'data' and struct.unpack_from('<I', wave, 40)[0] == len(wave) - 44
        assert sha(wave[44:]) == expected['pcmSha256'] and len(wave) == expected['frames'] * 4 + 44
        assert actual['schemaVersion'] == 1 and actual['sourceSha256'] == sha(raw)
        assert base64.b64decode(actual['originalSmaf']) == raw
        assert actual['score'] == independent['file']
        render = actual['render']
        assert render['model'] == reference['model'] and render['tableSha256'] == reference['tableSha256']
        assert (render['rate'], render['channels']) == (48000, 2)
        assert render['sourceMilliseconds'] * 48 == expected['sourceFrames']
        for key in ('frames', 'releaseFrames', 'operatorSteps', 'pcmSha256'): assert render[key] == expected[key]
        assert render['timeline'] == independent['timeline']
        commands = [c for c in independent['timeline']['commands'] if c['kind'] in ('direct_on', 'direct_off')]
        pitches = []
        for command in commands:
            packed = command['key']; original = packed & 1023; block = packed >> 10 & 7
            fnum = original * 0x10911 >> 16; converted_block = block
            while fnum > 1023:
                fnum >>= 1
                converted_block = min(7, converted_block + 1)
            pitches.append(dict(commandOrder=command['order'], originalPackedKey=packed, originalBlock=block,
                originalFnum=original, ma3Block=converted_block, ma3Fnum=fnum,
                ma3RegisterPitch=(fnum << 3 & 0x1c00) | (converted_block << 7) | (fnum & 127),
                modelPhaseStep=fnum * 2**converted_block * 4096))
        assert render['extendedPitches'] == pitches
        assert actual['attackSamples'] == [16384,11585,8192,5793,4096,2896,2048,1448,1024,724,512,362,256,181,128,91]
        assert actual['decaySamples'] == [0,131072,92682,65536,46341,32768,23170,16384,11585,8192,5793,4096,2896,2048,1448,1024]
        assert actual['releaseSamples'] == [262144,185364,131072,92682,65536,46341,32768,23170,16384,11585,8192,5793,4096,2896,2048,1448]
        assert 'not chip-exact' in actual['policy'] and 'without tail truncation' in actual['policy']
        return dict(resource=rid, frames=render['frames'], commands=len(render['timeline']['commands']),
                    directCommands=len(pitches), pcmSha256=render['pcmSha256'])

    results = []
    for rid in scores:
        directory = destination / 'dedicated' / str(rid)
        execute(['smaf-render', input_directory / f'resource_{rid:03}.mmf', '-o', directory])
        results.append(verify(rid, directory))
        assert sorted(p.name for p in directory.iterdir()) == [f'resource_{rid:03}.json', f'resource_{rid:03}.wav']
    directory = destination / 'batch'; execute(['audio', input_directory, '-o', directory])
    for rid in scores: assert verify(rid, directory) == next(r for r in results if r['resource'] == rid)
    assert sorted(p.name for p in directory.iterdir()) == sorted(f'resource_{rid:03}.{ext}' for rid in scores for ext in ('wav', 'json'))
    assert sha(source.read_bytes()) == PACKAGE
    for rid, data in scores.items(): assert (input_directory / f'resource_{rid:03}.mmf').read_bytes() == data
    report = dict(originalPackage=PACKAGE, sourceUnchanged=True, renders=results, runs=runs)
    (destination / 'verification.json').write_text(json.dumps(report, indent=2))
    print(json.dumps(dict(scores=5, actualExports=10, frames=sum(r['frames'] for r in results),
                         commands=sum(r['commands'] for r in results), directCommands=sum(r['directCommands'] for r in results))))


if __name__ == '__main__': main()

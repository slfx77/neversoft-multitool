"""Package retained original-instruction height proof; never rerun or replace it.

Explicit initial banks/control bytes come from the pinned proof generator's
prepare/query loops. Every original result and source record remains unchanged.
This performs no cartridge, native emulator or production Core execution.
"""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]
PROOF = ROOT / 'TestOutput/gbc-thps2-collision/height-profiles/proof.json'
PROOF_SHA = 'c651a397f7433a7e995d582ff7ba1d3a22ae9465bf844903f3653d8b4352580b'
SOURCE = ROOT / 'tools/research/gbc/thps2_height_profiles.py'
SOURCE_SHA = 'bedfd3a3bf36bbeca73adb0a8e105c6273f314f31dab68871a1caf42da20bbb7'


def sha(data):
    return hashlib.sha256(data).hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, default=ROOT / 'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps2HeightProfiles.json')
    args = parser.parse_args()
    proof_bytes = PROOF.read_bytes()
    assert sha(proof_bytes) == PROOF_SHA
    assert sha(SOURCE.read_bytes()) == SOURCE_SHA
    report = json.loads(proof_bytes)
    assert report['allPrefixQueries'] == 13008 and len(report['cases']) == 52
    assert report['originalQueryInstructions'] == 757588 and report['nativeCallBoundaries'] == 0
    original_cases = json.dumps(report['cases'])
    case_inputs = []
    for ordinal, case in enumerate(report['cases']):
        selector, local = divmod(ordinal, 13)
        assert case['globalLevel'] == selector * 2
        shadow = (local * 13 + 5) & 127 if local < 10 else 5
        actual = (local * 31 + 71) & 127 if local < 10 else 71
        state = bytearray([0xA5, 0x5A, shadow, selector, 0x7D])
        if case['entry'] == 0x2E64:
            assert local >= 10
            state.extend(case['inputCamera'].to_bytes(2, 'little'))
            state.extend(case['inputScreenX'].to_bytes(2, 'little'))
        else:
            assert local < 10 and case['entry'] == 0x2E71
        assert case['result']['romBank'] == shadow
        assert case['result']['orderedWrites'][2] == [0x2E7C, 0xFFFA, shadow]
        case_inputs.append(dict(beforeControlHex=state.hex(), beforeRomBank=actual))
    assert original_cases == json.dumps(report['cases'])
    report['caseInputs'] = case_inputs
    report['portableProvenance'] = dict(
        retainedProofPath=PROOF.relative_to(ROOT).as_posix(), retainedProofSha256=PROOF_SHA,
        originalGeneratorPath=SOURCE.relative_to(ROOT).as_posix(), originalGeneratorSha256=SOURCE_SHA,
        packagerPath=Path(__file__).resolve().relative_to(ROOT).as_posix(),
        packagerSha256=sha(Path(__file__).read_bytes()),
        inputPolicy='Explicit initial metadata from pinned prepare/query generation. All source and result records are retained unchanged; no fresh original or native execution.')
    data = (json.dumps(report, indent=2) + '\n').encode('utf-8')
    with args.output.open('xb') as output:
        output.write(data)
    assert PROOF.read_bytes() == proof_bytes
    print(json.dumps(dict(status='PASS', bytes=len(data), sha256=sha(data), originalCases=52,
                          allPrefixQueries=13008, ownedCases=sum(case['result']['owned'] for case in report['cases']))))


if __name__ == '__main__':
    main()

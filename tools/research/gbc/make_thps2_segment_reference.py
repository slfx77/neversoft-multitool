"""Package completed original segment proof into a compact asset/query fixture.

No original or native execution is repeated. Original HL/read ownership and
flags independently confirm the selected source records before packaging.
Full register/write/read traces remain in the immutable retained proof.
"""
import argparse
import hashlib
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]
PROOF = ROOT / 'TestOutput/gbc-thps2-collision/segments-01/proof.json'
PROOF_SHA = '9d566446f676434ec481de64e018be4e1c578c3ac36dd41cd44c5c6aa84875ac'


def sha(data):
    return hashlib.sha256(data).hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, default=ROOT / 'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps2Segments.json')
    args = parser.parse_args()
    raw = PROOF.read_bytes()
    assert sha(raw) == PROOF_SHA
    proof = json.loads(raw)
    families = {family['name']: family for family in proof['families']}
    simple = {0x2EDD: 'interval4728', 0x2EF9: 'interval471c', 0x2F15: 'interval4710', 0x2F31: 'interval46c8'}
    cases = []
    for ordinal, row in enumerate(proof['originalCases']):
        entry, selector = row['entry'], row['selector']
        expected = row.get('expectedMatch')
        source = None
        if entry == 0x3077:
            record = proof['indexedPath']['records'][row['inputHL']]
            source = record['source']
            after = bytes.fromhex(row['afterControlHex'])
            assert after[:5] == record['word0'].to_bytes(2, 'little') + record['word1'].to_bytes(2, 'little') + bytes([record['selectorByte']])
            assert row['registers']['HL'] == source['address'] + 5
        else:
            if entry in simple:
                name, slot, index = simple[entry], 0, expected
            elif entry == 0x2F5E:
                name, slot, index = 'classifiedIntervals', expected[0] if expected is not None else 0, expected[1] if expected is not None else 0
            elif entry == 0x2FE0:
                name, slot, index = 'directionalSegments', row['direction'], expected
            elif entry in (0x30A6, 0x31A2):
                name, slot, index = 'slopeSegments', expected[0] if expected is not None else 0, expected[1] if expected is not None else 0
            else:
                assert entry == 0x323C
                name, slot, index = 'anchorNonzero' if row['direction'] else 'anchorZero', 0, expected[0] if expected is not None else 0
            matched = expected is not None
            if entry == 0x323C:
                assert row['registers']['BC'] >> 8 == (index if matched else 255)
            else:
                zero = bool(row['registers']['F'] & 0x80)
                assert zero == (not matched if entry in simple else matched)
            if matched:
                family = families[name]
                binding = family['lists'][selector * family['slotsPerLevel'] + slot]
                source = binding['records'][index]['source']
                advanced = 4 if entry == 0x31A2 else source['bytes']
                assert row['registers']['HL'] == (0xFFFB if entry == 0x2F5E else source['address'] + advanced), (ordinal, entry, source, row['registers'])
                last = row['originalDataReads'][-1]
                assert last[1] == source['bank']
                assert last[2] == source['address'] + (1 if entry == 0x323C else advanced - 1)
                if entry in (0x30A6, 0x31A2):
                    assert bytes.fromhex(row['afterControlHex'])[9] == (slot + 1 if slot < 4 else 0)
                if entry == 0x30A6:
                    assert row['registers']['BC'] == expected[2]
        cases.append(dict(originalOrdinal=ordinal, entry=entry, globalLevel=row['globalLevel'],
                          x=row['x'], y=row['y'], direction=row['direction'], inputHL=row['inputHL'],
                          expectedMatch=expected, source=source,
                          nativeSlotCode=bytes.fromhex(row['afterControlHex'])[9],
                          originalInstructions=row['originalInstructions']))
    assert len(cases) == 5435
    fixture = {key: proof[key] for key in ('romSha256', 'families', 'indexedPath', 'aliasGroups', 'bindings',
               'uniqueLists', 'uniqueCountedBytes', 'countedRecordBindings', 'sourceConsumers', 'mapper',
               'selectionTable', 'originalCallCount', 'originalInstructions', 'nativeHelperBoundaries')}
    fixture.update(schemaVersion=1, cases=cases, provenance=dict(retainedProofPath=PROOF.relative_to(ROOT).as_posix(),
                   retainedProofSha256=PROOF_SHA, originalGeneratorSha256=proof['sourceGeneratorSha256'],
                   packagerSha256=sha(Path(__file__).read_bytes()),
                   policy='Unchanged source graph and compact query results. Original flags and HL/physical final-read ownership confirm each matched record; no execution repeated.'))
    output = (json.dumps(fixture, separators=(',', ':')) + '\n').encode('utf-8')
    with args.output.open('xb') as stream:
        stream.write(output)
    assert sha(PROOF.read_bytes()) == PROOF_SHA
    print(json.dumps(dict(status='PASS', bytes=len(output), sha256=sha(output), cases=len(cases))))


if __name__ == '__main__':
    main()

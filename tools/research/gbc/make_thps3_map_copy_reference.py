"""Package retained original THPS3 copy evidence; does not execute Core or ROM."""
import argparse
import json
from pathlib import Path
import struct

from thps3_sprite_timeline import sha

PROOF_SHA = '57fb082a7b31eb561dd2747e038ee929acb6ad92ca349a8eedb4abd4a40087ac'


def compact(row):
    value = {key: item for key, item in row.items() if key not in ('events', 'cells')}
    actions = bytearray()
    for event in row['events']:
        kind, pc = event[:2]
        if kind == 'bank':
            bank, address, byte = event[3], event[2], event[3]
        else:
            bank, address, byte = event[2:]
        actions.extend(struct.pack('<BHBHB', {'bank': 0, 'read': 1, 'write': 2}[kind],
                                   pc, bank, address, byte))
    value.update(actionsHex=actions.hex(), cellCount=len(row['cells']))
    return value


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--proof', type=Path, default=Path('TestOutput/gbc-thps3-map-copy-03/proof.json'))
    parser.add_argument('--output', type=Path, default=Path('tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps3MapCopy.json'))
    args = parser.parse_args()
    raw = args.proof.read_bytes()
    assert sha(raw) == PROOF_SHA
    proof = json.loads(raw)
    value = {key: proof[key] for key in ('schemaVersion', 'romSha256', 'scope', 'taskBindings',
             'descriptorCount', 'descriptors', 'sourceEvidence', 'states', 'triggerGateCases',
             'rejectedResearchInputs', 'resultingAuthoredRasters', 'totals')}
    value['originalProof'] = dict(path=str(args.proof).replace('\\', '/'), bytes=len(raw), sha256=PROOF_SHA)
    value['actionEncoding'] = '7-byte records: kind u8 (bank=0/read=1/write=2), instruction u16le, bank u8, address u16le, value u8'
    value['cases'] = [compact(row) for row in proof['cases']]
    producer = proof['dynamicProducer']
    value['dynamicProducer'] = {key: item for key, item in producer.items() if key != 'calls'}
    value['dynamicProducer']['calls'] = [compact(row) for row in producer['calls']]
    value['retainedCaptureAudit'] = {key: proof['retainedCaptureAudit'][key]
                                     for key in ('traceFiles', 'traceRows', 'exactCopyBoundaryRows')}
    encoded = (json.dumps(value, indent=2) + '\n').encode()
    args.output.write_bytes(encoded)
    print(json.dumps(dict(bytes=len(encoded), sha256=sha(encoded), cases=len(value['cases']),
                          producerCalls=len(producer['calls']), rasterContexts=len(value['resultingAuthoredRasters']))))


if __name__ == '__main__':
    main()

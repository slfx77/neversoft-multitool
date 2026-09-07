#!/usr/bin/env python3
"""Retain native register/WRAM observations as portable C# test expectations.

This never calls the Python collision transcription or a C# implementation.
Expected results are copied directly from successful native capture phases.
"""
import argparse
import csv
import hashlib
import json
from pathlib import Path

SHA = '1320a14ccfcd0e36a578620ea943da13655f85ed2a99f31eb96bd43b7bde57ec'
ROOT = Path(__file__).resolve().parents[3]


def u16(data, offset):
    return int.from_bytes(data[offset:offset+2], 'little')


def flags(wram):
    return {name: wram[int(name, 16)-0xc000] for name in ('D7CC', 'D7CD', 'D7CE', 'D7D1')}


def registers(row):
    result = {name: int(row[name], 16) for name in ('A','B','C','D','E','F','H','L','PC','SP')}
    result.update(BC=result['B']*256+result['C'], DE=result['D']*256+result['E'], HL=result['H']*256+result['L'])
    return result


def rows(path):
    with path.open() as stream:
        return list(csv.DictReader(stream, delimiter='\t'))


def metadata(folder):
    run = json.loads((folder / 'run.json').read_text())
    assert run['status'] == 'exited' and run['exitCode'] == 0 and run['probeCompleted'] and run['originalsUnchanged']
    assert run['originalHashes'][run['originalRom']] == SHA
    return run


def evidence(folder, names):
    return dict(capture=folder.relative_to(ROOT).as_posix(),
        sha256={name: hashlib.sha256((folder/name).read_bytes()).hexdigest() for name in names})


def state_inputs(wram):
    return dict(level=wram[0x9b3], heightReductionD812=u16(wram, 0x1812),
        maximumX=u16(wram, 0x9ce), maximumY=u16(wram, 0x9d0))


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument('--controlled', type=Path, default=ROOT/'TestOutput/gbc-bizhawk/thps3-collision-controlled-01')
    ap.add_argument('--output', type=Path, default=ROOT/'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps3CollisionNative.json')
    args = ap.parse_args()
    report = dict(schemaVersion=1, sourceSha256=SHA,
        expectationPolicy='Register and memory expectations copied directly from retained native TSV/WRAM phases; neither production code nor the Python collision model generates expected outputs',
        controlled=[], naturalQueries=[], naturalColumns=[], naturalVertical=[])
    for folder in sorted(args.controlled.resolve().iterdir()):
        if not folder.is_dir():
            continue
        case = metadata(folder)['intervention']['case']
        phases = {row['phase']: row for row in rows(folder/'collision.tsv')}
        wram = (folder/'injected_wram.bin').read_bytes()
        returned_wram = (folder/'return_wram.bin').read_bytes()
        native = dict(id=case['id'], kind=case['kind'], sourceCell=case['cell'], **state_inputs(wram),
            input=registers(phases['injected']), activePlane=wram[0x17d0], inputFlags=flags(wram),
            returned=registers(phases['return']), returnedFlags=flags(returned_wram),
            evidence=evidence(folder, ['collision.tsv','interventions.tsv','injected_wram.bin','return_wram.bin']))
        if case['kind'] != 'mask':
            name = 'class' if case['kind'] == 'span' else 'return'
            native['rawReturn'] = registers(phases['raw'])
            native['classified'] = registers(phases[name])
            native['classifiedFlags'] = flags((folder/(name+'_wram.bin')).read_bytes())
        if case['kind'] == 'span':
            native['anchorEntry'] = registers(phases['anchor-entry'])
            native['nativeAnchorBytesHex'] = returned_wram[0x17b9:0x17c0].hex()
        report['controlled'].append(native)
    assert len(report['controlled']) == 30
    base = ROOT/'TestOutput/gbc-bizhawk'
    def natural(name, address):
        folder = base/name
        assert metadata(folder)['intervention'] is None
        result = []
        for row in rows(folder/'trace.tsv'):
            assert int(row['registered_address'],16) == int(row['PC'],16) == address
            if int(row['bus_FF8B'],16) != 2:
                continue
            stem = f"watch_{int(row['hit']):06d}_frame_{int(row['frame']):06d}"
            wram = (folder/(stem+'_wram.bin')).read_bytes()
            result.append((row, registers(row), wram, evidence(folder,['trace.tsv',stem+'_wram.bin'])))
        return result
    for row, reg, wram, proof in natural('thps3-collision-query-01',0x6698):
        report['naturalQueries'].append(dict(frame=int(row['frame']), **state_inputs(wram),
            inputX=reg['BC'], inputY=reg['DE'], returned=reg, evidence=proof))
    entries = natural('thps3-collision-mask-entry-01',0x66c3)
    returns = natural('thps3-collision-mask-return-01',0x6684)
    for entry, returned in zip(entries,returns,strict=True):
        erow, ereg, ewram, eproof = entry
        rrow, rreg, rwram, rproof = returned
        assert erow['frame'] == rrow['frame'] and ereg['SP']+2 == rreg['SP']
        report['naturalColumns'].append(dict(frame=int(erow['frame']), shape=ereg['A'],
            inputX=ereg['BC'], inputY=ereg['DE'], returned=rreg, entryEvidence=eproof, returnEvidence=rproof))
    for row, reg, wram, proof in natural('thps3-collision-solver-return-01',0x412e):
        report['naturalVertical'].append(dict(frame=int(row['frame']), **state_inputs(wram),
            worldX=u16(wram,0x179d), worldY=u16(wram,0x17a0), activePlane=wram[0x17a6],
            returned=reg, returnedFlags=flags(wram), evidence=proof))
    assert [len(report[key]) for key in ('naturalQueries','naturalColumns','naturalVertical')] == [16,16,5]
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(report,indent=2)+'\n')
    print(json.dumps(dict(controlled=30,naturalQueries=16,naturalColumns=16,naturalVertical=5,output=str(args.output))))


if __name__ == '__main__':
    main()

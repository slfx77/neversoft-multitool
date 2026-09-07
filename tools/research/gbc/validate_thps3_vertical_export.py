"""Run/verify actual vertical collision exports against original ROM instructions."""
from __future__ import annotations
import argparse
import json
import os
from pathlib import Path
import subprocess
import time

from thps3_vertical_collision import ROOT, ROM, SHA, MappedCpu, sha, initial_wram, run_original
from thps3_collision import Collision
from thps3_levels import compressed, u16


def flags(value):
    return {key[0].lower()+key[1:]: number for key, number in value.items()}


def source(rom, actual, bank, address, length, descriptor):
    offset = bank * 16384 + address - (0x4000 if bank else 0)
    assert actual['bank'] == bank and actual['address'] == address
    assert actual['romOffset'] == offset and actual.get('bytes', actual.get('storedBytes')) == length
    assert actual.get('sha256', actual.get('storedSha256')) == sha(rom[offset:offset+length])
    assert actual['romEndExclusive'] == offset+length
    assert actual['descriptorOffset'] == descriptor


def anchor(rom, value, x, y):
    cpu = MappedCpu(rom); cpu.write_mem(0x2150, 2); cpu.mem[0xFF8B] = 2
    cpu.pc = 0x584A; cpu.sp = 0xFFDC; cpu.mem[0xFFDC:0xFFDE] = (0x412E).to_bytes(2, 'little')
    cpu.r[7] = value; cpu.set_pair(0, x); cpu.set_pair(1, y)
    while cpu.pc != 0x412E:
        assert cpu.executed < 4096
        cpu.step()
    return cpu


def validate(rom, path, case):
    actual = json.loads(path.read_text())
    assert actual['schemaVersion'] == 1 and actual['mode'] == 'verticalSearch'
    assert actual['sourceSha256'] == SHA and actual['sourceName'] == 'game.gbc'
    assert actual['defaultedOptions'] == []
    assert '6619' in actual['scope'] and 'no movement' in actual['scope']
    search = actual['search']; level = case['level']; base = 0x3610 + level * 40
    assert {key: search[key] for key in ('levelIndex', 'worldX', 'worldY', 'activePlaneD7D0', 'heightReductionD812', 'maximumSteps')} == dict(
        levelIndex=level, worldX=case['x'], worldY=case['y'], activePlaneD7D0=case['plane'],
        heightReductionD812=case['heightReduction'], maximumSteps=case['limit'])
    wram, width, height = initial_wram(rom, level, case['heightReduction'])
    expected = run_original(rom, wram, case['x'], case['y'], case['plane'], case['limit'])
    assert expected['bounded']
    for name, value in expected['returned'].items(): assert search[name.lower()] == value
    assert search['flags'] == flags(expected['returnedFlags'])
    assert search['activePlaneD7D0'] == expected['planeLatch']
    steps = search['steps']; queries = [step for step in steps if step['query'] is not None]
    columns = [step for step in steps if step['column'] is not None]
    assert [step['index'] for step in steps] == list(range(len(steps)))
    assert len(queries) == len(expected['queries']) and len(columns) == len(expected['columns'])
    model = Collision(rom)
    prefix_bytes = (max(wram[6*4096:6*4096+width*height])+1)*8
    for step, native in zip(queries, expected['queries']):
        query = step['query']; raw = model.query(wram, native['x'], native['y'])
        for key, reference in (('bc','inputX'),('de','inputY'),('lookupX','clampedX'),('lookupY','clampedY'),
            ('cellIndex','cellIndex'),('metatileIndex','metatileIndex'),('quadrant','quadrant'),
            ('shape','shape'),('plane','plane'),('hl','word'),('wramBank','wramBank')):
            assert query[key] == raw[reference]
        assert query['levelIndex'] == level
        assert query['maximumLookupX'] == width*16-1 and query['maximumLookupY'] == height*16-1-case['heightReduction']
        assert query['heightReductionD812'] == case['heightReduction']
        assert query['wramAddress'] == 0xD000 + (raw['cellIndex'] & 4095)
        assert query['mapDecodedOffset'] == raw['cellIndex'] & 4095
        source(rom, query['dictionaryWordSource'], raw['sourceBank'], raw['sourceAddress'], 2, base+36)
        source(rom, query['dictionaryPrefixSource'], wram[0x9B0], u16(wram,0x9B1), prefix_bytes, base+36)
        field = base + 27 + (raw['cellIndex'] >> 12)*3
        metadata, decoded, stored = compressed(rom, field)
        source(rom, query['mapSource'], metadata['bank'], metadata['cpuAddress'], len(stored), field)
        assert query['mapSource']['decodedBytes'] == len(decoded)
        assert query['mapSource']['decodedSha256'] == sha(decoded)
        assert query['mapSource']['slot'] == 6+(raw['cellIndex'] >> 12)
        assert query['mapSource']['wramBank'] == raw['wramBank'] and query['mapSource']['wramAddress'] == 0xD000
        classified = step['classification']
        assert classified['a'] == native['resultClass'] and classified['f'] == native['returnFlags']
        assert classified['hl'] == native['rawWord'] and classified['nativeReturnAddress'] == native['nativeReturnAddress']
        assert classified['matchesPlane'] == (raw['plane'] == (case['plane'] & 3))
        assert classified['flags'] == flags(native['flags']) and step['beforeFlags'] == flags(native['beforeFlags'])
        assert step['column'] is None
    for step, native in zip(columns, expected['columns']):
        column = step['column']; regs = native['returned']
        assert column['shape'] == native['shape'] and column['inputX'] == native['x'] and column['inputY'] == native['y']
        assert column['hit'] == native['hit']
        for key in ('A','F','DE','HL'): assert column[key.lower()] == regs[key]
        assert column['b']*256 + column['c'] == regs['BC']
        assert column['row'] == ((regs['DE']-native['y']) & 65535)
        source(rom, column['maskSource'], 0, 0x3AB4+native['shape']*16, 16, None)
        assert step['query'] is None and step['classification'] is None and step['beforeFlags'] is None
    is_anchor = not search['restoredWorldYOffset']
    assert is_anchor == (search['a'] >= 16)
    anchor_instructions = 0
    if is_anchor:
        native = anchor(rom, search['a'], search['bc'], search['de']); emitted = actual['anchor']
        for key, value in dict(a=native.r[7], f=native.f, bc=native.pair(0), de=native.pair(1), hl=native.pair(2)).items():
            assert emitted[key] == value
        assert emitted['nativeAnchorBytesHex'] == native.mem[0xD7B9:0xD7C0].hex()
        assert emitted['class'] == search['a'] and emitted['inputX'] == search['bc'] and emitted['inputY'] == search['de']
        assert emitted['span'] == native.mem[0xD7BA] and emitted['orientation'] == native.mem[0xD7BB]
        anchor_instructions = native.executed
    else: assert actual['anchor'] is None
    return dict(name=case['name'], bytes=path.stat().st_size, sha256=sha(path.read_bytes()),
        lookups=len(queries), masks=len(columns), originalInstructions=expected['instructions']+anchor_instructions)


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--rom',type=Path,default=ROM); parser.add_argument('--cli',type=Path)
    parser.add_argument('--output',type=Path,required=True); parser.add_argument('--report',type=Path,required=True)
    args=parser.parse_args(); rom=args.rom.read_bytes(); stamp=args.rom.stat().st_mtime_ns
    assert sha(rom)==SHA
    output=args.output.resolve(); report=args.report.resolve()
    assert output.is_relative_to(ROOT/'TestOutput') and report.is_relative_to(ROOT/'TestOutput') and not report.is_relative_to(output)
    assert not report.exists()
    golden=json.loads((ROOT/'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps3VerticalCollision.json').read_text())
    cases=list(golden['native'])
    for level in range(9):
        for larger in (False,True):
            cases.append(next(row for row in golden['source'] if row['level']==level and row['bounded'] and (row['returned']['A']>=16)==larger))
    cases.append(next(row for row in golden['source'] if row['bounded'] and row['returnedFlags']['D7CD']!=row['returnedFlags']['D7CE']))
    checks=[]; runs=[]
    binary=args.cli.resolve() if args.cli else None
    identity=dict(sha256=sha(binary.read_bytes()),mtimeNs=binary.stat().st_mtime_ns) if binary else None
    for case in cases:
        path=output/(case['name']+'.json')
        if binary:
            assert not path.exists()
            command=['dotnet',str(binary),'gbc-collision',str(args.rom.resolve()),'--vertical','-o',str(path)]
            for key,value in dict(level=case['level'],x=case['x'],y=case['y'],**{'active-plane':case['plane'],
                'height-reduction':case['heightReduction'],'max-steps':case['limit']}).items(): command+=['--'+key,str(value)]
            started=time.time(); result=subprocess.run(command,cwd=ROOT,capture_output=True,text=True,encoding='utf-8',errors='replace',timeout=60,
                creationflags=subprocess.CREATE_NO_WINDOW if os.name=='nt' else 0)
            runs.append(dict(command=command,exitCode=result.returncode,seconds=time.time()-started,stdout=result.stdout,stderr=result.stderr))
            assert result.returncode==0,(case['name'],result.stdout,result.stderr)
        checks.append(validate(rom,path,case))
    assert {p.name for p in output.iterdir()}=={case['name']+'.json' for case in cases}
    assert args.rom.read_bytes()==rom and args.rom.stat().st_mtime_ns==stamp
    if binary: assert identity==dict(sha256=sha(binary.read_bytes()),mtimeNs=binary.stat().st_mtime_ns)
    result=dict(passed=True,sourceSha256=SHA,originalsUnchanged=True,application=identity,runs=runs,artifacts=checks,
        totals=dict(files=len(checks),bytes=sum(r['bytes'] for r in checks),lookups=sum(r['lookups'] for r in checks),
                    masks=sum(r['masks'] for r in checks),originalInstructions=sum(r['originalInstructions'] for r in checks)))
    report.parent.mkdir(parents=True,exist_ok=True); report.write_text(json.dumps(result,indent=2)+'\n')
    print(json.dumps(result['totals']))


if __name__=='__main__': main()

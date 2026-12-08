"""Validate bank3D arithmetic rules against retained source traces and observed native pairs."""
from __future__ import annotations

import argparse
from collections import Counter
import csv
import gzip
import io
import json
from pathlib import Path

from thps3_audio import DEFAULT_ROM, ROOT, SHA, require, sha
from thps3_sequence_3d_model import Model
from thps3_sequences_3d import Bank3DCpu
from validate_audio_events_export import write_report


def validate(rom_path,native):
    protected={}
    def read(path):
        path=path.resolve(strict=True);stat=path.stat();data=path.read_bytes()
        require(stat.st_size<=32*1024*1024,'Model verification input bound exceeded')
        protected[path]=(stat.st_size,stat.st_mtime_ns,sha(data));return data
    rom=read(rom_path);require(len(rom)==1048576 and sha(rom)==SHA,'Unverified cartridge')
    counts=Counter();source_reads=set();original_instructions=0;compared_writes=0
    cases=[];representative=None
    def check(model,entry,selector,expected,name):
        nonlocal compared_writes
        result=model.operation(entry,selector)
        expected_writes=[(e['instructionAddress'],e['register'],e['value']) for e in expected['writes']]
        require(result['state'].hex()==expected['afterHex'],f'{name}: all111-byte state differs')
        require(result['writes']==expected_writes,f'{name}: ordered writes differ')
        source_reads.update(result['sourceReads']);compared_writes+=len(result['writes'])
        return result
    directory=ROOT/'TestOutput/gbc-thps3-sequences-3d'
    paths=[directory/f'primary-{slot:02}.json.gz' for slot in range(32)]
    paths.extend((directory/'secondary-31.json.gz',directory/'retained-stream-endpoint-input.json.gz'))
    for path in paths:
        trace=json.loads(gzip.decompress(read(path)))
        if 'operations' in trace:
            model=Model(rom,bytes.fromhex(trace['initialHex']),0xBB,1);operations=trace['operations']
        else:
            operations=[trace['operation']]
            representative=bytes.fromhex(operations[0]['beforeHex'])
            model=Model(rom,representative,trace['nr51Input'],trace['ieInput'])
        for i,op in enumerate(operations):
            require(bytes(model.s).hex()==op['beforeHex'],'Retained source trace is not sequential')
            check(model,op['entry'],op['selector'],op,f'{path.name}/{i}');counts['retainedSourceCalls']+=1
    require(representative is not None,'Missing retained native input fixture')
    def source_case(state,entry,selector,nr51,ie,name):
        nonlocal original_instructions
        cpu=Bank3DCpu(rom);cpu.mem[0xC400:0xC46F]=state;cpu.mem[0xFF25]=nr51;cpu.mem[0xFFFF]=ie
        expected=cpu.operation(entry,selector);original_instructions+=cpu.executed
        model=Model(rom,state,nr51,ie);result=check(model,entry,selector,expected,name)
        require(result['nr51']==cpu.mem[0xFF25] and result['ie']==cpu.mem[0xFFFF],name+': hardware result differs')
        actions=[dict(pc=pc,kind=kind) for pc,kind in ((0x478F,'DI'),(0x47A1,'EI')) if cpu.executed_pcs[pc]]
        require([{k:e[k] for k in ('pc','kind')} for e in result['interruptActions']]==actions,name+': DI/EI action order differs')
        cases.append(dict(name=name,entry=entry,selector=selector,beforeHex=state.hex(),nr51=nr51,ie=ie,
            afterHex=result['state'].hex(),writes=result['writes'],actions=result['interruptActions'],
            requests=result['streamRequests'],originalInstructions=cpu.executed))
        counts['additionalSourceCases']+=1
    # Live restored context: changing selection must retain every unselected or
    # bank3F-only byte. These are explicit source inputs, not gameplay reachability.
    for slot in range(32):
        state=bytearray(representative)
        state[0x35:0x45]=bytes((17*i+3)&255 for i in range(16));state[0x6D]=0xA5
        source_case(bytes(state),0x4000,slot,0x24,0xE1,f'warm-primary-{slot:02}')
    for slot in range(8):
        for priority in (0,1,2,0x7F,0x80,0xFF):
            for nr51 in (0,0xBB,0xFF):
                for ie in (0,1,0xFF):
                    state=bytearray(representative);state[0x6E]=priority;state[0x6D]=0xA5
                    source_case(bytes(state),0x4003,slot,nr51,ie,f'stream-{slot}-{priority}-{nr51}-{ie}')
    for active in (0x17,0x46,0xFF):
        for priority in (0,1,2,0x7F,0x80,0x81,0xFE,0xFF):
            state=bytearray(representative);state[0x5F]=active;state[0x60]=0xC4;state[0x66]=priority
            source_case(bytes(state),0x4003,31,0xBB,1,f'secondary31-{active}-{priority}')
    for canary in (0,1,0x7F,0x80,0xFF):
        source_case(bytes([canary]*111),0x4009,None,canary,canary,f'timer-init-{canary}')
    native_results=[]
    if native is not None:
        native=native.resolve(strict=True)
        comparison=json.loads(read(native/'sequence-source-comparison.json'))
        require(comparison['matched'] and comparison['originalsUnchanged'],'Native instruction comparison must pass first')
        def rows(name):return list(csv.DictReader(io.StringIO(read(native/name).decode()),delimiter='\t'))
        states=rows('states.tsv');writes=rows('writes.tsv');inputs=rows('inputs.tsv')
        before={int(r['operation']):r for r in states if r['kind']=='before'}
        after={int(r['operation']):r for r in states if r['kind']=='after'}
        for item in comparison['results']:
            if item['phase'] in ('Timer','StreamSetup'):continue
            first=before[item['operation']];last=after[item['operation']]
            start,end=int(first['event']),int(last['event']);raw=bytes.fromhex(first['AFBCDEHL_hex'])
            model=Model(rom,bytes.fromhex(first['state_hex']),int(first['nr51_hex'],16),int(first['ie_hex'],16))
            result=model.operation(int(first['PC'],16),raw[5] if item['phase'] in ('Primary','Secondary') else None)
            expected=[(int(r['PC'],16),int(r['register'],16),int(r['A_before_write'],16)) for r in writes if start<int(r['event'])<end]
            require(result['state'].hex()==last['state_hex'] and result['writes']==expected,'Semantic model differs from native '+str(item['operation']))
            expected_actions=[(int(r['PC'],16),r['kind']) for r in inputs if start<int(r['event'])<end and r['kind'] in ('DI','EI')]
            require([(a['pc'],a['kind']) for a in result['interruptActions']]==expected_actions,'Native DI/EI actions differ')
            require(result['nr51']==int(last['nr51_hex'],16) and result['ie']==int(last['ie_hex'],16),'Native hardware results differ')
            source_reads.update(result['sourceReads']);compared_writes+=len(expected);counts['nativeCalls']+=1
            native_results.append(dict(operation=item['operation'],phase=item['phase'],writes=len(expected),matched=True))
    state=bytearray(representative);state[0x5F:0x61]=bytes(2)
    model=Model(rom,bytes(state),0x42,0xE1);failed=False
    try:model.operation(0x4006)
    except ValueError:failed=True
    require(failed and bytes(model.s)==state and model.nr51==0x42 and model.ie==0xE1 and not model.writes,'Failed semantic operation did not roll back')
    for path,expected in protected.items():
        stat=path.stat();require((stat.st_size,stat.st_mtime_ns,sha(path.read_bytes()))==expected,'Model comparison input changed')
    return dict(schemaVersion=1,romSha256=SHA,matched=True,originalsUnchanged=True,counts=dict(counts),
        retainedCensusRerun=False,newOriginalInstructions=original_instructions,comparedRegisterWrites=compared_writes,
        immutableDataAddresses=len(source_reads),immutableAddresses=sorted(source_reads),sourceCases=cases,nativeResults=native_results,
        transactionalFailureChecked=True,scope='Separately expressed full111-byte arithmetic and source-pointer rules, exact ordered writes and explicit NR51/IE/DI/EI; no clock, game queue/mode policy or APU. Retained source traces are consumed without repeating their census.',
        sourceHashes={str(p.relative_to(ROOT)):v[2] for p,v in protected.items()}),protected


def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--rom',type=Path,default=DEFAULT_ROM)
    parser.add_argument('--native',type=Path)
    parser.add_argument('--output',type=Path,default=ROOT/'TestOutput/gbc-thps3-sequences-3d/model-validation.json')
    args=parser.parse_args();output=args.output.resolve()
    require(output.is_relative_to((ROOT/'TestOutput').resolve()),'Model report must stay in TestOutput')
    result,protected=validate(args.rom,args.native);write_report(output,result,protected)
    print(json.dumps({k:result[k] for k in ('matched','counts','newOriginalInstructions','comparedRegisterWrites','immutableDataAddresses','transactionalFailureChecked')}))


if __name__=='__main__':main()

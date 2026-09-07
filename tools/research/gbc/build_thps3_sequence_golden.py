"""Build deterministic THPS3 sequencer fixtures without the translated model.

Raw BizHawk pairs and retained original-instruction traces provide expectations;
explicit edge cases execute original SM83 instructions. No C# or Python state
model participates in expected state/register generation.
"""
from __future__ import annotations

import argparse
import csv
import gzip
import io
import json
from pathlib import Path
import struct

from thps3_audio import DEFAULT_ROM, ROOT, SHA, require, sha
from thps3_sequences import BASE, SIZE, SequenceCpu
from validate_audio_events_export import unique_object, write_report


def put16(state,at,value):state[at:at+2]=(value&65535).to_bytes(2,'little')


def build(rom_path: Path,trace_root: Path,native_roots: list[Path]) -> tuple[dict,dict]:
    protected={}
    def read(path,limit=16*1024*1024):
        path=path.resolve(strict=True);stat=path.stat()
        require(path.is_file() and stat.st_size<=limit,'Golden input byte bound exceeded')
        raw=path.read_bytes();protected[path]=(stat.st_size,stat.st_mtime_ns,sha(raw));return raw
    def json_file(path):return json.loads(read(path),object_pairs_hook=unique_object)
    rom=read(rom_path,1048576)
    require(len(rom)==1048576 and sha(rom)==SHA,'Unverified cartridge')
    native=SequenceCpu(rom)

    def source_case(label,state,entry=0x4006,selector=None):
        native.mem[BASE:BASE+SIZE]=state
        hits=native.executed_pcs[0x4891]
        output=native.operation(entry,selector)
        row=dict(label=label,entry=entry,selector=selector,beforeHex=bytes(state).hex(),afterHex=output['afterHex'],
                 writes=[[x['instructionAddress'],x['register'],x['value']] for x in output['writes']],
                 sourceInstructions=output['instructions'])
        if entry==0x4003:row['accepted']=native.executed_pcs[0x4891]>hits
        return row

    captures=[]
    for root in native_roots:
        manifest=json_file(root/'run.json')
        require(manifest['probeCompleted'] and manifest['originalsUnchanged'] and manifest['interventionValid'],
                'Native capture is incomplete/unverified')
        require(manifest['originalHashes'][str(rom_path.resolve())]==SHA,'Native cartridge differs')
        def table(name):return list(csv.DictReader(io.StringIO(read(root/name).decode()),delimiter='\t'))
        states,writes=table('sequence-states.tsv'),table('sequence-writes.tsv')
        require(len(states)<=2400 and len(writes)<=32768,'Native row bound exceeded')
        before,after,grouped={},{},{}
        for row in states:
            target=before if row['kind']=='before' else after if row['kind']=='after' else None
            key=int(row['operation'])
            require(target is not None and key not in target and int(row['depth'])==1 and int(row['bank'],16)==63,
                    'Invalid/duplicate/nested native state pair')
            target[key]=row
        require(before.keys()==after.keys(),'Incomplete native state pairs')
        for ordinal,row in enumerate(writes,1):
            key=int(row['operation']);pc=int(row['PC'],16);raw=bytes.fromhex(row['instruction_hex'])
            require(key in before and int(row['ordinal'])==ordinal and int(row['bank'],16)==63,'Invalid native event owner/ordinal/bank')
            offset=0xFC000+pc-0x4000
            require(0x4000<=pc<=0x48F0 and raw and rom[offset:offset+len(raw)]==raw,'Native instruction source differs')
            grouped.setdefault(key,[]).append([pc,int(row['register'],16),int(row['A_before_write'],16)])
        rows=[]
        for key,first in sorted(before.items()):
            last=after[key]
            require(all(first[field]==last[field] for field in ('phase','SP','return_PC')),'Native return boundary differs')
            entry={'Primary':0x4000,'Secondary':0x4003,'Update':0x4006}[first['phase']]
            selector=bytes.fromhex(first['AFBCDEHL_hex'])[5] if entry!=0x4006 else None
            require(int(first['PC'],16)==entry and int(last['write_ordinal'])-int(first['write_ordinal'])==len(grouped.get(key,[])),
                    'Native entry/event range differs')
            sample=dict(operation=key,frame=int(first['frame']),entry=entry,selector=selector,
                        beforeHex=first['state_hex'],afterHex=last['state_hex'],writes=grouped.get(key,[]))
            if entry==0x4003:
                proof=source_case('nativeRequestGate',bytes.fromhex(first['state_hex']),entry,selector)
                require(proof['afterHex']==sample['afterHex'] and proof['writes']==sample['writes'],'Native request source gate differs')
                sample['accepted']=proof['accepted']
            rows.append(sample)
        captures.append(dict(name=root.name,intervention=manifest['intervention'],
            interventionApplications=manifest['interventionApplications'],
            traceHashes={path.name:value[2] for path,value in protected.items() if path.parent==root.resolve()},
            cases=rows))

    census=json_file(trace_root/'census.json');scenarios=[]
    require(census['romSha256']==SHA and len(census['scenarios'])==39,'Unexpected source census')
    for case in census['scenarios']:
        meta=case['trace'];name=meta['path']
        require(Path(name).name==name,'Trace input path must be one file name')
        raw=read(trace_root/name)
        require(len(raw)==meta['bytes'] and sha(raw)==meta['sha256'],'Source trace compressed hash differs')
        with gzip.GzipFile(fileobj=io.BytesIO(raw)) as stream:decoded=stream.read(32*1024*1024+1)
        require(len(decoded)<=32*1024*1024 and len(decoded)==meta['decodedBytes'] and sha(decoded)==meta['decodedSha256'],
                'Source trace decoded hash/extent differs')
        trace=json.loads(decoded,object_pairs_hook=unique_object)
        calls=trace['setup'][:2]+trace['musicPrefix']+trace['setup'][2:]+trace['steps'][:120]
        rows=[]
        for index,call in enumerate(calls):
            if index:require(calls[index-1]['afterHex']==call['beforeHex'],'Source trace continuity differs')
            encoded=b''.join(struct.pack('<HHB',x['instructionAddress'],x['register'],x['value']) for x in call['writes'])
            require(sha(bytes.fromhex(call['afterHex']))==call['afterSha256'] and sha(encoded)==call['writesSha256'],
                    'Source state/write digest differs')
            row={key:call[key] for key in ('entry','selector','afterSha256','writesSha256')}
            row['writes']=len(call['writes'])
            if call['entry']==0x4003:
                proof=source_case('scenarioRequestGate',bytes.fromhex(call['beforeHex']),call['entry'],call['selector'])
                require(proof['afterHex']==call['afterHex'],'Scenario source gate differs')
                row['accepted']=proof['accepted']
            rows.append(row)
        scenarios.append(dict(kind=trace['kind'],slot=trace['slot'],sourceTraceSha256=meta['sha256'],
                              initialHex=calls[0]['beforeHex'],calls=rows))

    def seed():
        native.mem[BASE:BASE+SIZE]=bytes(SIZE)
        native.operation(0x4000,0);native.operation(0x4000,1);native.operation(0x4006)
        return bytes(native.mem[BASE:BASE+SIZE])
    initial=seed();edges=[]
    for slot in range(7):
        for pattern in range(3):
            state=bytes(SIZE) if pattern==0 else bytes([165])*SIZE if pattern==1 else bytes((i*17)&255 for i in range(SIZE))
            edges.append(source_case(f'warmPrimary/{slot}/{pattern}',state,0x4000,slot))
    for slot in range(32):
        for target in (255,0x17,0x46):
            for priority in (0,1,127,128,255):
                state=bytearray((i*17)&255 for i in range(SIZE));put16(state,0x5F,BASE+target);state[0x66]=priority
                edges.append(source_case(f'priority/{slot}/{target}/{priority}',state,0x4003,slot))
    mapped=rom[:0x4000]+rom[0xFC000:0x100000]
    values={value:mapped.index(value,0,0x4000) for value in (0,1,2)}
    for mode in (0,1,2):
        for accumulator in (0,2047,65534,65535):
            state=bytearray(initial);state[0]=2
            state[0x0B]=state[0x10]=state[0x13]=2
            put16(state,0x0C,0x48F7);put16(state,0x11,values[2]);put16(state,0x14,values[mode])
            put16(state,0x0E,accumulator);state[0x16]=255
            edges.append(source_case(f'pitchArithmetic/{mode}/{accumulator}',state))
    for count in (0,2,255):
        state=bytearray(initial);state[0]=2;state[0x0B]=state[0x10]=state[0x13]=count
        edges.append(source_case(f'counterWrap/{count}',state))
    for channel,at in enumerate((0,0x17,0x2E,0x46)):
        state=bytearray(initial);state[at:at+2]=bytes([1,1]);put16(state,at+2,0x4C80)
        require(mapped[0x4C80:0x4C83]==bytes.fromhex('29fd29'),'Explicit immutable FD input differs')
        edges.append(source_case(f'fdDispatch/{channel}/explicitImmutableContext',state))
    state=bytearray(initial);state[0x17]=2;state[0x22]=1;put16(state,0x23,0x59B1)
    forced=source_case('forcedFixedRom/expiry',state)
    require(bytes.fromhex(forced['afterHex'])[0x22:0x25]==bytes([225,1,0]),'Forced fixed-ROM expectation differs')
    edges.append(forced)
    control=json_file(trace_root/'control-flow.json')
    wave_fe=next(node['event']['source']['address'] for row in control['primary'] if row['channel']==2
                 for node in row['nodes'] if node['event']['event']==254)
    state=bytearray(initial);state[0x2E:0x30]=bytes([1,1]);put16(state,0x30,wave_fe)
    edges.append(source_case('waveAlternateLevel/FE',state))
    for path,identity in protected.items():
        stat=path.stat();require((stat.st_size,stat.st_mtime_ns,sha(path.read_bytes()))==identity,'Golden input changed')
    return dict(schemaVersion=1,romSha256=SHA,scope='Raw native pairs, retained original-instruction traces and explicit original-instruction state seeds; no translated model in expected outputs',
        writeHashEncoding='Repeated little-endian u16 instruction PC, u16 APU register, u8 value',
        nativeCaptures=captures,sourceScenarios=scenarios,sourceEdgeCases=edges,
        originalEdgeInstructions=native.executed,originalsUnchanged=True),protected


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--rom',type=Path,default=DEFAULT_ROM)
    parser.add_argument('--source-traces',type=Path,default=ROOT/'TestOutput/gbc-thps3-sequences-1200')
    parser.add_argument('--output',type=Path,default=ROOT/'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps3AudioSequences.json')
    args=parser.parse_args()
    captures=[ROOT/'TestOutput/gbc-bizhawk'/name for name in ('thps3-sequence-natural-03','thps3-sequence-effect-01')]
    report,protected=build(args.rom,args.source_traces,captures)
    write_report(args.output,report,protected)
    print(json.dumps(dict(nativeCases=sum(len(row['cases']) for row in report['nativeCaptures']),
        sourceScenarios=len(report['sourceScenarios']),sourceCalls=sum(len(row['calls']) for row in report['sourceScenarios']),
        edgeCases=len(report['sourceEdgeCases']),originalEdgeInstructions=report['originalEdgeInstructions'])))


if __name__=='__main__':main()

"""Portable bank3D expectations from retained original instructions and raw native pairs.

No arithmetic model or production code participates in expected values.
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
from thps3_sequences_3d import Bank3DCpu
from validate_audio_events_export import write_report


def build(rom_path,native_root):
    protected={}
    def read(path):
        path=path.resolve(strict=True);stat=path.stat();raw=path.read_bytes()
        require(len(raw)<=32*1024*1024,'Portable fixture input bound exceeded')
        protected[path]=(stat.st_size,stat.st_mtime_ns,sha(raw));return raw
    rom=read(rom_path);require(len(rom)==1048576 and sha(rom)==SHA,'Unverified cartridge')
    trace_root=ROOT/'TestOutput/gbc-thps3-sequences-3d'
    scenarios=[];edges=[];native=[];timers=[];instructions=0;representative=None
    def source_case(label,state,entry,selector,nr51,ie):
        nonlocal instructions
        cpu=Bank3DCpu(rom);cpu.mem[0xC400:0xC46F]=state;cpu.mem[0xFF25]=nr51;cpu.mem[0xFFFF]=ie
        result=cpu.operation(entry,selector);instructions+=cpu.executed
        events=[(x['instructionAddress'],x['register'],x['value']) for x in result['writes']]
        actions=[dict(pc=pc,kind=kind,afterWrites=next(i+1 for i,e in enumerate(events) if e[0]==0x478D))
            for pc,kind in ((0x478F,'Disable'),(0x47A1,'Enable')) if cpu.executed_pcs[pc]]
        requests=[]
        require(len(cpu.stream_requests)<=1,'Unexpected multiple stream requests in one original operation')
        for request in cpu.stream_requests:
            slot=request['selector']
            requests.append(dict(slot=slot,previousPriority=request['priority'],sourcePriority=rom[0xF4000+0x14BE+slot*6],
                accepted=bool(cpu.executed_pcs[0x473C])))
        row=dict(label=label,entry=entry,selector=selector,beforeHex=bytes(state).hex(),afterHex=result['afterHex'],
            nr51=nr51,ie=ie,nr51After=cpu.mem[0xFF25],ieAfter=cpu.mem[0xFFFF],writes=events,
            interruptActions=actions,streamRequests=requests,sourceInstructions=cpu.executed)
        if entry==0x4003:row['accepted']=bool(cpu.executed_pcs[0x473C] if selector<8 else cpu.executed_pcs[0x46DB])
        return row
    paths=[trace_root/f'primary-{i:02}.json.gz' for i in range(32)]
    paths += [trace_root/'secondary-31.json.gz',trace_root/'retained-stream-endpoint-input.json.gz']
    for path in paths:
        raw=read(path);trace=json.loads(gzip.decompress(raw))
        calls=trace.get('operations') or [trace['operation']]
        initial=bytes.fromhex(trace.get('initialHex',calls[0]['beforeHex']))
        nr51=trace.get('nr51Input',0xBB);ie=trace.get('ieInput',1)
        first_hardware=(nr51,ie);rows=[]
        if 'operation' in trace:representative=initial
        for i,call in enumerate(calls):
            if i:require(calls[i-1]['afterHex']==call['beforeHex'],'Retained original calls are not continuous')
            expected=[(x['instructionAddress'],x['register'],x['value']) for x in call['writes']]
            row=dict(entry=call['entry'],selector=call['selector'],afterSha256=sha(bytes.fromhex(call['afterHex'])),
                writesSha256=sha(b''.join(struct.pack('<HHB',*event) for event in expected)),writes=len(expected))
            if call['entry']==0x4003:
                gate=source_case('retainedGate',bytes.fromhex(call['beforeHex']),call['entry'],call['selector'],nr51,ie)
                require(gate['afterHex']==call['afterHex'] and gate['writes']==expected,'Retained original request differs')
                row['accepted']=gate['accepted']
            for _,address,value in expected:
                if address==0xFF25:nr51=value
                if address==0xFFFF:ie=value
            row.update(nr51After=nr51,ieAfter=ie);rows.append(row)
        scenarios.append(dict(name=path.name,traceSha256=sha(raw),initialHex=initial.hex(),nr51=first_hardware[0],ie=first_hardware[1],calls=rows))
    require(representative is not None,'No original endpoint input')
    for slot in range(32):
        state=bytearray(representative);state[0x35:0x45]=bytes((17*i+3)&255 for i in range(16));state[0x6D]=0xA5
        edges.append(source_case(f'warmPrimary/{slot}',state,0x4000,slot,0x24,0xE1))
    for slot in range(8):
        for priority in (0,1,2,0x7F,0x80,0xFF):
            for nr51 in (0,0xBB,0xFF):
                for ie in (0,1,0xFF):
                    state=bytearray(representative);state[0x6E]=priority;state[0x6D]=0xA5
                    edges.append(source_case(f'stream/{slot}/{priority}/{nr51}/{ie}',state,0x4003,slot,nr51,ie))
    for active in (0x17,0x46,0xFF):
        for priority in (0,1,2,0x7F,0x80,0x81,0xFE,0xFF):
            state=bytearray(representative);state[0x5F]=active;state[0x60]=0xC4;state[0x66]=priority
            edges.append(source_case(f'secondary31/{active}/{priority}',state,0x4003,31,0xBB,1))
    for canary in (0,1,0x7F,0x80,0xFF):edges.append(source_case(f'timerInitialize/{canary}',bytes([canary]*111),0x4009,None,canary,canary))
    manifest=json.loads(read(native_root/'run.json'));comparison=json.loads(read(native_root/'sequence-source-comparison.json'))
    require(manifest['probeCompleted'] and manifest['originalsUnchanged'] and manifest['intervention'] is None and comparison['matched'],
        'Native trace did not pass independent verification')
    def table(name):return list(csv.DictReader(io.StringIO(read(native_root/name).decode()),delimiter='\t'))
    states,writes,inputs=table('states.tsv'),table('writes.tsv'),table('inputs.tsv')
    before={int(r['operation']):r for r in states if r['kind']=='before'};after={int(r['operation']):r for r in states if r['kind']=='after'}
    for result in comparison['results']:
        key=result['operation'];first,last=before[key],after[key]
        start,end=int(first['event']),int(last['event'])
        require(all(first[f]==last[f] for f in ('phase','SP','return_PC')),'Native return boundary changed')
        events=[r for r in writes if start<int(r['event'])<end]
        phase=result['phase']
        if phase=='StreamSetup':continue
        row=dict(operation=key,frame=int(first['frame']),beforeHex=first['state_hex'],afterHex=last['state_hex'],
            nr51=int(first['nr51_hex'],16),ie=int(first['ie_hex'],16),nr51After=int(last['nr51_hex'],16),ieAfter=int(last['ie_hex'],16),
            writes=[[int(r['PC'],16),int(r['register'],16),int(r['A_before_write'],16)] for r in events])
        if phase=='Timer':
            row['writes']=[e for e in row['writes'] if 0xFF10<=e[1]<=0xFF26 or 0xFF30<=e[1]<=0xFF3F]
            row.update(interruptedBank=int(first['bank'],16),streamingModeEnabled=bytes.fromhex(first['context_hex'])[3]!=0)
            timers.append(row);continue
        row.update(entry=int(first['PC'],16),selector=bytes.fromhex(first['AFBCDEHL_hex'])[5] if phase in ('Primary','Secondary') else None,
            interruptActions=[dict(pc=int(r['PC'],16),kind='Disable' if r['kind']=='DI' else 'Enable',
                afterWrites=sum(int(e['event'])<int(r['event']) for e in events))
                for r in inputs if start<int(r['event'])<end and r['kind'] in ('DI','EI')])
        native.append(row)
    require(len(native)==246 and len(timers)==1010 and len(edges)==493,'Portable case census differs')
    for path,expected in protected.items():
        stat=path.stat();require((stat.st_size,stat.st_mtime_ns,sha(path.read_bytes()))==expected,'Golden input changed')
    return dict(schemaVersion=1,romSha256=SHA,
        scope='Retained original-instruction state/write digests,493 explicit original-code edge cases,246 raw native sequence pairs and1010 uninterrrupted native timer pairs. No translated model generates expectations.',
        writeHashEncoding='Repeated little-endian u16 instruction PC,u16 hardware register,u8 value',
        sourceScenarios=scenarios,sourceEdgeCases=edges,nativeCases=native,nativeTimerCases=timers,
        excludedNativeParents=[dict(operation=r['operation'],phase=r['phase'],reason=r['reason'],vectors=[int(e['PC'],16) for e in r['interrupts']])
            for r in comparison['excludedOperations']],originalEdgeInstructions=instructions,
        sourceHashes={str(path.relative_to(ROOT)):identity[2] for path,identity in protected.items()},originalsUnchanged=True),protected


def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--rom',type=Path,default=DEFAULT_ROM)
    parser.add_argument('--native',type=Path,default=ROOT/'TestOutput/gbc-bizhawk/thps3-sequence-3d-02')
    parser.add_argument('--output',type=Path,default=ROOT/'TestOutput/gbc-thps3-sequences-3d/staging/GbcThps3Bank3DAudioSequences.json')
    args=parser.parse_args();result,protected=build(args.rom,args.native);write_report(args.output,result,protected)
    print(json.dumps(dict(sourceCalls=sum(len(s['calls']) for s in result['sourceScenarios']),edgeCases=len(result['sourceEdgeCases']),
        nativeCalls=len(result['nativeCases']),nativeTimers=len(result['nativeTimerCases']),bytes=args.output.stat().st_size,sha256=sha(args.output.read_bytes()))))


if __name__=='__main__':main()

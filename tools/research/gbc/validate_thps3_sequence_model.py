"""Bounded independent bank3F model proof against source and native observations.

Expected bytes/writes come from retained raw BizHawk pairs, hashed source traces,
or fresh original-instruction calls with explicitly documented state seeds.
The model implements no SM83, CPU result registers, update clock or APU/PCM.
"""
from __future__ import annotations

import argparse
import csv
import gzip
import hashlib
import io
import json
from pathlib import Path
import struct

from thps3_audio import DEFAULT_ROM, ROOT, SHA, require, sha
from thps3_sequence_model import BASE, SIZE, CHANNELS, Model
from thps3_sequences import SequenceCpu
from validate_audio_events_export import unique_object, write_report


def put16(state,field,value):
    state[field:field+2]=(value&65535).to_bytes(2,'little')


class Inputs:
    def __init__(self):
        self.protected={}

    def read(self,path: Path,limit=16*1024*1024) -> bytes:
        path=path.resolve(strict=True);stat=path.stat()
        require(path.is_file() and stat.st_size<=limit,'Input exceeds byte bound')
        raw=path.read_bytes()
        require(len(raw)==stat.st_size,'Input changed during read')
        self.protected[path]=(stat.st_size,stat.st_mtime_ns,sha(raw))
        return raw

    def json(self,path: Path):
        return json.loads(self.read(path),object_pairs_hook=unique_object)

    def verify(self):
        for path,identity in self.protected.items():
            stat=path.stat()
            require((stat.st_size,stat.st_mtime_ns,sha(path.read_bytes()))==identity,'Input changed during proof')


def equal(result,expected_state,writes,label):
    require(result['state']==expected_state,
            f'{label}: state differs '+str([(hex(BASE+i),a,b) for i,(a,b) in
                enumerate(zip(result['state'],expected_state)) if a!=b]))
    require(result['writes']==writes,
            f'{label}: ordered source-PC/register/value writes differ: {result["writes"][:32]} != {writes[:32]}')


def source_sweep(inputs: Inputs,rom: bytes,root: Path) -> dict:
    census=inputs.json(root/'census.json')
    require(census['romSha256']==SHA,'Source census cartridge differs')
    require({(row['kind'],row['slot']) for row in census['scenarios']}==
            {('primary',i) for i in range(7)}|{('secondary',i) for i in range(32)},'Source scenario set differs')
    operations=events=decoded_bytes=0
    source_reads=set();cases=[]
    for scenario in census['scenarios']:
        meta=scenario['trace'];name=meta['path']
        require(Path(name).name==name,'Source trace path must be one file name')
        raw=inputs.read(root/name)
        require(len(raw)==meta['bytes'] and sha(raw)==meta['sha256'],'Source trace hash differs')
        with gzip.GzipFile(fileobj=io.BytesIO(raw)) as stream:
            decoded=stream.read(32*1024*1024+1)
        require(len(decoded)<=32*1024*1024 and len(decoded)==meta['decodedBytes'] and
                sha(decoded)==meta['decodedSha256'],'Source trace decoded hash/bound differs')
        decoded_bytes+=len(decoded)
        require(decoded_bytes<=128*1024*1024,'Aggregate source traces exceed byte bound')
        trace=json.loads(decoded,object_pairs_hook=unique_object)
        require(trace['kind']==scenario['kind'] and trace['slot']==scenario['slot'],'Trace identity differs')
        model=Model(rom,bytes.fromhex(trace['setup'][0]['beforeHex']))
        rows=trace['setup'][:2]+trace['musicPrefix']+trace['setup'][2:]+trace['steps']
        count=0
        for index,row in enumerate(rows):
            require(model.s.hex()==row['beforeHex'],f'{name}/{index}: source input continuity differs')
            result=model.operation(row['entry'],row['selector'])
            writes=[(x['instructionAddress'],x['register'],x['value']) for x in row['writes']]
            equal(result,bytes.fromhex(row['afterHex']),writes,f'{name}/{index}')
            source_reads.update(result['sourceReads']);count+=len(writes)
        operations+=len(rows);events+=count
        cases.append(dict(kind=trace['kind'],slot=trace['slot'],operations=len(rows),writes=count))
    expected_reads=set()
    for reader in census['readers']:
        for span in reader['sourceSpans']:
            expected_reads.update(range(span['address'],span['address']+span['bytes']))
    require(source_reads==expected_reads,'Independent model immutable source-read address union differs')
    require(events==census['registerWrites'],'Source aggregate write count differs')
    return dict(operations=operations,writes=events,immutableSourceAddresses=len(source_reads),
                expectedSourceInstructions=census['sourceInstructionsExecuted'],scenarios=cases,
                scope='Continuous independent model replay of all hashed source calls; exact immutable read-address union, full state and ordered writes')


def native_capture(inputs: Inputs,rom: bytes,rom_path: Path,directory: Path) -> dict:
    manifest=inputs.json(directory/'run.json')
    require(manifest['probeCompleted'] and manifest['originalsUnchanged'] and manifest['interventionValid'],
            'Native run was incomplete or failed source/intervention protection')
    require(manifest['audioSequenceMode'] in ('natural','effect') and
            manifest['originalHashes'][str(rom_path.resolve())]==SHA,'Native mode/cartridge differs')
    def table(name):
        return list(csv.DictReader(io.StringIO(inputs.read(directory/name).decode()),delimiter='\t'))
    states,writes,requests=(table(name) for name in ('sequence-states.tsv','sequence-writes.tsv','sequence-requests.tsv'))
    require(len(states)<=2400 and len(writes)<=32768 and len(requests)<=4096,'Native row bound exceeded')
    before,after,grouped={},{},{}
    for row in states:
        target=before if row['kind']=='before' else after if row['kind']=='after' else None
        key=int(row['operation'])
        require(target is not None and key not in target,'Invalid/duplicate native state row')
        require(int(row['bank'],16)==0x3F and int(row['depth'])==1,
                'Nested operation or different bank requires explicit separate replay')
        target[key]=row
    require(before.keys()==after.keys(),'Incomplete native operation pair')
    for ordinal,row in enumerate(writes,1):
        pc=int(row['PC'],16);raw=bytes.fromhex(row['instruction_hex'])
        require(int(row['ordinal'])==ordinal and int(row['bank'],16)==0x3F,'Native ordinal/bank differs')
        require(0x4000<=pc<=0x48F0 and raw and rom[0xFC000+pc-0x4000:0xFC000+pc-0x4000+len(raw)]==raw,
                'Native instruction-byte proof differs')
        key=int(row['operation'])
        require(key in before,'Native APU write is outside a complete operation')
        require(row['phase']==before[key]['phase'],'Native write phase differs')
        grouped.setdefault(key,[]).append((pc,int(row['register'],16),int(row['A_before_write'],16)))
    model=Model(rom,bytes(SIZE))
    cases=[]
    for key,first in sorted(before.items()):
        last=after[key]
        require(all(first[field]==last[field] for field in ('phase','SP','return_PC')),'Native return boundary differs')
        entry={'Primary':0x4000,'Secondary':0x4003,'Update':0x4006}[first['phase']]
        require(int(first['PC'],16)==entry,'Native entry veneer differs')
        raw=bytes.fromhex(first['AFBCDEHL_hex']);require(len(raw)==8,'Invalid native CPU context')
        model.s[:]=bytes.fromhex(first['state_hex'])
        result=model.operation(entry,raw[5])
        expected=grouped.get(key,[])
        equal(result,bytes.fromhex(last['state_hex']),expected,f'{directory.name}/{key}')
        require(int(last['write_ordinal'])-int(first['write_ordinal'])==len(expected),'Native pair ordinal range differs')
        cases.append(dict(operation=key,phase=first['phase'],beforeFrame=int(first['frame']),
                          afterFrame=int(last['frame']),writes=len(expected),afterSha256=sha(result['state'])))
    return dict(directory=str(directory),mode=manifest['audioSequenceMode'],operations=len(cases),writes=len(writes),
                excludedOperations=0,outsideWrites=0,intervention=manifest['intervention'],
                interventionApplications=manifest['interventionApplications'],requests=requests,cases=cases,
                scope='Direct raw native pairs versus independent state model; CPU result registers and cycles are deliberately outside this model')


def seeded_proofs(inputs: Inputs,rom: bytes,root: Path) -> dict:
    control=inputs.json(root/'control-flow.json')
    parameters=inputs.json(root/'parameter-flow.json')
    require(control['romSha256']==SHA and parameters['romSha256']==SHA,'Graph cartridge differs')
    native=SequenceCpu(rom);model=Model(rom,bytes(SIZE))
    digest=hashlib.sha256();counts={};events=0

    def compare(label,state,entry=0x4006,selector=None):
        nonlocal events
        native.mem[BASE:BASE+SIZE]=state
        model.s[:]=state
        expected=native.operation(entry,selector)
        result=model.operation(entry,selector)
        writes=[(x['instructionAddress'],x['register'],x['value']) for x in expected['writes']]
        equal(result,bytes.fromhex(expected['afterHex']),writes,label)
        counts[label.split('/')[0]]=counts.get(label.split('/')[0],0)+1
        events+=len(writes)
        digest.update(label.encode()+b'\0'+result['state'])
        digest.update(b''.join(struct.pack('<HHB',*row) for row in writes))
        require(native.executed<=10_000_000 and events<=500_000,'Seeded proof execution bound exceeded')
        return result

    def seed(primary=1,effect=None,update=False):
        native.mem[BASE:BASE+SIZE]=bytes(SIZE)
        native.operation(0x4000,0)
        native.operation(0x4000,primary)
        if update:native.operation(0x4006)
        if effect is not None:native.operation(0x4003,effect)
        return bytes(native.mem[BASE:BASE+SIZE])

    for graph in control['primary']:
        initial=seed(graph['selection']);base=CHANNELS[graph['channel']]
        for i,node in enumerate(graph['nodes']):
            state=bytearray(initial);pattern,order,transpose=node['before']
            state[base:base+2]=bytes([1,1]);put16(state,base+2,pattern)
            state[base+4]=transpose;put16(state,base+5,order)
            compare(f'primaryControl/{graph["selection"]}/{graph["channel"]}/{i}',state)
    for graph in control['secondary']:
        initial=seed(effect=graph['slot'])
        for i,node in enumerate(graph['nodes']):
            state=bytearray(initial);state[0x56:0x58]=bytes([1,1]);put16(state,0x58,node['before'])
            compare(f'secondaryControl/{graph["slot"]}/{i}',state)

    initial=seed(update=True)
    for instrument in parameters['instruments']:
        base=CHANNELS[instrument['channel']]
        for parameter in instrument['parameters']:
            counter=parameter['counterAddress']-BASE;pointer=parameter['pointerAddress']-BASE
            for i,node in enumerate(parameter['nodes']):
                state=bytearray(initial);state[base]=2;state[counter]=1;put16(state,pointer,node['before'])
                compare(f'parameterExpiry/{instrument["channel"]}/{instrument["index"]}/{parameter["name"]}/{i}',state)
            if parameter['boundary'] is not None:
                state=bytearray(initial);state[base]=2;state[counter]=1
                put16(state,pointer,parameter['boundary']['before'])
                result=compare('forcedFixedRom/expiry',state)
                require(result['state'][counter]==rom[0] and int.from_bytes(result['state'][pointer:pointer+2],'little')==1,
                        'Forced fixed-ROM expiry did not preserve source behavior')
    for graph in parameters['waveMemoryControl']:
        for i,node in enumerate(graph['nodes']):
            state=bytearray(initial);state[0x67]=1;put16(state,0x68,node['before'])
            compare(f'waveMemoryExpiry/{graph["selection"]}/{i}',state)

    for slot in range(7):
        for pattern in range(3):
            state=bytes(SIZE) if pattern==0 else bytes([165])*SIZE if pattern==1 else bytes((i*17)&255 for i in range(SIZE))
            compare(f'warmPrimary/{slot}/{pattern}',state,0x4000,slot)
    for slot in range(32):
        for target in (255,0x17,0x46):
            for priority in (0,1,127,128,255):
                state=bytearray((i*17)&255 for i in range(SIZE));put16(state,0x5F,BASE+target);state[0x66]=priority
                compare(f'priority/{slot}/{target}/{priority}',state,0x4003,slot)

    # Literal arithmetic expectations are expressed separately from Model.pitch:
    # 16-bit accumulated delta wraps, note addition wraps before table indexing,
    # pitch-mode0 ignores the note table, mode2 adds the accumulator, and all
    # emitted period highs are masked to three bits. Pointers select immutable
    # bytes as explicit retained context, without asserting asset ownership.
    mapped=rom[:0x4000]+rom[0xFC000:0x100000]
    value_at={value:mapped.index(value,0,0x4000) for value in (0,1,2)}
    for mode in (0,1,2):
        for accumulator in (0,2047,65534,65535):
            state=bytearray(initial);state[0]=2
            state[0x0B]=state[0x10]=state[0x13]=2
            put16(state,0x0C,0x48F7);put16(state,0x11,value_at[2]);put16(state,0x14,value_at[mode])
            put16(state,0x0E,accumulator);state[0x16]=255
            result=compare(f'pitchArithmetic/{mode}/{accumulator}',state)
            delta=int.from_bytes(mapped[0x48F7:0x48F9],'little')
            expected_acc=(accumulator+delta)%65536
            period=0 if mode==0 else int.from_bytes(mapped[0x48F9:0x48FB],'little')
            if mode!=1:period+=expected_acc
            period%=2048
            require(result['state'][0x0E:0x10]==expected_acc.to_bytes(2,'little'),'Literal pitch-accumulator expectation differs')
            pulse=[(reg,value) for pc,reg,value in result['writes'] if pc in (0x4189,0x418C)]
            require(pulse==[(0xFF14,period//256),(0xFF13,period%256)],'Literal wrapped-note/pitch-mode expectation differs')
    for count in (0,2,255):
        state=bytearray(initial);state[0]=2
        state[0x0B]=state[0x10]=state[0x13]=count
        result=compare(f'counterWrap/{count}',state)
        require(all(result['state'][at]==(count-1)%256 for at in (0x0B,0x10,0x13)),'Literal counter decrement differs')
        require(all(result['state'][at:at+2]==state[at:at+2] for at in (0x0C,0x11,0x14)),'Unexpired pointer changed')
    # The actual event corpus has no FD, but the source dispatch still defines
    # its behavior. Select immutable bytes as explicit retained pattern input;
    # this does not claim those bytes are an authored wave event or patch ROM.
    candidates=[at for at in range(0x48F7,0x7FFE) if mapped[at] not in (0,255) and mapped[at+1]==253]
    fd=next(at for at in candidates if mapped[at+2]<62 and
            0x4000<=int.from_bytes(mapped[0x4B11+2*mapped[at+2]:0x4B13+2*mapped[at+2]],'little')<0x7FF6)
    state=bytearray(initial);state[0x2E:0x30]=bytes([1,1]);put16(state,0x30,fd)
    result=compare('waveFdOrdinary/explicitImmutableContext',state)
    require(result['state'][0x30:0x32]==(fd+3).to_bytes(2,'little') and
            result['state'][0x45]==(253+state[0x32])%256,'Wave FD did not consume its ordinary instrument byte')
    require(not any(0x4434<=pc<=0x44F5 for pc,_,_ in result['writes']),'Fresh wave FD incorrectly ran its parameter tail')
    for channel in (0,1,3):
        base=CHANNELS[channel]
        state=bytearray(initial);state[base:base+2]=bytes([1,1]);put16(state,base+2,fd)
        result=compare(f'fdDispatch/{channel}/explicitImmutableContext',state)
        require(result['state'][base+2:base+4]==(fd+2).to_bytes(2,'little'),'Pulse/noise FD consumed an instrument byte')
        if channel in (0,1):
            expected_pcs=(0x4084,0x40F3) if channel==0 else (0x424A,0x42C4)
            require([(pc,value) for pc,_,value in result['writes'] if pc in expected_pcs]==
                    [(pc,state[base+7]) for pc in expected_pcs],'Pulse FD duplicate envelope order differs')
        else:
            require(result['state'][0x4F]==1 and not any(0x4590<=pc<=0x4658 for pc,_,_ in result['writes']),
                    'Noise FD did not defer its trigger and parameter tail')

    # Model errors must never leak a partially advanced state or write list.
    rollback=0
    for entry,selector,mutate in ((0x4000,7,None),(0x4003,32,None),(0x4006,None,0x8000),(0x4006,None,0xC40A)):
        state=bytearray(initial)
        if mutate is not None:
            state[0]=2;state[0x0B]=2;put16(state,0x0C,mutate)
        model.s[:]=state
        try:model.operation(entry,selector)
        except ValueError:pass
        else:raise ValueError('Expected explicit unsupported input failure')
        require(model.s==state and not model.writes and not model.source_reads,'Model failed-operation rollback differs')
        rollback+=1
    return dict(cases=counts,writes=events,originalInstructions=native.executed,aggregateSha256=digest.hexdigest(),
                rollbackAssertions=rollback,
                explicitFdInput=dict(bank=0x3F,address=fd,rawHex=mapped[fd:fd+3].hex(),
                                     policy='Immutable bytes selected as retained pattern input; not an authored-event ownership assertion'),
                scope='Full state/writes at every decoded control and parameter successor plus explicit warm initialization, priority, forced fixed-ROM and arithmetic inputs')


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--rom',type=Path,default=DEFAULT_ROM)
    parser.add_argument('--source-traces',type=Path,default=ROOT/'TestOutput/gbc-thps3-sequences-1200')
    parser.add_argument('--native',type=Path,action='append')
    parser.add_argument('--output',type=Path,default=ROOT/'TestOutput/gbc-thps3-sequences-1200/model-validation.json')
    args=parser.parse_args();inputs=Inputs();rom=inputs.read(args.rom,1048576)
    require(len(rom)==1048576 and sha(rom)==SHA,'Unverified cartridge')
    model_source=inputs.read(Path(__file__).with_name('thps3_sequence_model.py'))
    runner_source=inputs.read(Path(__file__).with_name('thps12_audio_instruction_probe.py'))
    result=dict(schemaVersion=1,romSha256=SHA,modelSha256=sha(model_source),sourceRunnerSha256=sha(runner_source),
                sourceSweep=source_sweep(inputs,rom,args.source_traces))
    print(json.dumps(dict(sourceOperations=result['sourceSweep']['operations'],sourceWrites=result['sourceSweep']['writes'])),flush=True)
    captures=args.native or [ROOT/'TestOutput/gbc-bizhawk'/name for name in ('thps3-sequence-natural-03','thps3-sequence-effect-01')]
    result['nativeCaptures']=[native_capture(inputs,rom,args.rom,path.resolve(strict=True)) for path in captures]
    print(json.dumps(dict(nativeOperations=sum(row['operations'] for row in result['nativeCaptures']),
                         nativeWrites=sum(row['writes'] for row in result['nativeCaptures']))),flush=True)
    result['seededProofs']=seeded_proofs(inputs,rom,args.source_traces)
    inputs.verify();result['matched']=result['originalsUnchanged']=True
    result['scope']='Independent 111-byte state and ordered source-PC/APU-write model; no CPU result, interrupt/update clock, APU or PCM equivalence'
    result['inputHashes']={str(path):identity[2] for path,identity in inputs.protected.items()}
    require(args.output.resolve().is_relative_to((ROOT/'TestOutput').resolve()),'Research output must remain under TestOutput')
    write_report(args.output,result,inputs.protected)
    print(json.dumps(dict(matched=True,seededProofs=result['seededProofs'],originalsUnchanged=True)))


if __name__=='__main__':
    main()

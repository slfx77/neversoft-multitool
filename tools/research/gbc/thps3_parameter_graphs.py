"""THPS3 bank3F typed instruments and parameter-stream source control graphs.

Interpretation follows the actual channel-specific readers. Native event-boundary
and counter-expiry calls independently check every descriptor and graph edge.
No pitch/envelope/APU rendering equivalence is implied by pointer-control proof.
"""
from __future__ import annotations

import argparse
from collections import Counter
import gzip
import json
from pathlib import Path

from thps3_audio import DEFAULT_ROM, ROOT, SHA, require, sha, source, sequence_records, secondary_effect_records
from thps3_sequence_graphs import BASE, SIZE, BANK, CHANNEL_BASES, cpu, get16, put16, investigate as control_graphs
from validate_audio_events_export import write_report


def mapped_rom(rom: bytes) -> bytes:
    return rom[:0x4000]+rom[BANK*0x4000:(BANK+1)*0x4000]


def ranges(rom: bytes, addresses: set[int]) -> list[dict]:
    result=[]
    for address in sorted(addresses):
        bank=0 if address<0x4000 else BANK
        if result and result[-1][0]==bank and result[-1][1]+result[-1][2]==address:
            result[-1][2]+=1
        else:
            result.append([bank,address,1])
    return [source(rom,*row) for row in result]


def parameter_graph(rom: bytes,start: int,width: int) -> dict:
    data=mapped_rom(rom)
    consumed=set()
    def read(at,size=1):
        require(0<=at and at+size<=len(data),"Parameter graph left mapped ROM")
        consumed.update(range(at,at+size));return data[at:at+size]
    pointer=start
    seen,nodes={},[]
    boundary=None
    while pointer not in seen:
        require(len(nodes)<16384,"Parameter graph exceeds pointer-state bound")
        seen[pointer]=len(nodes)
        before=pointer
        duration_at=pointer+width
        duration=read(duration_at)[0]
        pointer=duration_at+1
        redirect=None
        if duration==0:
            target=int.from_bytes(read(pointer,2),'little')
            redirect=target
            if not 0x4000<=target<0x8000:
                # A real CPU can read fixed ROM here. That does not establish
                # ownership of the target as part of this instrument: a fresh
                # event may replace the parameter before this expiry occurs.
                boundary=dict(before=before,durationAddress=duration_at,
                              redirect=target,reason='Redirect leaves bank3F; actual instrument lifetime required')
                break
            duration=read(target)[0]
            pointer=target+1
        value=read(pointer,width)
        nodes.append(dict(before=before,duration=duration,after=pointer,valueHex=value.hex(),redirect=redirect))
    return dict(initialPayloadPointer=start,payloadBytes=width,nodes=nodes,
                repeatNode=seen[pointer] if boundary is None else None,
                standaloneClosure=boundary is None,boundary=boundary,
                sourceRanges=ranges(rom,consumed),
                extentPolicy='Conditional counter-expiry reads; a standalone loop does not establish the actual instrument lifetime')


def specifications(channel: int):
    # name, source word offset, counter offset, pointer offset, value bytes.
    if channel in (0,1):
        return [('note',3,0x10,0x11,1),('pitchDelta',5,0x0B,0x0C,2),('pitchMode',7,0x13,0x14,1)]
    if channel==2:
        return [('waveLevel',0,7,8,1),('note',4,0x11,0x12,1),
                ('pitchDelta',6,0x0C,0x0D,2),('pitchMode',8,0x14,0x15,1)]
    return [('noisePolynomial',3,0x0A,0x0B,1),('noiseControl',5,0x0D,0x0E,1)]


def initial_state(rom: bytes) -> bytes:
    native=cpu(rom)
    native.r[3]=0;native.call(0x4000)
    native.r[3]=1;native.call(0x4000)
    native.call(0x4006)
    return bytes(native.mem[BASE:BASE+SIZE])


def check_parameter(rom: bytes,base_state: bytes,channel: int,counter: int,pointer: int,graph: dict) -> int:
    instructions=0
    for node in graph['nodes']:
        native=cpu(rom)
        native.mem[BASE:BASE+SIZE]=base_state
        # Suppress a fresh event on the target channel while preserving native
        # parameter update order. Wave-memory control is the final shared tail.
        if channel>=0:
            native.mem[CHANNEL_BASES[channel]]=2
        native.mem[counter]=1
        put16(native.mem,pointer,node['before'])
        native.call(0x4006,16384)
        require(native.mem[counter]==node['duration'] and get16(native.mem,pointer)==node['after'],
                f"Native parameter successor differs at {pointer:04X}, source {node['before']:04X}")
        instructions+=native.executed
    if graph['boundary'] is not None:
        boundary=graph['boundary']
        target=boundary['redirect']
        require(0<=target and target+1+graph['payloadBytes']<=0x4000,
                'Boundary probe requires explicit immutable fixed ROM context')
        native=cpu(rom)
        native.mem[BASE:BASE+SIZE]=base_state
        native.mem[CHANNEL_BASES[channel]]=2
        native.mem[counter]=1
        put16(native.mem,pointer,boundary['before'])
        native.call(0x4006,16384)
        require(native.mem[counter]==rom[target] and get16(native.mem,pointer)==target+1,
                'Forced fixed-ROM boundary differs from original instructions')
        graph['boundaryNativeProbe']=dict(explicitCounterSeed=1,pointerSeed=boundary['before'],
            afterCounter=native.mem[counter],afterPointer=get16(native.mem,pointer),
            contextSource=source(rom,0,target,1+graph['payloadBytes']),
            scope='Forced expiry with retained instrument; this is not an observed effect lifetime or asset extent')
        instructions+=native.executed
    return instructions


def check_observed_lifetimes(report: dict,trace_root: Path,protected: dict) -> None:
    """Audit bounded, hashed native-source traces without inventing lifetime edges."""
    def read_input(path: Path,limit: int) -> bytes:
        path=path.resolve(strict=True);stat=path.stat()
        require(stat.st_size<=limit,'Source trace input exceeds byte bound')
        value=path.read_bytes()
        protected[path]=(stat.st_size,stat.st_mtime_ns,sha(value))
        return value
    census_raw=read_input(trace_root/'census.json',8*1024*1024)
    census=json.loads(census_raw)
    require(census['romSha256']==SHA and len(census['scenarios'])==39,'Unexpected source trace census')
    require({(row['kind'],row['slot']) for row in census['scenarios']}==
            {('primary',i) for i in range(7)}|{('secondary',i) for i in range(32)},'Incomplete source scenario set')
    incomplete=[(instrument,parameter) for instrument in report['instruments']
                for parameter in instrument['parameters'] if not parameter['standaloneClosure']]
    observations=[dict(scenarios=set(),counterValues=Counter(),snapshots=0,boundarySnapshots=0,
                       replacementTransitions=0,expiryInputs=0) for _ in incomplete]
    total_decoded=0
    for scenario in census['scenarios']:
        name=scenario['trace']['path']
        require(Path(name).name==name,'Trace path must be one file name')
        compressed=read_input(trace_root/name,32*1024*1024)
        meta=scenario['trace']
        require(len(compressed)==meta['bytes'] and sha(compressed)==meta['sha256'],'Source trace hash differs')
        with gzip.open(trace_root/name,'rb') as stream:
            decoded=stream.read(32*1024*1024+1)
        require(len(decoded)<=32*1024*1024 and len(decoded)==meta['decodedBytes'] and
                sha(decoded)==meta['decodedSha256'],'Decoded source trace hash or bound differs')
        total_decoded+=len(decoded)
        require(total_decoded<=128*1024*1024,'Aggregate source traces exceed byte bound')
        trace=json.loads(decoded)
        require(trace['kind']==scenario['kind'] and trace['slot']==scenario['slot'],'Source trace identity differs')
        for section in ('setup','musicPrefix','steps'):
            for row in trace[section]:
                before,after=(bytes.fromhex(row[key]) for key in ('beforeHex','afterHex'))
                require(len(before)==SIZE and len(after)==SIZE,'Unexpected trace state size')
                for (_,parameter),observed in zip(incomplete,observations):
                    ptr=parameter['pointerAddress']-BASE;counter=parameter['counterAddress']-BASE
                    boundary=parameter['boundary']['before']
                    starts={parameter['initialPayloadPointer']}|{node['after'] for node in parameter['nodes']}
                    for state in (before,after):
                        pointer=get16(state,ptr)
                        if pointer in starts:
                            observed['snapshots']+=1
                            observed['scenarios'].add(name)
                        if pointer==boundary:
                            observed['boundarySnapshots']+=1
                            observed['counterValues'][state[counter]]+=1
                    if get16(before,ptr)==boundary:
                        if before[counter]==1:
                            observed['expiryInputs']+=1
                        if get16(after,ptr) not in starts:
                            observed['replacementTransitions']+=1
    for (_,parameter),observed in zip(incomplete,observations):
        values=observed.pop('counterValues')
        observed['scenarios']=sorted(observed['scenarios'])
        observed['counterRange']=[min(values),max(values)] if values else None
        observed['counterHistogram']=dict(sorted(values.items()))
        parameter['observedLifetime']=observed
    report['sourceTraceAudit']=dict(censusSha256=sha(census_raw),scenarios=39,decodedBytes=total_decoded,
        scope='Retained bounded source execution only; no assertion that every possible overlapping request preserves this lifetime')


def investigate(rom: bytes) -> dict:
    require(len(rom)==1048576 and sha(rom)==SHA,"Unverified cartridge")
    control=control_graphs(rom)
    data=mapped_rom(rom)
    usages={}
    for row in control['primary']:
        for node in row['nodes']:
            instrument=node.get('event',{}).get('instrument')
            if instrument is not None:
                usages.setdefault((row['channel'],instrument),dict(kind='primary',selection=row['selection'],node=node))
    effects={row['index']:row for row in secondary_effect_records(rom,BANK)}
    for row in control['secondary']:
        channel=1 if effects[row['slot']]['nativeChannelValue']==2 else 3
        for node in row['nodes']:
            instrument=node.get('event',{}).get('instrument')
            if instrument is not None:
                usages.setdefault((channel,instrument),dict(kind='secondary',slot=row['slot'],node=node))
    base_state=initial_state(rom)
    instruments,shared=[],[]
    instructions=control['sourceInstructionsExecuted']
    for (channel,index),usage in sorted(usages.items()):
        table=0x4B8D if channel==3 else 0x4B11
        pointer=int.from_bytes(data[table+index*2:table+index*2+2],'little')
        size=9 if channel in (0,1) else 10 if channel==2 else 7
        require(0x4000<=pointer and pointer+size<=0x8000,"Typed instrument leaves bank3F")
        raw=data[pointer:pointer+size]
        native=cpu(rom)
        native.mem[BASE:BASE+SIZE]=base_state
        base=CHANNEL_BASES[channel]
        node=usage['node']
        if usage['kind']=='primary':
            pattern,order,transpose=node['before']
            native.mem[base:base+2]=bytes([1,1])
            put16(native.mem,base+2,pattern)
            native.mem[base+4]=transpose
            put16(native.mem,base+5,order)
        else:
            native.r[3]=usage['slot'];native.call(0x4003)
            native.mem[0xC456:0xC458]=bytes([1,1])
            put16(native.mem,0xC458,node['before'])
        native.call(0x4006,16384)
        parameters=[]
        for name,at,counter,field,width in specifications(channel):
            target=int.from_bytes(raw[at:at+2],'little')
            require(get16(native.mem,base+field)==target and native.mem[base+counter]==1,
                    f"Native instrument fields differ: channel{channel} instrument{index}, {name}")
            try:
                graph=parameter_graph(rom,target,width)
            except ValueError as error:
                raise ValueError(f"channel {channel} instrument {index} {name} pointer {target:04X}: {error}") from error
            instructions+=check_parameter(rom,base_state,channel,base+counter,base+field,graph)
            parameters.append(dict(name=name,pointerSource=source(rom,BANK,pointer+at,2),
                                   counterAddress=base+counter,pointerAddress=base+field,**graph))
        if channel in (0,1):
            require(bytes(native.mem[base+7:base+9])==raw[1:3] and native.mem[base+10]==raw[0],"Pulse instrument header differs")
        elif channel==2:
            require(bytes(native.mem[base+10:base+12])==raw[2:4],"Alternate wave-level pointer differs")
            # Wave FE copies this retained word into the active level pointer
            # (43C3..43D2) and sets its counter1 before the normal parameter tail.
            alternate=int.from_bytes(raw[2:4],'little')
            graph=parameter_graph(rom,alternate,1)
            instructions+=check_parameter(rom,base_state,channel,base+7,base+8,graph)
            parameters.append(dict(name='alternateWaveLevel',pointerSource=source(rom,BANK,pointer+2,2),
                counterAddress=base+7,pointerAddress=base+8,retainedPointerAddress=base+10,
                activation='Wave FE copies the retained pointer into the active level pointer and sets counter1',**graph))
        else:
            require(bytes(native.mem[base+7:base+9])==raw[1:3],"Noise instrument envelope header differs")
        instructions+=native.executed
        instruments.append(dict(channel=channel,index=index,source=source(rom,BANK,pointer,size),
                                pointerSource=source(rom,BANK,table+index*2,2),rawHex=raw.hex(),parameters=parameters))
    for row in sequence_records(rom,BANK):
        if row['waveInitialization'] is None:
            continue
        pointer=row['waveInitialization']['envelopeAddress']
        graph=parameter_graph(rom,pointer,2)
        instructions+=check_parameter(rom,base_state,-1,0xC467,0xC468,graph)
        shared.append(dict(selection=row['index'],kind='waveMemoryRegisterAndValue',**graph))
    return dict(schemaVersion=1,romSha256=SHA,instruments=instruments,waveMemoryControl=shared,
                sourceInstructionsExecuted=instructions,
                scope="Typed instrument and parameter-pointer/expiry grammar checked against original instructions; pitch arithmetic, update timing, hardware envelopes and PCM still require complete state review")


def main() -> None:
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--rom',type=Path,default=DEFAULT_ROM)
    parser.add_argument('--output',type=Path,default=ROOT/'TestOutput/gbc-thps3-sequences-1200/parameter-flow.json')
    parser.add_argument('--source-traces',type=Path,default=ROOT/'TestOutput/gbc-thps3-sequences-1200')
    args=parser.parse_args()
    path=args.rom.resolve(strict=True);stat=path.stat();rom=path.read_bytes()
    result=investigate(rom)
    protected={path:(stat.st_size,stat.st_mtime_ns,sha(rom))}
    check_observed_lifetimes(result,args.source_traces.resolve(strict=True),protected)
    for original,identity in protected.items():
        current=original.stat()
        require((current.st_size,current.st_mtime_ns,sha(original.read_bytes()))==identity,
                'Input changed during parameter proof')
    require((path.stat().st_size,path.stat().st_mtime_ns,sha(path.read_bytes()))==protected[path],"ROM changed during parameter proof")
    write_report(args.output,result,protected)
    print(json.dumps(dict(instruments=len(result['instruments']),parameters=sum(len(x['parameters']) for x in result['instruments']),
                         parameterStates=sum(len(g['nodes']) for x in result['instruments'] for g in x['parameters']),
                         waveControls=len(result['waveMemoryControl']),instructions=result['sourceInstructionsExecuted'])))


if __name__=='__main__':
    main()

"""Portable THPS2 art-service fixtures from original instructions and native bytes.

The builder never invokes the translated decoder or any C# implementation.
All expected call states, payloads, history hashes and register events come
from the original SM83 instructions. Native expectations come from retained
capture bytes and retain their narrower field-comparison scope.
"""
from __future__ import annotations

import argparse
from collections import Counter
import json
from pathlib import Path

from thps2_art_service import ArtCpu, ROM, ROOT, ROM_SHA256
from thps2_sprites import art_census
from thps2_levels import capture_bytes, sha, word

CONTROL_RANGES = (
    ('object',0xC911,39),('character',0xC273,1),('request',0xC3FE,3),
    ('decoder',0xC629,17),('scratchFrame',0xC007,1),('queue',0xC02F,47),
    ('bankShadow',0xC021,1),('bankFlagsScratch',0xC000,1),('hramScratch',0xFFFA,3))
NATIVE_ADDRESSES = tuple(address+i for _,address,count in CONTROL_RANGES for i in range(count))
NATIVE_ADDRESS_SET = frozenset(NATIVE_ADDRESSES)
CONTROL_BYTES = len(NATIVE_ADDRESSES)+3
assert CONTROL_BYTES == 116


def control(cpu):
    return bytes(cpu.mem[address] for address in NATIVE_ADDRESSES)+bytes((cpu.bank,cpu.wram_bank,cpu.vram_bank))


def buffers(cpu):
    bank=cpu.bank2()
    return bank[:512],bank[2048:4096]


def delta(before,after):
    return [[i,value] for i,value in enumerate(after) if before[i]!=value]


class OriginalCpu(ArtCpu):
    def __init__(self,rom,wram=None):
        super().__init__(rom,wram)
        self.owned_writes=Counter()

    def write_mem(self,address,value):
        if hasattr(self,'owned_writes'):
            if address in NATIVE_ADDRESS_SET:
                kind='control'
            elif 0xC7C0 <= address < 0xC800:
                kind='localStack'
            elif (0xD000 <= address < 0xD200 or 0xD800 <= address < 0xE000) and self.wram_bank==2:
                kind='artBufferOrHistory'
            elif 0x2000 <= address < 0x4000:
                kind='romMapper'
            elif address in (0xFF4F,0xFF51,0xFF52,0xFF53,0xFF54,0xFF55,0xFF70):
                kind='transferOrBankRegister'
            else:
                raise AssertionError(f'Write outside compact art contract at {self.current_pc:04X}: {address:04X}')
            self.owned_writes[(kind,address)]+=1
        super().write_mem(address,value)


def call(cpu,address,*,full_buffers=False):
    before=control(cpu);events=len(cpu.events);transfers=len(cpu.transfers)
    instructions=cpu.call(address,100000)
    after=control(cpu);output,history=buffers(cpu)
    row=dict(entry=address,controlChanges=delta(before,after),stateSha256=sha(after+output+history),
             registerWrites=[[item[key] for key in ('pc','register','value','romBank','wramBank','vramBank')]
                             for item in cpu.events[events:]],
             transfers=cpu.transfers[transfers:],originalInstructions=instructions)
    if address==0x2502:
        row.update(decoderHex=cpu.mem[0xC629:0xC63A].hex(),outputSha256=sha(output),historySha256=sha(history))
    if address in (0x24CA,0x24CE):
        row.update(returnA=cpu.r[7],returnFlags=cpu.f)
    if full_buffers:
        row['buffers']=dict(outputHex=output.hex(),historyHex=history.hex())
    return row


def baseline(rom,character=0,mode=0):
    cpu=OriginalCpu(rom)
    cpu.mem[0xC911]=0xC2
    cpu.mem[0xC915]=0xFE
    cpu.mem[0xC273]=character
    cpu.mem[0xC3FF]=255
    cpu.mem[0xC400]=(mode+1)%4
    cpu.mem[0xC62D]=0x7B
    cpu.mem[0xC62E]=0xA5
    cpu.mem[0xC007]=0x5A
    cpu.mem[0xFFFA:0xFFFD]=bytes((0x11,0x22,0x33))
    return cpu


def source_case(rom,character,mode,index,record,template,full_buffers=False,stale_buffers=False,vram_bank=0):
    cpu=baseline(rom,character,mode)
    cpu.vram_bank=vram_bank;cpu.mem[0xFF4F]=vram_bank
    if stale_buffers:
        # Nonzero retained bytes outside the per-frame clear. Keep exactly the
        # source-proven pre-write seed zero; every other retained byte varies.
        cpu.wram[8192:12288]=bytes((i*73+19)&255 for i in range(4096))
        cpu.wram[0x2FDC:0x2FEE]=bytes(18)
    initial=control(cpu);output,history=buffers(cpu)
    result=dict(character=character,mode=mode,frame=index,descriptor=record['descriptor'],
        descriptorHex=rom[record['descriptor']['offset']:record['descriptor']['offset']+4].hex(),
        kind=record['kind'],initialControlChanges=delta(template,initial),initialStateSha256=sha(initial+output+history),
        initialBuffers=dict(outputSha256=sha(output),historySha256=sha(history)),calls=[])
    if full_buffers or stale_buffers:
        result['initialBuffers'].update(outputHex=output.hex(),historyHex=history.hex())
    cpu.r[7]=index;cpu.r[0]=mode
    result['calls'].append(call(cpu,0x24CE,full_buffers=full_buffers))
    assert cpu.f&128 and cpu.mem[0xC3FE]==1
    for _ in range(16):
        result['calls'].append(call(cpu,0x2502,full_buffers=full_buffers))
        if not cpu.mem[0xC3FE]:break
    else:raise AssertionError('Service call bound')
    assert cpu.mem[0xC03A]==1 and not cpu.transfers
    result['calls'].append(call(cpu,0x0680,full_buffers=full_buffers))
    assert cpu.mem[0xC056]==4 and not cpu.transfers
    result['calls'].append(call(cpu,0x0358,full_buffers=full_buffers))
    assert cpu.mem[0xC056]==0 and len(cpu.transfers)==1
    payload=bytes(cpu.mem[0x8000:0x8200])
    result.update(finalControlHex=control(cpu).hex(),decodedPayloadSha256=sha(payload),decodedPayloadBytes=len(payload),
        sourceInstructions=sum(item['originalInstructions'] for item in result['calls']))
    assert result['decodedPayloadSha256']==record['uploadedSha256']
    if full_buffers:result['decodedPayloadHex']=payload.hex()
    return result,cpu.owned_writes


def native_golden(rom):
    progress_dir=ROOT/'TestOutput/gbc-bizhawk/thps2-sprites-timeline-01'
    run=json.loads((progress_dir/'run.json').read_text())
    assert run['probeCompleted'] and run['originalsUnchanged']
    path=progress_dir/'timeline.tsv';requests=[];active=None;observations=[]
    for line in path.read_text().splitlines():
        fields=line.split('\t')
        if len(fields)!=15:continue
        number=int(fields[1]);side=fields[2];fixed=bytes.fromhex(fields[13]);io=bytes.fromhex(fields[14])
        if side=='after' and fixed[0x3FE]==1 and fixed[0x400]==1:
            cpu=ArtCpu(rom,fixed+bytes(28672));cpu.mem[0xFF00:]=io
            cpu.bank=fixed[0x21];cpu.wram_bank=(io[0x70]&7) or 1;cpu.vram_bank=io[0x4F]&1
            assert cpu.wram_bank==1 and cpu.vram_bank==0
            active=len(requests)
            requests.append(dict(frame=number,character=fixed[0x273],mode=fixed[0x400],sourceFrame=fixed[0x3FF],
                initialControlHex=control(cpu).hex(),bankInputPolicy='Recorded C021 shadow supplied as the explicit source ROM-bank input; WRAM/VRAM banks come from recorded IO. This is not a separate hardware ROM-bank measurement.',
                historyInputPolicy='Explicit zero history for portable source replay; only the 18-byte pre-write seed is independently established as native zero. Compare only the observed fixed-WRAM fields below.',
                observed=[]))
        if side!='before' or fixed[0x629]!=3:continue
        assert active is not None
        request=requests[active]
        assert (fixed[0x273],fixed[0x400],fixed[0x3FF])==(request['character'],request['mode'],request['sourceFrame'])
        observation=dict(frame=number,serviceOrdinal=len(request['observed']),decoderHex=fixed[0x629:0x63A].hex(),
            requestHex=fixed[0x3FE:0x401].hex(),objectKind=fixed[0x911],objectFrame=fixed[0x915],
            fixedWramSha256=sha(fixed),ioHramSha256=sha(io))
        request['observed'].append(observation);observations.append(observation)
    assert len(requests)==6 and len(observations)==29
    endpoint_dir=ROOT/'TestOutput/gbc-bizhawk/thps2-sprites-compressed-01'
    endpoint_run=json.loads((endpoint_dir/'run.json').read_text())
    assert endpoint_run['probeCompleted'] and endpoint_run['originalsUnchanged']
    stem=endpoint_dir/'frame_003200';physical=capture_bytes(stem,'wram')
    cpu=ArtCpu(rom,physical)
    io=capture_bytes(stem,'io');hram=capture_bytes(stem,'hram')
    assert len(io)==256 and len(hram)==127 and physical[0x2B]==0x11
    assert io[0x80:0xFF]==hram
    cpu.mem[0xFF00:]=io
    cpu.wram_bank=io[0x70]&7 or 1;cpu.vram_bank=io[0x4F]&1
    assert cpu.wram_bank==1 and cpu.vram_bank==0
    initial=control(cpu)
    endpoints=[]
    for frame in (3220,3240):
        end=endpoint_dir/f'frame_{frame:06}';fixed=capture_bytes(end,'wram');vram=capture_bytes(end,'vram')
        endpoints.append(dict(frame=frame,decoderHex=fixed[0x629:0x63A].hex(),requestHex=fixed[0x3FE:0x401].hex(),
            objectKind=fixed[0x911],objectFrame=fixed[0x915],outputHex=fixed[0x2000:0x2200].hex(),
            historyHex=fixed[0x2800:0x3000].hex(),untouchedGapSha256=sha(fixed[0x2200:0x2800]),
            vramHex=vram[:512].hex(),stateSha256=sha(end.with_suffix('.State').read_bytes()),wramSha256=sha(fixed),vramSha256=sha(vram)))
    return dict(schemaVersion=1,romSha256=ROM_SHA256,
        expectedDataPolicy='All expectation bytes below are retained native capture bytes; no translated model or source runner produces the expected values.',
        progress=dict(directory=str(progress_dir.relative_to(ROOT)),traceSha256=sha(path.read_bytes()),
            runSha256=sha((progress_dir/'run.json').read_bytes()),intervention=run['intervention'],requests=requests,
            compareFields=['decoder[17]','request[3]','object[0]','object[4]']),
        endpoint=dict(directory=str(endpoint_dir.relative_to(ROOT)),initialFrame=3200,
            runSha256=sha((endpoint_dir/'run.json').read_bytes()),initialStateSha256=sha(stem.with_suffix('.State').read_bytes()),
            initialControlHex=initial.hex(),initialOutputHex=physical[0x2000:0x2200].hex(),
            initialBankInputPolicy='Caller-explicit ROM bank 1, replaced before any switched-ROM source read. WRAM/VRAM banks and all native control bytes come from retained WRAM and IO/HRAM; hardware ROM bank was not separately captured.',
            initialHistoryHex=physical[0x2800:0x3000].hex(),initialUntouchedGapSha256=sha(physical[0x2200:0x2800]),
            intervention=endpoint_run['intervention'],operations=['0358 previous pending upload','recorded four-byte intervention',
                'explicit 2502,0680,0358 calls until request clears'],endpoints=endpoints,
            compareFields=['decoder[17]','request[3]','object[0]&31','object[4]','output[512]','history[2048]','VRAM[8000:8200]'],
            scope='Native endpoints, preserving the old pending transfer and recorded intervention; no intermediate native bank-buffer, interrupt or clock assertion.'))


def request_and_gate_cases(rom,template):
    rows=[]
    for entry in (0x24CA,0x24CE):
        for busy in (0,1,2,3,4,128):
            for same_frame in (False,True):
                for same_mode in (False,True):
                    cpu=baseline(rom)
                    cpu.mem[0xC3FE:0xC401]=bytes((busy,0 if same_frame else 1,0 if same_mode else 1))
                    cpu.mem[0xC629]=3
                    before=control(cpu);cpu.r[7]=0;cpu.r[0]=0
                    row=dict(kind='requestBoundary',entry=entry,requestedFrame=0,requestedMode=0,
                        initialControlChanges=delta(template,before),calls=[call(cpu,entry)],finalControlHex=control(cpu).hex())
                    rows.append(row)
    for gate in (0xC03A,0xC056,0xC02F):
        cpu=baseline(rom);cpu.mem[0xC3FE:0xC401]=bytes((1,0,1));cpu.mem[gate]=1
        before=control(cpu)
        rows.append(dict(kind='newRequestQueueGate',gate=gate,initialControlChanges=delta(template,before),
            calls=[call(cpu,0x2502)],finalControlHex=control(cpu).hex()))
        cpu=baseline(rom);cpu.mem[0xC3FE:0xC401]=bytes((1,0,1));before=control(cpu)
        calls=[call(cpu,0x2502)]
        cpu.mem[gate]=1
        interventions=[dict(beforeCall=1,address=gate,value=1)]
        for _ in range(16):
            calls.append(call(cpu,0x2502))
            if cpu.mem[0xC629]==0:break
        else:raise AssertionError('Gate fixture service bound')
        assert cpu.mem[0xC3FE]==2
        interventions.append(dict(beforeCall=len(calls),address=gate,value=0));cpu.mem[gate]=0
        calls.append(call(cpu,0x2502))
        rows.append(dict(kind='decoderFinishesBeforeQueueGateClears',gate=gate,
            initialControlChanges=delta(template,before),interventions=interventions,calls=calls,finalControlHex=control(cpu).hex()))
    assert len(rows)==54
    return rows


def verify_native_fixture(rom,fixture):
    def restore(raw,output,history):
        cpu=ArtCpu(rom);values=bytes.fromhex(raw)
        for address,value in zip(NATIVE_ADDRESSES,values):cpu.mem[address]=value
        cpu.bank,cpu.wram_bank,cpu.vram_bank=values[-3:]
        cpu.mem[0x4000:0x8000]=rom[cpu.bank*16384:(cpu.bank+1)*16384]
        cpu.mem[0xFF70]=cpu.wram_bank;cpu.mem[0xFF4F]=cpu.vram_bank
        cpu.wram[0x2000:0x2200]=output;cpu.wram[0x2800:0x3000]=history
        return cpu
    for request in fixture['progress']['requests']:
        cpu=restore(request['initialControlHex'],bytes(512),bytes(2048))
        for observed in request['observed']:
            cpu.call(0x2502,100000)
            assert cpu.mem[0xC629:0xC63A].hex()==observed['decoderHex']
            assert cpu.mem[0xC3FE:0xC401].hex()==observed['requestHex']
            assert cpu.mem[0xC911]==observed['objectKind'] and cpu.mem[0xC915]==observed['objectFrame']
    record=fixture['endpoint']
    cpu=restore(record['initialControlHex'],bytes.fromhex(record['initialOutputHex']),bytes.fromhex(record['initialHistoryHex']))
    cpu.call(0x0358,10000)
    for intervention in record['intervention']['writes']:cpu.mem[intervention['address']]=intervention['value']
    for _ in range(16):
        cpu.call(0x2502,100000);cpu.call(0x0680,10000);cpu.call(0x0358,10000)
        if not cpu.mem[0xC3FE]:break
    else:raise AssertionError('Native endpoint fixture call bound')
    output,history=buffers(cpu)
    for observed in record['endpoints']:
        assert cpu.mem[0xC629:0xC63A].hex()==observed['decoderHex']
        assert cpu.mem[0xC3FE:0xC401].hex()==observed['requestHex']
        assert cpu.mem[0xC911]&31==observed['objectKind']&31 and cpu.mem[0xC915]==observed['objectFrame']
        assert output.hex()==observed['outputHex'] and history.hex()==observed['historyHex']
        assert cpu.mem[0x8000:0x8200].hex()==observed['vramHex']


def write_json(path,data,protected):
    path=path.resolve()
    for source in protected:
        assert path!=source and (not path.exists() or not path.samefile(source))
    encoded=json.dumps(data,separators=(',',':')).encode()+b'\n'
    assert len(encoded)<=64*1024*1024
    path.parent.mkdir(parents=True,exist_ok=True);path.write_bytes(encoded)
    return dict(path=str(path),bytes=len(encoded),sha256=sha(encoded))


def verify_portable_fixture(rom,fixture):
    """Replay serialized representative/edge data using only the compact inputs."""
    template=bytes.fromhex(fixture['controlTemplateHex'])
    cases=[case for case in fixture['records'] if 'decodedPayloadHex' in case]
    cases+=fixture['additionalCases']+fixture['boundaryCases']
    instructions=calls=0
    for case in cases:
        values=bytearray(template)
        for index,value in case['initialControlChanges']:values[index]=value
        cpu=ArtCpu(rom)
        for address,value in zip(NATIVE_ADDRESSES,values):cpu.mem[address]=value
        cpu.bank,cpu.wram_bank,cpu.vram_bank=values[-3:]
        cpu.mem[0x4000:0x8000]=rom[cpu.bank*16384:(cpu.bank+1)*16384]
        cpu.mem[0xFF70]=cpu.wram_bank;cpu.mem[0xFF4F]=cpu.vram_bank
        initial=case.get('initialBuffers',{})
        cpu.wram[0x2000:0x2200]=bytes.fromhex(initial.get('outputHex',fixture['defaultOutputHex']))
        cpu.wram[0x2800:0x3000]=bytes.fromhex(initial.get('historyHex',fixture['defaultHistoryHex']))
        assert cpu.wram_bank==1
        if 'initialStateSha256' in case:
            output,history=buffers(cpu)
            assert sha(control(cpu)+output+history)==case['initialStateSha256']
        for ordinal,expected in enumerate(case['calls']):
            for intervention in case.get('interventions',[]):
                if intervention['beforeCall']==ordinal:cpu.mem[intervention['address']]=intervention['value']
            before=control(cpu)
            if expected['entry'] in (0x24CA,0x24CE):
                cpu.r[7]=case.get('frame',case.get('requestedFrame',0))
                cpu.r[0]=case.get('mode',case.get('requestedMode',0))
            event_start=len(cpu.events);transfer_start=len(cpu.transfers)
            executed=cpu.call(expected['entry'],100000);instructions+=executed;calls+=1
            values=bytearray(before)
            for index,value in expected['controlChanges']:values[index]=value
            assert control(cpu)==values
            output,history=buffers(cpu)
            assert sha(values+output+history)==expected['stateSha256']
            assert executed==expected['originalInstructions']
            actual_events=[[item[key] for key in ('pc','register','value','romBank','wramBank','vramBank')] for item in cpu.events[event_start:]]
            assert actual_events==expected['registerWrites'] and cpu.transfers[transfer_start:]==expected['transfers']
            if 'decoderHex' in expected:
                assert cpu.mem[0xC629:0xC63A].hex()==expected['decoderHex']
                assert sha(output)==expected['outputSha256'] and sha(history)==expected['historySha256']
            if 'returnFlags' in expected:assert (cpu.r[7],cpu.f)==(expected['returnA'],expected['returnFlags'])
            if 'buffers' in expected:
                assert output.hex()==expected['buffers']['outputHex'] and history.hex()==expected['buffers']['historyHex']
        assert control(cpu).hex()==case['finalControlHex']
    # Every compact state delta is structurally checked, including records
    # outside the bounded replay selection. No partial decoder state is dropped.
    for case in fixture['records']:
        values=bytearray(template)
        for index,value in case['initialControlChanges']:values[index]=value
        for row in case['calls']:
            assert len({p[0] for p in row['controlChanges']})==len(row['controlChanges'])
            for index,value in row['controlChanges']:
                assert 0<=index<116 and 0<=value<=255 and values[index]!=value
                values[index]=value
            if 'decoderHex' in row:assert values[43:60].hex()==row['decoderHex']
        assert values.hex()==case['finalControlHex']
    return dict(passed=True,portableCases=len(cases),portableCalls=calls,sourceInstructions=instructions,
                structurallyCheckedRecords=len(fixture['records']))


def contract_census(rom):
    """Observe scalar native reads; exclude helper bank-window slice copies."""
    class Memory(bytearray):
        def __getitem__(self,index):
            if isinstance(index,int) and getattr(self,'observing',False):
                cpu=self.cpu
                cpu.native_reads[(cpu.current_pc,index,cpu.bank,cpu.wram_bank)]+=1
            return super().__getitem__(index)
    parent=OriginalCpu
    class ReadCpu(parent):
        def __init__(self,rom,wram=None):
            super().__init__(rom,wram)
            self.native_reads=Counter()
            self.mem=Memory(self.mem);self.mem.cpu=self;self.mem.observing=False
        def step(self):
            self.mem.observing=True
            try:super().step()
            finally:self.mem.observing=False
        def write_mem(self,address,value):
            if not isinstance(self.mem,Memory):
                return super().write_mem(address,value)
            observed=self.mem.observing
            self.mem.observing=False
            try:super().write_mem(address,value)
            finally:self.mem.observing=observed
    readers=Counter();writers=Counter();instructions=0
    contexts,tables=art_census(rom)
    for character,mode,index in ((0,0,0),(0,1,0),(0,2,0),(0,3,0),(3,3,55),(12,3,51)):
        cpu=ReadCpu(rom);cpu.mem[0xC273]=character;cpu.mem[0xC3FF]=255
        cpu.r[7]=index;cpu.r[0]=mode;instructions+=cpu.call(0x24CE,1000)
        for _ in range(16):
            instructions+=cpu.call(0x2502,100000)
            if not cpu.mem[0xC3FE]:break
        else:raise AssertionError('Read census bound')
        instructions+=cpu.call(0x0680,10000);instructions+=cpu.call(0x0358,10000)
        readers.update(cpu.native_reads);writers.update(cpu.owned_writes)
    outside=[];controls=Counter();source_reads=Counter();stack_reads=Counter();buffer_reads=Counter()
    for (pc,address,rom_bank,wram_bank),count in readers.items():
        if address<0x8000:
            source_reads[(0 if address<0x4000 else rom_bank,address)]+=count
        elif address in NATIVE_ADDRESS_SET:
            controls[(pc,address)]+=count
        elif address==0xC02B:
            assert rom[pc:pc+3]==bytes.fromhex('fa2bc0')
            controls[(pc,address)]+=count
        elif 0xC7C0<=address<0xC800:
            stack_reads[address]+=count
        elif (0xD000<=address<0xD200 or 0xD800<=address<0xE000) and wram_bank==2:
            buffer_reads[address]+=count
        else:outside.append(dict(pc=pc,address=address,romBank=rom_bank,wramBank=wram_bank,reads=count))
    assert not outside,outside
    return dict(passed=True,romSha256=ROM_SHA256,sourceInstructions=instructions,
        compactControlBytes=CONTROL_BYTES,ownedOutputBytes=512,ownedHistoryBytes=2048,
        controlReadSites=[dict(pc=pc,address=address,reads=count) for (pc,address),count in sorted(controls.items())],
        writeSites=[dict(kind=kind,address=address,writes=count) for (kind,address),count in sorted(writers.items())],
        sourceReads=len(source_reads),stackReadAddresses=sorted(stack_reads),bufferReadAddresses=sorted(buffer_reads),
        excludedReadDomains=[],modeConstant=dict(address=0xC02B,value=0x11),
        scope='Six representative complete original requests cover raw and all compressed modes. Scalar native reads are observed; host write-handler/DMA-model reads and bank-window slice copies are excluded. The all-record golden independently rejects writes outside the same compact control/buffer/register/stack domains.')


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--rom',type=Path,default=ROM)
    parser.add_argument('--output',type=Path,default=ROOT/'TestOutput/gbc-thps2-art-service/golden')
    parser.add_argument('--limit',type=int,help='Development bound; partial files are named PARTIAL and cannot replace full fixtures')
    parser.add_argument('--contract-only',action='store_true',help='Bounded native scalar read/write audit of the compact state contract')
    parser.add_argument('--verify-existing',action='store_true',help='Replay compact representative/edge fixture inputs and all retained native expectations')
    args=parser.parse_args();rom=args.rom.read_bytes()
    assert len(rom)==2097152 and sha(rom)==ROM_SHA256
    protected={args.rom.resolve():(sha(rom),args.rom.stat().st_mtime_ns)}
    if args.verify_existing:
        assert not args.contract_only and args.limit is None
        source_path=args.output/'GbcThps2SpriteArtService.json';native_path=args.output/'GbcThps2SpriteArtNative.json'
        source=json.loads(source_path.read_text());native=json.loads(native_path.read_text())
        result=verify_portable_fixture(rom,source);verify_native_fixture(rom,native)
        result.update(nativeProgressSnapshots=29,nativeEndpoints=2,sourceFixtureSha256=sha(source_path.read_bytes()),nativeFixtureSha256=sha(native_path.read_bytes()))
        artifact=write_json(args.output/'portable-replay-validation.json',result,protected)
        for path,(digest,mtime) in protected.items():assert sha(path.read_bytes())==digest and path.stat().st_mtime_ns==mtime
        print(json.dumps(dict(**result,output=artifact)))
        return
    if args.contract_only:
        assert args.limit is None
        result=contract_census(rom)
        artifact=write_json(args.output/'compact-contract-census.json',result,protected)
        for path,(digest,mtime) in protected.items():assert sha(path.read_bytes())==digest and path.stat().st_mtime_ns==mtime
        print(json.dumps(dict(passed=True,sourceInstructions=result['sourceInstructions'],output=artifact)))
        return
    contexts,tables=art_census(rom);records=[];seen=set()
    for context in contexts:
        for record in tables[context['tableAddress']]:
            offset=record['descriptor']['offset']
            if offset in seen:continue
            seen.add(offset);records.append((context['character'],context['mode'],record['index'],record))
    assert len(records)==3169
    if args.limit is not None:
        assert 1<=args.limit<=3169
        records=records[:args.limit]
    template=control(baseline(rom));rows=[];writes=Counter()
    sample_keys={(0,0,0),(0,1,0),(0,2,0),(0,3,0),(3,3,55),(12,3,51)}
    for number,(character,mode,index,record) in enumerate(records):
        case,observed=source_case(rom,character,mode,index,record,template,(character,mode,index) in sample_keys)
        rows.append(case);writes.update(observed)
        if number%100==0:print(f'Original fixtures {number+1}/{len(records)}',flush=True)
    extras=[]
    for character,mode,index in ((0,1,0),(0,2,0),(0,3,0)):
        table=tables[word(rom,0x1C000+(character*4+mode)*2)]
        case,observed=source_case(rom,character,mode,index,table[index],template,True,True)
        case['purpose']='Nonzero retained output/history outside the exact clear and the independently boot-zero pre-write seed'
        extras.append(case);writes.update(observed)
    table=tables[word(rom,0x1C002)]
    case,observed=source_case(rom,0,1,0,table[0],template,True,False,1)
    case['purpose']='Explicit VRAM bank 1 input; the compressed marker path preserves it'
    extras.append(case);writes.update(observed)
    layout=[];offset=0
    for name,address,count in CONTROL_RANGES:
        layout.append(dict(name=name,offset=offset,address=address,bytes=count));offset+=count
    for name in ('romBank','wramBank','vramBank'):
        layout.append(dict(name=name,offset=offset,address=None,bytes=1));offset+=1
    result=dict(schemaVersion=1,romSha256=ROM_SHA256,
        expectedDataPolicy='Only original SM83 output states, buffers and register writes supply expectations. No translated decoder or production API is called. Applied general-DMA source copying is separately declared and checked against retained native payloads.',
        controlBytes=CONTROL_BYTES,controlLayout=layout,controlTemplateHex=template.hex(),
        defaultOutputHex=bytes(512).hex(),defaultHistoryHex=bytes(2048).hex(),
        stateHashEncoding='116 compact control bytes, then 512 output bytes, then 2048 history bytes; SHA256. ControlChanges are byte index/value replacements relative to the preceding state. Native context is CGB mode 0x11.',
        registerWriteEncoding=['instructionAddress','register','value','romBank','wramBank','vramBank'],
        records=rows,additionalCases=extras,boundaryCases=request_and_gate_cases(rom,template),
        originalWriteCensus=[dict(kind=kind,address=address,writes=count) for (kind,address),count in sorted(writes.items())],
        totals=dict(records=len(rows),sourceInstructions=sum(row['sourceInstructions'] for row in rows),
            calls=sum(len(row['calls']) for row in rows),serviceCalls=sum(sum(c['entry']==0x2502 for c in r['calls']) for r in rows)))
    namesuffix='-PARTIAL' if args.limit is not None else ''
    native=native_golden(rom);verify_native_fixture(rom,native)
    outputs=[write_json(args.output/f'GbcThps2SpriteArtService{namesuffix}.json',result,protected),
             write_json(args.output/f'GbcThps2SpriteArtNative{namesuffix}.json',native,protected)]
    for path,(digest,mtime) in protected.items():assert sha(path.read_bytes())==digest and path.stat().st_mtime_ns==mtime
    summary=dict(passed=True,partial=args.limit is not None,totals=result['totals'],outputs=outputs)
    print(json.dumps(summary))
    write_json(args.output/f'build-summary{namesuffix}.json',summary,protected)


if __name__=='__main__':main()

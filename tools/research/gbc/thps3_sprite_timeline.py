"""Bounded THPS3 fixed37BE source-frame stepping and native pair validation."""
from __future__ import annotations
import argparse
import csv
import hashlib
import json
from pathlib import Path

from thps12_audio_instruction_probe import Cpu
from thps3_static_census import SHA,excerpt


def sha(data):return hashlib.sha256(data).hexdigest()
def word(data,at):return int.from_bytes(data[at:at+2],'little')


def clip(rom,address):
    if not 0x4000<=address<0x8000:raise ValueError('Clip pointer outside source bank5')
    offset=5*16384+address-0x4000;count=rom[offset]
    if not count or address+1+count*2>0x8000:raise ValueError('Unbounded source frame sequence')
    raw=rom[offset:offset+1+count*2]
    entries=[word(raw,1+i*2) for i in range(count)]
    return dict(bank=5,address=address,romOffset=offset,bytes=len(raw),sha256=sha(raw),frameCount=count,
        loop=bool(entries[-1]&0x8000),frames=[dict(index=i,rawWord=value,sourceFrame=value&0xFFF,
            orientation=(value>>8)&0x60,unusedBit12=bool(value&0x1000)) for i,value in enumerate(entries)])


def advance(rom,native):
    obj=bytearray(native)
    if len(obj)!=27:raise ValueError('Requires complete27-byte object state')
    sequence=clip(rom,word(obj,17));index=obj[22]
    if index>=sequence['frameCount']:raise ValueError('Initial frame index outside source sequence')
    selected=sequence['frames'][index]
    obj[0]=obj[0]&0x9F|selected['orientation']
    obj[10:12]=selected['sourceFrame'].to_bytes(2,'little')
    accumulator=(word(obj,21)+word(obj,19))&65535
    boundary=accumulator>>8>=sequence['frameCount']
    if boundary:
        if sequence['loop']:
            accumulator=((accumulator>>8)%sequence['frameCount'])*256+(accumulator&255)
        else:
            accumulator=(sequence['frameCount']-1)*256
    obj[21:23]=accumulator.to_bytes(2,'little')
    return bytes(obj),boundary,selected,sequence


class MappedCpu(Cpu):
    def __init__(self,rom):super().__init__(rom);self.rom=rom;self.bank=1
    def write_mem(self,address,value):
        if address==0x2150:
            assert 0<=value<64
            self.bank=value;self.mem[0x4000:0x8000]=self.rom[value*16384:(value+1)*16384]
        else:super().write_mem(address,value)


def compare(rom,directory):
    manifest=json.loads((directory/'run.json').read_text())
    assert manifest['probeCompleted'] and manifest['originalsUnchanged'] and manifest['allOperationsPaired']
    assert manifest['intervention'] is None
    assert sha((directory/'probe.lua').read_bytes())==manifest['generatedProbeSha256']
    with (directory/'sprite-timeline.tsv').open(newline='') as stream:rows=list(csv.DictReader(stream,delimiter='\t'))
    assert len(rows)==manifest['pairedOperations']*2
    cpu=MappedCpu(rom);instructions=0;clips={};operations=[];interruptions=[]
    for before,after in zip(rows[::2],rows[1::2]):
        operation=int(before['operation']);address=int(before['object'],16)
        assert after['operation']==str(operation) and before['phase']=='before' and after['phase']=='after'
        before_obj=bytes.fromhex(before['object_hex']);after_obj=bytes.fromhex(after['object_hex'])
        expected,boundary,selected,sequence=advance(rom,before_obj)
        assert expected==after_obj,(operation,'object')
        assert bool(int(after['F'],16)&16)==boundary,(operation,'boundary carry')
        before_bus=(directory/f'timeline_{operation:06d}_before_bus.bin').read_bytes()
        after_bus=(directory/f'timeline_{operation:06d}_after_bus.bin').read_bytes()
        assert len(before_bus)==len(after_bus)==8192
        assert before_bus[address-0xC000:address-0xC000+27]==before_obj
        assert after_bus[address-0xC000:address-0xC000+27]==after_obj
        cpu.mem[0xC000:0xE000]=before_bus;cpu.mem[0xFF8B]=int(before['bank'],16)
        cpu.write_mem(0x2150,int(before['bank'],16));cpu.writes.clear()
        for name,index in (('B',0),('C',1),('D',2),('E',3),('H',4),('L',5),('A',7)):
            cpu.r[index]=int(before[name],16)
        cpu.pc=int(before['PC'],16);cpu.sp=int(before['SP'],16);cpu.f=int(before['F'],16)
        assert cpu.pc==0x37BE
        start=cpu.executed
        while cpu.pc not in (0x3819,0x3837,0x384A):
            assert cpu.executed-start<4096
            cpu.step()
        instructions+=cpu.executed-start
        differences=[dict(address=0xC000+i,instructionValue=a,nativeValue=b)
            for i,(a,b) in enumerate(zip(cpu.mem[0xC000:0xE000],after_bus)) if a!=b]
        if differences:
            # A native packed-wave Timer interrupt can occur inside this call.
            # Its remaining-block/pointer transition and stack writes are kept
            # explicit; this unclocked stepper does not claim full ISR replay.
            sp=int(before['SP'],16)
            assert all(0xC467<=item['address']<0xC46F or sp-128<=item['address']<sp for item in differences),(operation,differences)
            before_wave=before_bus[0x467:0x46F];after_wave=after_bus[0x467:0x46F]
            kind='stack-only-interrupt-compatible'
            if before_wave!=after_wave:
                assert word(before_wave,0)>0 and word(after_wave,0)==word(before_wave,0)-1,(operation,before_wave.hex(),after_wave.hex())
                assert word(after_wave,4)==(word(before_wave,4)+16)&65535
                assert before_wave[2:4]==after_wave[2:4]
                kind='packed-wave-timer-transition'
            interruptions.append(dict(operation=operation,beforeWaveState=before_wave.hex(),afterWaveState=after_wave.hex(),
                kind=kind,differences=differences,scope='Native interrupt-compatible memory changes; excluded from full-bus original-step replay'))
        assert cpu.bank==int(after['bank'],16)==int(before['bank'],16)==cpu.mem[0xFF8B]
        for name,index in (('B',0),('C',1),('D',2),('E',3),('H',4),('L',5),('A',7)):
            assert cpu.r[index]==int(after[name],16),(operation,name,cpu.r[index],after[name])
        assert (cpu.pc,cpu.sp,cpu.f)==tuple(int(after[name],16) for name in ('PC','SP','F'))
        clips[sequence['address']]=sequence
        operations.append(dict(index=operation,firstFrame=int(before['frame']),lastFrame=int(after['frame']),
            objectAddress=address,sourceGroup=before_obj[12],sequenceAddress=sequence['address'],rate=word(before_obj,19),
            beforeAccumulator=word(before_obj,21),afterAccumulator=word(after_obj,21),boundary=boundary,
            selected=selected,beforeHex=before_obj.hex(),afterHex=after_obj.hex(),sourceInstructions=cpu.executed-start,
            fullBusReplayMatches=not differences))
    return dict(directory=str(directory),operations=len(operations),sourceInstructions=instructions,
        objectBytes=len(operations)*27,nativeBusBytesCompared=(len(operations)-len(interruptions))*8192,
        fullBusReplayPairs=len(operations)-len(interruptions),interruptOverlaps=interruptions,registerValues=len(operations)*10,
        boundaries=sum(operation['boundary'] for operation in operations),
        clips=sorted(clips.values(),key=lambda item:item['address']),pairs=operations)


def source_edge_proof(rom,clips):
    cpu=MappedCpu(rom);cases=0;instructions=0;boundaries=0;initializers=0
    for sequence in clips:
        for rate in (0,1,127,128,255,256,257,512,65535):
            seed=bytearray((i*19+7)&255 for i in range(27))
            expected=bytearray(seed)
            expected[17:19]=sequence['address'].to_bytes(2,'little')
            expected[19:21]=rate.to_bytes(2,'little');expected[21:23]=b'\0\0'
            cpu.mem[0xD4BA:0xD4D5]=seed;cpu.sp=0xC7FE;cpu.set_pair(2,0xD4BA)
            cpu.set_pair(0,rate);cpu.set_pair(1,sequence['address'])
            instructions+=cpu.call(0x37A9,4096)
            assert cpu.mem[0xD4BA:0xD4D5]==expected;initializers+=1
            for index in range(sequence['frameCount']):
                for fraction in (0,1,127,255):
                    obj=bytearray(expected);obj[21:23]=(index*256+fraction).to_bytes(2,'little')
                    after,boundary,_,_=advance(rom,obj)
                    cpu.mem[0xD4BA:0xD4D5]=obj;cpu.mem[0xFF8B]=2;cpu.write_mem(0x2150,2)
                    cpu.sp=0xC7FE;cpu.set_pair(2,0xD4BA)
                    instructions+=cpu.call(0x37BE,4096)
                    assert cpu.mem[0xD4BA:0xD4D5]==after
                    assert bool(cpu.f&16)==boundary and cpu.bank==cpu.mem[0xFF8B]==2
                    cases+=1;boundaries+=boundary
    return dict(scope='Original37A9/37BE with each observed source clip, every frame index, four fractional counters and nine explicit rates; no controller or hardware clock',
        clips=len(clips),initializers=initializers,steps=cases,boundaries=boundaries,sourceInstructions=instructions)


def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('rom',type=Path)
    parser.add_argument('--capture',type=Path,required=True);parser.add_argument('--output',type=Path,required=True)
    args=parser.parse_args();rom=args.rom.read_bytes();assert len(rom)==1048576 and sha(rom)==SHA
    report=compare(rom,args.capture);edges=source_edge_proof(rom,report['clips']);args.output.mkdir(parents=True,exist_ok=True)
    (args.output/'native-comparison.json').write_text(json.dumps(dict(schemaVersion=1,romSha256=SHA,
        scope=__doc__,native=report,sourceEdges=edges),indent=2)+'\n')
    for name,start,end in (('initializer-and-stepper',0x37A9,0x384B),('selection',0x384B,0x3903)):
        (args.output/(name+'.txt')).write_text(excerpt(rom,start,end))
    print(json.dumps({key:value for key,value in report.items() if key not in ('clips','pairs','interruptOverlaps')}))
    print(json.dumps(dict(interruptOverlaps=len(report['interruptOverlaps']),
        overlapKinds={kind:sum(item['kind']==kind for item in report['interruptOverlaps'])
            for kind in sorted({item['kind'] for item in report['interruptOverlaps']})})))
    print(json.dumps(dict(clips=len(report['clips']),rates=sorted({p['rate'] for p in report['pairs']}))))
    print(json.dumps(edges))


if __name__=='__main__':main()

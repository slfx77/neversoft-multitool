"""Full111-byte original-instruction replay of observed bank3D calls and timer scopes.

Hardware values come from exact post-read native observations. Interrupt-bearing
parents are reported as exclusions rather than approximated by an invented clock.
"""
from __future__ import annotations

import argparse
from collections import Counter
import csv
import io
import json
from pathlib import Path

from thps12_audio_instruction_probe import Cpu
from thps3_audio import DEFAULT_ROM, ROOT, SHA, WaveCpu, require, sha
from thps3_sequences import BASE, SIZE
from thps3_sequences_3d import Bank3DCpu
from compare_thps3_sequences_native import registers_hex
from validate_audio_events_export import write_report


class NativeTimerCpu(WaveCpu):
    def __init__(self,rom,inputs):
        super().__init__(rom)
        self.inputs=list(inputs);self.input_index=0;self.events=[];self.instruction=0

    def step(self):
        require(self.executed<16384,'Bounded timer instruction budget exceeded')
        require(0x095E<=self.pc<=0x0A0C,'Timer execution left its owned instruction range')
        self.instruction=self.pc
        if self.pc in (0x09FF,0x0A05):
            require(self.input_index<len(self.inputs),'Original timer requested an unobserved STAT input')
            row=self.inputs[self.input_index];self.input_index+=1
            require(int(row['PC'],16)==self.pc+2 and int(row['register'],16)==0xFF41,'Native STAT read order changed')
            self.mem[0xFF41]=int(row['A_hex'],16)
        Cpu.step(self)

    def write_mem(self,address,value):
        super().write_mem(address,value)
        if address>=0xFF00:
            self.events.append((self.instruction,address,value&255))


def compare(directory,rom_path=DEFAULT_ROM):
    protected={}
    def read(path,limit=32*1024*1024):
        path=path.resolve(strict=True);stat=path.stat()
        require(stat.st_size<=limit,'Native capture input exceeded bound')
        raw=path.read_bytes();protected[path]=(stat.st_size,stat.st_mtime_ns,sha(raw));return raw
    manifest=json.loads(read(directory/'run.json'))
    require(manifest['probeCompleted'] and manifest['originalsUnchanged'] and manifest['allOperationsPaired'] and manifest['intervention'] is None,
        'Native run did not finish read-only and paired')
    rom=read(rom_path,1048576);require(len(rom)==1048576 and sha(rom)==SHA,'Unverified cartridge')
    def rows(name):return list(csv.DictReader(io.StringIO(read(directory/name).decode()),delimiter='\t'))
    states,writes,inputs=rows('states.tsv'),rows('writes.tsv'),rows('inputs.tsv')
    require(len(states)<=16384 and len(writes)<=65536 and len(inputs)<=160000,'Native row bound exceeded')
    before={};after={}
    for row in states:
        target=before if row['kind']=='before' else after if row['kind']=='after' else None
        require(target is not None and int(row['operation']) not in target,'Unknown or duplicate native boundary')
        target[int(row['operation'])]=row
    require(before.keys()==after.keys(),'Unpaired native scopes')
    all_events=[int(r['event']) for rows_ in (states,writes,inputs) for r in rows_]
    require(sorted(all_events)==list(range(1,len(all_events)+1)),'Native event ordinals are not complete and unique')
    for ordinal,row in enumerate(writes,1):
        require(int(row['ordinal'])==ordinal,'Native write ordinal differs')
        pc=int(row['PC'],16);bank=int(row['bank'],16)
        at=pc if pc<0x4000 else bank*16384+pc-0x4000
        source=bytes.fromhex(row['instruction_hex'])
        require(rom[at:at+len(source)]==source,'Native write instruction source differs')
    results=[];exclusions=[];mismatches=[];instructions=0;register_writes=0
    for identifier,first in sorted(before.items()):
        last=after[identifier];phase=first['phase']
        require(first['phase']==last['phase'] and first['SP']==last['SP'] and first['return_PC']==last['return_PC'],
            'Native phase, stack or saved return boundary differs')
        start,end=int(first['event']),int(last['event'])
        interrupt=[r for r in inputs if start<int(r['event'])<end and r['kind']=='InterruptVector']
        if interrupt:
            exclusions.append(dict(operation=identifier,phase=phase,beforeEvent=start,afterEvent=end,
                reason='Native interrupt inside operation; retained nested states and register inputs, no clock inferred.',interrupts=interrupt))
            continue
        observations=[r for r in inputs if start<int(r['event'])<end and r['kind']=='ReadValue']
        timer=phase=='Timer'
        cpu=NativeTimerCpu(rom,observations) if timer else Bank3DCpu(rom)
        cpu.mem[BASE:BASE+SIZE]=bytes.fromhex(first['state_hex'])
        cpu.mem[0xC974:0xC99F]=bytes.fromhex(first['context_hex'])
        cpu.mem[0xFF25]=int(first['nr51_hex'],16);cpu.mem[0xFFFF]=int(first['ie_hex'],16)
        cpu.mem[0xFF0F]=int(first['if_hex'],16)
        raw=bytes.fromhex(first['AFBCDEHL_hex'])
        cpu.r=[raw[2],raw[3],raw[4],raw[5],raw[6],raw[7],0,raw[0]];cpu.f=raw[1]
        if timer:
            bank=int(first['bank'],16);cpu.allowed_banks.add(bank);cpu.write_mem(0x2150,bank);cpu.mem[0xFF8B]=bank
        entry=int(first['PC'],16);finish=int(last['PC'],16)
        cpu.phase=phase if not timer else 'Timer'
        # Use a private stack for unchanged subroutine push/pop semantics. Stop
        # before the captured RET/RETI, so no caller or interrupt return is run.
        cpu.pc=entry;start_sp=cpu.sp;observed_reads=[]
        while cpu.pc!=finish or cpu.sp!=start_sp:
            require(cpu.executed<16384,'Native operation exceeded source instruction bound')
            if not timer and cpu.pc in (0x4774,0x4789):
                target=0xFF25 if cpu.pc==0x4774 else 0xFFFF
                observed_reads.append((cpu.pc+2,target,cpu.mem[target]))
            cpu.step()
        predicted_writes=cpu.events if timer else [(e['instructionAddress'],e['register'],e['value']) for e in cpu.events]
        native_writes=[(int(r['PC'],16),int(r['register'],16),int(r['A_before_write'],16))
            for r in writes if start<int(r['event'])<end]
        differences=[]
        state=bytes(cpu.mem[BASE:BASE+SIZE])
        if state.hex()!=last['state_hex']:differences.append(dict(field='state',source=state.hex(),native=last['state_hex']))
        if registers_hex(cpu)!=last['AFBCDEHL_hex']:
            differences.append(dict(field='registers',source=registers_hex(cpu),native=last['AFBCDEHL_hex']))
        if predicted_writes!=native_writes:differences.append(dict(field='writes',source=predicted_writes,native=native_writes))
        if not timer:
            native_reads=[(int(r['PC'],16),int(r['register'],16),int(r['A_hex'],16)) for r in observations]
            if observed_reads!=native_reads:differences.append(dict(field='CPU-visible read values',source=observed_reads,native=native_reads))
        else:
            require(cpu.input_index==len(observations),'Unused native timer STAT input')
            if cpu.bank!=int(last['bank'],16) or cpu.mem[0xFF8B]!=int(last['bank'],16):
                differences.append(dict(field='bank',source=cpu.bank,native=int(last['bank'],16)))
        for key,address in (('NR51',0xFF25),('IE',0xFFFF)):
            value=int(last['nr51_hex' if key=='NR51' else 'ie_hex'],16)
            if cpu.mem[address]!=value:differences.append(dict(field=key,source=cpu.mem[address],native=value))
        if differences:mismatches.append(dict(operation=identifier,phase=phase,differences=differences))
        instructions+=cpu.executed;register_writes+=len(native_writes)
        results.append(dict(operation=identifier,phase=phase,beforeEvent=start,afterEvent=end,
            originalInstructions=cpu.executed,registerWrites=len(native_writes),hardwareReads=len(observations),
            full111BytesMatched=state.hex()==last['state_hex'],matched=not differences,afterSha256=sha(state)))
    for path,expected in protected.items():
        stat=path.stat();require((stat.st_size,stat.st_mtime_ns,sha(path.read_bytes()))==expected,'Native comparison input changed')
    return dict(schemaVersion=1,romSha256=SHA,matched=not mismatches,sourceDirectory=str(directory),
        scope='Original instruction replay of full111 bytes, AF/BC/DE/HL and ordered hardware writes. Timer STAT inputs are exact observed CPU-read values. Every operation containing an interrupt is retained as an explicit exclusion; no inferred clock or APU.',
        originalsUnchanged=True,comparedOperations=len(results),phaseCounts=dict(Counter(r['phase'] for r in results)),
        comparedRegisterWrites=register_writes,sourceInstructionsExecuted=instructions,excludedOperations=exclusions,
        nestedOperations=sum(int(r['parent'])!=0 for r in before.values()),results=results,firstMismatches=mismatches[:32],
        mismatchedOperations=len(mismatches),traceHashes={p.name:v[2] for p,v in protected.items() if p.parent==directory}),protected


def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('directory',type=Path)
    parser.add_argument('--rom',type=Path,default=DEFAULT_ROM);args=parser.parse_args()
    directory=args.directory.resolve(strict=True)
    require(directory.is_relative_to((ROOT/'TestOutput').resolve()),'Research report must stay under TestOutput')
    result,protected=compare(directory,args.rom)
    write_report(directory/'sequence-source-comparison.json',result,protected)
    print(json.dumps({k:result[k] for k in ('matched','comparedOperations','phaseCounts','comparedRegisterWrites','sourceInstructionsExecuted','mismatchedOperations')}))
    if not result['matched']:raise SystemExit(1)


if __name__=='__main__':main()

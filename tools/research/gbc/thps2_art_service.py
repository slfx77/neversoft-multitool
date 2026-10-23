"""Bounded THPS2 skater art service research using original SM83 instructions.

No clock or interrupts are simulated. The caller explicitly invokes request,
service, transfer preparation and transfer submission in the source order.
General-DMA descriptors retain actual original instruction writes; applying
their source bytes to a separate VRAM image is an explicit data-copy model.
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path
from gbc_sample_paths import build_dir

from thps2_sprites import TimelineCpu, art_census, compressed_art, region
from thps2_levels import ROOT, ROM_SHA256, capture_bytes, sha, word
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import gbc_rom  # noqa: E402

_DEFAULT_BUILD = "Tony Hawk's Pro Skater 2 (2000-11, GBC - Final)"


def __getattr__(name):
    """Resolve the legacy source path only when it is explicitly requested."""
    if name == "ROM":
        return gbc_rom(_DEFAULT_BUILD)
    raise AttributeError(f"module {__name__!r} has no attribute {name!r}")
OUTPUT = ROOT / 'TestOutput/gbc-thps2-art-service'


class ArtCpu(TimelineCpu):
    """ROM, explicit WRAM/VRAM bank windows and observed untimed DMA writes."""
    def __init__(self, rom, wram=None):
        super().__init__(rom)
        self.bank = 1
        self.wram_bank = 1
        self.vram_bank = 0
        self.wram = bytearray(32768) if wram is None else bytearray(wram)
        assert len(self.wram) == 32768
        self.vram = bytearray(16384)
        self.mem[0xC000:0xD000] = self.wram[:4096]
        self.mem[0xD000:0xE000] = self.wram[4096:8192]
        self.mem[0xFF70] = 1
        self.events = []
        self.transfers = []
        self.current_pc = 0
        self.mem[0xC02B] = 0x11

    def step(self):
        self.current_pc = self.pc
        super().step()

    def write_mem(self, address, value):
        value &= 255
        if 0x2000 <= address < 0x3000:
            assert value < 128
            self.bank = value
        if address == 0xFF70:
            self.wram[self.wram_bank * 4096:(self.wram_bank + 1) * 4096] = self.mem[0xD000:0xE000]
            self.wram_bank = value & 7 or 1
            self.mem[0xD000:0xE000] = self.wram[self.wram_bank * 4096:(self.wram_bank + 1) * 4096]
        if address == 0xFF4F:
            self.vram[self.vram_bank * 8192:(self.vram_bank + 1) * 8192] = self.mem[0x8000:0xA000]
            self.vram_bank = value & 1
            self.mem[0x8000:0xA000] = self.vram[self.vram_bank * 8192:(self.vram_bank + 1) * 8192]
        super().write_mem(address, value)
        if address in (0xFF4F, 0xFF51, 0xFF52, 0xFF53, 0xFF54, 0xFF55, 0xFF70):
            self.events.append(dict(pc=self.current_pc, register=address, value=value,
                                   romBank=self.bank, wramBank=self.wram_bank, vramBank=self.vram_bank))
        if address == 0xFF55:
            assert value < 128, 'HBlank DMA outside this bounded service'
            source = self.mem[0xFF51] << 8 | self.mem[0xFF52] & 0xF0
            destination = 0x8000 | (self.mem[0xFF53] & 31) << 8 | self.mem[0xFF54] & 0xF0
            count = (value + 1) * 16
            assert 0x8000 <= destination < destination + count <= 0xA000
            assert (0x4000 <= source < source + count <= 0x8000 or 0xD000 <= source < source + count <= 0xE000)
            data = bytes(self.mem[source:source + count])
            self.transfers.append(dict(pc=self.current_pc, source=source, destination=destination, bytes=count,
                                       romBank=self.bank, wramBank=self.wram_bank, vramBank=self.vram_bank, sha256=sha(data)))
            self.mem[destination:destination + count] = data

    def bank2(self):
        if self.wram_bank == 2:
            return bytes(self.mem[0xD000:0xE000])
        return bytes(self.wram[8192:12288])

    def state(self):
        return dict(requestHex=self.mem[0xC3FE:0xC401].hex(), decoderHex=self.mem[0xC629:0xC63A].hex(),
                    scratchFrame=self.mem[0xC007], character=self.mem[0xC273], objectHex=self.mem[0xC911:0xC938].hex(),
                    transferQueueHex=self.mem[0xC02F:0xC064].hex(), romBank=self.bank, bankShadow=self.mem[0xC021],
                    wramBank=self.wram_bank, outputPointer=word(self.mem,0xC636),
                    bank2Sha256=sha(self.bank2()), events=len(self.events), transfers=len(self.transfers))


def decode_step_model(rom, before, bank2):
    """Independent arithmetic/state translation of mode 1 only (32B2)."""
    state = bytearray(before)
    data = bytearray(bank2)
    phase = state[0]
    assert len(state) == 17 and len(data) == 4096 and phase in range(4)
    if not phase:
        return bytes(state), bytes(data), 0
    assert state[1] == 1
    if phase == 1:
        state[4] = 0  # C62D
        state[0] = 2
    if state[0] == 2:
        count = word(state,6)
        assert count == 512
        data[2048:2048+count] = bytes(count)
        state[15:17] = (0x07EE).to_bytes(2,'little')
        state[2:4] = bytes(2)
        state[7] = (state[7]+0xD0)&255
        state[13:15] = (0xD000).to_bytes(2,'little')
        state[0] = 3
    bank = state[12]
    cursor = word(state,10)
    flags = word(state,2)
    output = word(state,13)
    history = word(state,15)
    work = 0
    def read_byte():
        nonlocal cursor
        assert 0x4000 <= cursor < 0x8000
        value = rom[bank*16384+cursor-0x4000]
        cursor += 1
        return value
    while work < 88:
        flags >>= 1
        if not flags & 0x100:
            flags = 0xFF00 | read_byte()
        if flags & 1:
            values = [read_byte()]
        else:
            low, high = read_byte(), read_byte()
            position = low | (high & 0xF0) << 4
            values = []
            # Copy forward, including writes made earlier in this same token.
            for index in range((high & 15)+3):
                value = data[2048+(position+index)%2048]
                data[2048+history] = value
                history = (history+1)%2048
                values.append(value)
        if flags & 1:
            data[2048+history] = values[0]
            history = (history+1)%2048
        assert 0xD000 <= output < output+len(values) <= 0xD200
        data[output-0xD000:output-0xD000+len(values)] = bytes(values)
        output += len(values)
        work += len(values)
        state[13:15] = output.to_bytes(2,'little')
        state[15:17] = history.to_bytes(2,'little')
        if output >= 0xD200:
            state[0] = 0
            # Original completion does not save the final local cursor/flags.
            return bytes(state), bytes(data), work
    state[10:12] = cursor.to_bytes(2,'little')
    state[2:4] = flags.to_bytes(2,'little')
    return bytes(state), bytes(data), work


def execute_case(rom, character, mode, frame, retained_wram=None):
    cpu = ArtCpu(rom, retained_wram)
    cpu.mem[0xC273] = character
    cpu.mem[0xC3FE:0xC401] = bytes((1,frame,mode))
    cpu.mem[0xC629] = 0
    # Independent service invocation: external queue ownership is explicit.
    cpu.mem[0xC02F] = cpu.mem[0xC03A] = cpu.mem[0xC03D] = cpu.mem[0xC056] = 0
    root = word(rom,0x1C000+(character*4+mode)*2)
    descriptor = 0x18000+root+frame*4
    raw = rom[descriptor:descriptor+4]
    source_at = raw[1]*16384+word(raw,2)-0x4000
    expected = rom[source_at:source_at+512] if raw[0] else compressed_art(rom,source_at)[0]
    rows = []
    instructions = 0
    for ordinal in range(16):
        before = cpu.state()
        # Establish the independent decoder's exact input at the original call.
        saved_step = cpu.step
        predictions = []
        def observed_step():
            if cpu.pc == 0x32B2:
                predictions.append(decode_step_model(rom, bytes(cpu.mem[0xC629:0xC63A]),cpu.bank2()))
            saved_step()
        cpu.step = observed_step
        count = cpu.call(0x2502,100000)
        cpu.step = saved_step
        instructions += count
        if predictions:
            predicted_state, predicted_bank, work = predictions[-1]
            assert bytes(cpu.mem[0xC62A:0xC63A]) == predicted_state[1:]
            assert cpu.bank2() == predicted_bank
            assert cpu.mem[0xC629] == predicted_state[0]
        else:
            work = 0
        rows.append(dict(ordinal=ordinal, before=before, after=cpu.state(), originalInstructions=count, decoderOutputBytes=work))
        assert not cpu.transfers, 'Queuing is not a native DMA submission'
        if not cpu.mem[0xC3FE]:
            break
    else:
        raise AssertionError('Bounded source service failed to queue art')
    assert cpu.mem[0xC03A] == 1
    assert cpu.mem[0xC915] == frame
    assert cpu.mem[0xC911] & 31 == (mode+2 if mode<3 else character+5)
    queue = bytes(cpu.mem[0xC040:0xC047])
    expected_queue = bytes((raw[1],0,2,0,0x80,raw[2],raw[3])) if raw[0] else bytes.fromhex('800002008000d0')
    assert queue == expected_queue
    instructions += cpu.call(0x0680,10000)
    prepared = cpu.state()
    assert cpu.mem[0xC056] == 4 and cpu.mem[0xC03A] == 0
    assert cpu.mem[0xC059] == 32 and not cpu.transfers
    instructions += cpu.call(0x0358,10000)
    assert cpu.mem[0xC056] == 0 and len(cpu.transfers) == 1
    assert bytes(cpu.mem[0x8000:0x8200]) == expected
    return dict(character=character,mode=mode,frame=frame,kind='raw' if raw[0] else 'compressed',
                descriptor=region(rom,descriptor,4),decodedSha256=sha(expected),serviceCalls=len(rows),
                originalInstructions=instructions,service=rows,queuedHex=queue.hex(),prepared=prepared,
                afterSubmission=cpu.state(),registerWrites=cpu.events,transfers=cpu.transfers), cpu


def boundary_cases(rom):
    requests=[]
    for entry,mask in ((0x24CA,1),(0x24CE,3)):
        for busy in (0,1,2,3,4,128):
            for same_frame in (False,True):
                for same_mode in (False,True):
                    cpu=ArtCpu(rom)
                    cpu.mem[0xC3FE:0xC401]=bytes((busy,0 if same_frame else 1,0 if same_mode else 1))
                    cpu.mem[0xC629]=3
                    before=cpu.state()
                    cpu.r[7]=0;cpu.r[0]=0
                    count=cpu.call(entry,1000)
                    fast=same_frame and same_mode
                    blocked=not fast and bool(busy&mask)
                    if fast or blocked:
                        assert cpu.mem[0xC3FE:0xC401].hex()==before['requestHex'] and cpu.mem[0xC629]==3
                    else:
                        assert cpu.mem[0xC3FE:0xC401]==bytes((1,0,0)) and cpu.mem[0xC629]==0
                    assert bool(cpu.f&128)==(not blocked)
                    requests.append(dict(entry=entry,busy=busy,sameFrame=same_frame,sameMode=same_mode,
                        outcome='sameFrameAndMode' if fast else 'busy' if blocked else 'requested',before=before,after=cpu.state(),originalInstructions=count))
    gates=[]
    for gate in (0xC03A,0xC056,0xC02F):
        cpu=ArtCpu(rom);cpu.mem[0xC3FE:0xC401]=bytes((1,0,1));cpu.mem[gate]=1
        before=cpu.state();count=cpu.call(0x2502,10000)
        assert cpu.state()==before
        gates.append(dict(gate=gate,kind='newRequestBlocked',before=before,after=cpu.state(),originalInstructions=count))
        cpu.mem[gate]=0;cpu.call(0x2502,100000)
        cpu.mem[gate]=1
        count=0;calls=0
        while cpu.mem[0xC629]:
            count+=cpu.call(0x2502,100000);calls+=1
            assert calls<=15
        assert cpu.mem[0xC3FE]==2 and cpu.mem[0xC03A]==int(gate==0xC03A)
        assert not cpu.transfers and cpu.bank2()[:512]==compressed_art(rom,0x48*16384+0x1000)[0]
        completed=cpu.state();cpu.mem[gate]=0;count+=cpu.call(0x2502,10000)
        assert cpu.mem[0xC3FE]==0 and cpu.mem[0xC03A]==1 and not cpu.transfers
        gates.append(dict(gate=gate,kind='decodingContinuesButQueueWaits',completed=completed,afterGateCleared=cpu.state(),calls=calls,originalInstructions=count))
    return dict(requests=requests,externalGates=gates)


def native_comparisons(rom):
    directory=ROOT/'TestOutput/gbc-bizhawk/thps2-sprites-compressed-01'
    run=json.loads((directory/'run.json').read_text())
    assert run['probeCompleted'] and run['originalsUnchanged']
    stem=directory/'frame_003200'
    before=capture_bytes(stem,'wram');cpu=ArtCpu(rom,before)
    # Preserve and service the retained previous upload. The four writes below
    # are the recorded native intervention, not a replacement of source data.
    instructions=cpu.call(0x0358,10000)
    cpu.mem[0xC26D]=1;cpu.mem[0xC3FE:0xC401]=bytes((1,0,1))
    services=[]
    for ordinal in range(16):
        instructions+=cpu.call(0x2502,100000)
        services.append(dict(ordinal=ordinal,state=cpu.state()))
        instructions+=cpu.call(0x0680,10000)
        instructions+=cpu.call(0x0358,10000)
        if not cpu.mem[0xC3FE]:break
    else:raise AssertionError('Retained request did not finish')
    endpoints=[]
    for number in (3220,3240):
        after_stem=directory/f'frame_{number:06}'
        after=capture_bytes(after_stem,'wram');vram=capture_bytes(after_stem,'vram')
        assert cpu.mem[0xC629:0xC63A]==after[0x629:0x63A]
        assert cpu.bank2()==after[0x2000:0x3000]
        assert cpu.mem[0x8000:0x8200]==vram[:512]
        assert cpu.mem[0xC3FE:0xC401]==after[0x3FE:0x401]
        assert cpu.mem[0xC911]&31==after[0x911]&31 and cpu.mem[0xC915]==after[0x915]
        endpoints.append(dict(frame=number,decoderBytes=17,bank2Bytes=4096,vramBytes=512,
            decoderHex=after[0x629:0x63A].hex(),bank2Sha256=sha(after[0x2000:0x3000]),vramSha256=sha(vram[:512]),
            stateSha256=sha(after_stem.with_suffix('.State').read_bytes())))
    timeline=ROOT/'TestOutput/gbc-bizhawk/thps2-sprites-timeline-01'
    timeline_run=json.loads((timeline/'run.json').read_text())
    assert timeline_run['probeCompleted'] and timeline_run['originalsUnchanged']
    path=timeline/'timeline.tsv';cache={};progress=[]
    for line in path.read_text().splitlines():
        parts=line.split('\t')
        if len(parts)!=15:continue
        number=int(parts[1]);phase=parts[2];data=bytes.fromhex(parts[-2])
        if phase=='after' and data[0x3FE]==1 and data[0x400]==1:
            result,_=execute_case(rom,data[0x273],data[0x400],data[0x3FF],data+bytes(28672))
            cache[(data[0x273],data[0x400],data[0x3FF])]=result
        if phase!='before' or data[0x629]!=3:continue
        key=(data[0x273],data[0x400],data[0x3FF]);reference=cache[key]
        matches=[i for i,item in enumerate(reference['service']) if item['after']['decoderHex']==data[0x629:0x63A].hex()]
        assert len(matches)==1
        item=reference['service'][matches[0]]
        assert item['after']['requestHex']==data[0x3FE:0x401].hex()
        assert item['after']['objectHex'][:2]==data[0x911:0x912].hex()
        assert bytes.fromhex(item['after']['objectHex'])[4]==data[0x915]
        progress.append(dict(frame=number,character=key[0],mode=key[1],sourceFrame=key[2],serviceOrdinal=matches[0],
            decoderHex=data[0x629:0x63A].hex(),outputBytes=item['decoderOutputBytes']))
    assert len(progress)==29 and len(cache)==6
    return dict(compressedEndpoint=dict(directory=str(directory.relative_to(ROOT)),intervention=run['intervention'],
        beforeStateSha256=sha(stem.with_suffix('.State').read_bytes()),originalInstructions=instructions,
        services=services,transfers=cpu.transfers,endpoints=endpoints,
        scope='Original calls from retained WRAM, preserving the pending previous upload and recorded four-byte intervention. Compare owned endpoint bytes; omitted controllers/PPU/interrupt scheduling are not replayed.'),
        progress=dict(directory=str(timeline.relative_to(ROOT)),intervention=timeline_run['intervention'],
            traceSha256=sha(path.read_bytes()),requests=len(cache),observations=progress,
            scope='Every retained phase-3 pre-timeline decoder snapshot matches one independently validated source service boundary, across six source requests. Fixed WRAM supplies exact decoder inputs; bank-2 history uses the separately source-proven boot-zero seed. No unobserved bank-2 intermediate bytes or call duration are asserted.'))


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--rom',type=Path)
    parser.add_argument('--output',type=Path,default=OUTPUT)
    parser.add_argument('--all-records',action='store_true',help='Bounded census of all 3,169 distinct art-table records')
    args=parser.parse_args()
    args.rom = args.rom or gbc_rom(_DEFAULT_BUILD)
    rom=args.rom.read_bytes();mtime=args.rom.stat().st_mtime_ns
    assert len(rom)==2097152 and sha(rom)==ROM_SHA256
    contexts,tables=art_census(rom)
    if args.all_records:
        cases=[];seen=set()
        for context in contexts:
            for record in tables[context['tableAddress']]:
                key=record['descriptor']['offset']
                if key in seen:continue
                seen.add(key);cases.append((context['character'],context['mode'],record['index']))
    else:
        cases=[(0,0,0),(0,1,0),(0,2,0),(0,3,0),(3,3,55),(12,3,51)]
    rows=[]
    for index,case in enumerate(cases):
        result,_=execute_case(rom,*case)
        rows.append(result)
        if len(cases)>100 and index%100==0:print(f'Validated {index+1}/{len(cases)} records',flush=True)
    report=dict(romSha256=ROM_SHA256,cases=rows,sourceInstructions=sum(row['originalInstructions'] for row in rows),
        sourceAnchors=[dict(name=name,source=region(rom,start,end-start)) for name,start,end in (
            ('requestAndService',0x24CA,0x2611),('mode1DecoderAndPhaseTable',0x32B2,0x3408),
            ('transferPreparationAndQueue',0x0680,0x080C),('cgbTransferSubmission',0x03EE,0x0553),
            ('vblankCallOrder',0x0267,0x0341))],
        scope='Explicit source call order: request input, repeated 2502 services, 0680 preparation, 0358 CGB DMA submission. No interrupt/clock or natural frame duration. Applied DMA bytes are a separate bounded copy model.')
    if not args.all_records:
        report['boundaryCases']=boundary_cases(rom)
        report['nativeComparisons']=native_comparisons(rom)
    assert args.rom.read_bytes()==rom and args.rom.stat().st_mtime_ns==mtime
    args.output.mkdir(parents=True,exist_ok=True)
    destination=args.output/('all-records.json' if args.all_records else 'source-cases.json')
    assert destination.resolve()!=args.rom.resolve()
    assert not destination.exists() or not destination.samefile(args.rom)
    destination.write_text(json.dumps(report,indent=2)+'\n')
    assert args.rom.read_bytes()==rom and args.rom.stat().st_mtime_ns==mtime
    print(json.dumps(dict(passed=True,cases=len(rows),instructions=report['sourceInstructions'],report=str(destination))))


if __name__=='__main__':main()

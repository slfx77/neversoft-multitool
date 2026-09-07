"""Bounded original-code census for THPS3's separate bank3D audio driver.

No sequencer translation, timer schedule or new emulator run. Source sweeps use
explicit neutral state, including C45F=FF; that is not a native cold initializer.
Retained savestates supply additional inputs, never claimed native update outputs.
"""
from __future__ import annotations

import argparse
from collections import Counter, defaultdict
import csv
import gzip
import json
from pathlib import Path

from extract_bizhawk_state import read_fields
from thps3_audio import DEFAULT_ROM, ROOT, SHA, require, sha, source, sequence_records, secondary_effect_records
from thps3_sequences import SequenceCpu, BASE, SIZE, apu, spans, write_trace
from thps12_audio_instruction_probe import Cpu
from thps3_static_census import excerpt

BANK = 0x3D


class Bank3DCpu(SequenceCpu):
    def __init__(self, rom):
        super().__init__(rom)
        self.mem[0x4000:0x8000] = rom[BANK*16384:(BANK+1)*16384]
        self.mem[0xC45F] = 0xFF
        self.mem[0xFF25] = 0xBB
        self.mem[0xFFFF] = 0x01
        self.stream_requests = []

    def operation(self, entry, selector=None):
        result = super().operation(entry, selector)
        if entry == 0x4009:
            for event in result['writes']: event['phase'] = 'TimerInitialize'
        return result

    def step(self):
        require(self.executed < 2_000_000, 'Bank3D per-scenario instruction bound exceeded')
        self.instruction = self.pc
        require(0x4000 <= self.pc <= 0x47B9, f'Bank3D execution left driver at {self.pc:04X}')
        self.executed_pcs[self.pc] += 1
        if self.pc == 0x4724:
            require(self.r[3] < 8, f'Wave event requested unowned stream slot {self.r[3]}')
            self.stream_requests.append(dict(call=self.phase, selector=self.r[3], priority=self.mem[0xC46E]))
        self.observing = True
        try:
            Cpu.step(self)
        finally:
            self.observing = False

    def write_mem(self, address, value):
        if self.observing and not 0xC700 <= address <= 0xC7FF:
            require(BASE <= address < BASE+SIZE or apu(address) or address in (0xFF05, 0xFF06, 0xFF07, 0xFFFF),
                    f'Bank3D write leaves explicit contract at {self.instruction:04X}: {address:04X}')
        Cpu.write_mem(self, address, value)
        if self.observing and not 0xC700 <= address <= 0xC7FF:
            self.write_locations[self.instruction][address] += 1
            if address >= 0xFF00:
                require(self.ordinal < 100_000, 'Bank3D event bound exceeded')
                self.ordinal += 1
                self.events.append(dict(ordinal=self.ordinal, phase=self.phase, bank=BANK,
                    instructionAddress=self.instruction, register=address, value=value & 255))


def neutral_scenario(rom, kind, slot, updates):
    cpu = Bank3DCpu(rom)
    initial = cpu.state().hex()
    operations = [cpu.operation(0x4009), cpu.operation(0x4000, 0)]
    operations.append(cpu.operation(0x4000, slot if kind == 'primary' else 1))
    if kind == 'secondary':
        operations.extend(cpu.operation(0x4006) for _ in range(32))
        operations.append(cpu.operation(0x4003, slot))
    for _ in range(updates):
        operations.append(cpu.operation(0x4006))
    return dict(kind=kind, selector=slot, initialHex=initial,
        inputPolicy='Explicit zero111 bytes except C45F=FF; NR51=BB and IE=01, then original4009/primary0. No timer calls or interrupts between sequence updates; this is not a game startup/default schedule.',
        operations=operations, streamRequests=cpu.stream_requests), cpu


def retained_input(rom, protected):
    directory = ROOT/'TestOutput/gbc-bizhawk/thps3-wave-stream-02'
    path = directory/'stream-complete.State'
    boot = ROOT/'TestOutput/gbc-bizhawk/thps3-boot-01/frame_000120.State'
    boot_wram = boot.with_name('frame_000120_wram.bin')
    key = 'p_->cpu/mem_/cart_/memptrs_/memchunk_ + memchunk_saveoffs'
    def read(path):
        raw = path.read_bytes(); stat = path.stat()
        protected[path.resolve()] = (stat.st_size, stat.st_mtime_ns, sha(raw))
        return raw
    read(boot); read(path)
    _, boot_fields = read_fields(boot)
    require(boot_fields[key][-32768:] == read(boot_wram), 'Native memory suffix differs from retained WRAM domain')
    _, fields = read_fields(path)
    require(len(fields[key]) == len(boot_fields[key]) == 57344, 'Native cartridge memory extent changed')
    wram = fields[key][-32768:]
    io = fields['p_->cpu/mem_/ioamhram_'][256:]
    require(wram[0x977] != 0, 'Retained stream endpoint is not bank3D mode')
    cpu = Bank3DCpu(rom)
    cpu.mem[BASE:BASE+SIZE] = wram[0x400:0x46F]
    cpu.mem[0xFF25] = io[0x25]; cpu.mem[0xFFFF] = io[0xFF]
    operation = cpu.operation(0x4006)
    return dict(path=path.relative_to(ROOT).as_posix(), stateSha256=sha(read(path)),
        wramSha256=sha(wram), driverMode=wram[0x977], nr51Input=io[0x25], ieInput=io[0xFF],
        inputPolicy='Full native111 bytes and backing NR51/IE retained at stream endpoint. One subsequent original-code update is a source prediction, not an observed native return.',
        operation=operation), cpu


def retained_midpoints(rom, protected):
    directory = ROOT/'TestOutput/gbc-bizhawk/thps3-collision-solver-return-01'
    def read(path):
        raw = path.read_bytes(); stat = path.stat()
        protected[path.resolve()] = (stat.st_size, stat.st_mtime_ns, sha(raw))
        return raw
    manifest = json.loads(read(directory/'run.json'))
    require(manifest['probeCompleted'] and manifest['originalsUnchanged'], 'Retained collision run was not verified')
    rows = list(csv.DictReader(read(directory/'trace.tsv').decode().splitlines(), delimiter='\t'))
    captures = []
    for row in rows:
        if int(row['bus_FF8B'], 16) != BANK: continue
        stem = directory/('watch_%06d_frame_%06d' % (int(row['hit']), int(row['frame'])))
        wram = read(stem.with_name(stem.name+'_wram.bin'))
        io = read(stem.with_name(stem.name+'_io.bin'))
        require(len(wram) == 32768 and len(io) == 256 and wram[0x977] != 0, 'Wrong retained native midpoint domain')
        captures.append(dict(row=row, state=wram[0x400:0x46F], io=io, wrapper=wram[0x974:0x97F],
            source=str(stem.relative_to(ROOT)), wramSha256=sha(wram), ioSha256=sha(io)))
    require(len(captures) == 11, 'Unexpected bank3D midpoint capture count')
    comparisons = []
    for first, last in zip(captures, captures[1:]):
        cpu = Bank3DCpu(rom); cpu.mem[BASE:BASE+SIZE] = first['state']
        cpu.mem[0xFF25] = first['io'][0x25]; cpu.mem[0xFFFF] = first['io'][0xFF]
        row = first['row']
        cpu.r = [int(row[key], 16) for key in ('B','C','D','E','H','L')]+[0,int(row['A'],16)]
        cpu.f = int(row['F'],16)
        cpu.pc = 0x412E
        cpu.phase = 'RetainedSuffix'
        # Resume the retained current call only until its final RET instruction;
        # no native stack or caller is replaced. Then explicitly enter one new
        # source update and stop before the next412E instruction.
        while cpu.pc != 0x45ED:
            require(cpu.executed < 16384, 'Midpoint suffix instruction bound')
            cpu.step()
        cpu.pc = 0x4006
        cpu.phase = 'NextPrefix'
        while cpu.pc != 0x412E:
            require(cpu.pc != 0x45ED and cpu.executed < 32768, 'Next source update did not reach retained midpoint')
            cpu.step()
        actual = cpu.state()
        differences = [dict(address=BASE+i, source=a, native=b) for i,(a,b) in enumerate(zip(actual,last['state'])) if a != b]
        comparisons.append(dict(first=first['source'], last=last['source'], firstFrame=int(first['row']['frame']),
            lastFrame=int(last['row']['frame']), beforeHex=first['state'].hex(), expectedAfterHex=last['state'].hex(),
            sourceAfterHex=actual.hex(), matched=not differences, differences=differences,
            matchedSequencer103Bytes=actual[:103] == last['state'][:103],
            observedBlockCountDifference=int.from_bytes(first['state'][103:105],'little')-int.from_bytes(last['state'][103:105],'little'),
            observedStreamPointerDifference=(int.from_bytes(last['state'][107:109],'little')-int.from_bytes(first['state'][107:109],'little'))&65535,
            originalInstructions=cpu.executed, sourceWrites=cpu.events,
            wrapperInputsEqual=first['wrapper'] == last['wrapper'],
            firstNr51=first['io'][0x25], firstIe=first['io'][0xFF]))
    return dict(captures=[{key:(value.hex() if isinstance(value,bytes) else value) for key,value in row.items() if key != 'io'} for row in captures],
        comparisons=comparisons, matched=sum(row['matched'] for row in comparisons),
        matchedSequencer103Bytes=sum(row['matchedSequencer103Bytes'] for row in comparisons),
        originalInstructions=sum(row['originalInstructions'] for row in comparisons),
        scope='Native412E-to-next412E111-byte comparison against an original suffix plus exactly one next-update prefix. Caller, interrupt and elapsed-frame schedules are not modeled; source writes are predictions, not captured native write expectations.')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--rom', type=Path, default=DEFAULT_ROM)
    parser.add_argument('--updates', type=int, default=120)
    parser.add_argument('--output', type=Path, default=ROOT/'TestOutput/gbc-thps3-sequences-3d')
    args = parser.parse_args()
    require(1 <= args.updates <= 1200, 'Updates must be1..1200')
    path = args.rom.resolve(strict=True); rom = path.read_bytes(); stat = path.stat()
    require(len(rom) == 1048576 and sha(rom) == SHA, 'Unverified THPS3 ROM')
    protected = {path: (stat.st_size, stat.st_mtime_ns, sha(rom))}
    output = args.output.resolve()
    require(output.is_relative_to((ROOT/'TestOutput').resolve()), 'Research output must stay under TestOutput')
    reads = defaultdict(Counter); writes = defaultdict(Counter); code = Counter()
    records = []; total_instructions = total_events = total_bytes = 0
    def retain(name, row, cpu):
        nonlocal total_instructions, total_events, total_bytes
        payload = (json.dumps(row, separators=(',', ':'))+'\n').encode()
        total_instructions += cpu.executed; total_events += cpu.ordinal; total_bytes += len(payload)
        require(total_instructions <= 15_000_000 and total_events <= 300_000 and total_bytes <= 64*1024*1024,
                'Aggregate bank3D census bound exceeded')
        write_trace(output/(name+'.json.gz'), gzip.compress(payload, mtime=0), protected)
        for pc, values in cpu.reads.items(): reads[pc].update(values)
        for pc, values in cpu.write_locations.items(): writes[pc].update(values)
        code.update(cpu.executed_pcs)
        records.append(dict(name=name, instructions=cpu.executed, writes=cpu.ordinal,
            calls=len(row.get('operations', [row.get('operation')])), streamRequests=len(cpu.stream_requests),
            fullTraceSha256=sha(payload)))
    for slot in range(32):
        row, cpu = neutral_scenario(rom, 'primary', slot, args.updates)
        retain(f'primary-{slot:02}', row, cpu)
    row, cpu = neutral_scenario(rom, 'secondary', 31, args.updates)
    retain('secondary-31', row, cpu)
    row, cpu = retained_input(rom, protected)
    retain('retained-stream-endpoint-input', row, cpu)
    midpoints = retained_midpoints(rom, protected)
    write_trace(output/'retained-midpoint-comparison.json', (json.dumps(midpoints,indent=2)+'\n').encode(), protected)
    # Preserve the cold-input failure instead of silently repairing its pointer.
    cold = Bank3DCpu(rom); cold.mem[0xC45F] = 0
    cold.operation(0x4009); cold.operation(0x4000, 0)
    cold_failure = None
    try: cold.operation(0x4006)
    except (ValueError, AssertionError) as error: cold_failure = str(error)
    require(cold_failure is not None, 'Unexpected all-zero cold-state behavior')
    all_addresses = {address for values in reads.values() for address in values}
    immutable = sorted(address for address in all_addresses if address < 0x8000)
    mutable = sorted(address for address in all_addresses if address >= 0x8000)
    report = dict(schemaVersion=1, romSha256=SHA, bank=BANK, updates=args.updates,
        scenarios=records, instructions=total_instructions, orderedRegisterWrites=total_events,
        executedInstructionStarts=len(code), immutableDataAddresses=len(immutable),
        mutableReads=mutable, nativeStateReads=[address for address in mutable if BASE <= address < BASE+SIZE],
        externalMutableReads=[address for address in mutable if not BASE <= address < BASE+SIZE],
        nativeStateWrites=sorted({address for values in writes.values() for address in values if BASE <= address < BASE+SIZE}),
        readSites=[dict(pc=pc, addresses=sorted(values)) for pc, values in sorted(reads.items())],
        writeSites=[dict(pc=pc, addresses=sorted(values)) for pc, values in sorted(writes.items())],
        consumedSourceRanges=[source(rom, 0 if start < 0x4000 else BANK, start, count) for start,count in spans(immutable)],
        primaryDescriptors=sequence_records(rom, BANK), secondaryDescriptors=secondary_effect_records(rom, BANK),
        allZeroColdStateFailure=cold_failure,
        retainedMidpoints=dict(captures=len(midpoints['captures']), matched=midpoints['matched'],
            matchedSequencer103Bytes=midpoints['matchedSequencer103Bytes'],
            comparisons=len(midpoints['comparisons']), originalInstructions=midpoints['originalInstructions']),
        scope='Original-code source traces with explicit no-interrupt update calls; no independent translated model, native sequence-return parity, complete graph closure or timing/PCM claim.')
    write_trace(output/'census.json', (json.dumps(report, indent=2)+'\n').encode(), protected)
    for name, first, last in [('primary',0xF45EE,0xF46B4),('wave-channel',0xF4362,0xF43D0),
        ('secondary-and-stream',0xF46B4,0xF47A3),('background-channel',0xF4534,0xF45EE)]:
        write_trace(output/(name+'.txt'), (excerpt(rom, first, last)+'\n').encode(), protected)
    for path, (size, mtime, digest) in protected.items():
        require(path.stat().st_size == size and path.stat().st_mtime_ns == mtime and sha(path.read_bytes()) == digest,
                f'Research input changed: {path}')
    print(json.dumps({key:report[key] for key in ('instructions','orderedRegisterWrites','executedInstructionStarts',
        'immutableDataAddresses','externalMutableReads','allZeroColdStateFailure')}))


if __name__ == '__main__':
    main()

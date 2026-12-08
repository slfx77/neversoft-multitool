"""Prove the complete 095E timer bus against retained native scopes and source.

Creates new research reports/portable candidates only. No emulator, production
code, existing captures, old wave/sequence goldens or prior reports are changed.
"""
from __future__ import annotations

import argparse
from bisect import bisect_right, bisect_left
from collections import Counter
import csv
import io
import json
from pathlib import Path
import struct

from compare_thps3_sequences_native import registers_hex
from thps3_audio import DEFAULT_ROM, ROOT, SHA, require, sha, source, stream_records
from thps3_audio_timer import MAX_ORDINAL, TimerCpu, semantic_timer
from validate_audio_events_export import write_report


def prove(output, rom_path):
    protected = {}

    def read(path, limit=32 * 1024 * 1024):
        path = path.resolve(strict=True)
        stat = path.stat()
        require(stat.st_size <= limit, 'Research input exceeds byte bound')
        raw = path.read_bytes()
        protected[path] = (stat.st_size, stat.st_mtime_ns, sha(raw))
        return raw

    rom = read(rom_path, 1048576)
    require(len(rom) == 1048576 and sha(rom) == SHA, 'Unverified cartridge')
    require(rom[0x0998] == 0xFB and rom[0x0A0C] == 0xD9, 'Timer interrupt/return source changed')
    streams = stream_records(rom)
    for name in ('GbcThps3AudioProgram.json', 'GbcThps3AudioStartup.json',
                 'GbcThps3Bank3DAudioSequences.json', 'GbcThps3Audio.json'):
        path = ROOT / 'tests/NeversoftMultitool.Tests/GoldenFiles' / name
        if path.is_file():
            read(path)
    for name in ('thps3_audio_timer.py', 'prove_thps3_audio_timer.py',
                 'thps12_audio_instruction_probe.py', 'thps3_sequences.py'):
        read(Path(__file__).parent / name)

    candidates, native_results, excluded = [], [], []
    chosen_native = set()
    counts = Counter()
    instruction_total = bus_total = stat_total = old_apu_total = 0

    def check(label, state, mapped, shadow, nr51, stat, ordinal, registers=None, save=False):
        nonlocal instruction_total, bus_total, stat_total, old_apu_total
        expected = semantic_timer(rom, streams, state, mapped, shadow, nr51, stat, ordinal)
        cpu = TimerCpu(rom, state, mapped, shadow, nr51, stat, ordinal, registers=registers)
        actual = cpu.run()
        require(all(actual[key] == expected[key] for key in actual), f'Source/semantic mismatch: {label}')
        require(bytes.fromhex(actual['stateHex'])[:103] == bytes(state[:103])
                and bytes.fromhex(actual['stateHex'])[111:] == bytes(state[111:]),
                'Timer changed state outside its eight shared stream bytes')
        require(registers is None or registers_hex(cpu) == registers, 'Timer did not restore AF/BC/DE/HL')
        sample_reads = [row for row in cpu.data_reads if 0x4000 <= row['address'] < 0x8000]
        block = expected['sourceBlock']
        require(len(sample_reads) == (16 if block else 0), 'Original source block read count differs')
        if block:
            require([row['address'] for row in sample_reads] == list(range(block['address'], block['address'] + 16)),
                    'Original source block read addresses differ')
        apu = sum(row['kind'] == 'Apu' for row in actual['writes'])
        instruction_total += cpu.executed
        bus_total += len(actual['writes'])
        old_apu_total += apu
        stat_total += len(stat)
        counts[expected['disposition']] += 1
        case = dict(name=label, beforeStateHex=bytes(state).hex(), mappedBank=mapped, bankShadow=shadow,
                    nr51=nr51, statReadValues=stat, writeOrdinal=ordinal, expected=expected,
                    originalInstructions=cpu.executed, originalDataReads=cpu.data_reads)
        if registers is not None:
            case['AFBCDEHL_hex'] = registers
        if save:
            candidates.append(case)
        return cpu, expected, case

    for capture in ('thps3-audio-wrapper-01', 'thps3-audio-wrapper-02', 'thps3-audio-wrapper-03'):
        directory = ROOT / 'TestOutput/gbc-bizhawk' / capture
        manifest = json.loads(read(directory / 'run.json'))
        prior = json.loads(read(directory / 'wrapper-source-comparison.json'))
        require(manifest['probeCompleted'] and manifest['originalsUnchanged']
                and manifest['allOperationsPaired'] and manifest['intervention'] is None,
                'Capture did not finish paired and without intervention')
        require(prior['matched'] and prior['originalsUnchanged'], 'Prior retained proof was not complete')
        read(directory / 'probe.lua')

        def rows(name):
            return list(csv.DictReader(io.StringIO(read(directory / name).decode()), delimiter='\t'))

        states, writes, inputs = rows('states.tsv'), rows('writes.tsv'), rows('inputs.tsv')
        require(len(states) <= 16384 and len(writes) <= 65536 and len(inputs) <= 160000,
                'Native row count exceeds bound')
        all_events = sorted(int(row['event']) for collection in (states, writes, inputs) for row in collection)
        require(all_events == list(range(1, len(all_events) + 1)), 'Native events are not contiguous and unique')
        require([int(row['ordinal']) for row in writes] == list(range(1, len(writes) + 1)),
                'Native physical write ordinals differ')
        before, after = {}, {}
        for row in states:
            target = before if row['kind'] == 'before' else after if row['kind'] == 'after' else None
            require(target is not None and int(row['operation']) not in target, 'Duplicate or unknown boundary')
            target[int(row['operation'])] = row
        require(before.keys() == after.keys(), 'Unpaired native scope')
        write_events = [int(row['event']) for row in writes]
        input_events = [int(row['event']) for row in inputs]
        selected = set()
        prior_selected = {row['operation'] for row in prior['results'] if row['phase'] == 'Timer'}
        for identifier, first in before.items():
            if first['phase'] != 'Timer':
                continue
            last = after[identifier]
            start, end = int(first['event']), int(last['event'])
            require(last['phase'] == 'Timer' and first['SP'] == last['SP']
                    and first['return_PC'] == last['return_PC']
                    and first['PC'] == '095E' and last['PC'] == '0A0C', 'Timer boundary differs')
            scope_inputs = inputs[bisect_right(input_events, start):bisect_left(input_events, end)]
            interrupts = [row for row in scope_inputs if row['kind'] == 'InterruptVector']
            if interrupts:
                excluded.append(dict(capture=capture, operation=identifier, beforeEvent=start, afterEvent=end,
                                     reason='Native interrupt inside timer parent; no inferred interleaving',
                                     interrupts=interrupts))
                continue
            observations = [row for row in scope_inputs if row['kind'] == 'ReadValue']
            require(len(observations) == len(scope_inputs), 'Unexpected unowned timer input/action')
            require(all(row['register'] == 'FF41' and row['PC'] in ('0A01', '0A07') for row in observations),
                    'Unowned native timer read')
            native_writes = writes[bisect_right(write_events, start):bisect_left(write_events, end)]
            state = bytes.fromhex(first['state_hex'] + first['context_hex'])
            shadow = int(first['bank'], 16)
            ordinal = int(first['write_ordinal'])
            cpu, result, case = check(f'{capture}-Timer-{identifier}', state, shadow, shadow,
                                     int(first['nr51_hex'], 16), [int(row['A_hex'], 16) for row in observations],
                                     ordinal, first['AFBCDEHL_hex'])
            require(result['stateHex'] == last['state_hex'] + last['context_hex'], 'Native full154 differs')
            require(registers_hex(cpu) == last['AFBCDEHL_hex'], 'Native returned GPRs differ')
            require(result['bankShadow'] == int(last['bank'], 16), 'Native final FF8B shadow differs')
            require(result['nr51'] == int(last['nr51_hex'], 16), 'Native final NR51 differs')
            require(first['ie_hex'] == last['ie_hex'] and first['if_hex'] == last['if_hex'],
                    'Native IE/IF boundary changed outside timer body')
            require(result['writeOrdinal'] == int(last['write_ordinal']), 'Native final write ordinal differs')
            predicted = [(row['ordinal'], row['instructionAddress'], row['address'], row['value'], row['bankShadowBefore'])
                         for row in result['writes']]
            observed = [(int(row['ordinal']), int(row['PC'], 16), int(row['register'], 16),
                         int(row['A_before_write'], 16), int(row['bank'], 16)) for row in native_writes]
            require(predicted == observed, 'Native full bus write order/value/shadow differs')
            for row in native_writes:
                pc = int(row['PC'], 16)
                instruction = bytes.fromhex(row['instruction_hex'])
                require(0x095E <= pc < 0x0A0C and rom[pc:pc + len(instruction)] == instruction,
                        'Native bus source instruction differs')
            require([(row['instructionAddress'] + 2, row['value']) for row in result['statReads']]
                    == [(int(row['PC'], 16), int(row['A_hex'], 16)) for row in observations],
                    'Native STAT loop/read site differs')
            selected.add(identifier)
            key = (result['disposition'], shadow)
            if key not in chosen_native or len(observations) == 30 and 'max-stat' not in chosen_native:
                chosen_native.add(key)
                if len(observations) == 30:
                    chosen_native.add('max-stat')
                case['nativeEvidence'] = dict(capture=capture, operation=identifier, before=first, after=last,
                                             writes=native_writes, readObservations=observations,
                                             entryMappingPolicy='MappedBank is declared equal to observed FF8B for replay; actual entry mapping was not independently captured',
                                             interruptActionPolicy='EI0998 is source-derived, not native-hooked; native after boundary is before RETI0A0C')
                candidates.append(case)
            native_results.append(dict(capture=capture, operation=identifier, disposition=result['disposition'],
                                       originalInstructions=cpu.executed, busWrites=len(result['writes']),
                                       apuWrites=sum(row['kind'] == 'Apu' for row in result['writes']),
                                       statReads=len(observations), observedBankShadow=shadow,
                                       writeOrdinalBefore=ordinal, writeOrdinalAfter=result['writeOrdinal'],
                                       full154Sha256=sha(bytes.fromhex(result['stateHex'])), matched=True))
        require(selected == prior_selected, 'New native selection differs from retained successful timer scopes')

    require(len(native_results) == 1413, 'Retained timer scope census changed')
    native_metrics = dict(cases=len(native_results), originalInstructions=instruction_total, busWrites=bus_total,
                          priorApuOnlyWrites=old_apu_total, additionalShadowMapperWrites=bus_total - old_apu_total,
                          statReads=stat_total, maxStatReads=max(row['statReads'] for row in native_results),
                          dispositions=dict(counts), bankShadows=dict(Counter(row['observedBankShadow'] for row in native_results)),
                          sourceDerivedEiActions=sum(row['busWrites'] != 0 for row in native_results),
                          terminalRetiBoundaries=len(native_results))
    source_start = dict(instructions=instruction_total, writes=bus_total, reads=stat_total, counts=dict(counts))
    source_results = []

    def seed(stream, block=0):
        state = bytearray((index * 37 + stream['index'] * 19 + block * 3) & 255 for index in range(154))
        state[114] = 0x80
        struct.pack_into('<H', state, 0x67, stream['blocks'] - block)
        state[0x6A] = stream['source']['bank']
        struct.pack_into('<H', state, 0x6B, stream['source']['address'] + block * 16)
        return state

    def source_case(label, state, mapped, shadow, nr51, stat, ordinal=1234, save=False):
        cpu, result, _ = check(label, state, mapped, shadow, nr51, stat, ordinal,
                               'a55012345678abcd', save)
        source_results.append(dict(name=label, disposition=result['disposition'],
                                   originalInstructions=cpu.executed, busWrites=len(result['writes']),
                                   statReads=len(stat), finalStateSha256=sha(bytes.fromhex(result['stateHex']))))

    for stream in streams:
        for index in range(stream['blocks']):
            source_case(f'stream-{stream["index"]}-block-{index}', seed(stream, index),
                        (index + stream['index']) % 64, (index * 3 + 7) % 64,
                        (index * 17) & 255, [0xC0, 0xC3, 0xC2, 0xC1], 100000 + index,
                        index in (0, stream['blocks'] - 1))
    for mode in range(256):
        state = seed(streams[0])
        state[114] = mode
        source_case(f'literal-mode-{mode}', state, 2, 3, mode, [1, 0],
                    save=mode in (0, 1, 127, 255))
    for mapped in range(64):
        state = seed(streams[0])
        state[0x67:0x69] = b'\0\0'
        state[0x6A:0x6D] = b'\xff\x01\x00'
        source_case(f'exhausted-unread-invalid-source-map-{mapped}', state, mapped, 255, 85, [3, 0],
                    save=mapped in (0, 63))
        state[114] = 0
        state[0x67:0x69] = b'\xff\xff'
        source_case(f'disabled-unread-invalid-source-map-{mapped}', state, mapped, 255, 85, [3, 0],
                    save=mapped in (0, 63))
    for value in range(256):
        first = [value, 0] if value & 3 else [value, 1, 0]
        second = [3, value, 0] if value & 2 else [3, value]
        source_case(f'first-stat-byte-{value}', seed(streams[0]), 7, 0, 51, first)
        source_case(f'second-stat-byte-{value}', seed(streams[0]), 0, 7, 51, second)
    source_case('maximum-256-explicit-stat-reads', seed(streams[0]), 63, 0, 0,
                [0] * 127 + [3] + [2] * 127 + [1], save=True)
    source_case('maximum-final-bus-ordinal', seed(streams[0]), 0, 63, 255,
                [1, 0], MAX_ORDINAL - 28, save=True)

    rejected = []
    base = dict(state=seed(streams[0]), mapped_bank=2, bank_shadow=3, nr51=255,
                stat_reads=[1, 0], ordinal=0, max_writes=28)
    invalid = [('short-state', dict(state=bytes(153))), ('long-state', dict(state=bytes(155))),
               ('mapping-minus-one', dict(mapped_bank=-1)), ('mapping-64', dict(mapped_bank=64)),
               ('shadow-minus-one', dict(bank_shadow=-1)), ('shadow-256', dict(bank_shadow=256)),
               ('nr51-minus-one', dict(nr51=-1)), ('nr51-256', dict(nr51=256)),
               ('missing-stat', dict(stat_reads=[])), ('one-stat', dict(stat_reads=[1])),
               ('too-many-stat', dict(stat_reads=[0] * 255 + [1, 0])),
               ('stat-nonbyte', dict(stat_reads=[256, 0])), ('stat-boolean', dict(stat_reads=[True, 0])),
               ('first-loop-exhausted', dict(stat_reads=[0, 0])),
               ('second-loop-exhausted', dict(stat_reads=[3, 2])),
               ('unused-stat', dict(stat_reads=[1, 0, 1])),
               ('active-invalid-restore-shadow', dict(bank_shadow=255)),
               ('write-bound-before-final', dict(max_writes=27)),
               ('ordinal-overflow', dict(ordinal=MAX_ORDINAL - 27)),
               ('negative-ordinal', dict(ordinal=-1)), ('negative-bound', dict(max_writes=-1))]
    for name, offset, value in (('misaligned-pointer', 0x6B, 0xEF), ('invalid-stream-bank', 0x6A, 1),
                                ('count-does-not-match-source', 0x67, 2)):
        state = bytearray(base['state'])
        state[offset] = value
        invalid.append((name, dict(state=state)))
    for name, changes in invalid:
        arguments = dict(base, **changes)
        before = bytes(arguments['state'])
        try:
            semantic_timer(rom, streams, **arguments)
            raise AssertionError(f'Invalid timer contract accepted: {name}')
        except ValueError as error:
            require(bytes(arguments['state']) == before, 'Rejected timer mutated caller state')
            rejected.append(dict(name=name, rejected=True, reason=str(error), callerStateUnchanged=True))

    source_metrics = dict(cases=len(source_results), originalInstructions=instruction_total - source_start['instructions'],
                          busWrites=bus_total - source_start['writes'], statReads=stat_total - source_start['reads'],
                          dispositions={key: value - source_start['counts'].get(key, 0) for key, value in counts.items()},
                          descriptorBlocks=1462, literalModeBytes=256, distinctActualMappings=64,
                          statValuesInEachLoop=256, invalidInputsRejected=len(rejected))
    fixture = dict(schemaVersion=1, romSha256=SHA,
                   scope='Research portable candidates. Full154 state and all bus writes with literal STAT reads. EI and RETI are untimed source boundaries, and actual entry mapping is not independently native-captured.',
                   cases=candidates, rejections=rejected)
    result = dict(schemaVersion=1, matched=True, romSha256=SHA,
                  source=source(rom, 0, 0x095E, 0x0A0D - 0x095E),
                  native=native_metrics, sourceOnly=source_metrics,
                  exclusions=excluded, nativeResults=native_results, sourceResults=source_results,
                  contract='Full154, distinct actual mapping and FF8B shadow, explicit NR51 and finite exact-consumption STAT reads; global bus ordinal counts APU+shadow+mapper. No clock, nested interrupt schedule, IME or PCM.',
                  mappingEvidence='Native bank column is FF8B only. Entry actual mapping equals it by declared replay input, not independent native proof. Divergent mappings are separately original-source proved.',
                  actionEvidence='EI0998 source execution and RETI0A0C terminal opcode; neither native EI scheduling nor RETI completion was captured.',
                  immutableInputHashes={str(path.relative_to(ROOT)) if path.is_relative_to(ROOT) else str(path): expected[2]
                                        for path, expected in protected.items()}, originalsUnchanged=True)
    for path, expected in protected.items():
        stat = path.stat()
        require((stat.st_size, stat.st_mtime_ns, sha(path.read_bytes())) == expected, 'Timer proof input changed')
    output = output.resolve()
    require(output.is_relative_to((ROOT / 'TestOutput').resolve()) and not output.exists(),
            'Use a fresh timer research output beneath TestOutput')
    output.mkdir(parents=True)
    (output / '.keep').write_text('Retain full timer bus research/native contract until promoted to production code and tests.\n')
    write_report(output / 'timer-contract-candidates.json', fixture, protected)
    result['fixture'] = dict(file='timer-contract-candidates.json', bytes=(output / 'timer-contract-candidates.json').stat().st_size,
                             sha256=sha((output / 'timer-contract-candidates.json').read_bytes()), cases=len(candidates))
    write_report(output / 'timer-full-bus-proof.json', result, protected)
    print(json.dumps({key: result[key] for key in ('matched', 'native', 'sourceOnly', 'fixture')}))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--rom', type=Path, default=DEFAULT_ROM)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    prove(args.output, args.rom)


if __name__ == '__main__':
    main()

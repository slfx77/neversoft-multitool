"""Audit THPS2 script-to-art shared state with original code and retained calls.

The 43-byte script API omits the original bank-selection side effect. This
checks the additional art-service fields before designing their composition;
it does not invent a frame clock or regenerate existing source fixtures.
"""
from __future__ import annotations

import argparse
from collections import Counter
import json
from pathlib import Path

from build_thps2_art_service_golden import NATIVE_ADDRESSES, control, delta
from build_thps2_sprite_sequence_golden import inputs
from thps2_art_service import ArtCpu, ROOT, ROM, ROM_SHA256
from thps2_levels import sha

SCRIPT_ADDRESSES = tuple(range(0xC911, 0xC938)) + (0xC3FE, 0xC3FF, 0xC400, 0xC629)


def script_call(rom, registers, fixed, io, actual_bank=None):
    cpu = ArtCpu(rom, fixed + bytes(28672))
    cpu.mem[0xFF00:] = io
    cpu.wram_bank = (io[0x70] & 7) or 1
    cpu.vram_bank = io[0x4F] & 1
    cpu.write_mem(0x2000, fixed[0x21] if actual_bank is None else actual_bank)
    cpu.pc, cpu.sp = registers[:2]
    cpu.r = [registers[3], registers[4], registers[5], registers[6], registers[8], registers[9], 0, registers[2]]
    cpu.f = registers[7]
    before = control(cpu)
    while cpu.pc != 0x275A:
        assert cpu.executed < 10000
        cpu.step()
    after = control(cpu)
    expected = bytearray(before)
    for index, address in enumerate(NATIVE_ADDRESSES):
        if address in SCRIPT_ADDRESSES:
            expected[index] = cpu.mem[address]
    expected[108] = expected[113] = 3  # C021 and actual source ROM bank.
    assert after == expected
    assert not cpu.events and not cpu.transfers
    return cpu, before, after


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--rom', type=Path, default=ROM)
    parser.add_argument('--output', type=Path, default=ROOT/'TestOutput/gbc-thps2-script-art-bridge')
    parser.add_argument('--golden', type=Path)
    args = parser.parse_args()
    rom = args.rom.read_bytes()
    assert sha(rom) == ROM_SHA256
    first = ROOT/'TestOutput/gbc-bizhawk/thps2-sprites-timeline-01/timeline.tsv'
    _, seed_regs, seed_fixed, seed_io = inputs(first.read_text().splitlines()[0])
    fixture = ROOT/'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps2SpriteSequences.json'
    golden = json.loads(fixture.read_text())
    source = []; native = []; instructions = 0
    changes = Counter(); banks = Counter()
    for ordinal, row in enumerate(golden['source']):
        fixed = bytearray(seed_fixed)
        data = bytes.fromhex(row['beforeHex'])
        for address, value in zip(SCRIPT_ADDRESSES, data): fixed[address-0xC000] = value
        registers = list(seed_regs); registers[2] = data[18]
        # Independent actual/shadow canaries confirm the unconditional switch.
        fixed[0x21] = (ordinal * 37 + 5) & 127
        actual_bank = (ordinal * 13 + 71) & 127
        cpu, before, after = script_call(rom, registers, bytes(fixed), seed_io, actual_bank)
        assert bytes(cpu.mem[address] for address in SCRIPT_ADDRESSES).hex() == row['afterHex']
        instructions += cpu.executed
        for index, value in delta(before, after):
            if index >= 113 or NATIVE_ADDRESSES[index] not in SCRIPT_ADDRESSES: changes[str(index)] += 1
        banks[(before[108], before[113])] += 1
        source.append(dict(name=row['name'], inputBankShadow=before[108], inputRomBank=before[113],
                           outputBankShadow=after[108], outputRomBank=after[113], originalInstructions=cpu.executed))
    for group in golden['nativeGroups']:
        path = ROOT/'TestOutput/gbc-bizhawk'/group['name']/'timeline.tsv'
        assert sha(path.read_bytes()) == group['traceSha256']
        lines = path.read_text().splitlines()
        for at in range(0, len(lines), 2):
            before_row, registers, fixed, io = inputs(lines[at])
            after_row, _, returned_fixed, returned_io = inputs(lines[at+1])
            cpu, before, after = script_call(rom, registers, fixed, io)
            assert before_row[0] == after_row[0] and cpu.mem[0xC000:0xD000] == returned_fixed
            for index, address in enumerate(NATIVE_ADDRESSES):
                observed = returned_fixed[address-0xC000] if address < 0xD000 else returned_io[address-0xFF00]
                assert after[index] == observed, (group['name'], at//2, hex(address))
            assert after[114] == ((returned_io[0x70] & 7) or 1) and after[115] == returned_io[0x4F] & 1
            instructions += cpu.executed
            native.append(dict(capture=group['name'], index=int(before_row[0]), frame=int(before_row[1]),
                beforeControlHex=before.hex(), afterControlHex=after.hex(), originalInstructions=cpu.executed))
    assert len(source) == 2451 and len(native) == 644
    report = dict(passed=True, sourceSha256=ROM_SHA256,
        policy='Fixed C911 skater object only. Merge the43 script bytes, then C021=3 and actual ROM bank=3; every other art-service control byte remains unchanged. Native ROM-bank inputs use recorded C021 shadow, not a separate physical-bank observation. No scheduling, sound-queue execution or art completion is inferred.',
        scriptAddresses=SCRIPT_ADDRESSES, extraControlIndices=[108,113], extraValues=[3,3],
        sourceCalls=len(source), nativeCalls=len(native), originalInstructions=instructions,
        changedExtraFields=dict(changes), sourceBankCanaryPairs=len(banks), source=source, native=native,
        sourceFixtureSha256=sha(fixture.read_bytes()), originalRomUnchanged=sha(args.rom.read_bytes()) == ROM_SHA256)
    output = args.output.resolve()
    assert output.is_relative_to(ROOT/'TestOutput')
    output.mkdir(parents=True, exist_ok=True)
    (output/'shared-state-comparison.json').write_text(json.dumps(report, indent=2)+'\n', encoding='utf-8')
    if args.golden:
        args.golden.parent.mkdir(parents=True, exist_ok=True)
        args.golden.write_text(json.dumps(dict(schemaVersion=1, sourceSha256=ROM_SHA256, policy=report['policy'],
            originalInstructions=instructions, sourceFixtureSha256=report['sourceFixtureSha256'],
            source=source, native=native), separators=(',', ':'))+'\n', encoding='utf-8')
    print(json.dumps({key: value for key, value in report.items() if key not in ('source','native','scriptAddresses')}))


if __name__ == '__main__':
    main()

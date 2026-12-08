"""Source/original-instruction proof of THPS2 group-0 terrain grids.

This owns the three grids consumed by 2E0D. Group-1 profiles and segments are
separate owners. Optional retained native captures are replayed; this program
does not launch an emulator or implement full collision response.
"""
import argparse
import csv
import json
from pathlib import Path

from thps2_art_service import ArtCpu, ROOT, ROM, ROM_SHA256
from thps2_levels import sha, word, source_offset

OUTPUT = ROOT / 'TestOutput/gbc-thps2-collision/terrain-grid'


def region(rom, bank, address, size):
    offset = address if bank == 0 else source_offset(bank, address, size)
    data = rom[offset:offset+size]
    assert len(data) == size
    return dict(bank=bank, address=address, romOffset=offset, bytes=size,
                sha256=sha(data), sourceHex=data.hex())


def catalog(rom):
    assert sha(rom) == ROM_SHA256
    # Original74BB gates this initializer on C5F2 == 0. The existing seven-level
    # source table supplies its three selectors, rather than adjacent pointers.
    levels = []
    for global_id in range(7):
        group, selector = rom[0x18BBB+global_id*2:0x18BBD+global_id*2]
        if group:
            continue
        assert selector == len(levels)
        at = 0x22DF3 + selector*3
        table, bank = word(rom, at), rom[at+2]
        assert bank == 8 and table == 0x6E08 + selector*48
        columns = []
        for index in range(16):
            pointer = source_offset(bank, table+index*3, 3)
            address, data_bank = word(rom, pointer), rom[pointer+2]
            columns.append(dict(index=index, pointer=region(rom, bank, table+index*3, 3),
                                source=region(rom, data_bank, address, 2048)))
        levels.append(dict(globalLevel=global_id, group=0, selector=selector,
                           selection=region(rom, 6, 0x4BBB+global_id*2, 2),
                           root=region(rom, 8, 0x6DF3+selector*3, 3),
                           columnsSource=region(rom, bank, table, 48), columns=columns))
    assert [value['globalLevel'] for value in levels] == [1, 3, 5]
    return levels


def model(level, horizontal, vertical):
    column = level['columns'][horizontal >> 8]
    offset = (248 - (vertical & 248))*8 + ((horizontal & 248) >> 2)
    data = bytes.fromhex(column['source']['sourceHex'])
    return word(data, offset), column['source']['address']+offset, offset


class Original(ArtCpu):
    def __init__(self, rom):
        self.terrain_writes = []
        super().__init__(rom)

    def write_mem(self, address, value):
        if address in (0x2000, 0x3000, 0xC021, 0xC5FB, 0xC5FC, 0xFFFA):
            self.terrain_writes.append([getattr(self, 'current_pc', 0), address, value & 255])
        super().write_mem(address, value)


def invoke(cpu, level, horizontal, vertical, shadow, actual):
    cpu.write_mem(0x2000, actual)
    cpu.mem[0xC021] = shadow
    cpu.mem[0xC008:0xC00C] = vertical.to_bytes(2, 'little') + horizontal.to_bytes(2, 'little')
    cpu.mem[0xC5F8:0xC5FB] = bytes.fromhex(level['root']['sourceHex'])
    cpu.mem[0xC5FB:0xC5FD] = b'\xa5\x5a'
    cpu.mem[0xFFFA] = 0x7D
    cpu.r = [0x13, 0x57, 0x24, 0x68, 0x35, 0x79, 0, 0x91]
    cpu.f = 0xB0
    cpu.pc, cpu.sp = 0x2E0D, 0xFFD8
    cpu.mem[0xFFD8:0xFFDA] = b'\xFE\x03'
    cpu.executed = 0
    cpu.writes.clear()
    cpu.terrain_writes.clear()
    before_fixed = bytes(cpu.mem[0xC000:0xD000])
    while cpu.pc != 0x03FE:
        assert cpu.executed < 256
        cpu.step()
    expected, address, offset = model(level, horizontal, vertical)
    assert word(cpu.mem, 0xC5FB) == expected
    assert cpu.bank == shadow and cpu.mem[0xC021] == shadow and cpu.mem[0xFFFA] == shadow
    assert cpu.sp == 0xFFDA
    fixed = bytearray(before_fixed)
    fixed[0x5FB:0x5FD] = expected.to_bytes(2, 'little')
    assert cpu.mem[0xC000:0xD000] == fixed
    assert cpu.pair(2) == address+2
    return dict(word=expected, address=address, byteOffset=offset, romBank=cpu.bank,
                bankShadow=cpu.mem[0xC021], scratch=cpu.mem[0xFFFA],
                registersHex=bytes((cpu.r[7], cpu.f, *cpu.r[:6])).hex(),
                writes=list(cpu.terrain_writes), instructions=cpu.executed)


def native_calls(rom, levels, capture):
    with (capture/'terrain-grid.tsv').open(newline='') as stream:
        rows = list(csv.DictReader(stream, delimiter='\t'))
    cases, instructions = [], 0
    addresses = (*range(0xC008, 0xC00C), 0xC021, *range(0xC5F8, 0xC5FD), 0xFFFA)
    for index in range(0, len(rows), 2):
        before, after = rows[index:index+2]
        assert before['kind'] == 'before' and after['kind'] == 'after' and before['index'] == after['index']
        prefix = bytes.fromhex(before['mapped_bank_prefix'])
        candidates = [bank for bank in range(128) if rom[bank*16384:bank*16384+32] == prefix]
        assert len(candidates) == 1
        cpu = Original(rom)
        cpu.write_mem(0x2000, candidates[0])
        cpu.mem[0xC000:0xD000] = bytes.fromhex(before['fixed_hex'])
        cpu.mem[0xFF00:] = bytes.fromhex(before['io_hex'])
        r = bytes.fromhex(before['AFBCDEHL'])
        cpu.r = [*r[2:], 0, r[0]]
        cpu.f = r[1]
        cpu.pc, cpu.sp = int(before['PC'], 16), int(before['SP'], 16)
        assert cpu.pc == 0x2E0D and word(cpu.mem, cpu.sp) == int(before['caller'], 16)
        control = bytes(cpu.mem[a] for a in addresses)
        level = next(level for level in levels if bytes.fromhex(level['root']['sourceHex']) == control[5:8])
        expected, address, _ = model(level, word(control, 2), word(control, 0))
        cpu.writes.clear()
        cpu.terrain_writes.clear()
        cpu.executed = 0
        while cpu.pc != 0x2E63:
            assert cpu.executed < 256
            cpu.step()
        assert cpu.mem[0xC000:0xD000].hex() == after['fixed_hex']
        assert bytes((cpu.r[7], cpu.f, *cpu.r[:6])).hex().upper() == after['AFBCDEHL']
        assert cpu.pc == int(after['PC'], 16) and cpu.sp == int(after['SP'], 16)
        assert cpu.mem[0xFFFA:] == bytes.fromhex(after['io_hex'])[0xFA:]
        assert after['mapped_bank_prefix'] == rom[cpu.bank*16384:cpu.bank*16384+32].hex()
        assert cpu.bank == control[4] and word(cpu.mem, 0xC5FB) == expected and cpu.pair(2) == address+2
        instructions += cpu.executed
        cases.append(dict(index=int(before['index']), frame=int(before['frame']), caller=int(before['caller'],16),
                          globalLevel=level['globalLevel'], beforeControlHex=control.hex(),
                          afterControlHex=bytes(cpu.mem[a] for a in addresses).hex(),
                          beforeRomBank=candidates[0], afterRomBank=cpu.bank,
                          orderedWrites=list(cpu.terrain_writes), originalInstructions=cpu.executed))
    return cases, instructions


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, default=OUTPUT)
    parser.add_argument('--golden', type=Path)
    parser.add_argument('--capture', type=Path)
    args = parser.parse_args()
    rom = ROM.read_bytes()
    levels = catalog(rom)
    cpu = Original(rom)
    instructions = 0
    for level in levels:
        reference = bytearray()
        for y in range(0, 256, 8):
            for x in range(0, 4096, 8):
                result = invoke(cpu, level, x, y, 5, 71)
                instructions += result['instructions']
                reference.extend(result['word'].to_bytes(2, 'little'))
        level['originalQueryWordsHex'] = reference.hex()
        level['originalQueryWordsSha256'] = sha(reference)
    edges = []
    for level in levels:
        for index in range(128):
            x = (index*37+7) & 4095
            y = (index*523+255) & 65535
            shadow, actual = (index*13+5) & 127, (index*31+71) & 127
            result = invoke(cpu, level, x, y, shadow, actual)
            instructions += result['instructions']
            edges.append(dict(globalLevel=level['globalLevel'], horizontal=x, vertical=y,
                              inputBankShadow=shadow, inputRomBank=actual, result=result))
    native, native_instructions = native_calls(rom, levels, args.capture) if args.capture else ([], 0)
    report = dict(romSha256=ROM_SHA256, policy='Original2E0D, source grids only. '
                  'Horizontal0..4095, vertical low byte wraps and high byte is ignored. '
                  'No semantic terrain-bit names, rendered alignment or collision response inferred.',
                  initializer=region(rom, 0, 0x2DE8, 0x2E0D-0x2DE8),
                  consumer=region(rom, 0, 0x2E0D, 0x2E64-0x2E0D),
                  groupGate=region(rom, 5, 0x74BB, 16),
                  controllerSamples=region(rom, 5, 0x4048, 0x409B-0x4048),
                  levels=levels, edgeCases=edges, sourceQueryCalls=49152+len(edges),
                  sourceInstructions=instructions, nativeCases=native, nativeInstructions=native_instructions,
                  originalInstructions=instructions+native_instructions, nativeCallBoundaries=len(native),
                  nativeTraceSha256=sha((args.capture/'terrain-grid.tsv').read_bytes()) if args.capture else None,
                  nativePolicy='One recorded global-stage1 selector intervention before original loader1C45; '
                  'otherwise original calls from2E0D topreRET2E63, all fixedWRAM/GPR/stack/scratch/banks checked. '
                  'This is not a natural-menu-selection observation.' if args.capture else 'No native capture supplied.')
    args.output.mkdir(parents=True, exist_ok=True)
    (args.output/'.keep').write_text('Unfinished THPS2 terrain integration.\n')
    (args.output/'proof.json').write_text(json.dumps(report, indent=2)+'\n')
    if args.golden:
        args.golden.write_text(json.dumps(report, separators=(',', ':'))+'\n')
    print(json.dumps(dict(passed=True, levels=len(levels), sourceQueries=report['sourceQueryCalls'],
                         originalInstructions=report['originalInstructions'], nativeCallBoundaries=len(native))))


if __name__ == '__main__':
    main()

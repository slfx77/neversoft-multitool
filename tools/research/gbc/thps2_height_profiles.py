"""Bounded THPS2 group-1 height-profile ownership and original query proof.

No emulator, production implementation, controller simulation or background
alignment is claimed. Following independently owned counted records delimit
the word prefixes; authored camera bounds remain separate source facts.
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path

from thps2_art_service import ArtCpu, ROOT, ROM, ROM_SHA256
from thps2_levels import gbc_disasm, sha, source_offset, word

CONTRACT = [0xC008, 0xC009, 0xC021, 0xC5F5, 0xFFFA]
DEFAULT_OUTPUT = ROOT / 'TestOutput/gbc-thps2-collision/height-profiles'


def region(rom, bank, address, size):
    offset = address if bank == 0 else source_offset(bank, address, size)
    data = rom[offset:offset + size]
    assert len(data) == size
    return dict(bank=bank, address=address, romOffset=offset, bytes=size, sha256=sha(data), sourceHex=data.hex())


class Original(ArtCpu):
    def __init__(self, rom):
        self.trace, self.sample_reads = [], []
        super().__init__(rom)

    def write_mem(self, address, value):
        if address in (*CONTRACT, 0x2000, 0x3000):
            self.trace.append([getattr(self, 'current_pc', 0), address, value & 255])
        super().write_mem(address, value)

    def step(self):
        if self.pc in (0x2EA3, 0x2EA4):
            self.sample_reads.append([self.pc, self.bank, self.pair(2), self.mem[self.pair(2)]])
        super().step()


def prepare(cpu, entry, selector, shadow=5, actual=71):
    cpu.write_mem(0x2000, actual)
    cpu.mem[0xC021] = shadow
    cpu.mem[0xC5F5] = selector
    cpu.mem[0xC008:0xC00A] = b'\xa5\x5a'
    cpu.mem[0xFFFA] = 0x7D
    cpu.r = [0x13, 0x57, 0x24, 0x68, 0x35, 0x79, 0, 0x91]
    cpu.f = 0xB0
    cpu.pc, cpu.sp, cpu.executed = entry, 0xFFD8, 0
    cpu.mem[0xFFD8:0xFFDA] = b'\xfe\x03'
    cpu.writes.clear()
    cpu.trace.clear()
    cpu.sample_reads.clear()


def finish(cpu, maximum=512):
    while cpu.pc != 0x03FE:
        assert cpu.executed < maximum
        cpu.step()
    assert cpu.sp == 0xFFDA


def query(cpu, profile, world_x, shadow=5, actual=71, wrapper=None):
    prepare(cpu, 0x2E64 if wrapper is not None else 0x2E71, profile['selector'], shadow, actual)
    cpu.set_pair(2, world_x)
    if wrapper is not None:
        camera, screen = wrapper
        cpu.mem[0xC198:0xC19A] = camera.to_bytes(2, 'little')
        cpu.mem[0xC91E:0xC920] = screen.to_bytes(2, 'little')
        world_x = (camera + screen) & 65535
    before = bytes(cpu.mem[0xC000:0xD000])
    finish(cpu)
    source = profile['profile']
    byte_offset = world_x * 2 & 65535
    address = source['address'] + byte_offset & 65535
    assert 0x4000 <= address < 0x7FFF, 'Only source-ROM boundary examples are executed'
    raw = cpu.rom[source['bank'] * 16384 + address - 0x4000:source['bank'] * 16384 + address - 0x4000 + 2]
    expected = int.from_bytes(raw, 'little')
    flags = (0x80 if byte_offset >> 8 == 0 else 0) | (0x20 if (source['address'] & 4095) + (byte_offset & 4095) > 4095 else 0) | (0x10 if source['address'] + byte_offset > 65535 else 0)
    assert cpu.pair(0) == byte_offset and cpu.pair(1) == expected and cpu.pair(2) == address + 1
    assert cpu.r[7] == raw[0] and cpu.f == flags
    assert cpu.bank == cpu.mem[0xC021] == cpu.mem[0xFFFA] == shadow
    fixed = bytearray(before)
    fixed[8:10] = world_x.to_bytes(2, 'little')
    assert bytes(cpu.mem[0xC000:0xD000]) == fixed
    assert cpu.sample_reads == [[0x2EA3, source['bank'], address, raw[0]], [0x2EA4, source['bank'], address + 1, raw[1]]]
    writes = [[0x2E72, 0xC008, world_x & 255], [0x2E76, 0xC009, world_x >> 8], [0x2E7C, 0xFFFA, shadow]]
    for bank in (8, source['bank'], shadow):
        writes += [[0x12C2, 0xC021, bank], [0x12C5, 0x2000, bank], [0x12C9, 0x3000, 0]]
    assert cpu.trace == writes
    return dict(worldX=world_x, owned=byte_offset + 2 <= source['bytes'], sourceAddress=address,
                word=expected, byteOffset=byte_offset, registers=dict(A=cpu.r[7], F=cpu.f, BC=cpu.pair(0), DE=cpu.pair(1), HL=cpu.pair(2), SP=cpu.sp),
                finalControlHex=bytes(cpu.mem[address] for address in CONTRACT).hex(), romBank=cpu.bank,
                instructions=cpu.executed, orderedWrites=list(cpu.trace), originalSampleReads=list(cpu.sample_reads))


def catalog(rom):
    assert sha(rom) == ROM_SHA256
    levels = []
    for global_id in (0, 2, 4, 6):
        group, selector = rom[0x18BBB + global_id * 2:0x18BBD + global_id * 2]
        assert group == 1 and selector == len(levels)
        root = region(rom, 8, 0x6DFC + selector * 3, 3)
        far = bytes.fromhex(root['sourceHex'])
        bank, start = far[0], word(far, 1)
        boundary_pointer = region(rom, 11, 0x4758 + selector * 3, 3)
        boundary_far = bytes.fromhex(boundary_pointer['sourceHex'])
        assert boundary_far[0] == bank
        end = word(boundary_far, 1)
        assert 0x4000 <= start < end < 0x8000 and (end - start) % 2 == 0
        profile = region(rom, bank, start, end - start)
        count = rom[profile['romOffset'] + profile['bytes']]
        boundary = region(rom, bank, end, 1 + count * 4)
        following_pointer = region(rom, 11, 0x474C + selector * 3, 3)
        following = bytes.fromhex(following_pointer['sourceHex'])
        assert following[0] == bank and word(following, 1) == end + boundary['bytes']
        script_pointer = region(rom, 0, 0x1E4A + selector * 2, 2)
        script_address = word(rom, script_pointer['address'])
        script_end = (0x1EFE, 0x1F29, 0x1F54, 0x1F80)[selector]
        script = region(rom, 0, script_address, script_end - script_address)
        script_bytes = bytes.fromhex(script['sourceHex'])
        at = script_bytes.index(bytes.fromhex('1602'))
        assert script_bytes.count(bytes.fromhex('1602')) == 1
        camera_command = region(rom, 0, script_address + at, 10)
        camera = bytes.fromhex(camera_command['sourceHex'])[2:]
        levels.append(dict(globalLevel=global_id, group=group, selector=selector,
                           selection=region(rom, 6, 0x4BBB + global_id * 2, 2), root=root, profile=profile,
                           wordCount=profile['bytes'] // 2, boundaryPointer=boundary_pointer,
                           followingCountedRecord=boundary, followingRecordCount=count, followingPointer=following_pointer,
                           scriptPointer=script_pointer, script=script, cameraCommand=camera_command,
                           authoredCameraBounds=[word(camera, at) for at in range(0, 8, 2)]))
    assert [level['wordCount'] for level in levels] == [2824, 2400, 3480, 4304]
    return levels


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, default=DEFAULT_OUTPUT)
    args = parser.parse_args()
    rom = ROM.read_bytes()
    levels = catalog(rom)
    cpu = Original(rom)
    instructions = 0
    cases = []
    for level in levels:
        words = bytearray()
        for world_x in range(level['wordCount']):
            result = query(cpu, level, world_x)
            assert result['owned']
            instructions += result['instructions']
            words.extend(result['word'].to_bytes(2, 'little'))
        assert bytes(words) == bytes.fromhex(level['profile']['sourceHex'])
        level['originalQueryWordsSha256'] = sha(words)
        for index, world_x in enumerate((0, 127, 128, 255, 256, level['wordCount'] - 1,
                                        0x8000, 0x8000 + level['wordCount'] - 1, level['wordCount'], level['authoredCameraBounds'][3])):
            result = query(cpu, level, world_x, (index * 13 + 5) & 127, (index * 31 + 71) & 127)
            instructions += result['instructions']
            cases.append(dict(globalLevel=level['globalLevel'], inputHL=world_x, entry=0x2E71, result=result))
        for camera, screen in ((16, 80), (0xFFFF, 1), (level['wordCount'] - 81, 80)):
            result = query(cpu, level, 0, wrapper=(camera, screen))
            instructions += result['instructions']
            cases.append(dict(globalLevel=level['globalLevel'], inputCamera=camera, inputScreenX=screen, entry=0x2E64, result=result))

        # Original 323C proves that the next address belongs to a separate
        # count + four-byte-stride record, and its no-match path reaches the
        # independently selected opposite-direction record immediately after it.
        prepare(cpu, 0x323C, level['selector'])
        cpu.mem[0xC277] = 1
        cpu.mem[0xC008:0xC00A] = b'\0\0'
        finish(cpu)
        expected_end = level['followingCountedRecord']['address'] + level['followingCountedRecord']['bytes']
        assert cpu.pair(2) == expected_end and cpu.r[0] == 255 and cpu.bank == 5
        level['boundaryConsumerOriginalInstructions'] = cpu.executed

        # Execute the actual nine-byte camera command payload at 1854.
        prepare(cpu, 0x1854, level['selector'])
        cpu.set_pair(2, level['cameraCommand']['address'] + 1)
        finish(cpu)
        assert cpu.mem[0xC184:0xC18D] == bytes.fromhex(level['cameraCommand']['sourceHex'])[1:]
        level['cameraCommandOriginalInstructions'] = cpu.executed
        print(json.dumps(dict(globalLevel=level['globalLevel'], words=level['wordCount'],
                              cameraMaximumX=level['authoredCameraBounds'][3], boundary=hex(level['followingCountedRecord']['address']))), flush=True)

    report = dict(schemaVersion=1, romSha256=ROM_SHA256, policy=__doc__, nativeCallBoundaries=0,
                  extentPolicy='Word prefix ending before the next independently owned count+4-byte-stride record; not a length field, camera bound, background width, or controller reachability claim.',
                  contractAddresses=CONTRACT, cameraWrapperInputs=[0xC198, 0xC199, 0xC91E, 0xC91F], levels=levels, cases=cases,
                  allPrefixQueries=sum(level['wordCount'] for level in levels), edgeAndWrapperQueries=len(cases),
                  originalQueryInstructions=instructions,
                  directConsumer=region(rom, 0, 0x2E71, 0x2EAC - 0x2E71), cameraWrapper=region(rom, 0, 0x2E64, 13),
                  boundaryConsumer=region(rom, 0, 0x323C, 0x32A8 - 0x323C), mapper=region(rom, 0, 0x12C2, 11),
                  stageScriptSelector=region(rom, 0, 0x1E28, 0x1E44 - 0x1E28), cameraCommandConsumer=region(rom, 0, 0x1854, 18),
                  cameraCommandDispatch=region(rom, 0, 0x196E + 0x16, 2))
    args.output.mkdir(parents=True, exist_ok=False)
    (args.output / 'proof.json').write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
    lines = []
    for source in (report['cameraWrapper'], report['directConsumer'], report['boundaryConsumer'], report['stageScriptSelector'], report['cameraCommandConsumer']):
        at = source['romOffset']
        while at < source['romOffset'] + source['bytes']:
            instruction = gbc_disasm.decode(rom, at)
            lines.append(instruction.text())
            at += instruction.size
    (args.output / 'source.txt').write_text('\n'.join(lines) + '\n', encoding='utf-8')
    assert sha(ROM.read_bytes()) == ROM_SHA256
    print(json.dumps(dict(status='PASS', profiles=len(levels), prefixQueries=report['allPrefixQueries'],
                          edgeAndWrapperQueries=len(cases), originalQueryInstructions=instructions, nativeCallBoundaries=0)), flush=True)


if __name__ == '__main__':
    main()

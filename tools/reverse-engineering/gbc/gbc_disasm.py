#!/usr/bin/env python3
"""Bank-aware Sharp SM83 / LR35902 disassembly; no Z80 substitution or execution.

An instruction has both its physical ROM offset and its bank-window CPU address.
The default window convention is bank zero at 0000..3fff, other banks at
4000..7fff. This is a view, not a simulation of the cartridge controller: a
fixed-bank branch into 4000..7fff has an unresolved bank unless supplied by the
caller. Reads never silently cross a 16 KiB bank boundary.
"""
from __future__ import annotations

import argparse
from dataclasses import asdict, dataclass
import hashlib
import json
from pathlib import Path
import zipfile

BANK_SIZE = 0x4000
R8 = ('B', 'C', 'D', 'E', 'H', 'L', '[HL]', 'A')
R16 = ('BC', 'DE', 'HL', 'SP')
STACK = ('BC', 'DE', 'HL', 'AF')
MEM16 = ('[BC]', '[DE]', '[HL+]', '[HL-]')
CC = ('NZ', 'Z', 'NC', 'C')
ALU = ('ADD', 'ADC', 'SUB', 'SBC', 'AND', 'XOR', 'OR', 'CP')


@dataclass(frozen=True)
class Instruction:
    offset: int
    bank: int
    address: int
    raw: bytes
    mnemonic: str
    operands: str
    size: int
    branch_target: int | None = None
    flow: str = 'normal'
    conditional: bool = False
    memory_target: int | None = None
    memory_access: str | None = None

    def text(self) -> str:
        suffix = ' ' + self.operands if self.operands else ''
        return f'{self.offset:06X}  {self.bank:03X}:{self.address:04X}  {self.raw.hex(" ").upper():<8}  {self.mnemonic}{suffix}'

    def record(self) -> dict:
        result = asdict(self)
        result['raw'] = self.raw.hex()
        return result


def cpu_address(offset: int) -> int:
    if offset < 0:
        raise ValueError('Negative ROM offset')
    return offset if offset < BANK_SIZE else BANK_SIZE + offset % BANK_SIZE


def rom_offset(bank: int, address: int) -> int:
    if bank < 0 or not 0 <= address < 0x8000:
        raise ValueError('Bank must be nonnegative and CPU address must be in ROM space')
    if address < BANK_SIZE:
        if bank != 0:
            raise ValueError('Fixed ROM window requires bank zero')
        return address
    # MBC5 permits bank zero in the switchable window; preserve that selection.
    return bank * BANK_SIZE + address - BANK_SIZE


def decode(rom: bytes, offset: int, *, address: int | None = None) -> Instruction:
    if offset < 0 or offset >= len(rom):
        raise ValueError('Instruction offset is outside the ROM')
    bank, within = divmod(offset, BANK_SIZE)
    pc = cpu_address(offset) if address is None else address
    if not 0 <= pc < 0x8000 or pc % BANK_SIZE != within:
        raise ValueError('CPU address does not map to the physical offset within its bank')
    op = rom[offset]
    x, y, z = op >> 6, op >> 3 & 7, op & 7
    p, q = y >> 1, y & 1
    size, mnemonic, operands = 1, '', ''
    target = memory = access = None
    flow, conditional = 'normal', False

    def immediate(n: int) -> int:
        nonlocal size
        size = n + 1
        if within + size > BANK_SIZE or offset + size > len(rom):
            raise ValueError(f'Truncated or bank-crossing instruction at {offset:#x}')
        return int.from_bytes(rom[offset + 1:offset + size], 'little')

    def byte() -> str:
        return f'${immediate(1):02X}'

    def word() -> str:
        return f'${immediate(2):04X}'

    def relative() -> str:
        nonlocal target
        value = immediate(1)
        target = (pc + 2 + (value if value < 128 else value - 256)) & 0xffff
        return f'${target:04X}'

    def signed() -> str:
        value = immediate(1)
        return f'{value if value < 128 else value - 256:+d}'

    if x == 0:
        if z == 0:
            if y == 0:
                mnemonic = 'NOP'
            elif y == 1:
                mnemonic, operands = 'LD', f'[{word()}], SP'
                memory, access = immediate(2), 'write'
            elif y == 2:
                mnemonic, operands, flow = 'STOP', byte(), 'stop'
            else:
                mnemonic, operands, flow = 'JR', relative(), 'jump'
                if y >= 4:
                    operands, conditional = f'{CC[y - 4]}, {operands}', True
        elif z == 1:
            mnemonic, operands = ('LD', f'{R16[p]}, {word()}') if q == 0 else ('ADD', f'HL, {R16[p]}')
        elif z == 2:
            mnemonic, operands = 'LD', f'{MEM16[p]}, A' if q == 0 else f'A, {MEM16[p]}'
        elif z == 3:
            mnemonic, operands = ('INC' if q == 0 else 'DEC'), R16[p]
        elif z in (4, 5):
            mnemonic, operands = ('INC' if z == 4 else 'DEC'), R8[y]
        elif z == 6:
            mnemonic, operands = 'LD', f'{R8[y]}, {byte()}'
        else:
            mnemonic = ('RLCA', 'RRCA', 'RLA', 'RRA', 'DAA', 'CPL', 'SCF', 'CCF')[y]
    elif x == 1:
        if op == 0x76:
            mnemonic, flow = 'HALT', 'stop'
        else:
            mnemonic, operands = 'LD', f'{R8[y]}, {R8[z]}'
    elif x == 2:
        mnemonic, operands = ALU[y], (f'A, {R8[z]}' if y in (0, 1, 3) else R8[z])
    else:
        if z == 0:
            if y < 4:
                mnemonic, operands, flow, conditional = 'RET', CC[y], 'return', True
            elif y in (4, 6):
                memory = 0xff00 + immediate(1)
                access = 'write' if y == 4 else 'read'
                mnemonic, operands = 'LDH', f'[${memory:04X}], A' if y == 4 else f'A, [${memory:04X}]'
            elif y == 5:
                mnemonic, operands = 'ADD', f'SP, {signed()}'
            else:
                mnemonic, operands = 'LD', f'HL, SP{signed()}'
        elif z == 1:
            if q == 0:
                mnemonic, operands = 'POP', STACK[p]
            elif p < 2:
                mnemonic, flow = ('RET' if p == 0 else 'RETI'), 'return'
            elif p == 2:
                mnemonic, operands, flow = 'JP', 'HL', 'indirect'
            else:
                mnemonic, operands = 'LD', 'SP, HL'
        elif z == 2:
            if y < 4:
                target = immediate(2)
                mnemonic, operands, flow, conditional = 'JP', f'{CC[y]}, ${target:04X}', 'jump', True
            elif y in (4, 6):
                mnemonic, operands = 'LDH', '[C], A' if y == 4 else 'A, [C]'
            else:
                memory = immediate(2)
                access = 'write' if y == 5 else 'read'
                mnemonic, operands = 'LD', f'[${memory:04X}], A' if y == 5 else f'A, [${memory:04X}]'
        elif z == 3:
            if y == 0:
                target = immediate(2)
                mnemonic, operands, flow = 'JP', f'${target:04X}', 'jump'
            elif y == 1:
                cb = immediate(1)
                cx, cy, cz = cb >> 6, cb >> 3 & 7, cb & 7
                if cx == 0:
                    mnemonic, operands = ('RLC', 'RRC', 'RL', 'RR', 'SLA', 'SRA', 'SWAP', 'SRL')[cy], R8[cz]
                else:
                    mnemonic, operands = ('BIT', 'RES', 'SET')[cx - 1], f'{cy}, {R8[cz]}'
            elif y >= 6:
                mnemonic = 'DI' if y == 6 else 'EI'
        elif z == 4 and y < 4:
            target = immediate(2)
            mnemonic, operands, flow, conditional = 'CALL', f'{CC[y]}, ${target:04X}', 'call', True
        elif z == 5:
            if q == 0:
                mnemonic, operands = 'PUSH', STACK[p]
            elif p == 0:
                target = immediate(2)
                mnemonic, operands, flow = 'CALL', f'${target:04X}', 'call'
        elif z == 6:
            mnemonic, operands = ALU[y], (f'A, {byte()}' if y in (0, 1, 3) else byte())
        elif z == 7:
            target = y * 8
            mnemonic, operands, flow = 'RST', f'${target:02X}', 'call'
    if not mnemonic:
        mnemonic, operands, flow = 'INVALID', f'${op:02X}', 'invalid'
    return Instruction(offset, bank, pc, rom[offset:offset + size], mnemonic, operands, size,
                       target, flow, conditional, memory, access)


def load(path: str | Path) -> tuple[bytes, str]:
    path = Path(path)
    if path.suffix.lower() != '.zip':
        if path.stat().st_size > 8 * 1024 * 1024:
            raise ValueError('ROM exceeds the 8 MiB inspection bound')
        return path.read_bytes(), path.name
    with zipfile.ZipFile(path) as archive:
        members = [entry for entry in archive.infolist() if not entry.is_dir()
                   and Path(entry.filename).suffix.lower() in ('.gb', '.gbc')]
        if len(members) != 1 or members[0].file_size > 8 * 1024 * 1024:
            raise ValueError('ZIP must contain exactly one bounded GB/GBC cartridge')
        return archive.read(members[0]), members[0].filename


def header(rom: bytes) -> dict:
    if len(rom) < 0x150:
        raise ValueError('Truncated cartridge header')
    check = 0
    for value in rom[0x134:0x14d]:
        check = (check - value - 1) & 255
    return {'bytes': len(rom), 'sha256': hashlib.sha256(rom).hexdigest(),
            'title_bytes': rom[0x134:0x143].hex(), 'cgb_flag': rom[0x143],
            'cartridge_type': rom[0x147], 'rom_size_code': rom[0x148],
            'ram_size_code': rom[0x149], 'header_checksum': rom[0x14d],
            'computed_header_checksum': check,
            'global_checksum': int.from_bytes(rom[0x14e:0x150], 'big'),
            'computed_global_checksum': (sum(rom[:0x14e]) + sum(rom[0x150:])) & 65535}


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('rom', help='ROM or ZIP with exactly one GB/GBC ROM')
    parser.add_argument('--offset', type=lambda s: int(s, 0))
    parser.add_argument('--bank', type=lambda s: int(s, 0))
    parser.add_argument('--address', type=lambda s: int(s, 0))
    parser.add_argument('--count', type=int, default=64)
    parser.add_argument('--header', action='store_true')
    parser.add_argument('--find-u16', type=lambda s: int(s, 0), help='Raw byte-pattern census, not proven pointers or instruction boundaries')
    parser.add_argument('--json', action='store_true')
    args = parser.parse_args()
    rom, _ = load(args.rom)
    if args.header:
        print(json.dumps(header(rom), indent=2))
        return
    if args.find_u16 is not None:
        if not 0 <= args.find_u16 <= 65535:
            parser.error('--find-u16 requires 0..65535')
        needle = args.find_u16.to_bytes(2, 'little')
        sites = [i for i in range(len(rom) - 1) if rom[i:i + 2] == needle and i % BANK_SIZE != BANK_SIZE - 1]
        print(json.dumps([{'offset': i, 'bank': i // BANK_SIZE, 'address': cpu_address(i)} for i in sites], indent=2))
        return
    if (args.bank is None) != (args.address is None) or args.offset is not None and args.bank is not None:
        parser.error('Use --offset or the pair --bank/--address')
    if not 1 <= args.count <= 1_000_000:
        parser.error('--count requires 1..1000000')
    offset = args.offset if args.offset is not None else rom_offset(args.bank, args.address) if args.bank is not None else 0x100
    pc = args.address if args.address is not None else cpu_address(offset)
    result = []
    for _ in range(args.count):
        ins = decode(rom, offset, address=pc)
        result.append(ins.record())
        if not args.json:
            print(ins.text())
        offset += ins.size
        pc += ins.size
        if offset >= len(rom) or offset % BANK_SIZE == 0:
            break
    if args.json:
        print(json.dumps(result, indent=2))


if __name__ == '__main__':
    main()

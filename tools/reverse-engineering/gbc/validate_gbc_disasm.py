#!/usr/bin/env python3
"""Compare every SM83 opcode and operand to the independent gbdev opcode table."""
import argparse
import hashlib
import json
from pathlib import Path
from gbc_disasm import decode, rom_offset, cpu_address

def expected_operands(row, op, immediate, pc):
    parts = []
    for operand in row['operands']:
        name = operand['name']
        if name in ('a16', 'n16'):
            name = f'${immediate:04X}'
        elif name == 'n8':
            name = f'${immediate & 255:02X}'
        elif name == 'a8':
            name = f'${0xff00 + (immediate & 255):04X}'
        elif name == 'e8':
            value = immediate & 255
            signed = value if value < 128 else value - 256
            name = f'${(pc + 2 + signed) & 65535:04X}' if row['mnemonic'] == 'JR' else f'{signed:+d}'
        if operand.get('increment'):
            name += '+'
        if operand.get('decrement'):
            name += '-'
        if not operand['immediate']:
            name = '[' + name + ']'
        parts.append(name)
    if row['mnemonic'] in ('SUB', 'AND', 'XOR', 'OR', 'CP'):
        assert parts[0] == 'A'
        parts.pop(0)
    if op == 0xf8:
        parts = [parts[0], 'SP' + parts[2]]
    return ', '.join(parts)


def verify(path):
    data = Path(path).read_bytes()
    reference = json.loads(data)
    cases = 0
    for prefix, rows in reference.items():
        for key, row in rows.items():
            op = int(key, 16)
            if prefix == 'unprefixed' and op == 0xcb:
                continue  # CB is a prefix; every concrete suffix is checked below.
            for immediate in (0, 0x007f, 0x0080, 0xffff, 0xa365):
                for offset in (0, 0x4000, 0x8ff0):
                    code = bytes((op, immediate & 255, immediate >> 8)) if prefix == 'unprefixed' else bytes((0xcb, op))
                    rom = bytes(offset) + code
                    ins = decode(rom, offset)
                    mnemonic = row['mnemonic']
                    illegal = mnemonic.startswith('ILLEGAL_')
                    expected = f'${op:02X}' if illegal else expected_operands(row, op if prefix == 'unprefixed' else -1, immediate, cpu_address(offset))
                    assert ins.mnemonic == ('INVALID' if illegal else mnemonic), (prefix, key, ins.text(), row)
                    assert ins.size == row['bytes'], (prefix, key, ins.text(), row)
                    assert ins.operands == expected, (prefix, key, ins.text(), expected)
                    assert ins.raw == code[:ins.size]
                    cases += 1
    for code in (b'\x10', b'\xcb', b'\xcd\x12', b'\x06'):
        try:
            decode(code, 0)
            raise AssertionError('Accepted truncation')
        except ValueError:
            pass
    for code in (b'\x10\x00', b'\xcb\xff', b'\xcd\x12\x34'):
        try:
            decode(bytes(0x3fff) + code, 0x3fff)
            raise AssertionError('Accepted bank crossing')
        except ValueError:
            pass
    assert decode(bytes(0x4000) + b'\x18\xfc', 0x4000).branch_target == 0x3ffe
    assert decode(b'\x18\xfc', 0).branch_target == 0xfffe
    assert rom_offset(0, 0x4000) == 0
    assert decode(b'\x00', 0, address=0x4000).address == 0x4000
    assert decode(b'\xe0\x40', 0).memory_target == 0xff40
    assert decode(b'\xea\x00\x20', 0).memory_access == 'write'
    return {'reference_sha256': hashlib.sha256(data).hexdigest(), 'opcode_operand_cases': cases,
            'concrete_opcodes': 511, 'truncation_cases': 4, 'bank_crossing_cases': 3,
            'address_flow_and_io_checks': 6, 'errors': 0}


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('reference', help='gbdev/gb-opcodes Opcodes.json; see README for acquisition')
    parser.add_argument('--output', type=Path)
    args = parser.parse_args()
    result = json.dumps(verify(args.reference), indent=2)
    if args.output:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(result + '\n')
    print(result)

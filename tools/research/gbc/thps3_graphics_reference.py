#!/usr/bin/env python3
"""Independent native-sentinel and token-form THPS3 decompression/image reference."""
import argparse
from collections import Counter
import hashlib
import json
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / 'reverse-engineering' / 'gbc'))
import gbc_disasm as gb
from thps3_static_census import SHA, excerpt


def tokens(source, maximum=65536):
    out, at, events = bytearray(), 0, []
    while True:
        flags = source[at]
        at += 1
        for bit in range(8):
            start = at
            if not flags & (1 << bit):
                out.append(source[at]); at += 1
                events.append(('literal', start, len(out) - 1, 1, 0))
            else:
                tag = source[at]; at += 1
                if tag >= 0x60:
                    distance, count, kind = 256 - tag, 2, 'short'
                else:
                    distance = (tag & 15) * 256 + source[at]; at += 1
                    if distance == 0:
                        return bytes(out), at, events
                    count, kind = (tag >> 4) + 3, 'long'
                    if count == 8:
                        count += source[at]; at += 1; kind = 'extended'
                if distance > len(out):
                    raise ValueError('External decoded history required')
                if count > maximum - len(out):
                    raise ValueError('Output exceeds bound')
                events.append((kind, start, len(out), count, distance))
                for _ in range(count):
                    out.append(out[-distance])
            if len(out) > maximum:
                raise ValueError('Output exceeds bound')


def sentinel(source, maximum=65536):
    """Literal register/control transcription of 0E2A..0EA3, no original code execution."""
    memory, hl, de, b, carry = bytearray(65536), 0, 0, 0, 0
    def read():
        nonlocal hl
        value = source[hl]; hl += 1
        return value
    while True:
        if b == 0:
            a = read()
            carry, b = a & 1, (a >> 1) | 0x80  # SCF; RRA; LD B,A
        if carry == 0:
            if de >= maximum: raise ValueError('Output exceeds bound')
            memory[de] = read(); de += 1
        else:
            a = read()
            if a >= 0x60:
                reference, copies = de + a - 256, [2]
            else:
                saved_b = b
                c, b = a, a & 15
                length = ((c & 0xf0) >> 4) + 3
                c = read()
                if (b | c) == 0:
                    return bytes(memory[:de]), hl
                reference = de - (b * 256 + c)
                # The native length-eight branch pops the saved source pointer,
                # reads one extension byte there, then always copies eight more.
                copies = [read(), 8] if length == 8 else [length]
                b = saved_b
            if reference < 0: raise ValueError('External decoded history required')
            for count in copies:
                for _ in range(count):
                    if de >= maximum: raise ValueError('Output exceeds bound')
                    memory[de] = memory[reference]; de += 1; reference += 1
        carry, b = b & 1, b >> 1  # SRL B; carry selects next token


def pack(events):
    out = bytearray()
    for start in range(0, len(events), 8):
        group = events[start:start + 8]
        out.append(sum((kind << bit) for bit, (kind, _) in enumerate(group)))
        for _, data in group: out.extend(data)
    return out


def synthetic():
    cases = []
    literals = [(0, bytes((index & 255,))) for index in range(4095)]
    for tag in range(0x60, 256):
        cases.append(pack(literals[:256] + [(1, bytes((tag,))), (1, b'\0\0')]))
    for high in range(6):
        for distance in (1, 2, 159, 160, 255, 256, 4095):
            for extension in ((0, 1, 255) if high == 5 else (None,)):
                code = bytes(((high << 4) | (distance >> 8), distance & 255))
                if extension is not None: code += bytes((extension,))
                cases.append(pack(literals + [(1, code), (1, b'\0\0')]))
    for tag in (0, 0x10, 0x20, 0x30, 0x40, 0x50):
        cases.append(bytes((1, tag, 0)))
    for source in cases:
        data, consumed, _ = tokens(source)
        assert (data, consumed) == sentinel(source)
        assert consumed == len(source)
    return len(cases)


def render(decoded, palette):
    from PIL import Image
    # Independent logical-index view of the native sequential signed tile upload:
    # source tile ordinal 0..255 is exactly the map's unsigned byte value, since
    # the upload wraps from 97FF to 8800 at ordinal128.
    pixels = bytearray(160 * 144 * 4)
    decisions = []
    for cell, (tile, attributes) in enumerate(zip(decoded[1], decoded[3])):
        source = decoded[2 if attributes & 8 else 0]
        assert tile * 16 + 16 <= len(source), ('uninitialized tile', cell, tile, attributes)
        colors = [int.from_bytes(palette[(attributes & 7) * 8 + i * 2:(attributes & 7) * 8 + i * 2 + 2], 'little') for i in range(4)]
        decisions.append((cell, tile, attributes))
        for y in range(8):
            sy = 7 - y if attributes & 64 else y
            low, high = source[tile * 16 + sy * 2:tile * 16 + sy * 2 + 2]
            for x in range(8):
                sx = x if attributes & 32 else 7 - x
                color = colors[((low >> sx) & 1) | (((high >> sx) & 1) << 1)]
                rgba = bytes((((color >> shift) & 31) * 255 + 15) // 31 for shift in (0, 5, 10)) + b'\xff'
                at = ((cell // 20 * 8 + y) * 160 + cell % 20 * 8 + x) * 4
                pixels[at:at + 4] = rgba
    return Image.frombytes('RGBA', (160, 144), bytes(pixels)), bytes(pixels), decisions


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('rom')
    parser.add_argument('--output', type=Path, default=Path('TestOutput/gbc-thps3/graphics'))
    parser.add_argument('--golden', type=Path)
    args = parser.parse_args()
    rom, member = gb.load(args.rom)
    assert hashlib.sha256(rom).hexdigest() == SHA
    out = args.output; out.mkdir(parents=True, exist_ok=True)
    reports, all_events = [], Counter()
    h = lambda data: hashlib.sha256(data).hexdigest()
    for index in range(9):
        start = 0x500 + index * 15
        descriptor = rom[start:start + 15]
        streams, decoded = [], []
        for slot in range(5):
            bank = descriptor[slot * 3]
            address = int.from_bytes(descriptor[slot * 3 + 1:slot * 3 + 3], 'little')
            offset = gb.rom_offset(bank, address)
            source = rom[offset:(offset // 0x4000 + 1) * 0x4000]
            if slot == 4:
                palette = source[:64]
                assert len(palette) == 64
                palette_record = {'bank': bank, 'address': address, 'offset': offset, 'bytes': 64, 'sha256': h(palette)}
                (out / f'screen_{index:02d}_palette.bin').write_bytes(palette)
                continue
            data, consumed, events = tokens(source, 4096)
            assert (data, consumed) == sentinel(source, 4096)
            assert consumed <= 0x8000 - address
            assert (len(data) == 360 if slot & 1 else 0 < len(data) <= 4096 and len(data) % 16 == 0)
            decoded.append(data)
            counts = Counter(event[0] for event in events); all_events.update(counts)
            streams.append({'slot': slot, 'bank': bank, 'address': address, 'offset': offset,
                            'stored_bytes': consumed, 'decoded_bytes': len(data),
                            'stored_sha256': h(source[:consumed]), 'decoded_sha256': h(data),
                            'counts': dict(counts)})
            (out / f'screen_{index:02d}_stream_{slot}.bin').write_bytes(data)
        picture, pixels, decisions = render(decoded, palette)
        picture.save(out / f'screen_{index:02d}.png')
        reports.append({'index': index, 'descriptor_offset': start, 'descriptor_hex': descriptor.hex(),
                        'streams': streams, 'palette': palette_record, 'rgba_sha256': h(pixels),
                        'width': 160, 'height': 144, 'map_decisions': decisions})
    report = {'schema_version': 1, 'rom_sha256': SHA, 'member': member,
              'synthetic_two_form_cases': synthetic(), 'stream_count': 36,
              'decoded_bytes': sum(s['decoded_bytes'] for b in reports for s in b['streams']),
              'stored_bytes': sum(s['stored_bytes'] for b in reports for s in b['streams']),
              'token_counts': dict(all_events), 'bitmaps': reports,
              'color_policy': 'Uncorrected RGB555 scaled to nearest 8-bit value, opaque backgrounds',
              'validation': 'Two independent source-derived decoder forms agree; production/runtime checks use validate_thps3_bitmaps.py'}
    (out / 'reference.json').write_text(json.dumps(report, indent=2) + '\n')
    if args.golden:
        args.golden.parent.mkdir(parents=True, exist_ok=True)
        compact = {**report, 'bitmaps': [{k: v for k, v in b.items() if k != 'map_decisions'} for b in reports]}
        args.golden.write_text(json.dumps(compact, indent=2) + '\n')
    for name, first, last in [('cgb-bitmap-loader.txt', 0xd08, 0xdba), ('cgb-map-copy.txt', 0xf22, 0xf35),
                              ('cgb-startup-selector.txt', 0x6e5d, 0x6e93), ('cgb-state-selector.txt', 0x6574, 0x6589),
                              ('cgb-map-wrapper.txt', 0x73dd, 0x7408)]:
        (out / name).write_text(excerpt(rom, first, last))
    print(json.dumps({k: v for k, v in report.items() if k != 'bitmaps'}, indent=2))


if __name__ == '__main__':
    main()

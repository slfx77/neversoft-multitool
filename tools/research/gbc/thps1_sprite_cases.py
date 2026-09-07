"""Bounded source-template poses and native upload requests; not authored scenes."""
from __future__ import annotations

from thps1_sprites import SHA256, assemble, dynamic_art, sha, source, u16


def template_pose(rom: bytes, index: int, flags: int = 0) -> tuple[bytes, dict]:
    pointer = source(rom, 2, 0x51EF + index * 2, 2)
    address = u16(rom, pointer['romOffset'])
    record = source(rom, 2, address, 11)
    raw = rom[record['romOffset']:record['romEndExclusive']]
    obj = bytearray(35)
    obj[:5] = raw[:5]
    obj[7], obj[10] = 72, 88
    obj[11], obj[13], obj[14], obj[15] = raw[5:9]
    obj[23], obj[24] = raw[9:11]
    # Explicit test inputs after native constructor mapping: stable pose, no
    # camera adjustment/scripts/timers. Unwritten native bytes are zero canaries.
    obj[1] = flags
    obj[14:18] = bytes(4)
    obj[23:27] = bytes(4)
    return bytes(obj), dict(index=index, pointer=pointer, source=record, rawHex=raw.hex(),
        policy='Native 11-byte constructor mapping with explicit test pose, flip flags, disabled scripts/timers, zero canaries in otherwise unspecified fields')


def cases(rom: bytes, suite: str) -> list[dict]:
    assert sha(rom) == SHA256
    result = []
    if suite == 'assembly':
        for template in (32, 19, 26):
            for flip in (0, 32, 64, 96):
                obj, record = template_pose(rom, template, flip)
                parts, frame = assemble(rom, obj)
                result.append(dict(id=f'template{template:02d}-flip{flip:02x}',
                    objectAddress=0xC800, objectHex=obj.hex(), template=record,
                    frame=frame, expectedOamHex=b''.join(parts).hex(),
                    scope='Source frame/template geometry with controlled flip and pose; runtime artwork/palette is not claimed as authored for this template'))
    elif suite == 'art':
        for mode in (2, 3):
            for selector in (0, 63, 64, 88, 127):
                obj, record = template_pose(rom, 26)
                obj = bytearray(obj); obj[4] = selector
                parts, frame = assemble(rom, bytes(obj))
                art = dynamic_art(rom, 0, mode, selector)
                result.append(dict(id=f'mode{mode}-frame{selector:03d}',
                    objectAddress=0xC93B, objectHex=bytes(obj).hex(), template=record,
                    frame=frame, expectedOamHex=b''.join(parts).hex(), art=art,
                    artHex=rom[art['source']['romOffset']:art['source']['romEndExclusive']].hex(),
                    scope='Source-owned mode/frame request through original native queue and DMA; controlled selection does not prove natural reachability'))
    else:
        raise ValueError(suite)
    return result


def lua_cases(rows: list[dict]) -> str:
    import json
    return ','.join('{id=%s,object_address=%d,object_hex=%s,expected_oam=%s,mode=%d,frame=%d,art_hex=%s}' % (
        json.dumps(row['id']), row['objectAddress'], json.dumps(row['objectHex']),
        json.dumps(row['expectedOamHex']), row.get('art', {}).get('mode', -1),
        row.get('art', {}).get('appliedFrame', -1), json.dumps(row.get('artHex', '')))
        for row in rows)

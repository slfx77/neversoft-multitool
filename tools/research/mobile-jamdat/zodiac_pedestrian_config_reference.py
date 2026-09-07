"""Retain the 31 literal pedestrian configs and exact bank-table association.

Static ARM inspection only. The record's small +8 value is deliberately unnamed:
its palette ownership still requires the consumer trace. No GBA palette pairing.
"""
import hashlib
import json
from pathlib import Path
import struct
import sys

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / 'tools/research/mobile-native'))
from inspect_zodiac_native import ARM_SHA


def sha(raw): return hashlib.sha256(raw).hexdigest()


def main():
    raw = (ROOT / 'output/mobile-zodiac-rider-research/arm.bin').read_bytes()
    assert sha(raw) == ARM_SHA
    census = json.loads((ROOT / 'output/mobile-zodiac-pedestrian-bank/census.json').read_text())
    assert census['armSha256'] == ARM_SHA
    tables = {t['tableOffset']: t for t in census['tables']}
    word = lambda at: struct.unpack_from('<I', raw, at)[0]
    records = []
    for index in range(31):
        # LDR r4,[pc,#literal]; ADD r4,r4,sl; relocate +20,+0,+4.
        start = 0x61e70 + index * 32
        load = word(start); assert load & 0xfffff000 == 0xe59f4000
        literal = start + 8 + (load & 4095); assert literal == 0x62258 + index * 4
        config = word(literal); words = list(struct.unpack_from('<6I', raw, config))
        table = tables[words[0]]
        for at in (start+12,start+20,start+28):
            branch = word(at); assert branch >> 24 == 0xeb
            displacement = branch & 0xffffff
            if displacement & 0x800000: displacement -= 1 << 24
            assert at + 8 + displacement * 4 == 0x3bb8
        assert word(start+4) == 0xe084400a and word(start+8) == 0xe2840014
        assert word(start+16) == 0xe1a00004 and word(start+24) == 0xe2840004
        text = None
        if words[5]:
            end = raw.index(0, words[5], words[5]+256)
            text = raw[words[5]:end].decode('ascii')
        records.append(dict(index=index, constructorOffset=start, constructorSha256=sha(raw[start:start+32]),
            literalOffset=literal, configOffset=config, configHex=raw[config:config+24].hex(), words=words,
            frameTableIndex=table['index'], frameTableOffset=words[0], frameOffsets=table['frameOffsets'],
            animationTableOffset=words[1], unresolvedWord8=words[2], unresolvedWord12=words[3],
            unresolvedWord16=words[4], optionalStringOffset=words[5], optionalString=text))
    assert len({r['configOffset'] for r in records}) == 31
    assert {r['frameTableIndex'] for r in records} == set(range(31))
    texture_name = word(0x62e98)
    assert raw[texture_name:texture_name+42] == b'\\PALM\\Programs\\TonyHawk-THSL\\textures.bin\0'
    report = dict(armSha256=ARM_SHA, configs=records,
        pointerRelocator=dict(offset=0x3bb8, sha256=sha(raw[0x3bb8:0x3c08])),
        textureRoute=dict(constructorOffset=0x62d0c, loaderOffset=0x62e10, filenameLiteral=0x62e98,
            filenameOffset=texture_name, filename='\\PALM\\Programs\\TonyHawk-THSL\\textures.bin',
            note='Separate lazy texture loader, not evidence of pedestrian palette association.'),
        limitation='Exact literal config and animation-table pointers only; palette-index meaning, animation-table extent and timing require consumer proof.')
    target = ROOT / 'output/mobile-zodiac-pedestrian-bank/configs.json'
    target.write_text(json.dumps(report, indent=2)+'\n')
    print(json.dumps(dict(configs=len(records), associations=len(tables), strings=sum(r['optionalString'] is not None for r in records), output=str(target)), indent=2))


if __name__ == '__main__': main()

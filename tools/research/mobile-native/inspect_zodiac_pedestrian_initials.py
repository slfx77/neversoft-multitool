#!/usr/bin/env python3
"""Static constructor-selected clips for all Zodiac authored pedestrian records.

Future scene-composition context only. These are constructor selections if a
record is instantiated, not a claim that all records spawn in one game state.
The existing export API keeps its explicit clip/frame choice unchanged.
"""
import hashlib
import json
from pathlib import Path
import struct

import capstone
from inspect_zodiac_lvc import zodiac_contents
from inspect_zodiac_native import arm_resource, ARM_SHA
from inspect_zodiac_raster_origin import veneer


def sha(data):
    return hashlib.sha256(data).hexdigest()


def main():
    arm, _, _ = arm_resource(next(zodiac_contents(Path('Sample/Builds/mobile-catalog.json')).rglob('*.prc')).read_bytes())
    assert sha(arm) == ARM_SHA
    reference = json.loads(Path('output/mobile-zodiac-pedestrian-clock-reference/reference.json').read_text())
    assert reference['armSha256'] == ARM_SHA
    assert veneer(arm, 0x142f0) == 0x7ff71 and veneer(arm, 0x14300) == 0x7ff61
    selections = []
    for level in reference['levels']:
        for placement in level['records']:
            config = reference['configs'][placement['configIndex']]
            at, config_at = placement['offset'], config['offset']
            assert arm[at:at + 36].hex() == placement['rawHex']
            assert arm[config_at:config_at + 24].hex() == config['rawHex']
            state, mask = arm[at], arm[config_at + 17]
            path = struct.unpack_from('<I', arm, at + 28)[0]
            assert path == placement['word28']
            if path:
                assert 0 <= path <= len(arm) - 8
                direction = arm[path + 4]
                path_record = dict(offset=path, rawHex=arm[path:path + 8].hex(), sha256=sha(arm[path:path + 8]))
            else:
                direction, path_record = 2, None
            effective = 0 if state == 5 and mask & 32 == 0 else state
            prior_states = sum(bool(mask & (1 << bit)) for bit in range(min(effective, 8)))
            held = effective == 0 and mask & 1 == 0
            index = direction if held else direction + prior_states * 4
            assert 0 <= direction <= 3 and 0 <= index < len(config['clips'])
            clip = config['clips'][index]
            selections.append(dict(level=level['index'], levelName=level['name'], placement=placement['index'],
                                   placementOffset=at, config=config['index'], configOffset=config_at,
                                   stateByte0=state, configMaskByte17=mask, pathFirstRecord=path_record,
                                   direction=direction, directionIsNullPathDefault=path == 0,
                                   effectiveState=effective, priorEnabledStateCount=prior_states,
                                   clip=index, clipOffset=clip['offset'], clipRawHex=clip['rawHex'],
                                   step=0 if held else clip['step'], held=held, cursor=0,
                                   firstFrameReference=clip['first'], drawFlags=clip['drawFlags']))
    assert len(selections) == 107 and sum(item['held'] for item in selections) == 1
    output = Path('output/mobile-zodiac-pedestrian-clock-reference')
    proofs = []
    for name, start, end in [('constructor-state-selection', 0x14644, 0x146f0),
                             ('enabled-state-clip-selection', 0x14230, 0x142f0)]:
        decoder = capstone.Cs(capstone.CS_ARCH_ARM, capstone.CS_MODE_ARM)
        (output / (name + '.txt')).write_text('\n'.join(
            f'{item.address:08x} {item.mnemonic} {item.op_str}' for item in decoder.disasm(arm[start:end], start)) + '\n')
        proofs.append(dict(name=name, offset=start, end=end, sha256=sha(arm[start:end])))
    report = dict(armSha256=ARM_SHA, constructorCall=0x151c8, selectionCall=0x146d8,
                  proofs=proofs, selections=selections, heldSelections=1,
                  policy='Constructor selection if this authored record is instantiated. Spawn/mode filters, later state changes, movement and scheduler behavior are not simulated; existing explicit artwork/clip export defaults are unchanged.')
    (output / 'initial-selections.json').write_text(json.dumps(report, indent=2) + '\n')
    print('verified constructor selections', len(selections), 'held', report['heldSelections'])


if __name__ == '__main__':
    main()

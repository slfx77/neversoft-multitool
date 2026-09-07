#!/usr/bin/env python3
"""Static-source Zodiac animation updates; never executes original game code.

This reference preserves the native mutable cursor state and separately checks
ordinary forward clamping against a closed-form integer solution for every clip.
Global-counter mode uses explicitly supplied counter values, never assumed FPS.
"""
import argparse
import hashlib
import json
from pathlib import Path
import struct

from inspect_zodiac_lvc import zodiac_contents, lvc_members, decode_lvc
from inspect_zodiac_model_poses import model_payloads, BANK_SHA
from inspect_zodiac_native import arm_resource, ARM_SHA


def i32(value):
    value &= 0xffffffff
    return value - 0x100000000 if value & 0x80000000 else value


def div(a, b):
    if not b:
        raise ValueError("undefined native zero divisor")
    return i32((abs(a) // abs(b)) * (-1 if (a < 0) != (b < 0) else 1))


def rem(a, b):
    return i32(a - i32(div(a, b) * b))


def select(count, mode=1, start=0, end=-1, turn=-1, step=128):
    start = count - 1 if start < 0 else start
    end = count - 1 if end < 0 else end
    return dict(mode=mode, cursor=start << 8, step=step, count=count,
                start=start, end=end, turn=turn,
                direction=(end > start) - (end < start))


def update(state, counter=None):
    s = state.copy()
    mode = s['mode']
    if mode in (1, 2, 3):
        s['cursor'] = i32(s['cursor'] + i32(s['direction'] * s['step']))
    tick = s['cursor'] >> 8
    if mode == 1 and i32(tick * s['direction']) >= i32(s['end'] * s['direction']):
        if s['turn'] <= 0:
            s['cursor'] = s['end'] << 8
        else:
            s['end'], s['turn'] = s['turn'], s['end']
            s['direction'] = -s['direction']
    elif mode == 2 and tick >= s['count']:
        s['cursor'] = 0
    elif mode == 3 and i32(tick * s['direction']) > i32(s['end'] * s['direction']):
        s['cursor'] = s['end'] << 8
        s['start'], s['end'] = s['end'], s['start']
        s['direction'] = -s['direction']
    elif mode == 4:
        span = s['counterEnd'] - s['counterStart']
        length = i32(span << 8)
        phase = i32(div(i32(counter - s['counterOrigin']), s['counterDivisor']) << 8)
        period = i32(span << 9) if length > 0 else i32(-length << 1)
        phase = rem(phase, period)
        # The decreasing native branch compares against the signed negative
        # span too. Preserve that literal behavior rather than symmetrizing it.
        if phase > length:
            phase = i32(period - phase)
        s['cursor'] = i32((s['counterStart'] << 8) + (phase if length > 0 else -phase))
        if length > 0 and s['cursor'] >> 8 >= s['count']:
            s['cursor'] = (s['count'] - 1) << 8
        elif length <= 0 and s['cursor'] < 0:
            s['cursor'] = 0
    return s


def frame(data, words, clip, state):
    first, count = struct.unpack_from('<hh', data, words[7] + clip * 4)
    tick = state['cursor'] >> 8
    absolute = i32(first + tick)
    if not 0 <= absolute < words[2]:
        return dict(**state, tick=tick, absoluteTick=absolute, frame=None)
    physical = struct.unpack_from('<h', data, words[6] + absolute * 2)[0]
    return dict(**state, tick=tick, absoluteTick=absolute, frame=physical)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--catalog', type=Path, default=Path('Sample/Builds/mobile-catalog.json'))
    parser.add_argument('--output', type=Path, default=Path('output/mobile-zodiac-animation-timeline-reference.json'))
    args = parser.parse_args()
    contents = zodiac_contents(args.catalog)
    prc = next(contents.rglob('*.prc')).read_bytes()
    arm, _, _ = arm_resource(prc)
    assert hashlib.sha256(arm).hexdigest() == ARM_SHA
    bank = next(decode_lvc(encoded)[0] for name, _, encoded in lvc_members(contents) if name == 'modldata.lvc')
    assert hashlib.sha256(bank).hexdigest() == BANK_SHA
    targets = [0x7fbd8 + struct.unpack_from('<h', arm, 0x7fbd8 + mode * 2)[0] for mode in range(5)]
    assert targets == [0x7fda3, 0x7fbe3, 0x7fc5d, 0x7fc87, 0x7fced]
    assert struct.unpack_from('<I', arm, 0x7fddc)[0] == 0x18dcb0
    assert struct.unpack_from('<I', arm, 0x7fb10)[0] == 256
    ranges = [('selector', 0x7fdf8, 0x7feb2, 'thumb'), ('update', 0x7fbb4, 0x7fddc, 'thumb'),
              ('counter_setup', 0x7fadc, 0x7fb14, 'thumb'), ('counter_helpers', 0x28e0, 0x2a14, 'arm'),
              ('signed_division', 0x6d99c, 0x6da38, 'arm'), ('tick_to_remap', 0x5f794, 0x5f7bc, 'arm'),
              ('initial_clip', 0x5f214, 0x5f230, 'arm'), ('rider_selector', 0x18aac, 0x18c60, 'arm'),
              ('global_increment', 0x5cc8, 0x5ce4, 'arm'), ('alternate_global_increment', 0x587f8, 0x58814, 'arm'),
              ('scheduler', 0x51a20, 0x51bfc, 'arm')]
    report = dict(armSha256=ARM_SHA, bankSha256=BANK_SHA, clockUnit='explicit native updates; no wall-clock rate inferred',
                  initialRider=dict(clip=146, mode=1, start=0, end=-1, turn=-1, step=128),
                  counterOffset=0x18dcb0, switchTargets=targets,
                  sourceRanges=[dict(name=n, start=a, end=b, mode=m, sha256=hashlib.sha256(arm[a:b]).hexdigest()) for n,a,b,m in ranges],
                  models=[], cases=[])
    comparisons = 0
    for index, offset, data in model_payloads(bank):
        words = struct.unpack_from('<19I', data)
        clips = [struct.unpack_from('<hh', data, words[7] + i * 4) for i in range(words[3])]
        assert all(first >= 0 and count >= 0 for first,count in clips)
        report['models'].append(dict(index=index, sha256=hashlib.sha256(data).hexdigest(), clips=len(clips),
                                     nonemptyClips=sum(count > 0 for _,count in clips)))
        for clip, (first,count) in enumerate(clips):
            if count == 0:
                continue
            # Four source-observed rates plus a fractional large-step boundary.
            for step in (64,128,157,256,513):
                state = select(count, step=step)
                samples = []
                limit = (count * 256 + step - 1) // step + 3
                for at in range(limit + 1):
                    actual = frame(data, words, clip, state)
                    assert actual['cursor'] == min(at * step, (count - 1) * 256)
                    assert actual['frame'] == struct.unpack_from('<h',data,words[6]+2*(first+min(at*step//256,count-1)))[0]
                    comparisons += 1
                    if at in {0,1,2,limit//2,limit-2,limit-1,limit}:
                        samples.append(dict(update=at, **actual))
                    state = update(state)
                report['cases'].append(dict(model=index, clip=clip, selection=select(count,step=step), samples=samples))
        # Static models have no clip table or animation cursor selections.
        if not clips:
            continue
        # Branch/state examples come from source transitions on actual clip 0.
        count=clips[0][1]
        for mode in (0,1,2,3):
            for reverse in (False,True):
                start,end=(count-1,0) if reverse else (0,count-1)
                state=select(count,mode,start,end,step=157)
                initial=state.copy();samples=[]
                for at in range(min(4096,count*8+8)):
                    samples.append(dict(update=at,**frame(data,words,0,state)))
                    state=update(state)
                report['cases'].append(dict(model=index,clip=0,selection=initial,samples=samples))
        for turn in (0,1,count-1):
            state=select(count,1,0,count//2,turn,513)
            initial=state.copy();samples=[]
            for at in range(min(4096,count*8+8)):
                samples.append(dict(update=at,**frame(data,words,0,state)))
                state=update(state)
            report['cases'].append(dict(model=index,clip=0,selection=initial,samples=samples))
        if index==0:
            count=clips[146][1]
            for start,end in ((0,10),(10,0),(5,5)):
                state=select(count,mode=4,start=start,end=end)
                state.update(counterStart=start,counterEnd=end,counterOrigin=100,counterDivisor=2)
                samples=[]
                for counter in (100,101,102,119,120,121,139,140,141,142,160):
                    try:
                        result=frame(data,words,146,update(state,counter))
                    except ValueError as ex:
                        result=dict(error=str(ex))
                    samples.append(dict(counter=counter,**result))
                report['cases'].append(dict(model=index,clip=146,selection=state,samples=samples))
            first,count=clips[146]
            report['initialRider'].update(firstTick=first,tickCount=count,physicalFrame=struct.unpack_from('<h',data,words[6]+first*2)[0])
    report['closedFormComparisons']=comparisons
    args.output.parent.mkdir(parents=True,exist_ok=True)
    args.output.write_text(json.dumps(report,separators=(',',':'))+'\n',encoding='utf-8')
    print(json.dumps({k:v for k,v in report.items() if k not in ('cases','sourceRanges')},indent=2))


if __name__ == '__main__':
    main()

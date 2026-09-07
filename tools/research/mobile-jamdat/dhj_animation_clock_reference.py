"""Independent native ct state transitions and explicit tick-domain fixtures.

No game code executes. Source clock units are arbitrary integer units supplied
by callers (30 per prop tick, 80 per rider tick); they are not wall milliseconds.
"""
import json
from pathlib import Path


class Clock:
    def __init__(self, frames, start=0, end=None, mode=2):
        self.frames, self.first = frames, start
        self.last = frames if end is None else end
        self.frame, self.origin, self.mode, self.active = 0, -1, mode, True

    def update(self, clock):
        if self.active:
            if self.origin == -1:
                self.origin = clock
            # Fixtures use bounded nonnegative differences, so Python floor is
            # also Java truncation here. Export input must reject other domains.
            self.frame = self.first + (clock - self.origin) // 32
            if self.frame > self.last:
                if self.mode == 2:
                    self.frame, self.origin = self.first, clock
                else:
                    self.frame, self.active, self.origin = self.last, False, -1
        return dict(sourceClock=clock, frame=self.frame, origin=self.origin, active=self.active)


def fixture(name, clocks, expected, frames=6, first=0, last=None, mode=2):
    native = Clock(frames, first, last, mode)
    rows = [native.update(clock) for clock in clocks]
    assert [r['frame'] for r in rows] == expected, name
    return dict(name=name, sourceFrameCount=frames, first=first,
                last=frames if last is None else last, mode=mode, period=32, updates=rows)


def main():
    rows = [
        fixture('prop-loop-inclusive-end', [i*30 for i in range(10)], [0,0,1,2,3,4,5,6,0,0]),
        fixture('rider-loop-skips-unvisited-source-frame', [i*80 for i in range(8)], [0,2,5,0,2,5,0,2]),
        fixture('one-shot-clamps-and-stops', [i*80 for i in range(6)], [0,2,5,6,6,6], mode=1),
        fixture('large-update-discards-loop-overshoot', [0,320,352,384], [0,0,1,2]),
        fixture('first-update-establishes-origin', [400,480,560,640], [31,33,36,38], frames=1065, first=31,last=60),
        fixture('inclusive-end-does-not-stop-until-passed', [0,192,224,256], [0,6,6,6], mode=1),
    ]
    assert rows[2]['updates'][2]['active'] and not rows[2]['updates'][3]['active']
    assert rows[-1]['updates'][1]['active'] and not rows[-1]['updates'][2]['active']
    assert rows[3]['updates'][1]['origin'] == 320
    target = Path('output/mobile-dhj-animation-audit/clock-fixtures.json')
    target.write_text(json.dumps(dict(source='ct.a(J)V, x constructors, af/bf clock callers',fixtures=rows),indent=2)+'\n',encoding='utf-8',newline='\n')
    print(f'{len(rows)} independent clock fixtures; {sum(len(r["updates"]) for r in rows)} exact state snapshots')


if __name__ == '__main__': main()

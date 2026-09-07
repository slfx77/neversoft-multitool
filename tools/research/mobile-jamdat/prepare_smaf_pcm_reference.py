"""Build bounded numerical-reference inputs from the independent SMAF ledger.

Only the separately authored C model reads this small scratch transport. Raw
voice bytes and ordered metric commands come from original-JAR research reports.
"""
import json
from pathlib import Path
import struct

KINDS = {'volume':1,'expression':2,'pan':3,'modulation':4,'note_on':5,
         'direct_on':6,'note_off':7,'direct_off':8}
ROOT = Path('output/mobile-smaf-reference')


def write(name, voices, commands, source_frames):
    assert 0 < len(voices) <= 16 and len(commands) <= 200000 and source_frames <= 48000 * 600
    out = bytearray(struct.pack('<4sIII', b'SFM1', len(voices), len(commands), source_frames))
    for voice in voices:
        assert len(voice) == 18 and voice[:2] == b'\x43\x03' and voice[-1] == 247
        out.extend(voice)
    prior = 0
    for time, kind, channel, value, key, voice in commands:
        assert prior <= time <= source_frames; prior = time
        out.extend(struct.pack('<6I', time, kind, channel & 0xffffffff,
                               value & 0xffffffff, key, voice & 0xffffffff))
    path = ROOT / (name + '.sfm')
    path.write_bytes(out)
    return str(path)


def main():
    ROOT.mkdir(parents=True, exist_ok=True)
    ledger = json.loads(Path('output/mobile-smaf-extended-notes.json').read_text())
    names=[]
    for stream in ledger['streams']:
        resource = stream['resource']['id']
        schedule = json.loads(Path(f'output/mobile-smaf-schedule-{resource}.json').read_text())
        assert schedule['scoreSha256'] == stream['scoreSha256']
        voices = [bytes.fromhex(v['sourceHex']) for v in stream['voices']]
        commands = [(c['milliseconds']*48, KINDS.get(c['kind'], 0), c['channel'], c['value'], c['key'], c['voiceIndex'])
                    for c in schedule['commands']]
        names.append(write(f'resource-{resource}',voices,commands,schedule['durationMilliseconds']*48))
    # Analytic DC square: zero phase step, muted sine modulator, square carrier,
    # attack91 samples, release1448 samples, no scaling or voice modulation.
    square = bytes([0x43,3,0,0,0,0,1,0x10,0,0xf0,0xfc,0,0x14,0xf0,0xf0,0,6,247])
    for name,volume,pan in [('analytic-square-left',127,0),('analytic-square-right',127,127),('analytic-volume-zero',0,0)]:
        commands=[(0,1,0,volume,0,-1),(0,2,0,127,0,-1),(0,3,0,pan,0,-1),
                  (0,6,0,127,0x80000000,0),(192,8,0,0,0x80000000,0)]
        names.append(write(name,[square],commands,384))
    sine = bytearray(square); sine[-2]=0
    base=[(0,1,0,127,0,-1),(0,2,0,127,0,-1),(0,3,0,0,0,-1),(0,5,0,127,69,0)]
    for name,middle in [('analytic-phase-base',[]),('analytic-phase-continuous',[(2400,5,0,127,69,0)]),
                        ('analytic-phase-restart',[(2400,7,0,0,69,0),(2400,5,0,127,69,0)])]:
        names.append(write(name,[bytes(sine)],base+middle+[(4800,7,0,0,69,0)],9600))
    (ROOT/'inputs.json').write_text(json.dumps(names,indent=2)+'\n',encoding='utf-8',newline='\n')
    print(f'Prepared {len(names)} independent PCM inputs, including six analytic controls')


if __name__ == '__main__': main()

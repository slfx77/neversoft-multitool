"""Read original PG SMAF scores and retain source-proven extended-note/voice fields.

This is a static research ledger, not audio rendering. It reproduces the MA-2
score converter's adjacent zero-duration register pairing, not the different
phrase converter. It does not execute, compile, or redistribute vendor code.
"""
import argparse
from collections import Counter
import hashlib
import json
from pathlib import Path
import sys
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "mobile-later-j2me"))
from inspect_pg_smaf import PACKAGE, inspect, sha
from resource_census import read_bundle
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402

REVISION = "10099f6cf01c87997ae59c67254cc0ed37d7439e"
BASE = f"https://github.com/denjhang/MA-3-MegaMod/blob/{REVISION}/megagrrl_ymu762%20code/firmware/main/YMU762/"
SOURCES = {
    "mammfcnv.c": "c9041d26c2a86bc271fbf2a2cd8d018dc5ed1a5bc7779570c87a3da369319e35",
    "masnddrv.c": "cb7bd66153ca8e765ad15820fd8256283124abad411d5dbde36d405a3bcb66fb",
    "maphrcnv.c": "db68c38a39e9e9e8a5b3d8fcb0374d7cf8697ca7ae43f355abe9debb6bf8bf96",
    "matable.h": "d2dd2efd2891f3b3ce5f358e04a968dd0b67ec360fec566f2bedc0a8885bda5f",
}


def packed(value):
    return json.dumps(value, sort_keys=True, separators=(",", ":")).encode()


def voice(event, track, index):
    raw = bytes.fromhex(event["data"])
    assert raw[:2] == b"\x43\x03" and raw[-1] == 247
    p = raw[2:-1]
    assert p[0] < 16 and len(p) >= 5
    algorithm = p[3] & 7
    count = 2 if algorithm < 2 else 4
    assert len(p) == 5 + count * 5
    operators = []
    # Derived parameters retain every original byte and unused header bits.
    converted = bytearray([0x80 | (p[4] & 3), (p[3] & 0xc0) | algorithm])
    for number in range(count):
        a, b, c, d, e = p[5 + number * 5:10 + number * 5]
        fields = dict(multiplier=a >> 4, vibrato=(a >> 3) & 1,
                      envelopeType=(a >> 2) & 1, sustain=(a >> 1) & 1,
                      keyScaleRate=a & 1, releaseRate=b >> 4, decayRate=b & 15,
                      attackRate=c >> 4, sustainLevel=c & 15,
                      totalLevel=d >> 2, keyScaleLevel=d & 3,
                      vibratoDepth=e >> 6, amplitudeDepth=(e >> 4) & 3,
                      amplitudeModulation=(e >> 3) & 1, waveform=e & 7)
        assert bytes([(fields['multiplier'] << 4) | (fields['vibrato'] << 3) |
                      (fields['envelopeType'] << 2) | (fields['sustain'] << 1) | fields['keyScaleRate'],
                      (fields['releaseRate'] << 4) | fields['decayRate'],
                      (fields['attackRate'] << 4) | fields['sustainLevel'],
                      (fields['totalLevel'] << 2) | fields['keyScaleLevel'],
                      (fields['vibratoDepth'] << 6) | (fields['amplitudeDepth'] << 4) |
                      (fields['amplitudeModulation'] << 3) | fields['waveform']]) == bytes([a,b,c,d,e])
        operators.append(dict(index=number, sourceHex=bytes([a,b,c,d,e]).hex(), **fields))
        sustain_rate = 0 if fields['envelopeType'] else fields['releaseRate']
        release = 4 if fields['sustain'] else fields['releaseRate']
        converted.extend([(sustain_rate << 4) | fields['keyScaleRate'],
                          (release << 4) | fields['decayRate'], c, d,
                          (fields['amplitudeDepth'] << 5) | (fields['amplitudeModulation'] << 4) |
                          (fields['vibratoDepth'] << 1) | fields['vibrato'],
                          a & 0xf0, (fields['waveform'] << 3) | (((p[3] >> 3) & 7) if number == 0 else 0)])
    return dict(index=index, track=track, offset=event['offset'], sourceHex=raw.hex(),
                authoredVoiceId=p[0], bank=p[1], program=p[2] & 127, rawProgram=p[2],
                lfo=p[3] >> 6, feedback=(p[3] >> 3) & 7, algorithm=algorithm,
                basicOctave=p[4] & 3, rawOctave=p[4], operators=operators,
                ma3VoiceHex=converted.hex(), ma3VoiceSha256=sha(converted))


def message(event):
    raw = bytes.fromhex(event['exclusive'])
    assert len(raw) == 6 and raw[:3] == b'\x43\x03\x90' and raw[-1] == 247
    assert raw[3] & 0xf0 in (0xb0, 0xc0)
    if raw[3] & 0xf0 == 0xc0:
        assert raw[4] & 0xc0 == 0, 'Unobserved reserved high pitch bits'
    return raw[3] & 15, raw[3] >> 4, raw[4]


def ledger(track, voices):
    events = track['events']; result = []; program_changes = []; note_bindings = []
    bank = [0] * 16; binding = [None] * 16; low = [0] * 16; high = [0] * 16
    channel_base = max(0, track['number'] - 1) * 4
    # Seek stop excludes the four-byte EOS marker; native dwSeqSize does too.
    sequence_end = events[-1]['offset']
    i = 0
    while i < len(events):
        event = events[i]; kind = event['kind']
        if 'channel' in event:
            ch = channel_base + event['channel']; assert 0 <= ch < 16
            if kind == 'bank': bank[ch] = event['value']
            elif kind == 'program':
                matches = [v for v in voices if v['bank'] == bank[ch] and v['program'] == event['value']]
                assert len(matches) == 1, 'Missing or ambiguous authored voice binding'
                binding[ch] = matches[0]['index']
                program_changes.append(dict(**event, globalChannel=ch, authoredBank=bank[ch], voiceIndex=binding[ch]))
            elif kind == 'note':
                assert binding[ch] is not None, 'Normal note before authored voice binding'
                note_bindings.append(dict(offset=event['offset'], order=event['order'], milliseconds=event['milliseconds'],
                                          globalChannel=ch, voiceIndex=binding[ch]))
        if kind != 'exclusive':
            i += 1; continue
        ch, register, value = message(event)
        assert channel_base <= ch < channel_base + 4, 'Cross-track direct control needs shared scheduler audit'
        source_events = [event]
        (low if register == 11 else high)[ch] = value
        # The native full-score converter reads the following raw event only
        # when >10 bytes remain; this includes its delta and exclusive framing.
        next_event = events[i + 1] if i + 1 < len(events) else None
        if next_event and sequence_end - next_event['offset'] > 10 and next_event['kind'] == 'exclusive':
            next_ch, next_register, next_value = message(next_event)
            if next_event['delta'] == 0 and next_ch == ch and next_register != register:
                assert bytes.fromhex(next_event['data'])[:4] == b'\x00\xff\xf0\x06'
                assert len(bytes.fromhex(next_event['data'])) == 10
                (low if next_register == 11 else high)[ch] = next_value
                source_events.append(next_event); i += 1
        assert binding[ch] is not None, 'Direct note before authored voice binding'
        key = ((high[ch] & 31) << 8) | low[ch]
        block, fnum = (key >> 10) & 7, key & 1023
        # Native no-transposition MA-2 -> MA-3 compatibility conversion.
        # Both key_control modes select this factor at key_offset=0.
        scaled = fnum * 0x10911 >> 16; converted_block = block
        while scaled > 1023:
            scaled >>= 1; converted_block = min(7, converted_block + 1)
        hardware_pitch = ((scaled << 3) & 0x1c00) | (converted_block << 7) | (scaled & 127)
        result.append(dict(index=len(result), sourceEvents=source_events,
                           milliseconds=event['milliseconds'], globalChannel=ch,
                           low=low[ch], high=high[ch], packedKey=0x80000000 | key,
                           keyOn=bool(high[ch] & 32), velocity=127 if high[ch] & 32 else 0,
                           block=block, fnum=fnum, voiceIndex=binding[ch],
                           nativeCommand='NOTE_ON_MA2EX' if high[ch] & 32 else 'NOTE_OFF_MA2EX',
                           untransposedMa3Block=converted_block, untransposedMa3Fnum=scaled,
                           untransposedMa3Pitch=hardware_pitch))
        i += 1
    assert sum(len(row['sourceEvents']) for row in result) == sum(e['kind'] == 'exclusive' for e in events)
    return dict(number=track['number'], channelBase=channel_base, channelStatus=track['channelStatus'],
                commands=result, programChanges=program_changes, noteBindings=note_bindings)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', default='output/mobile-smaf-extended-notes.json')
    parser.add_argument('--source-cache', default='output/mobile-smaf-exclusive-audit')
    args = parser.parse_args()
    for name, expected in SOURCES.items():
        assert sha((Path(args.source_cache) / name).read_bytes()) == expected
    builds = Path('Sample/Builds')
    variant = next(v for v in json.loads((builds / 'mobile-catalog.json').read_text())['variants']
                   if v['sha256'] == PACKAGE and v['status'] == 'imported')
    original = package_in(builds / variant['outputPath'])
    assert sha(original.read_bytes()) == PACKAGE
    streams = []
    with zipfile.ZipFile(original) as jar:
        assert jar.testzip() is None
        raw = jar.read('res5.raw')
        for entry in read_bundle(raw):
            if entry['type'] != 6: continue
            payload = raw[entry['offset']:entry['offset'] + entry['length']]
            streams.append(dict(resource=entry, **inspect(payload)))
    prior = json.loads(Path('output/mobile-pg-smaf.json').read_text())
    assert streams == prior['streams'], 'Original-byte census changed'
    output_streams = []
    for stream in streams:
        voices = []
        for track in sorted(stream['tracks'], key=lambda row: row['number']):
            for event in track['setup']: voices.append(voice(event, track['number'], len(voices)))
        assert len(voices) <= 16 and len({(v['bank'], v['program']) for v in voices}) == len(voices)
        tracks = [ledger(track, voices) for track in stream['tracks']]
        output_streams.append(dict(resource=stream['resource'], scoreSha256=stream['sha256'], voices=voices, tracks=tracks))
    all_tracks = [t for s in output_streams for t in s['tracks']]
    all_commands = [c for t in all_tracks for c in t['commands']]
    all_voices = [v for s in output_streams for v in s['voices']]
    summary = dict(rawTimedMessages=sum(len(c['sourceEvents']) for c in all_commands),
                   semanticCommands=len(all_commands), coalescedPairs=sum(len(c['sourceEvents']) == 2 for c in all_commands),
                   commandKinds=dict(Counter(c['nativeCommand'] for c in all_commands)),
                   setupVoices=len(all_voices), distinctMa3Voices=len({v['ma3VoiceHex'] for v in all_voices}),
                   operatorCounts=dict(Counter(len(v['operators']) for v in all_voices)),
                   programBindings=sum(len(t['programChanges']) for t in all_tracks),
                   normalNoteBindings=sum(len(t['noteBindings']) for t in all_tracks),
                   directNoteBindings=len(all_commands), streamLedgerSha256=sha(packed(output_streams)))
    assert summary['rawTimedMessages'] == 335 and summary['setupVoices'] == 49
    assert summary['programBindings'] == 61 and summary['normalNoteBindings'] == 1375
    assert sha(original.read_bytes()) == PACKAGE
    destination = Path(args.output).resolve()
    assert destination.is_relative_to(Path('output').resolve()), 'Research output must remain under output/'
    destination.parent.mkdir(parents=True, exist_ok=True)
    report = dict(package=PACKAGE, member='res5.raw', sourceRevision=REVISION,
                  sources=[dict(name=name, sha256=digest, url=BASE + name) for name,digest in SOURCES.items()],
                  scope='Static MA-2 full-score command/voice ledger; no device audio or full scheduler emulation',
                  summary=summary, streams=output_streams)
    destination.write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8', newline='\n')
    print(json.dumps(summary, indent=2))


if __name__ == '__main__': main()

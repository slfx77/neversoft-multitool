"""Canonical field projection from independently parsed original data and scheduler.

Does not import or execute C#; retains every parsed field and original chunk/event
byte, including null/default properties absent from the research JSON shorthand.
"""
import hashlib
import json
from pathlib import Path


def chunk(c):
    return dict(idHex=c['idHex'], offset=c['offset'], length=c['size'], payloadHex=c['data'])


def event(e):
    return dict(order=e['order'], offset=e['offset'], milliseconds=e['milliseconds'],
                delta=e.get('delta', 0), kind=e['kind'], sourceHex=e['data'],
                channel=e.get('channel', -1), value=e.get('value', 0), note=e.get('note', 0),
                octave=e.get('octave', 0), gate=e.get('gate', 0), exclusiveHex=e.get('exclusive'))


def main():
    census = json.loads(Path('output/mobile-pg-smaf.json').read_text())
    ledger = json.loads(Path('output/mobile-smaf-extended-notes.json').read_text())
    rows = []
    for s, l in zip(census['streams'], ledger['streams'], strict=True):
        resource = s['resource']['id']
        timeline = json.loads(Path(f'output/mobile-smaf-schedule-{resource}.json').read_text())
        assert s['sha256'] == l['scoreSha256'] == timeline['scoreSha256']
        voices = [{k: v for k, v in voice.items() if k not in ('ma3VoiceHex', 'ma3VoiceSha256')}
                  for voice in l['voices']]
        tracks = []
        for t in sorted(s['tracks'], key=lambda t: t['number']):
            track = {k: v for k, v in t.items() if k not in ('events', 'chunks', 'setup')}
            track.update(chunks=[chunk(c) for c in t['chunks']], events=[event(e) for e in t['events']])
            tracks.append(track)
        file = dict(sha256=s['sha256'], byteCount=s['bytes'], checksum=s['crc'],
                    chunks=[chunk(c) for c in s['chunks']], tracks=tracks, voices=voices,
                    durationMilliseconds=timeline['durationMilliseconds'])
        for command in timeline['commands']:
            command.setdefault('retrigger', None)
        timeline = {k: v for k, v in timeline.items() if k not in ('resource', 'scoreSha256')}
        rows.append(dict(resource=resource, file=file, timeline=timeline))
    result = dict(provenance=dict(package=census['package'], member=census['member'],
                  sourceRevision=ledger['sourceRevision'], sourceFiles=ledger['sources'],
                  methods=['inspect_pg_smaf.py', 'inspect_smaf_extended_notes.py', 'schedule_smaf.py']), scores=rows)
    raw = json.dumps(result, sort_keys=True, separators=(',', ':')).encode()
    path = Path('output/mobile-smaf-stage/MobileSmafMetadata.json')
    path.write_bytes(raw + b'\n')
    counts = dict(scores=len(rows), voices=sum(len(r['file']['voices']) for r in rows),
                  operators=sum(len(v['operators']) for r in rows for v in r['file']['voices']),
                  events=sum(len(t['events']) for r in rows for t in r['file']['tracks']),
                  commands=sum(len(r['timeline']['commands']) for r in rows),
                  chunks=sum(len(r['file']['chunks']) + sum(len(t['chunks']) for t in r['file']['tracks']) for r in rows))
    print(json.dumps(dict(path=str(path), bytes=len(raw)+1, sha256=hashlib.sha256(raw+b'\n').hexdigest(), **counts)))


if __name__ == '__main__':
    main()

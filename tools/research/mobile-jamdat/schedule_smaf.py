"""Independent static HandyPhone scheduler; exact command order, no game execution.

The score converter prepares one pending event per track. Its two stable queues
give offs priority on equal timestamps; preparing a new normal note replaces the
first pending later off on that channel. Original bytes are in the census/ledger.
"""
from collections import Counter
import hashlib
import json
from pathlib import Path


def schedule(stream, ledger):
    tracks = sorted(stream['tracks'], key=lambda t: t['number'])
    metadata = {t['number']:t for t in ledger['tracks']}
    registers = {t['number']:{c['sourceEvents'][0]['order']:c for c in metadata[t['number']]['commands']} for t in tracks}
    positions = [0] * len(tracks)
    octave = [4] * 16
    pending, offs, result, replaced = [], [], [], []
    insert = 0
    note_counts = [0] * 16
    maximum_pending = 0
    maximum_count = 0

    def enqueue(queue, row):
        nonlocal insert, maximum_pending
        row['_insert'] = insert; insert += 1
        queue.append(row); queue.sort(key=lambda r:(r['milliseconds'],r['_insert']))
        maximum_pending = max(maximum_pending, len(offs))

    def prepare(index):
        t = tracks[index]; number = t['number']; pos = positions[index]
        if pos >= len(t['events']): return
        event = t['events'][pos]; positions[index] += 1
        if event['kind'] == 'end': return
        kind = event['kind']; ch = event.get('channel', -1)
        if ch >= 0: ch += max(0, number - 1) * 4
        row = dict(track=number, sourceOrders=[event['order']], sourceOffsets=[event['offset']],
                   milliseconds=event['milliseconds'], kind=kind, channel=ch,
                   value=event.get('value', 0), key=0, voiceIndex=-1, gateMilliseconds=0,
                   _trackIndex=index)
        if kind == 'program':
            row['voiceIndex'] = next(p['voiceIndex'] for p in metadata[number]['programChanges'] if p['order'] == event['order'])
        elif kind == 'octave_shift':
            value = event['value']
            if value <= 4: octave[ch] = value + 4
            elif 129 <= value <= 132: octave[ch] = 132 - value
        elif kind == 'expression_short':
            row['value'] = 0 if event['value'] == 1 else event['value'] * 8 + 15
            row['kind'] = 'expression'
        elif kind in ('modulation_short','modulation'):
            value = event['value']
            if kind == 'modulation_short': value = (value - 1) * 8 if value <= 11 else [96,112,127][value - 12]
            depth = 0 if value == 0 else 1 if value <= 16 else 2 if value <= 48 else 3 if value <= 80 else 4
            row['kind'] = 'modulation'; row['value'] = depth
        elif kind == 'note':
            key = ((event['octave'] + octave[ch]) * 12 + event['note']) & 255
            key = 0 if key < 12 else 127 if key > 139 else key - 12
            row.update(kind='note_on', key=key, value=127, gateMilliseconds=event['gate'] * 4,
                       voiceIndex=next(p['voiceIndex'] for p in metadata[number]['noteBindings'] if p['order'] == event['order']))
            old = next((r for r in offs if r['channel'] == ch and r['milliseconds'] > row['milliseconds']), None)
            if old is not None:
                offs.remove(old)
                replaced.append(dict(oldTrack=old['track'], oldSourceOrders=old['sourceOrders'],
                                     oldOffMilliseconds=old['milliseconds'], replacementTrack=number,
                                     replacementSourceOrder=event['order']))
            enqueue(offs, {**row, 'milliseconds':row['milliseconds'] + row['gateMilliseconds'],
                           'kind':'note_off', 'value':0, '_trackIndex':None})
        elif kind == 'exclusive':
            command = registers[number][event['order']]
            positions[index] += len(command['sourceEvents']) - 1
            row.update(channel=command['globalChannel'], key=command['packedKey'],
                       voiceIndex=command['voiceIndex'], value=command['velocity'],
                       sourceOrders=[e['order'] for e in command['sourceEvents']],
                       sourceOffsets=[e['offset'] for e in command['sourceEvents']])
            if command['keyOn']: row['kind'] = 'direct_on'
            else:
                enqueue(offs, {**row, 'kind':'direct_off', '_trackIndex':None})
                row['kind'] = 'direct_off_queued'
        elif kind not in ('bank','volume','pan','expression','nop'):
            raise ValueError('Unverified scheduler control: '+kind)
        enqueue(pending, row)

    for i in range(len(tracks)): prepare(i)
    while pending or offs:
        queue = offs if offs and (not pending or offs[0]['milliseconds'] <= pending[0]['milliseconds']) else pending
        row = queue.pop(0); track_index = row.pop('_trackIndex'); row.pop('_insert')
        kind, ch = row['kind'], row['channel']
        if kind in ('note_on','direct_on'):
            note_counts[ch] = (note_counts[ch] + 1) & 255
            row['retrigger'] = note_counts[ch] == 1
            maximum_count = max(maximum_count, note_counts[ch])
        elif kind in ('note_off','direct_off'): note_counts[ch] = 0
        row['noteCounter'] = note_counts[ch] if ch >= 0 else 0
        row['order'] = len(result); result.append(row)
        if track_index is not None: prepare(track_index)
    assert all(a['milliseconds'] <= b['milliseconds'] for a,b in zip(result,result[1:]))
    return dict(resource=stream['resource']['id'], scoreSha256=stream['sha256'],
                durationMilliseconds=max(t['events'][-1]['milliseconds'] for t in tracks),
                commands=result, replacedGates=replaced, maximumPendingOffs=maximum_pending,
                maximumNativeNoteCounter=maximum_count, finalNativeNoteCounters=note_counts)


def main():
    census = json.loads(Path('output/mobile-pg-smaf.json').read_text())
    ledger = json.loads(Path('output/mobile-smaf-extended-notes.json').read_text())
    streams = [schedule(a,b) for a,b in zip(census['streams'],ledger['streams'],strict=True)]
    summaries=[]
    for s in streams:
        raw = json.dumps(s,sort_keys=True,separators=(',',':')).encode()
        digest = hashlib.sha256(raw).hexdigest()
        summaries.append(dict(resource=s['resource'], commands=len(s['commands']),
                              kinds=dict(Counter(c['kind'] for c in s['commands'])),
                              replacedGates=len(s['replacedGates']), maxPendingOffs=s['maximumPendingOffs'],
                              maxNativeNoteCounter=s['maximumNativeNoteCounter'], sha256=digest))
        Path(f"output/mobile-smaf-schedule-{s['resource']}.json").write_bytes(raw)
    Path('output/mobile-smaf-schedule.json').write_text(json.dumps(summaries,indent=2)+'\n',encoding='utf-8',newline='\n')
    print(json.dumps(summaries,indent=2))


if __name__ == '__main__': main()

"""Independently verify actual THPS3 audio-events CLI output using original code.

Native4000(slot0),4000(selected),optional4003(effect),then explicit4006 calls.
No translated sequencer/model, frame clock, APU simulation or PCM is used.
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path

from thps3_audio import DEFAULT_ROM, SHA, require, sha, source
from thps3_sequences import BASE, SIZE, SequenceCpu
from validate_audio_streams_export import catalog_metadata, header, without_policies
from validate_audio_events_export import unique_object, write_report

MAX_BYTES,MAX_EVENTS,MAX_UPDATES=32*1024*1024,65536,3600
NAMES={'initial-state.bin','requested-state.bin','final-state.bin','gbc-audio-events.json','gbc-audio-events-manifest.json'}


def validate(directory: Path,rom_path: Path=DEFAULT_ROM) -> tuple[dict,dict]:
    directory=directory.resolve(strict=True);protected={};total=0
    require(directory.is_dir(),'Expected export directory')
    def read(path,limit):
        path=path.resolve(strict=True);stat=path.stat()
        require(path.is_file() and stat.st_size<=limit,'Input exceeds byte bound')
        raw=path.read_bytes();require(len(raw)==stat.st_size,'Input changed during read')
        protected[path]=(stat.st_size,stat.st_mtime_ns,sha(raw));return raw
    children=list(directory.iterdir())
    require(len(children)==5 and {path.name for path in children}==NAMES,'Export file membership differs')
    require(all(path.is_file() and not path.is_symlink() and not
                (getattr(path.lstat(),'st_file_attributes',0)&0x400) for path in children),'Export member is not an ordinary file')
    files={}
    for name in sorted(NAMES):
        files[name]=read(directory/name,MAX_BYTES-total);total+=len(files[name])
    m=json.loads(files['gbc-audio-events-manifest.json'],object_pairs_hook=unique_object)
    e=json.loads(files['gbc-audio-events.json'],object_pairs_hook=unique_object)
    require(m['schemaVersion']==e['schemaVersion']==1 and m['titleId']=='thps3-gbc'
            and m['sourceSha256']==e['sourceSha256']==SHA,'Unexpected THPS3 export identity')
    require(m['driverBank']==63 and m['nativeStateAddress']==BASE and m['maximumUpdates']==MAX_UPDATES
            and m['maximumEvents']==MAX_EVENTS and m['maximumOutputBytes']==MAX_BYTES,'State/budget contract differs')
    require('vBlanks' not in m and 'no frame/cycle duration' in m['timingPolicy'] and 'PCM' in m['timingPolicy'],
            'Export implies an unsupported clock/render contract')
    require(m['schedulePolicy']==e['schedulePolicy'] and 'once' in m['schedulePolicy']
            and 'does not imply' in m['schedulePolicy'],'Explicit update schedule is missing')
    updates=m['updates'];selection=m['selection']
    music,effect=selection['musicSlot'],selection['effectSlot']
    require(type(updates) is int and 1<=updates<=MAX_UPDATES and len(e['updates'])==updates,'Update count differs')
    require(type(music) is int and 0<=music<7 and (effect is None or type(effect) is int and 0<=effect<32),'Selection bound differs')
    require('not a stop' in selection['primaryZeroPolicy'] and 'priority gate' in selection['requestPolicy']
            and 'outside this export' in selection['requestPolicy'],'Native request/primary0 policies differ')
    rom=read(rom_path,1048576)
    require(len(rom)==1048576 and sha(rom)==SHA,'Unverified source cartridge')
    require(m['sourceName']==rom_path.name and m['header']==header(rom),'Source header/name differs')
    driver=next(row for row in catalog_metadata(rom,[])['drivers'] if row['bank']==63)
    expected_catalog=dict(driverBank=63,driverSource=driver['source'],primaryTable=driver['primaryTable'],
        secondaryTable=driver['secondaryTable'],primarySequences=driver['sequences'],secondaryEffects=driver['secondaryEffects'],
        allowedSourceRanges=[source(rom,0,0,0x4000),driver['source']])
    require(without_policies(m['catalog'])==expected_catalog,'Catalog/source-range metadata differs')
    require('not consumed' in m['catalog']['sourceReadPolicy'],'Allowed ranges are incorrectly labeled as consumed assets')
    require(all('not inferred' in item['extentPolicy'] for item in m['catalog']['primarySequences']),
            'Primary descriptor extent policy differs')
    require(all('pattern/event-stream' in item['extentPolicy'] for item in m['catalog']['secondaryEffects']),
            'Secondary pattern entry policy differs')
    require(without_policies(selection['primary'])==driver['sequences'][music],'Selected primary descriptor differs')
    require(without_policies(selection['secondary'])==(driver['secondaryEffects'][effect] if effect is not None else None),
            'Selected secondary descriptor differs')
    artifacts=m['artifacts'];expected_names=NAMES-{'gbc-audio-events-manifest.json'}
    require(len(artifacts)==4 and {row['path'] for row in artifacts}==expected_names,'Artifact index differs')
    for row in artifacts:
        require(row==dict(path=row['path'],bytes=len(files[row['path']]),sha256=sha(files[row['path']])),
                'Artifact source/hash metadata differs')
    cpu=SequenceCpu(rom)
    operations=[]
    def immutable_reads():
        return sum(count for addresses in cpu.reads.values() for address,count in addresses.items() if address<0x8000)
    def meta():
        raw=cpu.state()
        return dict(bytes=SIZE,sha256=sha(raw),hex=raw.hex(),writeOrdinal=cpu.ordinal)
    def call(entry,slot,phase,expected_writes,expected_after=None,expected_reads=None):
        before_reads=immutable_reads();hits=cpu.executed_pcs[0x4891]
        result=cpu.operation(entry,slot)
        expected=[dict(ordinal=row['ordinal'],phase=phase,codeBank=63,mappedBank=63,
                       instructionAddress=row['instructionAddress'],register=row['register'],value=row['value'])
                  for row in result['writes']]
        require(expected_writes==expected,f'{phase}: exported ordered source-PC/register/value events differ')
        if expected_after is not None:require(expected_after==meta(),f'{phase}: complete driver state metadata differs')
        reads=immutable_reads()-before_reads
        if expected_reads is not None:require(expected_reads==reads,f'{phase}: immutable source-read count differs ({expected_reads} != {reads})')
        require(cpu.ordinal<=MAX_EVENTS and cpu.executed<=8_000_000,'Source validation execution bound exceeded')
        operations.append(dict(phase=phase,selector=slot,instructions=result['instructions'],sourceReads=reads,
                               writes=len(expected),afterSha256=sha(cpu.state())))
        return cpu.executed_pcs[0x4891]>hits
    def state_file(name):
        require(files[name+'-state.bin']==cpu.state() and m[name+'State']==meta(),f'{name}: raw/native state metadata differs')
    call(0x4000,0,'Initialize',e['nativeInitialization'])
    state_file('initial')
    primary=e['primarySelection']
    call(0x4000,music,'Primary',primary['writes'],primary['after'],primary['sourceReads'])
    request=e['secondaryRequest']
    if effect is None:
        require(request is None and selection['effectAccepted'] is None,'Unexpected effect request')
    else:
        require(request is not None,'Missing effect request')
        accepted=call(0x4003,effect,'Secondary',request['writes'],request['after'],request['sourceReads'])
        require(request['accepted']==selection['effectAccepted']==accepted,'Native priority acceptance differs')
    state_file('requested')
    for index,row in enumerate(e['updates']):
        require(row['index']==index,'Update ordinal differs')
        call(0x4006,None,'Update',row['writes'],row['after'],row['sourceReads'])
    state_file('final')
    require(m['eventCount']==cpu.ordinal,'Aggregate event count differs')
    for path,identity in protected.items():
        stat=path.stat();require((stat.st_size,stat.st_mtime_ns,sha(path.read_bytes()))==identity,'Validation input changed')
    return dict(schemaVersion=1,romSha256=SHA,matched=True,originalsUnchanged=True,
        exportDirectory=str(directory),musicSlot=music,effectSlot=effect,updates=updates,
        comparedOperations=len(operations),comparedRegisterWrites=cpu.ordinal,sourceInstructionsExecuted=cpu.executed,
        exportBytes=total,exportedFiles=5,operations=operations,
        scope='Original native instructions versus all exported state/event/catalog/source metadata and exact output membership; no translated model, frame/cycle clock, APU or PCM',
        inputHashes={str(path):identity[2] for path,identity in protected.items()}),protected


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('directory',type=Path)
    parser.add_argument('--rom',type=Path,default=DEFAULT_ROM)
    parser.add_argument('--output',type=Path)
    args=parser.parse_args();report,protected=validate(args.directory,args.rom)
    output=args.output or args.directory.parent/(args.directory.name+'-source-validation.json')
    write_report(output,report,protected)
    print(json.dumps({key:report[key] for key in ('matched','updates','comparedOperations','comparedRegisterWrites',
        'sourceInstructionsExecuted','exportBytes','exportedFiles','originalsUnchanged')}))


if __name__=='__main__':main()

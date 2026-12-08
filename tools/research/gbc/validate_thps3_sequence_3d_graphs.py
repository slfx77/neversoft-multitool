"""Full-state arithmetic checks at every independently closed bank3D graph boundary."""
from __future__ import annotations

import argparse
from collections import Counter
import json
from pathlib import Path

from thps3_audio import DEFAULT_ROM, ROOT, SHA, require, sha
from thps3_sequence_3d_model import Model
from thps3_sequences_3d import Bank3DCpu
from validate_audio_events_export import write_report


def validate(rom_path,root):
    protected={}
    def read(path):
        path=path.resolve(strict=True);stat=path.stat();data=path.read_bytes()
        protected[path]=(stat.st_size,stat.st_mtime_ns,sha(data));return data
    rom=read(rom_path);require(len(rom)==1048576 and sha(rom)==SHA,'Unverified cartridge')
    control=json.loads(read(root/'control-flow.json'));parameters=json.loads(read(root/'parameter-flow.json'))
    require(control['romSha256']==parameters['romSha256']==SHA,'Graph cartridge differs')
    counts=Counter();cases=[];instructions=0;writes=0
    def seed(primary=1,effect=None,update=False):
        nonlocal instructions
        cpu=Bank3DCpu(rom);cpu.operation(0x4000,0);cpu.operation(0x4000,primary)
        if update:cpu.operation(0x4006)
        if effect is not None:cpu.operation(0x4003,effect)
        instructions+=cpu.executed
        return cpu.state(),cpu.mem[0xFF25],cpu.mem[0xFFFF]
    def put16(state,offset,value):state[offset:offset+2]=(value&65535).to_bytes(2,'little')
    def check(label,state,nr51,ie):
        nonlocal instructions,writes
        cpu=Bank3DCpu(rom);cpu.mem[0xC400:0xC46F]=state;cpu.mem[0xFF25]=nr51;cpu.mem[0xFFFF]=ie
        expected=cpu.operation(0x4006)
        model=Model(rom,bytes(state),nr51,ie);result=model.operation(0x4006)
        events=[(x['instructionAddress'],x['register'],x['value']) for x in expected['writes']]
        require(result['state'].hex()==expected['afterHex'],label+': full111-byte state mismatch')
        require(result['writes']==events,label+': ordered source-PC writes mismatch')
        require(result['nr51']==cpu.mem[0xFF25] and result['ie']==cpu.mem[0xFFFF],label+': hardware mismatch')
        instructions+=cpu.executed;writes+=len(events);counts[label.split('/')[0]]+=1
        require(instructions<=2_000_000 and writes<=32768,'Full graph proof bound exceeded')
        cases.append(dict(label=label,entry=0x4006,selector=None,beforeHex=bytes(state).hex(),nr51=nr51,ie=ie,
            afterHex=expected['afterHex'],nr51After=cpu.mem[0xFF25],ieAfter=cpu.mem[0xFFFF],writes=events,
            originalInstructions=cpu.executed))
    for graph in control['primary']:
        initial,nr51,ie=seed(graph['selection']);base=(0,0x17,0x2E,0x46)[graph['channel']]
        for i,node in enumerate(graph['nodes']):
            state=bytearray(initial);pattern,order,transpose=node['before']
            state[base:base+2]=bytes([1,1]);put16(state,base+2,pattern)
            state[base+4]=transpose;put16(state,base+5,order)
            check(f'primary/{graph["selection"]}/{graph["channel"]}/{i}',state,nr51,ie)
    for graph in control['secondary']:
        initial,nr51,ie=seed(effect=graph['slot'])
        for i,node in enumerate(graph['nodes']):
            state=bytearray(initial);state[0x56:0x58]=bytes([1,1]);put16(state,0x58,node['before'])
            check(f'secondary/{graph["slot"]}/{i}',state,nr51,ie)
    initial,nr51,ie=seed(update=True)
    for instrument in parameters['instruments']:
        base=(0,0x17,0x2E,0x46)[instrument['channel']]
        for parameter in instrument['parameters']:
            require(parameter['standaloneClosure'] and parameter['boundary'] is None,'Unproven parameter lifetime boundary')
            counter=parameter['counterAddress']-0xC400;pointer=parameter['pointerAddress']-0xC400
            for i,node in enumerate(parameter['nodes']):
                state=bytearray(initial);state[base]=2;state[counter]=1;put16(state,pointer,node['before'])
                check(f'parameter/{instrument["channel"]}/{instrument["index"]}/{parameter["name"]}/{i}',state,nr51,ie)
    for path,expected in protected.items():
        stat=path.stat();require((stat.st_size,stat.st_mtime_ns,sha(path.read_bytes()))==expected,'Graph proof input changed')
    return dict(schemaVersion=1,romSha256=SHA,matched=True,originalsUnchanged=True,counts=dict(counts),
        originalInstructions=instructions,registerWrites=writes,cases=cases,
        inputPolicy='Explicit neutral C45F=FF before original primary0/selected initialization; exact source event/counter pointer seeds. No native cold-default or elapsed-time claim.',
        scope='Original instruction outputs compared with separately expressed arithmetic at every primary/secondary control node and parameter expiry; all111 bytes, hardware results and ordered writes.',
        sourceHashes={str(path.relative_to(ROOT)):value[2] for path,value in protected.items()}),protected


def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--rom',type=Path,default=DEFAULT_ROM)
    parser.add_argument('--root',type=Path,default=ROOT/'TestOutput/gbc-thps3-sequences-3d')
    args=parser.parse_args();root=args.root.resolve(strict=True)
    require(root.is_relative_to((ROOT/'TestOutput').resolve()),'Graph output must stay under TestOutput')
    result,protected=validate(args.rom,root);write_report(root/'graph-model-validation.json',result,protected)
    print(json.dumps({k:result[k] for k in ('matched','counts','originalInstructions','registerWrites')}))


if __name__=='__main__':main()

"""Close THPS3 bank3D order/pattern control paths with original handler checks.

The independently decoded control graph is checked by executing original 4006
instructions with explicitly seeded event-boundary pointers/counters. C45F=FF is an explicit neutral research input, not a cold default. This proves
source grammar and consumed extents, not full audio-state repetition or timing.
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path
import struct

from thps3_audio import DEFAULT_ROM, ROOT, SHA, require, sha, source, sequence_records, secondary_effect_records
from thps12_audio_instruction_probe import Cpu
from validate_audio_events_export import write_report

BANK, BASE, SIZE = 0x3D, 0xC400, 111
CHANNEL_BASES = (0xC400, 0xC417, 0xC42E, 0xC446)


def cpu(rom: bytes) -> Cpu:
    result = Cpu(rom)
    result.mem[0xC45F] = 0xFF  # Explicit neutral research input, not native cold default.
    result.mem[0xFF25] = 0xBB
    result.mem[0xFFFF] = 1
    result.mem[0x4000:0x8000] = rom[BANK*16384:(BANK+1)*16384]
    return result


def get16(memory, at: int) -> int:
    return memory[at] | memory[at+1] << 8


def put16(memory, at: int, value: int) -> None:
    memory[at:at+2] = struct.pack("<H", value)


def source_read(rom: bytes, at: int, size: int, consumed: set[int]) -> bytes:
    require(0x4000 <= at < 0x8000 and at+size <= 0x8000, "Pattern control read leaves bank3D")
    consumed.update(range(at,at+size))
    offset = BANK*16384+at-0x4000
    return rom[offset:offset+size]


def event(rom: bytes, pattern: int, consumed: set[int], channel: int) -> tuple[dict,int]:
    duration, note = source_read(rom,pattern,2,consumed)
    require(duration not in (0,255), "Redirected pattern did not begin with an event duration")
    # Bank3D wave checks only FF. Every other note has a third stream-selector
    # byte; it never dispatches the bank3F FE envelope operation.
    width = 2 if note in ((255,) if channel==2 else (253,254,255)) else 3
    raw = source_read(rom,pattern,width,consumed)
    return dict(source=source(rom,BANK,pattern,width),rawHex=raw.hex(),duration=duration,event=note,
                instrument=raw[2] if width==3 else None),pattern+width


def primary_graph(rom: bytes, start: int, channel: int) -> dict:
    # The native initializer sets each active pattern cursor to the 00 sentinel.
    pattern, order, transpose = 0x47BF, start, 0
    consumed, visited, nodes = set(), {}, []
    while (pattern,order,transpose) not in visited:
        require(len(nodes)<16384,"Primary control graph exceeds state bound")
        key = (pattern,order,transpose)
        visited[key] = len(nodes)
        first = source_read(rom,pattern,1,consumed)[0]
        redirect = None
        if first==255:
            target = int.from_bytes(source_read(rom,pattern+1,2,consumed),'little')
            redirect = dict(kind="redirectOrderList",address=target)
            order = target
        if first in (0,255):
            transpose,index = source_read(rom,order,2,consumed)
            order += 2
            pointer = 0x4A1A+index*2
            pattern = int.from_bytes(source_read(rom,pointer,2,consumed),'little')
        decoded,pattern = event(rom,pattern,consumed,channel)
        nodes.append(dict(before=list(key),redirect=redirect,event=decoded,after=[pattern,order,transpose]))
    return dict(entryOrderAddress=start,nodes=nodes,repeatNode=visited[(pattern,order,transpose)],
                consumed=sorted(consumed))


def secondary_graph(rom: bytes, start: int) -> dict:
    pattern = start
    consumed, visited, nodes = set(), {}, []
    terminal = None
    while pattern not in visited:
        require(len(nodes)<16384,"Secondary control graph exceeds state bound")
        before = pattern
        visited[pattern] = len(nodes)
        first = source_read(rom,pattern,1,consumed)[0]
        redirect = None
        require(first!=255,"Secondary order-list redirection needs a separate retained-order-state model")
        if first==0:
            low,high = source_read(rom,pattern+1,2,consumed)
            if high==0:
                terminal = len(nodes)
                nodes.append(dict(before=before,terminal=True,lowByte=low,highByte=high))
                break
            pattern = low | high<<8
            redirect = dict(kind="redirectPattern",address=pattern)
        decoded,pattern = event(rom,pattern,consumed,1)
        nodes.append(dict(before=before,terminal=False,redirect=redirect,event=decoded,after=pattern))
    return dict(entryPatternAddress=start,nodes=nodes,terminalNode=terminal,
                repeatNode=None if terminal is not None else visited[pattern],consumed=sorted(consumed))


def ranges(rom: bytes, addresses: list[int]) -> list[dict]:
    spans = []
    for address in addresses:
        if spans and spans[-1][0]+spans[-1][1]==address:
            spans[-1][1]+=1
        else:
            spans.append([address,1])
    return [source(rom,BANK,start,size) for start,size in spans]


def validate_primary(rom: bytes, selection: int, channel: int, graph: dict) -> int:
    seed = cpu(rom)
    seed.r[3]=0; seed.call(0x4000)
    seed.r[3]=selection; seed.call(0x4000)
    state = bytes(seed.mem[BASE:BASE+SIZE])
    instructions = seed.executed
    base = CHANNEL_BASES[channel]
    for node in graph["nodes"]:
        native = cpu(rom)
        native.mem[BASE:BASE+SIZE] = state
        pattern,order,transpose = node["before"]
        native.mem[base:base+2] = bytes([1,1])
        put16(native.mem,base+2,pattern)
        native.mem[base+4]=transpose
        put16(native.mem,base+5,order)
        native.call(0x4006,16384)
        actual = [get16(native.mem,base+2),get16(native.mem,base+5),native.mem[base+4]]
        require(actual==node["after"],f"Primary native successor differs: selection {selection} channel {channel} at {pattern:04X}")
        instructions += native.executed
    return instructions


def validate_secondary(rom: bytes, slot: int, graph: dict) -> int:
    seed = cpu(rom)
    seed.r[3]=0; seed.call(0x4000)
    seed.r[3]=1; seed.call(0x4000)
    seed.r[3]=slot; seed.call(0x4003)
    state = bytes(seed.mem[BASE:BASE+SIZE])
    instructions = seed.executed
    for node in graph["nodes"]:
        native=cpu(rom)
        native.mem[BASE:BASE+SIZE]=state
        native.mem[0xC456:0xC458]=bytes([1,1])
        put16(native.mem,0xC458,node["before"])
        native.call(0x4006,16384)
        if node["terminal"]:
            require(native.mem[0xC45F]==255 and native.mem[0xC461]==255,"Native secondary terminal differs")
        else:
            require(get16(native.mem,0xC458)==node["after"],f"Secondary native successor differs: slot {slot} at {node['before']:04X}")
        instructions += native.executed
    return instructions


def investigate(rom: bytes) -> dict:
    require(len(rom)==1048576 and sha(rom)==SHA,"Unverified cartridge")
    primary,secondary=[],[]
    instructions=0
    for selection in sequence_records(rom,BANK):
        for channel in selection["channels"]:
            if channel["operation"]!="replaceOrderList":
                continue
            graph=primary_graph(rom,channel["address"],channel["channel"])
            instructions += validate_primary(rom,selection["index"],channel["channel"],graph)
            graph["sourceRanges"]=ranges(rom,graph.pop("consumed"))
            primary.append(dict(selection=selection["index"],channel=channel["channel"],**graph))
    for descriptor in secondary_effect_records(rom,BANK):
        graph=secondary_graph(rom,descriptor["patternAddress"])
        instructions += validate_secondary(rom,descriptor["index"],graph)
        graph["sourceRanges"]=ranges(rom,graph.pop("consumed"))
        secondary.append(dict(slot=descriptor["index"],**graph))
    return dict(schemaVersion=1,romSha256=SHA,bank=BANK,primary=primary,secondary=secondary,
                sourceInstructionsExecuted=instructions,
                scope="Complete order/pattern pointer control closure with seeded native event-boundary checks; these extents exclude instruments/modulation streams and do not prove full state, update timing or PCM")


def main() -> None:
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--rom",type=Path,default=DEFAULT_ROM)
    parser.add_argument("--output",type=Path,default=ROOT/"TestOutput/gbc-thps3-sequences-3d/control-flow.json")
    args=parser.parse_args()
    path=args.rom.resolve(strict=True)
    stat=path.stat(); rom=path.read_bytes()
    result=investigate(rom)
    protected={path:(stat.st_size,stat.st_mtime_ns,sha(rom))}
    require((path.stat().st_size,path.stat().st_mtime_ns,sha(path.read_bytes()))==protected[path],"ROM changed during control proof")
    write_report(args.output,result,protected)
    print(json.dumps(dict(primaryGraphs=len(result['primary']),primaryStates=sum(len(x['nodes']) for x in result['primary']),
        secondaryGraphs=len(result['secondary']),secondaryStates=sum(len(x['nodes']) for x in result['secondary']),
        loopingEffects=[x['slot'] for x in result['secondary'] if x['repeatNode'] is not None],instructions=result['sourceInstructionsExecuted'])))


if __name__=="__main__":
    main()

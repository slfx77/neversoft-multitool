"""THPS3 authored bank5 clip census from bounded source selector consumers.

No pointer search: immediate operands are accepted only at reviewed source
instructions in a controller control-flow closure; table lengths follow the
consumers' masks, explicit fields, or null-terminated record grammar.
"""
from __future__ import annotations
import argparse
import csv
import hashlib
import json
from pathlib import Path

from thps3_static_census import SHA, excerpt, gb
from thps3_sprite_timeline import MappedCpu, clip, advance


def sha(data): return hashlib.sha256(data).hexdigest()
def word(data, at): return int.from_bytes(data[at:at+2], 'little')


def controller_code(rom, roots):
    pending, seen, scheduler, unresolved = list(roots), {}, [], []
    while pending:
        at = pending.pop()
        if at in seen or not 0x8000 <= at < 0xC000:
            continue
        ins = gb.decode(rom, at)
        seen[at] = ins
        if ins.branch_target is not None and 0x4000 <= ins.branch_target < 0x8000:
            pending.append(ins.branch_target + 0x4000)
        # Exact source tail: LD DE,target; LD A,2; JP14CE. Scheduler14CE
        # maps A and executes DE. It does not return to these tail sites.
        if ins.branch_target == 0x14CE and rom[at-5] == 0x11 and rom[at-2:at] == b'\x3e\x02':
            target = word(rom, at-4)
            assert 0x4000 <= target < 0x8000
            scheduler.append(dict(instructionAddress=at-0x4000, target=target,
                                  raw=rom[at-5:at+3].hex()))
            pending.append(target + 0x4000)
        # RST00 consumes an inline jump table. Do not disassemble that data
        # by falling through. This census does not need the stats helper's
        # indirect table to establish any additional clip roots.
        if rom[at] == 0xC7 or ins.flow in ('indirect', 'invalid'):
            unresolved.append(dict(address=at-0x4000, reason='inline RST00 table' if rom[at] == 0xC7 else ins.flow))
            continue
        if ins.flow in ('jump', 'return') and not ins.conditional:
            continue
        pending.append(at + ins.size)
    return seen, sorted(scheduler, key=lambda x:x['instructionAddress']), sorted(unresolved, key=lambda x:x['address'])


def census(rom):
    assert len(rom) == 1048576 and sha(rom) == SHA, 'Unverified THPS3 ROM'
    assert rom[0x260F:0x2619].hex() == '2169400e020600cd6814'
    base_code, _, _=controller_code(rom,[0x8069])
    assert 0x937E in base_code and 0x9FCF in base_code
    assert rom[0x937E:0x9384].hex()=='210256c3f556'
    assert rom[0x9FCF:0x9FD5].hex()=='21a262c3f556'
    callbacks, code_roots = [], [0x8069]
    for address in (0x5602, 0x62A2):
        rows = []
        for index in range(64):
            at = 0x4000 + address + index*8
            condition = word(rom, at)
            if condition == 0:
                break
            functions = [word(rom, at+field) for field in (2,4,6)]
            assert all(value == 0 or 0x4000 <= value < 0x8000 for value in functions)
            code_roots.extend(value+0x4000 for value in functions if value)
            rows.append(dict(index=index, conditionAddress=condition, callbacks=functions))
        else:
            raise ValueError('Unbounded controller callback table')
        callbacks.append(dict(bank=2, address=address, bytes=index*8+2, rows=rows,
                              sha256=sha(rom[0x4000+address:at+2]),
                              evidence='2:56F5/5708 advances eight-byte records to a zero condition pointer; 5384 or5FD5 dispatches the three callback fields'))
    code, scheduler, unresolved = controller_code(rom, code_roots)
    owned, roots, selectors, clips, descriptors = {}, [], {}, {}, []

    def own(bank, address, length, kind):
        assert 0x4000 <= address and address+length <= 0x8000
        for at in range(address, address+length):
            key = (bank, at)
            if key in owned:
                assert owned[key] == kind, ('Conflicting source roles', key, owned[key], kind)
            owned[key] = kind

    def operand(pc, register, role):
        at = 0x4000+pc
        assert at in code, f'Operand {pc:04X} lacks controller-flow ownership'
        assert rom[at] == {'HL':0x21,'DE':0x11}[register]
        return dict(bank=2, instructionAddress=pc, raw=rom[at:at+3].hex(),
                    register=register, value=word(rom, at+1), role=role)

    def add_clip(address, owner):
        if address not in clips:
            item = clip(rom, address)
            item['owners'] = []
            item['rawHex'] = rom[item['romOffset']:item['romOffset']+item['bytes']].hex()
            clips[address] = item
            own(5, address, item['bytes'], 'clip')
        if owner not in clips[address]['owners']:
            clips[address]['owners'].append(owner)

    def table(address, count, owner, role='orientation'):
        key = (address,count)
        own(5, address, count*2, 'clip-pointer-table')
        if key not in selectors:
            raw = rom[0x10000+address:0x10000+address+count*2]
            selectors[key] = dict(bank=5,address=address,count=count,bytes=len(raw),sha256=sha(raw),
                                  role=role,pointers=[word(raw,i*2) for i in range(count)],owners=[])
        if owner not in selectors[key]['owners']:
            selectors[key]['owners'].append(owner)
        for index, target in enumerate(selectors[key]['pointers']):
            add_clip(target, dict(tableAddress=address,index=index))

    # Every direct root operand reaches fixed384B; its D7C2 &7 indexes eight
    # words before D7A7 &3 indexes the selected orientation row. The special
    # 42B3 path restricts root4628 to slopes0/1; preserve that gate explicitly.
    root_operands = [0x40A0,0x419D,0x41C4,0x4245,0x4272,0x4298,0x42BD,0x432D,
                     0x4A7E,0x4A9D,0x4AB5,0x4ACE,0x4AEF,0x4B07]
    for pc in root_operands:
        evidence = operand(pc,'HL','fixed384B eight-way slope root')
        address = evidence['value']
        raw = rom[0x10000+address:0x10000+address+16]
        root = dict(bank=5,address=address,bytes=16,sha256=sha(raw),owner=evidence,
                    pointers=[word(raw,i*2) for i in range(8)],
                    allowedSlopeSelectors=[0,1] if pc==0x4298 else list(range(8)))
        roots.append(root)
        own(5,address,16,'slope-pointer-table')
        for index in root['allowedSlopeSelectors']:
            table(root['pointers'][index],4,dict(rootAddress=address,slope=index))

    # Direct fixed388E operands and the53F1 rate wrapper (preserves DE).
    direct_de = [0x42FB,0x430C,0x4569,0x4595,0x45D4,0x4826,0x4899,0x4C52,0x4C83,
                 0x4C93,0x4CC4,0x4CDD,0x4CFE,0x4D16,0x531C,0x5335,0x5350,
                 0x535E,0x5368,0x57ED,0x6048,0x5498,0x54AC,0x54C0,0x54D4,
                 0x54E8,0x54FC,0x5510,0x553A,0x553F,0x5597,0x55A5,0x55B3,
                 0x55C1,0x55CF,0x55DD,0x55EB,0x55F9]
    for pc in direct_de:
        evidence = operand(pc,'DE','fixed388E or2:53F1 orientation row')
        table(evidence['value'],4,evidence)
    # 604B /6051 selects HL instead of DE on D7A7 bit2, then copies HL to DE.
    evidence = operand(0x604B,'HL','2:6051 chooses alternative row with D7A7 bit2')
    table(evidence['value'],4,evidence)

    # Paired DE/HL rows in callbacks feeding605E (preserves both operands
    # across rate calculation and selects using D7A7 bit2 at6051).
    paired_pc = [0x611D,0x616A,0x6181,0x6198,0x61AF,0x61C6,0x61DD,0x61F4,
                 0x620B,0x621C,0x622D,0x623E,0x624F,0x6260,0x6271,0x6282,0x6293]
    for pc in paired_pc:
        for delta, register in ((0,'DE'),(3,'HL')):
            evidence=operand(pc+delta,register,'2:605E preserves paired orientation rows;6051 selects by D7A7 bit2')
            table(evidence['value'],4,evidence)

    # Phase descriptors are NOT pointer-only data. Bytes0..2 are a trick
    # identifier and a rate. 5407 reads words at3/5/7;6080 reads paired words
    # at3/5,7/9,11/13. No following pointer is used as an extent guess.
    for pcs, fields, length in (([0x54A1,0x54B5,0x54C9,0x54DD,0x54F1,0x5505,0x5519],(3,5,7),9),
                               ([0x6176,0x618D,0x61A4,0x61BB,0x61D2,0x61E9,0x6200],(3,5,7,9,11,13),15)):
        for pc in pcs:
            evidence=operand(pc,'HL','2:5407 three-phase descriptor' if length==9 else '2:6080 three-phase paired descriptor')
            address=evidence['value'];raw=rom[0x4000+address:0x4000+address+length]
            assert all(0x4000+address+i not in code for i in range(length)), 'Descriptor overlaps source code'
            own(2,address,length,'phase-descriptor')
            descriptor=dict(bank=2,address=address,bytes=length,sha256=sha(raw),rawHex=raw.hex(),
                            trickSelector=raw[0],rate=word(raw,1),owner=evidence,fields=[])
            for field in fields:
                target=word(raw,field)
                descriptor['fields'].append(dict(offset=field,tableAddress=target))
                table(target,4,dict(descriptorBank=2,descriptorAddress=address,field=field))
            descriptors.append(descriptor)

    # Nine RAM-mediated rows: immediate DE -> DB52/54/56; source6486/64D6/
    # 6568 reads those exact words before388E. Branches63B5/63DD/6405 choose
    # the sets. No arbitrary RAM value is promoted into the catalog.
    for pc in (0x63B5,0x63C0,0x63CB,0x63DD,0x63E8,0x63F3,0x6405,0x6410,0x641B):
        evidence=operand(pc,'DE','immediate RAM-mediated selector DB52/54/56 ->6486/64D6/6568 ->388E')
        at=pc+0x4000
        assert rom[at+3:at+5] == b'\x7b\xea' and rom[at+7:at+9] == b'\x7a\xea'
        evidence['ramAddress']=word(rom,at+5)
        assert word(rom,at+9)==evidence['ramAddress']+1
        table(evidence['value'],4,evidence)

    # Two bank2 four-way orientation rows select bank5 five-way speed tables.
    # 5AE7 CP5; clamp4 supplies the exact secondary table bound to38E3.
    for pc in (0x5AAC,0x5AB5):
        evidence=operand(pc,'DE','2:5AAC chooses orientation row;5AE7 clamps speed bucket0..4')
        address=evidence['value'];raw=rom[0x4000+address:0x4000+address+8]
        assert all(0x4000+address+i not in code for i in range(8))
        own(2,address,8,'speed-orientation-table')
        for index in range(4):
            table(word(raw,index*2),5,dict(bank2Table=address,orientation=index,owner=evidence),'speed-bucket')

    evidence=operand(0x577D,'DE','direct37A9;2:5775 explicitly changes object artwork group to4')
    add_clip(evidence['value'],evidence)

    # Code is in bank2, animation data in bank5: equal CPU addresses do not
    # imply overlap. Check only matching physical-bank ownership.
    assert not any(bank==2 and address+0x4000 in code for bank,address in owned)
    by_kind={}
    for (bank,address),kind in owned.items():by_kind[kind]=by_kind.get(kind,0)+1
    assert by_kind['clip']==sum(item['bytes'] for item in clips.values()), 'Distinct clips overlap'
    assert by_kind['clip-pointer-table']==sum(item['bytes'] for item in selectors.values()), 'Distinct selector rows overlap'
    bank5=sorted(address for bank,address in owned if bank==5)
    intervals=[]
    for address in bank5:
        if not intervals or intervals[-1][1]!=address:intervals.append([address,address+1])
        else:intervals[-1][1]+=1
    assert intervals == [[0x4000,0x7015]], 'Source-owned bank5 coverage changed'
    tail=rom[0x17015:0x18000]
    assert set(tail)=={255}
    return dict(schemaVersion=1,romSha256=SHA,
        scope='Complete count-driven closure of the explicitly source-owned selectors below, not a whole-ROM code/data or natural reachability claim',
        sourceEntry=dict(address=0x260F,raw=rom[0x260F:0x2619].hex(),taskEntryBank=2,taskEntryAddress=0x4069),
        callbackTables=callbacks,controllerInstructionCount=len(code),schedulerEdges=scheduler,
        unresolvedControllerEdges=unresolved,roots=roots,selectorTables=list(selectors.values()),
        phaseDescriptors=descriptors,clips=sorted(clips.values(),key=lambda x:x['address']),
        ownershipBytes=by_kind,bank5OwnedIntervals=intervals,
        bank5RemainingBytes=dict(address=0x7015,bytes=len(tail),uniformValue=255,sha256=sha(tail),
            policy='Observed FF bytes after the count-driven closure, not decoded as clips or code'),
        groupPolicy='Clip words contain frame IDs but no artwork group. Player initialization40CD uses2:4000[D775]; direct clip7004 temporarily sets group4 at5775. Preserve caller group as explicit state.',
        summary=dict(uniqueSlopeRoots=len({r['address'] for r in roots}),selectorTables=len(selectors),
            phaseDescriptors=len(descriptors),clips=len(clips),frames=sum(x['frameCount'] for x in clips.values()),
            loopClips=sum(x['loop'] for x in clips.values()),clipBytes=sum(x['bytes'] for x in clips.values()),
            bank5OwnedBytes=len(bank5)))


def verify(rom, report, observed_report=None, golden_cases=None):
    """Independent original instructions check all selector rows and clip frames."""
    instructions=selectors_checked=frames_checked=retained_checked=slope_checked=initializers=0
    object_address=0xD4BA
    def record(cpu,before,operation,**inputs):
        if golden_cases is not None:
            # Expected fields come ONLY from the original instruction runner.
            # The separately expressed model is an assertion above/below, not
            # the fixture producer. Retain all27 bytes including unused state.
            golden_cases.append(dict(operation=operation,beforeHex=bytes(before).hex(),
                afterHex=bytes(cpu.mem[object_address:object_address+27]).hex(),
                afterFlags=cpu.f,afterBank=cpu.bank,afterBankShadow=cpu.mem[0xFF8B],**inputs))
    # Exact four-way selector388E and five-way speed helper38E3. Vary the
    # complete selector byte, proving masks rather than only indices0..3.
    for row in report['selectorTables']:
        for index,target in enumerate(row['pointers']):
            cpu=MappedCpu(rom);cpu.write_mem(0x2150,2);cpu.mem[0xFF8B]=2
            cpu.mem[0xD78E:0xD790]=object_address.to_bytes(2,'little')
            initial=bytearray((i*17+3)&255 for i in range(27))
            initial[17:19]=(0x7FFF).to_bytes(2,'little')
            cpu.mem[object_address:object_address+27]=initial
            cpu.set_pair(0,0x123);cpu.sp=0xC7FE
            if row['count']==4:
                cpu.set_pair(1,row['address'])
                cpu.mem[0xD7A7]=0xFC|index
                instructions+=cpu.call(0x388E,2048)
                rate=0x123
            else:
                pointer=row['address']+index*2
                cpu.set_pair(2,pointer)
                instructions+=cpu.call(0x38E3,2048)
                rate=0
            state=bytes(cpu.mem[object_address:object_address+27])
            expected=bytearray(initial)
            expected[17:19]=target.to_bytes(2,'little')
            expected[19:21]=rate.to_bytes(2,'little')
            expected[21:23]=b'\0\0'
            assert state==expected, (row['address'],index,target,rate,state.hex())
            assert cpu.bank==2 and cpu.mem[0xFF8B]==2
            selectors_checked+=1
            record(cpu,initial,'orientation' if row['count']==4 else 'speed',
                tableAddress=row['address'],index=index,selectorByte=0xFC|index,rate=0x123)
            if row['count']==4:
                # A previous clip anywhere in this orientation row preserves
                # the accumulator, even when a different orientation is now
                # selected. It still writes the new rate and clip pointer.
                initial[17:19]=row['pointers'][(index+1)%4].to_bytes(2,'little')
                cpu.mem[object_address:object_address+27]=initial
                cpu.set_pair(0,0x123);cpu.set_pair(1,row['address']);cpu.sp=0xC7FE
                instructions+=cpu.call(0x388E,2048)
                expected[21:23]=initial[21:23]
                assert cpu.mem[object_address:object_address+27]==expected
                assert cpu.bank==cpu.mem[0xFF8B]==2
                retained_checked+=1
                record(cpu,initial,'orientation',tableAddress=row['address'],index=index,
                       selectorByte=0xFC|index,rate=0x123)
    seen_roots=set()
    for root in report['roots']:
        if root['address'] in seen_roots:continue
        seen_roots.add(root['address'])
        for slope in root['allowedSlopeSelectors']:
            row=root['pointers'][slope]
            for orientation in range(4):
                target=word(rom,0x10000+row+orientation*2)
                for unchanged in (False,True):
                    cpu=MappedCpu(rom);cpu.write_mem(0x2150,2);cpu.mem[0xFF8B]=2
                    cpu.mem[0xD78E:0xD790]=object_address.to_bytes(2,'little')
                    cpu.mem[0xD7C2]=0xF8|slope;cpu.mem[0xD7A7]=0xFC|orientation
                    previous=root['address'] if unchanged else 0
                    cpu.mem[0xD7AB:0xD7AD]=previous.to_bytes(2,'little')
                    initial=bytearray((i*17+3)&255 for i in range(27))
                    initial[17:19]=(0x7FFF).to_bytes(2,'little')
                    cpu.mem[object_address:object_address+27]=initial
                    cpu.set_pair(0,0x321);cpu.set_pair(2,root['address']);cpu.sp=0xC7FE
                    instructions+=cpu.call(0x384B,2048)
                    expected=bytearray(initial)
                    expected[17:19]=target.to_bytes(2,'little')
                    expected[19:21]=(0x321).to_bytes(2,'little')
                    if not unchanged:expected[21:23]=b'\0\0'
                    assert cpu.mem[object_address:object_address+27]==expected
                    assert word(cpu.mem,0xD7AB)==root['address']
                    assert cpu.bank==cpu.mem[0xFF8B]==2
                    slope_checked+=1
                    record(cpu,initial,'slope',rootAddress=root['address'],beforeRoot=previous,
                        afterRoot=word(cpu.mem,0xD7AB),slopeByte=0xF8|slope,selectorByte=0xFC|orientation,rate=0x321)
    for item in report['clips']:
        cpu=MappedCpu(rom);cpu.write_mem(0x2150,2);cpu.mem[0xFF8B]=2
        initial=bytearray((i*13+5)&255 for i in range(27))
        cpu.mem[object_address:object_address+27]=initial
        cpu.set_pair(0,0x123);cpu.set_pair(1,item['address']);cpu.set_pair(2,object_address);cpu.sp=0xC7FE
        instructions+=cpu.call(0x37A9,4096)
        expected=bytearray(initial);expected[17:23]=item['address'].to_bytes(2,'little')+b'\x23\x01\0\0'
        assert cpu.mem[object_address:object_address+27]==expected
        record(cpu,initial,'initialize',clipAddress=item['address'],rate=0x123)
        initializers+=1
        for index in range(item['frameCount']):
            # Rate257/fraction255 exercises wrap, clamping and carry. Root's
            # independent timeline validator retains broader arithmetic cases.
            cpu=MappedCpu(rom);cpu.write_mem(0x2150,2);cpu.mem[0xFF8B]=2
            initial=bytearray((i*29+7)&255 for i in range(27))
            initial[17:19]=item['address'].to_bytes(2,'little')
            initial[19:21]=(257).to_bytes(2,'little')
            initial[21:23]=bytes((255,index))
            cpu.mem[object_address:object_address+27]=initial
            cpu.set_pair(2,object_address);cpu.sp=0xC7FE
            expected,boundary,_,_=advance(rom,initial)
            instructions+=cpu.call(0x37BE,4096)
            assert bytes(cpu.mem[object_address:object_address+27])==expected
            assert bool(cpu.f&0x10)==boundary
            assert cpu.bank==2 and cpu.mem[0xFF8B]==2
            frames_checked+=1
            record(cpu,initial,'step',clipAddress=item['address'],carry=bool(cpu.f&16))
    observed=[]
    if observed_report:
        native=json.loads(observed_report.read_text())
        for item in native['native']['clips']:
            actual=next(x for x in report['clips'] if x['address']==item['address'])
            assert actual['sha256']==item['sha256'] and actual['bytes']==item['bytes']
            observed.append(item['address'])
    return dict(passed=True,sourceInstructions=instructions,selectorCases=selectors_checked,
                orientationRetainsAccumulatorCases=retained_checked,slopeSelectorCases=slope_checked,
                initializers=initializers,frameCases=frames_checked,observedClipsContained=observed,
                scope='Original fixed388E/38E3 selector state and37BE complete object bytes; source instruction execution with explicit inputs, not a new emulator capture')


def retained_native_goldens(path):
    report=json.loads(path.read_text())
    assert report['romSha256']==SHA
    directory=Path(report['native']['directory'])
    manifest=json.loads((directory/'run.json').read_text())
    assert manifest['probeCompleted'] and manifest['originalsUnchanged'] and manifest['allOperationsPaired']
    assert manifest['intervention'] is None
    trace=directory/'sprite-timeline.tsv'
    with trace.open(newline='') as stream:rows=list(csv.DictReader(stream,delimiter='\t'))
    assert len(rows)==report['native']['operations']*2
    cases=[]
    for before,after,pair in zip(rows[::2],rows[1::2],report['native']['pairs']):
        assert before['operation']==after['operation']==str(pair['index'])
        assert before['phase']=='before' and after['phase']=='after'
        assert before['object_hex'].lower()==pair['beforeHex'] and after['object_hex'].lower()==pair['afterHex']
        cases.append(dict(operation=int(before['operation']),beforeHex=before['object_hex'],afterHex=after['object_hex'],
            objectAddress=pair['objectAddress'],
            beforeBank=int(before['bank'],16),afterBank=int(after['bank'],16),carry=bool(int(after['F'],16)&16),
            fullBusReplayMatches=pair['fullBusReplayMatches'],sourceGroup=pair['sourceGroup']))
    assert sha((directory/'probe.lua').read_bytes())==manifest['generatedProbeSha256']
    return dict(reportSha256=sha(path.read_bytes()),traceSha256=sha(trace.read_bytes()),
        directory=str(directory),probeSha256=manifest['generatedProbeSha256'],cases=cases,
        policy='Expected object bytes copied from original retained native TSV, not a sequence model. Nine interrupt-overlap pairs match object state but remain excluded from full-bus replay.')


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('rom',type=Path)
    parser.add_argument('--output',type=Path,default=Path('TestOutput/gbc-thps3-sprite-clips'))
    parser.add_argument('--observed-report',type=Path,default=Path('TestOutput/gbc-thps3-sprite-timeline/native-comparison.json'))
    args=parser.parse_args()
    source=args.rom.resolve();rom=source.read_bytes();before=source.stat().st_mtime_ns
    out=args.output.resolve()
    if out==source or out in source.parents:raise ValueError('Output would overlap source')
    report=census(rom);golden_cases=[]
    report['verification']=verify(rom,report,args.observed_report if args.observed_report.exists() else None,golden_cases)
    plan={'census.json':json.dumps(report,indent=2)+'\n'}
    golden=dict(schemaVersion=1,romSha256=SHA,objectAddress=0xD4BA,objectBytes=27,initialBank=2,
        sourcePolicy='Expected bytes/flags/bank are captured exclusively after executing original immutable SM83 instructions. No model-produced expected state and no clock assumption.',
        sourceCases=golden_cases,
        native=retained_native_goldens(args.observed_report) if args.observed_report.exists() else None)
    plan['sequence-golden.json']=json.dumps(golden,indent=2)+'\n'
    for name,start,end in [('controller-entry',0x260F,0x2619),('selectors',0x384B,0x3903),
                           ('speed-selector',0x9AAC,0x9AF6),('callback-dispatch',0x9384,0x93C1),
                           ('callback-bound',0x96F5,0x9724),('phase-three',0x9407,0x9493),
                           ('phase-paired',0xA080,0xA118),('ram-rows',0xA395,0xA42B)]:
        plan[name+'.txt']=excerpt(rom,start,end)
    assert sum(len(value.encode('utf-8')) for value in plan.values())<=8*1024*1024
    for name in plan:
        target=out/name
        for protected in (source,args.observed_report):
            if target.resolve()==protected.resolve() or (target.exists() and protected.exists() and target.samefile(protected)):
                raise ValueError('Output aliases a protected input')
    out.mkdir(parents=True,exist_ok=True)
    for name,value in plan.items():(out/name).write_text(value,encoding='utf-8')
    assert source.read_bytes()==rom and source.stat().st_mtime_ns==before
    print(json.dumps(dict(**report['summary'],verification=report['verification'],output=str(out))))


if __name__=='__main__':main()

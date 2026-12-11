"""Separate original-instruction proof for THPS1 initializer2/group0 frame6.

Runs one initializer, both source creator fragments for owner IDs0..3, and one
object/OAM helper. No native emulator, scheduler, prior fixture or compiled renderer is
executed. A new independent source raster and portable proof remain separate
from the four-frame initializer4 catalog until reviewed.
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path
import struct

from thps1_generic_art_audit import file_info
from make_thps1_generic_sprite_reference import run
from thps1_sprites import ROOT, ROM_PATH, SHA256, sha, source, assemble
from thps1_sprite_timeline import TimelineCpu, cpu_registers
from thps1_oam_runtime import OamCpu
from thps2_oam_composition import compose


def initialized(before, raw, y, x):
    """Independent destination-field projection, preserving every unwritten byte."""
    result = bytearray(before)
    result[:5] = raw[:5]
    result[5:7] = bytes(2)
    result[7] = y
    result[8:10] = bytes(2)
    result[10] = x
    result[11] = raw[5]
    result[12] = 0
    result[13:16] = raw[6:9]
    result[23:25] = raw[9:11]
    result[30:34] = bytes(4)
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, default=ROOT/'TestOutput/gbc-thps1-template2-sprite-proof-02')
    args = parser.parse_args()
    output = args.output.resolve()
    assert output.is_relative_to(ROOT/'TestOutput') and not output.exists()
    audit_path = ROOT/'TestOutput/gbc-thps1-generic-remaining-audit-01/audit.json'
    assert sha(audit_path.read_bytes()) == 'f01713e1046e5d3ed9a44040ce693d8ff0cd56dbabc7a8b9acee04d9c176a892'
    audit = json.loads(audit_path.read_bytes())
    protected_paths = [ROM_PATH, audit_path, Path(__file__),
        *[ROOT/'tools/research/gbc'/name for name in ('thps1_generic_remaining_audit.py',
            'thps1_generic_art_audit.py', 'make_thps1_generic_sprite_reference.py', 'thps1_sprites.py',
            'thps1_sprite_timeline.py', 'thps1_oam_runtime.py', 'thps12_audio_instruction_probe.py',
            'thps2_oam_composition.py')],
        *[ROOT/'tests/NeversoftMultitool.Tests/GoldenFiles'/name for name in
            ('GbcThps1GenericSprites.json', 'GbcThps1Textures.json', 'GbcThps2Textures.json')],
        *[ROOT/'TestOutput/gbc-integration'/name for name in ('GbcThps1Textures.json', 'GbcThps2Textures.json')]]
    protected = [file_info(path) for path in protected_paths]
    rom = ROM_PATH.read_bytes()
    assert sha(rom) == SHA256
    candidate = audit['candidate']
    initializer = next(row for row in audit['templates'] if row['index'] == 2)
    raw = bytes.fromhex(initializer['sourceHex'])
    at = candidate['selectedObjects'][0]
    cpu = TimelineCpu(rom)
    cpu.mem[0xC000:0xE000] = bytes((i*37+19)&255 for i in range(8192))
    cpu.mem[0xC021] = 5
    cpu.set_pair(0, 0x3058)
    cpu.set_pair(1, 0xBEEF)
    cpu.set_pair(2, at)
    cpu.r[7] = 2
    cpu.f = 0x10
    before, init_call = run(cpu, 0x3179, 5)
    obj = initialized(before[at:at+35], raw, 0x30, 0x58)
    expected = bytearray(before[0xC000:0xE000])
    expected[at-0xC000:at-0xC000+35] = obj
    assert cpu.mem[0xC000:0xE000] == expected and cpu.pair(2) == at and cpu.pair(1) == 0xBEEF
    init_call.update(selector=2, objectAddress=at, beforeObjectHex=before[at:at+35].hex(),
                     afterObjectHex=bytes(obj).hex(), independentObjectHex=obj.hex())
    direct_object = bytes(obj)
    creator_calls = []
    for entry, end, displacement in ((0x512D, 0x5147, 8), (0x5F10, 0x5F2A, 248)):
        for owner in range(4):
            cpu = TimelineCpu(rom)
            cpu.mem[0xC000:0xE000] = bytes((i*41+owner*23+entry)&255 for i in range(8192))
            cpu.mem[0xC021] = 5
            cpu.mem[0xC31C] = owner
            cpu.bank = 5
            cpu.mem[0x4000:0x8000] = rom[5*16384:6*16384]
            cpu.sp = 0xFFE0
            cpu.pc = entry
            cpu.set_pair(0, 0xC25E)
            cpu.set_pair(1, 0xBEEF)
            cpu.set_pair(2, 0xC777)
            cpu.r[7] = 0x63
            cpu.f = 0x10
            before = bytes(cpu.mem)
            before_registers = cpu_registers(cpu)
            cpu.source_writes.clear()
            while cpu.pc != end:
                assert cpu.executed < 1000
                assert entry <= cpu.pc < end or 0x603A <= cpu.pc < 0x604B or 0x3179 <= cpu.pc < 0x31D0 or cpu.pc in (8, 11, 14, 24, 27)
                cpu.step()
            address = candidate['selectedObjects'][owner]
            obj = initialized(before[address:address+35], raw, 0, 0)
            obj[29] = owner*2
            obj[31] = displacement
            expected = bytearray(before[0xC000:0xE000])
            expected[address-0xC000:address-0xC000+35] = obj
            assert cpu.mem[0xC000:0xE000] == expected
            assert cpu.bank == 5 and cpu.sp == 0xFFE0 and cpu.pair(2) == address+31 and cpu.pair(1) == 29
            creator_calls.append(dict(entry=entry, end=end, bank=5, ownerId=owner, objectAddress=address,
                displacement=displacement, beforeRegisters=before_registers, afterRegisters=cpu_registers(cpu),
                beforeObjectHex=before[address:address+35].hex(), afterObjectHex=bytes(cpu.mem[address:address+35]).hex(),
                independentObjectHex=obj.hex(), beforeWramSha256=sha(before[0xC000:0xE000]),
                afterWramSha256=sha(bytes(cpu.mem[0xC000:0xE000])), orderedWrites=cpu.source_writes,
                originalInstructions=cpu.executed, instructionPcs=cpu.instruction_pcs,
                policy='Exact straight-line source fragment plus original nested calls, entered with an explicit bounded owner ID; stops before the following controller instruction. No invented caller return or full task reachability.'))

    frame = candidate['frame']
    left = min(piece['xOffset'] for piece in frame['pieces'])
    top = min(piece['yOffset'] for piece in frame['pieces'])
    width = max(piece['xOffset']+8 for piece in frame['pieces'])-left
    height = max(piece['yOffset']+16 for piece in frame['pieces'])-top
    assert (left, top, width, height) == (-8, -8, 16, 16)
    obj = bytearray(direct_object)
    assert obj[0] & 64 and obj[3:5] == bytes([6, 0])
    obj[7] = 16-top
    obj[10] = 8-left
    cpu = OamCpu(rom)
    cpu.mem[0xC000:0xE000] = bytes((i*29+41)&255 for i in range(8192))
    cpu.mem[at:at+35] = obj
    cpu.mem[0xC021] = 2
    stale = bytearray((i*17+7)&255 for i in range(160))
    for i in range(0, 160, 4):
        stale[i] = 0xF0
    cpu.mem[0xDE00:0xDEA0] = stale
    cpu.mem[0xFFFA:0xFFFF] = bytes.fromhex('2841526374')
    cpu.set_pair(2, at)
    cpu.set_pair(1, 0xDE00)
    cpu.set_pair(0, 0x1234)
    before, oam_call = run(cpu, 0x40DB, 2)
    pieces, selected = assemble(rom, bytes(obj))
    emitted = b''.join(pieces)
    expected = bytearray(before[0xC000:0xE000])
    expected[0x1E00:0x1E00+len(emitted)] = emitted
    assert selected['selector'] == 6 and len(pieces) == 2 and len(emitted) == 8
    assert cpu.mem[0xC000:0xE000] == expected and cpu.mem[at:at+35] == obj
    scratch = bytes([38, obj[7], obj[10], 0x30, 6])
    assert cpu.mem[0xFFFA:0xFFFF] == scratch and cpu.pair(1) == 0xDE08 and cpu.pair(2) == at
    original_oam = bytes(cpu.mem[0xDE00:0xDEA0])
    assert original_oam[8:] == stale[8:]
    oam_call.update(group=0, frameIndex=6, objectAddress=at, objectHex=obj.hex(),
        initialCapacity=40, returnedCapacity=38, beforeOamHex=stale.hex(), originalOamHex=original_oam.hex(),
        independentEmittedHex=emitted.hex(), afterScratchHex=scratch.hex())
    oam = bytearray(160)
    for i in range(0, 160, 4):
        oam[i] = 0xF0
    oam[:8] = emitted
    vram = bytearray(16384)
    vram[0x480:0x4C0] = rom[0x44180:0x441C0]
    palette = bytearray(64)
    raw_palette = rom[0x11911:0x11919]
    effective_palette = b''.join(struct.pack('<H', word | ((word >> 8) & 2)) for word, in struct.iter_unpack('<H', raw_palette))
    palette[48:56] = effective_palette
    plane, _, candidates = compose(oam, vram, palette)
    assert max(map(len, candidates)) == 2
    rgba = b''.join(plane[y*640:y*640+width*4] for y in range(height))
    sources = []
    for row in audit['sources']:
        if row['role'].startswith('template'):
            continue
        sources.append(row)
    for role, bank, address, size in [('cgbObjectHelper', 2, 0x40DB, 0x94),
        ('mapperSelectAndScratch', 0, 8, 7), ('mapperSelectOnly', 0, 24, 4)]:
        row = source(rom, bank, address, size)
        row.update(role=role, sourceHex=rom[row['romOffset']:row['romEndExclusive']].hex())
        sources.append(row)
    for context in candidate['setupContexts']:
        row = source(rom, 0, 0x223E+28*context['level'], 28)
        row.update(role=f'level{context["level"]}SetupScript', sourceHex=rom[row['romOffset']:row['romEndExclusive']].hex())
        sources.append(row)
    for info in protected:
        assert file_info(Path(info['path'])) == info
    report = dict(schemaVersion=1, romSha256=SHA256, provenance=dict(policy=__doc__, inputs=protected),
        sources=sources, initializer=initializer, initializerCall=init_call, creatorCalls=creator_calls,
        setupContexts=candidate['setupContexts'], frames=[dict(group=0, frameIndex=6, initializerIndex=2,
            frameBase=6, frameOffset=0, tileAddend=0x30, paletteAddend=6, record=frame,
            sourceBounds=dict(left=left, top=top, width=width, height=height),
            sourceAnchor=dict(x=-left, y=-top), objectAnchor=dict(x=8-left, y=16-top),
            normalizedOamHex=oam.hex(), nativeObservationCount=0)], originalCalls=[oam_call],
        tileUploadHex=bytes(vram[0x480:0x4C0]).hex(), tileUploadPolicy='Only the complete64 source-owned bytes needed by frame6; transfer4 complete448-byte descriptor/upload retained separately.',
        rawPaletteHex=raw_palette.hex(), effectivePaletteHex=effective_palette.hex(), paletteHex=palette.hex(),
        palettePolicy='Fixed palette6 in slot6 of an explicit64-byte projection; unreferenced slots zero. Live palette effects remain external.',
        rasters=[dict(group=0, frameIndex=6, width=width, height=height, rgbaSha256=sha(rgba),
            opaquePixels=sum(rgba[i] != 0 for i in range(3, len(rgba), 4)), nativeObservationCount=0)],
        totals=dict(frames=1, rasters=1, rgbaPixels=256, opaquePixels=sum(rgba[i] != 0 for i in range(3, len(rgba), 4)),
            sourcePieces=2, originalCalls=10, originalInitializerCalls=1, originalCreatorFragments=8,
            originalOamCalls=1, originalInstructions=init_call['originalInstructions']+oam_call['originalInstructions']+sum(row['originalInstructions'] for row in creator_calls),
            sourceLevelBindings=5, nativeCalls=0, nativeFramebuffers=0))
    raw_report = (json.dumps(report, indent=2)+'\n').encode('utf-8')
    output.mkdir(parents=True)
    (output/'.keep').touch()
    (output/'proof.json').write_bytes(raw_report)
    (output/'GbcThps1Template2Sprites.json').write_bytes(raw_report)
    print(json.dumps(dict(passed=True, bytes=len(raw_report), sha256=sha(raw_report), **report['totals'])))


if __name__ == '__main__':
    main()

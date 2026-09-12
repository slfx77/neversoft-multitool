"""Original initializer/OAM proof for the four source-bound THPS1 template4 frames.

Consumes the separate retained-input audit, executes five bounded original
calls, and computes four independent normalized asset rasters. No emulator,
compiled program, full census or existing fixture is run or changed.
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path

from thps1_generic_art_audit import file_info
from thps1_sprites import ROOT, ROM_PATH, SHA256, sha, source, assemble
from thps1_sprite_timeline import TimelineCpu, cpu_registers
from thps1_oam_runtime import OamCpu
from thps2_oam_composition import compose


def run(cpu, entry, bank):
    cpu.pc = entry
    cpu.bank = bank
    cpu.mem[0x4000:0x8000] = cpu.rom[bank*16384:(bank+1)*16384]
    cpu.sp = 0xFFE0
    cpu.push(0x3FFF)
    cpu.source_writes.clear()
    before_registers = cpu_registers(cpu)
    before = bytes(cpu.mem)
    while cpu.pc != 0x3FFF:
        assert cpu.executed < 4000
        assert cpu.pc in range(entry, 0x31D0 if entry == 0x3179 else 0x416F) or cpu.pc in (8, 11, 14, 24, 27)
        cpu.step()
    assert cpu.sp == 0xFFE0 and cpu.bank == bank
    return before, dict(entry=entry, beforeRegisters=before_registers, afterRegisters=cpu_registers(cpu),
        originalInstructions=cpu.executed, instructionPcs=cpu.instruction_pcs,
        orderedWrites=cpu.source_writes, beforeWramSha256=sha(before[0xC000:0xE000]),
        afterWramSha256=sha(bytes(cpu.mem[0xC000:0xE000])),
        returnPolicy='Direct bounded call with declared synthetic return3FFF atFFDE; no source caller or timing is inferred.')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, default=ROOT / 'TestOutput/gbc-thps1-generic-sprite-proof-02')
    parser.add_argument('--golden', type=Path, default=ROOT / 'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps1GenericSprites.json')
    args = parser.parse_args()
    assert args.output.resolve().is_relative_to(ROOT / 'TestOutput')
    assert not args.output.exists() and not args.golden.exists()
    audit_path = ROOT / 'TestOutput/gbc-thps1-generic-art-audit-02/audit.json'
    assert sha(audit_path.read_bytes()) == 'd85ccbdfd06a68b14fc6510ba03146091d574c50562fcfd64a2d475e1ce9e21c'
    audit = json.loads(audit_path.read_bytes())
    protected = [file_info(path) for path in [ROM_PATH, audit_path, Path(__file__),
        *[ROOT / 'tools/research/gbc' / name for name in ('thps1_generic_art_audit.py', 'thps1_sprites.py',
        'thps1_sprite_timeline.py', 'thps1_oam_runtime.py', 'thps12_audio_instruction_probe.py', 'thps2_oam_composition.py')]]]
    rom = ROM_PATH.read_bytes()
    assert sha(rom) == SHA256
    initializer = bytes.fromhex(audit['initializer']['hex'])
    at = 0xCA53
    cpu = TimelineCpu(rom)
    cpu.mem[0xC000:0xE000] = bytes((i*37+19)&255 for i in range(8192))
    cpu.mem[0xC021] = 5
    cpu.set_pair(0, 0x3058)
    cpu.set_pair(1, 0xBEEF)
    cpu.set_pair(2, at)
    cpu.r[7] = 4
    cpu.f = 0x10
    before, init_call = run(cpu, 0x3179, 5)
    expected = bytearray(before[0xC000:0xE000])
    obj = bytearray(expected[at-0xC000:at-0xC000+35])
    obj[:5] = initializer[:5]
    obj[5:7] = bytes(2);obj[7] = 0x30;obj[8:10] = bytes(2);obj[10] = 0x58
    obj[11] = initializer[5];obj[12] = 0;obj[13:16] = initializer[6:9]
    obj[23:25] = initializer[9:11];obj[30:34] = bytes(4)
    expected[at-0xC000:at-0xC000+35] = obj
    assert bytes(cpu.mem[0xC000:0xE000]) == expected
    assert cpu.pair(2) == at and cpu.pair(1) == 0xBEEF
    init_call.update(objectAddress=at, selector=4, beforeObjectHex=before[at:at+35].hex(),
        afterObjectHex=bytes(cpu.mem[at:at+35]).hex(), independentObjectHex=obj.hex())
    original_initializer = bytes(cpu.mem[at:at+35])
    palette = bytearray(64)
    palette[56:64] = bytes.fromhex(audit['palette7EffectiveHex'])
    vram = bytearray(16384)
    vram[0x4C0:0x600] = bytes.fromhex(audit['tileArtwork']['sourceHex'])
    sources = {}

    def keep(role, src):
        key = (src['romOffset'], src['bytes'])
        if key not in sources:
            sources[key] = {k: v for k, v in src.items() if k != 'role'}
            sources[key]['sourceHex'] = rom[src['romOffset']:src['romEndExclusive']].hex()
            sources[key]['roles'] = []
        if role not in sources[key]['roles']:sources[key]['roles'].append(role)

    for src in audit['sources']:keep(src['role'], src)
    keep('mapperSelectAndScratch', source(rom, 0, 8, 7))
    keep('mapperSelectOnly', source(rom, 0, 24, 4))
    calls, rasters, frames = [], [], []
    for frame in audit['frames']:
        index = frame['frameIndex'];bounds = frame['sourceBounds']
        keep(f'frame{index}Pointer', frame['framePointer'])
        keep(f'frame{index}Pieces', frame['pieceSource'])
        # Source script13 toggles visibility before these four draws. These
        # independent calls request each source frame; they do not run its waits.
        obj = bytearray(original_initializer)
        obj[0] |= 64;obj[4] = index-7
        obj[7] = 16-bounds['top'];obj[10] = 8-bounds['left']
        cpu = OamCpu(rom)
        cpu.mem[0xC000:0xE000] = bytes((i*29+41)&255 for i in range(8192))
        cpu.mem[at:at+35] = obj
        cpu.mem[0xC021] = 2
        initial_oam = bytearray((i*17+7)&255 for i in range(160))
        for i in range(0, 160, 4):initial_oam[i] = 0xF0
        cpu.mem[0xDE00:0xDEA0] = initial_oam
        cpu.mem[0xFFFA:0xFFFF] = bytes.fromhex('2841526374')
        cpu.set_pair(2, at);cpu.set_pair(1, 0xDE00);cpu.set_pair(0, 0x1234)
        before, call = run(cpu, 0x40DB, 2)
        pieces, _ = assemble(rom, bytes(obj))
        independent = b''.join(pieces)
        expected = bytearray(before[0xC000:0xE000])
        expected[0x1E00:0x1E00+len(independent)] = independent
        assert bytes(cpu.mem[0xC000:0xE000]) == expected
        assert bytes(cpu.mem[at:at+35]) == obj
        assert cpu.mem[0xFFFA] == 40-len(pieces)
        assert cpu.pair(1) == 0xDE00+len(independent) and cpu.pair(2) == at
        expected_scratch = bytes((40-len(pieces), obj[7], obj[10], obj[13], obj[2]))
        assert cpu.mem[0xFFFA:0xFFFF] == expected_scratch
        oam = bytes(cpu.mem[0xDE00:0xDEA0])
        assert oam[len(independent):] == initial_oam[len(independent):]
        call.update(group=0, frameIndex=index, objectAddress=at, objectHex=obj.hex(),
            cursor=0xDE00, initialCapacity=40, returnedCapacity=cpu.mem[0xFFFA],
            beforeOamHex=initial_oam.hex(), originalOamHex=oam.hex(), afterScratchHex=expected_scratch.hex(),
            independentEmittedHex=independent.hex())
        calls.append(call)
        normalized_oam = bytearray(160)
        for i in range(0, 160, 4):normalized_oam[i] = 0xF0
        normalized_oam[:len(independent)] = oam[:len(independent)]
        plane, _, selected = compose(normalized_oam, vram, palette)
        width, height = bounds['width'], bounds['height']
        rgba = b''.join(plane[y*160*4:y*160*4+width*4] for y in range(height))
        assert max(map(len, selected)) == len(pieces) <= 4
        rasters.append(dict(group=0, frameIndex=index, width=width, height=height, rgbaSha256=sha(rgba),
            opaquePixels=sum(rgba[i] != 0 for i in range(3, len(rgba), 4)),
            nativeObservationCount=frame['nativeObservationCount'],
            pixelProvenance='Independent source-derived asset raster; retained observations apply only to frame8.'))
        frames.append(dict(frame, normalizedOamHex=normalized_oam.hex()))
    assert len(calls) == 4 and sum(r['width']*r['height'] for r in rasters) == 1280
    for info in protected:assert info == file_info(Path(info['path']))
    report = dict(schemaVersion=1, romSha256=SHA256,
        provenance=dict(inputs=protected, policy=__doc__), sources=list(sources.values()),
        initializer=audit['initializer'], initializerCall=init_call, frameProgram=audit['frameProgram'],
        setupContexts=audit['setupContexts'], tileTransfer=audit['tileTransfer'], tileArtwork=audit['tileArtwork'],
        palette7RawHex=audit['palette7RawHex'], palette7EffectiveHex=audit['palette7EffectiveHex'],
        palettePolicy=audit['palettePolicy'], frames=frames, originalCalls=calls, rasters=rasters,
        retainedCaptures=audit['retainedCaptures'],
        previewPolicy='Full signed piece bounds, native OAM object anchor(8-left,16-top), fixed palette7, transparent color0. No live game position, controller timing or inherited VRAM is synthesized.',
        totals=dict(frames=4, rasters=4, sourcePieces=10, originalCalls=5,
            originalInstructions=init_call['originalInstructions']+sum(c['originalInstructions'] for c in calls),
            rgbaPixels=1280, opaquePixels=sum(r['opaquePixels'] for r in rasters),
            retainedNativeContexts=6, retainedNativeOpaquePixels=984, nativeCallBoundaries=0))
    raw = (json.dumps(report, indent=2)+'\n').encode('utf-8')
    args.output.mkdir(parents=True)
    (args.output / '.keep').touch()
    (args.output / 'proof.json').write_bytes(raw)
    with args.golden.open('xb') as stream:stream.write(raw)
    print(json.dumps(dict(passed=True, bytes=len(raw), sha256=sha(raw), **report['totals'])))


if __name__ == '__main__':main()

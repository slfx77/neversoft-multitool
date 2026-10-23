#!/usr/bin/env python3
"""Independent source rasters/ranges plus direct native THPS1 initial-state expectations."""
import argparse
import csv
import json
from pathlib import Path
from gbc_sample_paths import build_dir
import struct

from extract_bizhawk_state import read_fields
from thps1_levels import ROOT, SHA256, inspect, sha
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import gbc_rom  # noqa: E402


def main():
    ap=argparse.ArgumentParser(description=__doc__)
    ap.add_argument('--rom',type=Path)
    ap.add_argument('--output',type=Path,default=ROOT/'tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps1Levels.json')
    args=ap.parse_args()
    args.rom = args.rom or gbc_rom("Tony Hawk's Pro Skater (2000-3, GBC - Final)")
    rom=args.rom.read_bytes()
    assert sha(rom)==SHA256
    levels=inspect(rom,ROOT/'TestOutput/gbc-thps1-levels')
    native=[]
    for index in range(5):
        folder=ROOT/f'TestOutput/gbc-bizhawk/thps1-level-selector-{index:02d}'
        run=json.loads((folder/'run.json').read_text())
        assert run['probeCompleted'] and run['originalsUnchanged'] and run['interventionAppliedExactlyOnce']
        with (folder/'level-trace.tsv').open() as stream:
            row=next(row for row in csv.DictReader(stream,delimiter='\t') if row['phase']=='initial-loader')
        stem=folder/f'watch_000001_frame_{int(row["frame"]):06d}'
        wram=Path(str(stem)+'_wram.bin').read_bytes()
        _,fields=read_fields(folder/'frame_002700.State')
        palette=fields['p_->cpu/mem_/lcd_/bgpData_']
        assert wram[0x446]==index and len(palette)==64
        native.append(dict(levelIndex=index,capture=stem.relative_to(ROOT).as_posix(),
            cameraX=struct.unpack_from('<H',wram,0x1fd)[0],cameraY=struct.unpack_from('<H',wram,0x1f7)[0],
            descriptorHex=wram[0x1db:0x1e3].hex(),wramTilesHex=wram[0x1000:0x1400].hex(),
            wramAttributesHex=wram[0x1400:0x1800].hex(),effectivePaletteHex=palette.hex(),
            wramSha256=sha(wram),paletteStateSha256=sha((folder/'frame_002700.State').read_bytes())))
    report=dict(schemaVersion=1,sourceSha256=SHA256,
        expectationPolicy='Full raster/range expectations from independent Python source expansion; native initial WRAM and BG palette bytes copied directly from isolated captures; no C# model generates expected data',
        levels=levels,nativeInitial=native)
    args.output.parent.mkdir(parents=True,exist_ok=True)
    args.output.write_text(json.dumps(report,indent=2)+'\n')
    print(json.dumps(dict(levels=5,pixels=sum(row['width']*row['height'] for row in levels),
                         chunks=sum(len(row['chunks']) for row in levels),output=str(args.output))))


if __name__=='__main__':
    main()

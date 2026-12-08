"""Private, bounded native fixed-bank audio wrapper and both-driver capture; no interventions."""
from __future__ import annotations

import argparse
import csv
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import time

from run_bizhawk_probe import lua_string, sha
from thps3_audio import DEFAULT_ROM, SHA, gbc_disasm, read


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--rom',type=Path,default=DEFAULT_ROM)
    parser.add_argument('--output',type=Path,required=True)
    parser.add_argument('--window',action='append',help='Inclusive start:exclusive end, within frames 0..3600; repeat for separated windows')
    args=parser.parse_args()
    windows=[]
    for value in args.window or ('1200:1260','2400:2460','3000:3240'):
        try:start,end=map(int,value.split(':'))
        except ValueError:parser.error('Each --window must be start:end')
        if not 0<=start<end<=3600:parser.error('Window must satisfy 0 <= start < end <= 3600')
        if windows and start<windows[-1][1]:parser.error('Windows must be ordered and nonoverlapping')
        windows.append([start,end])
    rom=args.rom.resolve(strict=True);output=args.output.resolve()
    if sha(rom)!=SHA:parser.error('Requires the verified THPS3 cartridge')
    command=[sys.executable,'-B',str(Path(__file__).with_name('run_bizhawk_probe.py')),str(rom),
        '--output',str(output),'--frames','3600','--capture-every','3600','--prepare-only']
    presses=('1200:Start:8','1500:A:8','1800:A:8','2100:A:8','2400:A:8','3000:Left:600')
    for press in presses:command.extend(('--press',press))
    subprocess.run(command,check=True)
    (output/'.keep').write_text('Retain bounded native wrapper evidence while conclusions are being promoted.\n',encoding='ascii')
    raw=rom.read_bytes();sites=[]
    for bank,start,end in ((0,0x095E,0x0A0D),(0,0x2196,0x227A),(0,0x2284,0x233B),(0x3D,0x4000,0x47BA),(0x3F,0x4000,0x48F1)):
        cursor=start if bank==0 else bank*16384+start-0x4000
        last=cursor+end-start
        while cursor<last:
            ins=gbc_disasm.decode(raw,cursor);opcode=raw[cursor]
            if opcode in (0xE0,0xE2,0x12,0x77,0xEA):
                sites.append(dict(bank=bank,address=cursor if bank==0 else cursor-bank*16384+0x4000,
                    opcode=opcode,literal=raw[cursor+1] if opcode==0xE0 else int.from_bytes(raw[cursor+1:cursor+3],'little') if opcode==0xEA else 0,
                    sourceHex=raw[cursor:cursor+ins.size].hex()))
            cursor+=ins.size
    config=output/'probe-config.lua'
    previous=config.read_text()
    assert previous.count('return {')==1
    additions='windows={%s},maximum_drains=240,fingerprints={[61]=%s,[63]=%s},timer_fingerprint=%s,write_sites={%s},\n' % (
        ','.join('{%d,%d}' % tuple(window) for window in windows),
        lua_string(read(raw,0x3D,0x4000,16).hex()),lua_string(read(raw,0x3F,0x4000,16).hex()),lua_string(raw[0x095E:0x096E].hex()),
        ','.join('{bank=%d,address=%d,opcode=%d,literal=%d,source_hex=%s}' %
            (s['bank'],s['address'],s['opcode'],s['literal'],lua_string(s['sourceHex'])) for s in sites))
    config.write_text(previous.replace('return {','return {\n'+additions),encoding='ascii')
    helper=Path(__file__).with_name('bizhawk_thps3_audio_wrapper_probe.lua')
    probe=output/'probe.lua';shutil.copyfile(helper,probe)
    path=output/'run.json';manifest=json.loads(path.read_text())
    protected={p:dict(bytes=Path(p).stat().st_size,mtimeNs=Path(p).stat().st_mtime_ns,sha256=h)
        for p,h in manifest['originalHashes'].items()}
    manifest.update(probeGenerator=dict(path=str(Path(__file__).resolve()),sha256=sha(Path(__file__))),
        probeSource=dict(path=str(helper.resolve()),sha256=sha(helper)),generatedProbeSha256=sha(probe),
        scope='Read-only original gameplay, full154-byte fixed-wrapper/both-driver operation boundaries with nested timer/register/interrupt observations; no state or selector interventions and no inferred clock.',
        audioRegisterWriteSites=sites,audioCaptureBounds=dict(windows=windows,lastFrame=3600,drains=240,operations=8192,writes=65536,events=160000),
        protectedOriginalIdentities=protected)
    startup=subprocess.STARTUPINFO();startup.dwFlags|=subprocess.STARTF_USESHOWWINDOW;startup.wShowWindow=subprocess.SW_HIDE
    started=time.monotonic()
    with (output/'stdout.txt').open('wb') as stdout,(output/'stderr.txt').open('wb') as stderr:
        process=subprocess.Popen(manifest['command'],cwd=output/'runtime',
            env=dict(os.environ,NM_GBC_PROBE_CONFIG=str(config)),startupinfo=startup,
            creationflags=subprocess.CREATE_NO_WINDOW,stdout=stdout,stderr=stderr)
        manifest.update(status='running',pid=process.pid);path.write_text(json.dumps(manifest,indent=2)+'\n')
        try:manifest.update(status='exited',exitCode=process.wait(timeout=240))
        except subprocess.TimeoutExpired:
            process.kill();process.wait();manifest.update(status='timeout',exitCode=process.returncode)
    log=(output/'probe.txt').read_text() if (output/'probe.txt').exists() else ''
    rows=[]
    if (output/'states.tsv').exists():
        with (output/'states.tsv').open(newline='') as stream:rows=list(csv.DictReader(stream,delimiter='\t'))
    before={r['operation'] for r in rows if r['kind']=='before'}
    after={r['operation'] for r in rows if r['kind']=='after'}
    unchanged=all(Path(p).stat().st_size==v['bytes'] and Path(p).stat().st_mtime_ns==v['mtimeNs'] and sha(Path(p))==v['sha256']
        for p,v in protected.items())
    manifest.update(elapsedSeconds=round(time.monotonic()-started,3),probeCompleted='complete frame=' in log,
        originalsUnchanged=unchanged,pairedOperations=len(before&after),allOperationsPaired=before==after,
        completeDrains=sum(r['kind']=='after' and r['phase']=='Drain' for r in rows),interventionValid=manifest['intervention'] is None)
    path.write_text(json.dumps(manifest,indent=2)+'\n')
    print(json.dumps({k:manifest[k] for k in ('status','probeCompleted','originalsUnchanged','pairedOperations','allOperationsPaired','completeDrains')}))
    if manifest['status']!='exited' or manifest['exitCode']!=0 or not manifest['probeCompleted'] or not unchanged or before!=after or manifest['completeDrains']!=240:
        raise SystemExit(1)


if __name__=='__main__':main()

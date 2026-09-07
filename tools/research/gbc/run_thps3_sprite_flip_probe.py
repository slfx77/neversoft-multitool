"""Bounded private native THPS3 sprite flips at the original assembler entry."""
import argparse
import csv
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import time

from run_bizhawk_probe import sha
from thps3_static_census import SHA


def audit_intervention(output, manifest):
    intervention=manifest['intervention']
    assert intervention['kind']=='nativeSpriteOrientationInput'
    assert intervention['assemblerAddress']==0x1898 and intervention['objectAddress']==0xD5C8
    assert intervention['bitMask']==0x60 and intervention['value'] in (64,96)
    assert (intervention['firstFrame'],intervention['lastFrameExclusive'])==(2700,2760)
    assert sha(output/'probe.lua')==manifest['generatedProbeSha256']
    with (output/'trace.tsv').open(newline='') as stream:
        rows=list(csv.DictReader(stream,delimiter='\t'))
    targets=[row for row in rows if int(row['H'],16)*256+int(row['L'],16)==0xD5C8]
    entries=re.findall(r'sprite-flip frame=(\d+) address=D5C8 before=([0-9A-F]{2}) after=([0-9A-F]{2})',
        (output/'probe.txt').read_text())
    assert len(entries)==len(targets) and 0<len(entries)<=60
    for row,(frame,before,after) in zip(targets,entries):
        assert int(row['PC'],16)==0x1898 and int(row['registered_address'],16)==0x1898
        assert int(row['frame'])==int(frame) and 2700<=int(frame)<2760
        assert int(after,16)==int(before,16)&~0x60|intervention['value']
    return dict(applications=len(entries),targetCallbacks=len(targets),
        firstFrame=int(entries[0][0]),lastFrame=int(entries[-1][0]),orientationBits=intervention['value'])


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('rom',type=Path)
    parser.add_argument('--output',type=Path,required=True)
    parser.add_argument('--flip',type=int,choices=(64,96),required=True)
    args=parser.parse_args()
    rom=args.rom.resolve(strict=True)
    if sha(rom)!=SHA:parser.error('Requires verified THPS3 cartridge')
    output=args.output.resolve()
    command=[sys.executable,'-B',str(Path(__file__).with_name('run_bizhawk_probe.py')),str(rom),
        '--output',str(output),'--frames','2760','--capture-every','60',
        '--watch','execute:0x1898','--trace-start','2700','--trace-end','2760','--max-hits','180','--prepare-only']
    for press in ('1200:Start:8','1500:A:8','1800:A:8','2100:A:8','2400:A:8'):
        command.extend(('--press',press))
    subprocess.run(command,check=True)
    probe=output/'probe.lua'
    source=probe.read_text()
    point='  hits = hits + 1\n'
    assert source.count(point)==1
    injected='''  local address=emu.getregister("H")*256+emu.getregister("L")
  if address==0xD5C8 then
    assert(memory.read_u8(address+12,"System Bus")==0,"unexpected skater group")
    local before=memory.read_u8(address,"System Bus")
    local after=before-math.floor(before/32)%%4*32+%d
    memory.write_u8(address,after,"System Bus")
    assert(memory.read_u8(address,"System Bus")==after)
    write_log(string.format("sprite-flip frame=%%d address=D5C8 before=%%02X after=%%02X",emu.framecount(),before,after))
  end
''' % args.flip
    probe.write_text(source.replace(point,point+injected),encoding='ascii')
    path=output/'run.json';manifest=json.loads(path.read_text())
    manifest['probeGenerator']=dict(path=str(Path(__file__).resolve()),sha256=sha(Path(__file__)))
    manifest['generatedProbeSha256']=sha(probe)
    manifest['intervention']=dict(kind='nativeSpriteOrientationInput',assemblerAddress=0x1898,
        objectAddress=0xD5C8,bitMask=0x60,value=args.flip,firstFrame=2700,lastFrameExclusive=2760,
        purpose='Only object orientation bits change before original assembler; source art, coordinates, ROM, PC, SP and palettes retain native values')
    startup=subprocess.STARTUPINFO();startup.dwFlags|=subprocess.STARTF_USESHOWWINDOW;startup.wShowWindow=subprocess.SW_HIDE
    started=time.monotonic()
    with (output/'stdout.txt').open('wb') as stdout,(output/'stderr.txt').open('wb') as stderr:
        process=subprocess.Popen(manifest['command'],cwd=output/'runtime',
            env=dict(os.environ,NM_GBC_PROBE_CONFIG=str(output/'probe-config.lua')),startupinfo=startup,
            creationflags=subprocess.CREATE_NO_WINDOW,stdout=stdout,stderr=stderr)
        manifest.update(status='running',pid=process.pid);path.write_text(json.dumps(manifest,indent=2)+'\n')
        try:
            code=process.wait(timeout=180);manifest.update(status='exited',exitCode=code)
        except subprocess.TimeoutExpired:
            process.kill();process.wait();manifest.update(status='timeout',exitCode=process.returncode)
    log=(output/'probe.txt').read_text() if (output/'probe.txt').exists() else ''
    manifest.update(elapsedSeconds=round(time.monotonic()-started,3),probeCompleted='complete frame=2760' in log,
        originalsUnchanged=all(sha(Path(p))==value for p,value in manifest['originalHashes'].items()),
        orientationApplications=log.count('sprite-flip '))
    if manifest['probeCompleted']:
        manifest['interventionAudit']=audit_intervention(output,manifest)
    path.write_text(json.dumps(manifest,indent=2)+'\n')
    print(json.dumps({k:manifest[k] for k in ('status','probeCompleted','originalsUnchanged','orientationApplications')}))
    if manifest['status']!='exited' or manifest['exitCode']!=0 or not manifest['probeCompleted'] or not manifest['originalsUnchanged'] or not manifest.get('interventionAudit'):
        raise SystemExit(1)


if __name__=='__main__':main()

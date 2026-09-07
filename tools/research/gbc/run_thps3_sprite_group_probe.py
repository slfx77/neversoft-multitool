"""Private bounded source-group input at the original THPS3 artwork consumer."""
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


def audit_intervention(output,manifest):
    intervention=manifest['intervention']
    assert intervention['kind']=='nativeSpriteGroupInput'
    assert intervention['consumerAddress']==0x1B5C and intervention['objectAddress']==0xD5C8
    assert intervention['group'] in (1,3,4) and intervention['sourceFrame']==0
    assert sha(output/'probe.lua')==manifest['generatedProbeSha256']
    with (output/'trace.tsv').open(newline='') as stream:
        targets=[row for row in csv.DictReader(stream,delimiter='\t')
            if int(row['H'],16)*256+int(row['L'],16)==0xD5C8]
    entries=re.findall(r'sprite-group frame=(\d+) before=([0-9A-F]{54}) after=([0-9A-F]{54})',
        (output/'probe.txt').read_text())
    assert 0<len(entries)==len(targets)<=60
    for row,(frame,before,after) in zip(targets,entries):
        assert int(row['PC'],16)==0x1B5C and int(row['registered_address'],16)==0x1B5C
        assert int(row['frame'])==int(frame) and 2700<=int(frame)<2760
        expected=bytearray.fromhex(before);expected[0]&=~8
        expected[10:13]=bytes((0,0,intervention['group']))
        assert bytes.fromhex(after)==expected
    return dict(applications=len(entries),targetCallbacks=len(targets),group=intervention['group'],sourceFrame=0)


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('rom',type=Path);parser.add_argument('--output',type=Path,required=True)
    parser.add_argument('--group',type=int,choices=(1,3,4),required=True)
    args=parser.parse_args();rom=args.rom.resolve(strict=True);output=args.output.resolve()
    if sha(rom)!=SHA:parser.error('Requires verified THPS3 cartridge')
    command=[sys.executable,'-B',str(Path(__file__).with_name('run_bizhawk_probe.py')),str(rom),
        '--output',str(output),'--frames','2760','--capture-every','60',
        '--watch','execute:0x1B5C','--trace-start','2700','--trace-end','2760','--max-hits','180','--prepare-only']
    for press in ('1200:Start:8','1500:A:8','1800:A:8','2100:A:8','2400:A:8'):command.extend(('--press',press))
    subprocess.run(command,check=True)
    probe=output/'probe.lua';source=probe.read_text();point='  hits = hits + 1\n'
    assert source.count(point)==1
    injected='''  local address=emu.getregister("H")*256+emu.getregister("L")
  if address==0xD5C8 then
    local function snapshot()
      local parts={}
      for n=0,26 do parts[#parts+1]=string.format("%%02X",memory.read_u8(address+n,"System Bus")) end
      return table.concat(parts)
    end
    local before=snapshot()
    local flags=memory.read_u8(address,"System Bus")
    memory.write_u8(address,flags-math.floor(flags/8)%%2*8,"System Bus")
    memory.write_u8(address+10,0,"System Bus")
    memory.write_u8(address+11,0,"System Bus")
    memory.write_u8(address+12,%d,"System Bus")
    write_log(string.format("sprite-group frame=%%d before=%%s after=%%s",emu.framecount(),before,snapshot()))
  end
''' % args.group
    probe.write_text(source.replace(point,point+injected),encoding='ascii')
    path=output/'run.json';manifest=json.loads(path.read_text())
    manifest['probeGenerator']=dict(path=str(Path(__file__).resolve()),sha256=sha(Path(__file__)))
    manifest['generatedProbeSha256']=sha(probe)
    manifest['intervention']=dict(kind='nativeSpriteGroupInput',consumerAddress=0x1B5C,
        objectAddress=0xD5C8,group=args.group,sourceFrame=0,firstFrame=2700,lastFrameExclusive=2760,
        purpose='Only source group/frame and player-palette flag input changed before original art/palette consumers; original coordinates, ROM, PC, SP and decoded art retained')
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
        originalsUnchanged=all(sha(Path(p))==value for p,value in manifest['originalHashes'].items()))
    if manifest['probeCompleted']:manifest['interventionAudit']=audit_intervention(output,manifest)
    path.write_text(json.dumps(manifest,indent=2)+'\n')
    print(json.dumps({k:manifest.get(k) for k in ('status','probeCompleted','originalsUnchanged','interventionAudit')}))
    if manifest['status']!='exited' or manifest['exitCode']!=0 or not manifest['probeCompleted'] or not manifest['originalsUnchanged'] or not manifest.get('interventionAudit'):
        raise SystemExit(1)


if __name__=='__main__':main()

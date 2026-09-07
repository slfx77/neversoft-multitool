"""Read-only private native observations of the THPS3 frame-sequence player."""
import argparse
import csv
import json
import os
from pathlib import Path
import subprocess
import sys
import time

from run_bizhawk_probe import sha
from thps3_static_census import SHA


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('rom',type=Path);parser.add_argument('--output',type=Path,required=True)
    args=parser.parse_args();rom=args.rom.resolve(strict=True);output=args.output.resolve()
    if sha(rom)!=SHA:parser.error('Requires verified THPS3 cartridge')
    command=[sys.executable,'-B',str(Path(__file__).with_name('run_bizhawk_probe.py')),str(rom),
        '--output',str(output),'--frames','3600','--capture-every','300',
        '--watch','execute:0x37BE','--trace-start','2700','--trace-end','3600','--max-hits','450','--prepare-only']
    for press in ('1200:Start:8','1500:A:8','1800:A:8','2100:A:8','2400:A:8',
            '2820:Right:240','2900:A:60','3140:Left:240','3380:B:120'):
        command.extend(('--press',press))
    subprocess.run(command,check=True)
    helper=Path(__file__).with_name('bizhawk_thps3_sprite_timeline_probe.lua')
    probe=output/'probe.lua';source=probe.read_text()
    for point in ('local function on_memory()','  hits = hits + 1\n','  write_log("complete frame='):
        assert source.count(point)==1
    source=source.replace('local function on_memory()',helper.read_text()+'\nlocal function on_memory()')
    source=source.replace('  hits = hits + 1\n','  hits = hits + 1\n  timeline_before()\n')
    source=source.replace('  write_log("complete frame=','  timeline_finish()\n  write_log("complete frame=')
    probe.write_text(source,encoding='ascii')
    path=output/'run.json';manifest=json.loads(path.read_text())
    manifest['probeGenerator']=dict(path=str(Path(__file__).resolve()),sha256=sha(Path(__file__)))
    manifest['pairedHelper']=dict(path=str(helper.resolve()),sha256=sha(helper))
    manifest['generatedProbeSha256']=sha(probe)
    manifest['scope']='Read-only before37BE/after3819,3837,384A object and8KiB bus observations; normal controller input, no state intervention'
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
    with (output/'sprite-timeline.tsv').open(newline='') as stream:rows=list(csv.DictReader(stream,delimiter='\t'))
    paired=len(rows)%2==0 and all(a['phase']=='before' and b['phase']=='after'
        and a['operation']==b['operation']==str(i+1) and a['object']==b['object']
        for i,(a,b) in enumerate(zip(rows[::2],rows[1::2])))
    manifest.update(elapsedSeconds=round(time.monotonic()-started,3),probeCompleted='complete frame=3600' in log,
        originalsUnchanged=all(sha(Path(p))==value for p,value in manifest['originalHashes'].items()),
        pairedOperations=len(rows)//2,allOperationsPaired=paired)
    path.write_text(json.dumps(manifest,indent=2)+'\n')
    print(json.dumps({k:manifest.get(k) for k in ('status','probeCompleted','originalsUnchanged','pairedOperations','allOperationsPaired')}))
    if manifest['status']!='exited' or manifest['exitCode']!=0 or not manifest['probeCompleted'] or not manifest['originalsUnchanged'] or not paired or not 1<=len(rows)//2<=450:
        raise SystemExit(1)


if __name__=='__main__':main()

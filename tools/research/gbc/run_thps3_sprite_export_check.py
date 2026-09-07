"""Run one actual THPS3 sprite CLI batch, preserving exact command and input hashes."""
from __future__ import annotations

import argparse
import json
from pathlib import Path
import subprocess
import time

from validate_thps3_sprite_export import ROOT, ROM_PATH, SHA, sha, verify


def main() -> None:
    ap=argparse.ArgumentParser(description=__doc__)
    ap.add_argument('--dll',type=Path,required=True);ap.add_argument('--output',type=Path,required=True)
    ap.add_argument('--record',type=Path,required=True);ap.add_argument('--context',type=int);ap.add_argument('--frame',type=int)
    args=ap.parse_args();dll=args.dll.resolve();output=args.output.resolve();record=args.record.resolve()
    assert output.is_relative_to(ROOT/'TestOutput') and record.is_relative_to(ROOT/'TestOutput')
    assert not record.is_relative_to(output)
    assert not output.exists() and not record.exists(), 'Output and run record must be fresh'
    assert args.frame is None or args.context is not None
    assert sha(ROM_PATH.read_bytes()) == SHA
    command=['dotnet',str(dll),'gbc-sprites',str(ROM_PATH),'-o',str(output)]
    if args.context is not None:command += ['--context',str(args.context)]
    if args.frame is not None:command += ['--frame',str(args.frame)]
    before=sha(dll.read_bytes());started=time.time()
    print(json.dumps(dict(command=command,applicationSha256=before,sourceSha256=SHA)),flush=True)
    result=subprocess.run(command,cwd=ROOT,capture_output=True,text=True,encoding='utf-8',errors='replace',check=False)
    run=dict(schemaVersion=1,command=command,cwd=str(ROOT),applicationSha256=before,sourceSha256=SHA,
             startedUtc=time.strftime('%Y-%m-%dT%H:%M:%SZ',time.gmtime(started)),seconds=time.time()-started,
             exitCode=result.returncode,stdout=result.stdout,stderr=result.stderr,
             verifierSha256=sha((ROOT/'tools/research/gbc/validate_thps3_sprite_export.py').read_bytes()))
    record.parent.mkdir(parents=True,exist_ok=True);record.write_text(json.dumps(run,indent=2)+'\n')
    assert result.returncode==0, result.stdout+'\n'+result.stderr
    assert sha(dll.read_bytes())==before and sha(ROM_PATH.read_bytes())==SHA
    report=verify(ROM_PATH,output,args.context,args.frame)
    report_path=record.with_name(record.stem+'-verification.json');assert not report_path.exists()
    report_path.write_text(json.dumps(report,indent=2)+'\n')
    run.update(passed=True,originalsUnchanged=True,verificationReport=str(report_path),verificationSha256=sha(report_path.read_bytes()))
    record.write_text(json.dumps(run,indent=2)+'\n')
    print(json.dumps(report['totals'],indent=2),flush=True)


if __name__=='__main__':main()

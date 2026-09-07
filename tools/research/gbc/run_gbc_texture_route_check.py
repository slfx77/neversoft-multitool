"""Run the actual Windows GBC Texture routes and preserve exact inputs/commands."""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import time

from validate_bitmap_texture_export import verify_combined

ROOT=Path(__file__).resolve().parents[3]
def sha(path):return hashlib.sha256(path.read_bytes()).hexdigest()


def main() -> None:
    ap=argparse.ArgumentParser(description=__doc__)
    for name in ('application','oracle','rom','reference','output','record'):
        ap.add_argument('--'+name,type=Path,required=True)
    ap.add_argument('--archive',type=Path);args=ap.parse_args()
    output=args.output.resolve();record=args.record.resolve()
    assert output.is_relative_to(ROOT/'TestOutput') and record.is_relative_to(ROOT/'TestOutput')
    assert not record.is_relative_to(output) and not output.exists() and not record.exists()
    inputs={name:getattr(args,name).resolve() for name in ('application','oracle','rom','reference')}
    if args.archive:inputs['archive']=args.archive.resolve()
    hashes={name:sha(path) for name,path in inputs.items()}
    command=['dotnet',str(inputs['oracle']),str(inputs['application']),str(inputs['rom']),str(output),str(inputs['reference'])]
    if args.archive:command.append(str(inputs['archive']))
    started=time.time();print(json.dumps(dict(command=command,inputSha256=hashes)),flush=True)
    result=subprocess.run(command,cwd=ROOT,capture_output=True,text=True,encoding='utf-8',errors='replace',check=False)
    run=dict(schemaVersion=1,command=command,cwd=str(ROOT),inputSha256=hashes,
             startedUtc=time.strftime('%Y-%m-%dT%H:%M:%SZ',time.gmtime(started)),seconds=time.time()-started,
             exitCode=result.returncode,stdout=result.stdout,stderr=result.stderr,
             verifierSha256=sha(ROOT/'tools/research/gbc/validate_bitmap_texture_export.py'))
    record.parent.mkdir(parents=True,exist_ok=True);record.write_text(json.dumps(run,indent=2)+'\n')
    assert result.returncode==0,result.stdout+'\n'+result.stderr
    assert {name:sha(path) for name,path in inputs.items()}==hashes
    report=json.loads((output/'ui-route-verification.json').read_bytes());assert report['passed']
    verified=verify_combined(output,report)
    verification=output/'png-verification.json';verification.write_text(json.dumps(verified,indent=2)+'\n')
    run.update(passed=True,originalsUnchanged=True,verificationReport=str(verification),verificationSha256=sha(verification))
    record.write_text(json.dumps(run,indent=2)+'\n')
    print(json.dumps({key:verified[key] for key in ('pngCount','pixels','routes')},indent=2),flush=True)


if __name__=='__main__':main()

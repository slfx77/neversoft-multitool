"""Decompile static representatives for every distinct placement-branch size."""
import hashlib
import argparse
import json
import pathlib
import subprocess
import zipfile
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402


def main():
    parser=argparse.ArgumentParser();parser.add_argument('--package-prefix',action='append',default=[]);args=parser.parse_args()
    rows=json.loads(pathlib.Path('output/mobile-pg-scene-loop-audit.json').read_text())['variants']
    census={r['package']:r for r in json.loads(pathlib.Path('output/mobile-pg-scene-census.json').read_text())['variants']}
    seen=set()
    for row in rows:
        key=row['placementInstructions'],row['mode'],row['sourceClass']
        if args.package_prefix:
            if not any(row['package'].startswith(prefix) for prefix in args.package_prefix):continue
        elif key in seen:continue
        seen.add(key);root=pathlib.Path('output/mobile-pg-scene-profile-research',row['package'][:12]);root.mkdir(exist_ok=True)
        name=row['sourceClass'];destination=root/name
        if not destination.with_suffix('.java').exists():
            with zipfile.ZipFile(package_in(pathlib.Path('Sample/Builds', census[row['package']]['outputPath']))) as jar:raw=jar.read(name)
            assert hashlib.sha256(raw).hexdigest()==row['sourceSha256'];destination.write_bytes(raw)
            result=subprocess.run(['java','-Xmx256m','-jar','output/research-tools/cfr-0.152.jar',str(destination),'--outputdir',str(root),'--silent','true'],capture_output=True,text=True)
            assert result.returncode==0,result.stderr
        print(row['package'][:12],name,row['placementInstructions'],flush=True)


if __name__=='__main__':main()

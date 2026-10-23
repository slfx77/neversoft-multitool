"""Retain selected-area PG loader/helper call sites for bounded source review.

Class files are only parsed or passed to CFR; games never execute. Generated
source is evidence alongside retained original bytecode, not production routing.
"""
import argparse
import hashlib
import json
import pathlib
import subprocess
import zipfile
from p8_canvas_audit import class_file
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402


def main():
    parser=argparse.ArgumentParser();parser.add_argument('--decompile',action='store_true');args=parser.parse_args()
    audit=json.loads(pathlib.Path('output/mobile-pg-scene-source-audit.json').read_text())
    census={row['package']:row for row in json.loads(pathlib.Path('output/mobile-pg-scene-census.json').read_text())['variants']}
    selected={}
    for row in audit['variants']:selected.setdefault(row['normalizedSha256'],row)
    result=[]
    for row in selected.values():
        package=row['package'];root=pathlib.Path('output/mobile-pg-scene-profile-research',package[:12]);root.mkdir(parents=True,exist_ok=True)
        source=package_in(pathlib.Path('Sample/Builds', census[package]['outputPath']));classes={}
        with zipfile.ZipFile(source) as jar:
            for name in jar.namelist():
                if not name.endswith('.class'):continue
                raw=jar.read(name);classes[name[:-6]]=(hashlib.sha256(raw).hexdigest(),class_file(raw))
            raw=jar.read(row['sourceClass']);assert hashlib.sha256(raw).hexdigest()==row['sourceSha256']
        owner=row['sourceClass'][:-6];methods=classes[owner][1]
        loader=next(method for method in methods if list(method[:2])==row['loader'])
        calls=[]
        for instruction in loader[2]:
            target=instruction['ref']
            if instruction['op'] not in (182,183,184,185) or not target:continue
            helper=next((m for m in classes.get(target[0],('',[]))[1] if m[:2]==tuple(target[1:])),None)
            calls.append(dict(offset=instruction['offset'],target=target,helperClassSha256=classes.get(target[0],('',[]))[0],helper=helper))
        result.append(dict(package=package,sourceSha256=row['sourceSha256'],sourceClass=row['sourceClass'],
                           shape=row['normalizedSha256'],packages=audit['shapes'][row['normalizedSha256']],loader=loader,calls=calls))
        if args.decompile:
            class_path=root/pathlib.PurePosixPath(row['sourceClass']).name
            if not class_path.exists():class_path.write_bytes(raw)
            java_path=root/(class_path.stem+'.java')
            if not java_path.exists():
                process=subprocess.run(['java','-Xmx256m','-jar','output/research-tools/cfr-0.152.jar',str(class_path),'--outputdir',str(root),'--silent','true'],capture_output=True,text=True)
                assert process.returncode==0,(package,process.stderr)
        print(package[:12],row['sourceClass'],len(calls),'retained calls',flush=True)
    pathlib.Path('output/mobile-pg-scene-helper-audit.json').write_text(json.dumps(dict(shapes=len(result),variants=result),indent=2))


if __name__=='__main__':main()

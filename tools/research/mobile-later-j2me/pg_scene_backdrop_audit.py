"""Original PG backdrop/horizon bodies, isolated without rider or UI branches."""
import collections
import hashlib
import json
import pathlib
import zipfile
from p8_canvas_audit import class_file
from pg_scene_source_audit import normalize
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402


def main():
    profiles=json.loads(pathlib.Path('output/mobile-pg-scene-profile-bindings.json').read_text())['variants']
    census={r['package']:r for r in json.loads(pathlib.Path('output/mobile-pg-scene-census.json').read_text())['variants']}
    canvases=json.loads(pathlib.Path('output/mobile-pg-scene-canvas-inventory.json').read_text())['proof']
    rows=[];proof={};counts=collections.Counter()
    for row in profiles:
        renderer=row['sceneRenderer'];method=canvases[renderer['methodSha256']];code=method[2]
        start=next(i for i,op in enumerate(code) if op['offset']==row['canvas']['horizonProof'][0]['offset'])
        end=next(i for i,op in enumerate(code) if op['offset']==row['canvas']['secondFillOffset'])+1
        body=(method[0],method[1],code[start:end+1])
        with zipfile.ZipFile(package_in(pathlib.Path('Sample/Builds', census[row['package']]['outputPath']))) as jar:raw=jar.read(renderer['sourceClass'])
        assert hashlib.sha256(raw).hexdigest()==renderer['classSha256']
        _,pool=class_file(raw,include_pool=True)
        normalized,aliases=normalize(body,pool,renderer['sourceClass'][:-6],'z',{})
        sha=hashlib.sha256(json.dumps(normalized,separators=(',',':')).encode()).hexdigest()
        proof.setdefault(sha,dict(original=body,normalized=normalized,aliases=aliases));counts[(len(body[2]),len(census[row['package']]['backdropImages']))]+=1
        rows.append(dict(package=row['package'],classSha256=renderer['classSha256'],method=method[:2],
            bodySha256=sha,canvas=row['canvas'],backdrops=len(census[row['package']]['backdropImages'])))
    report=dict(packages=len(rows),variants=rows,proof=proof)
    pathlib.Path('output/mobile-pg-scene-backdrop-audit.json').write_text(json.dumps(report,indent=2))
    print([(key,count) for key,count in counts.items()])


if __name__=='__main__':main()

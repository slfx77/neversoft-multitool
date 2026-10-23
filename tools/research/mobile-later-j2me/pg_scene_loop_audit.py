"""Isolate every six-layer PG drawing loop, retaining complete source evidence.

Metric/local-name canonicalization is a diff aid only. It is not a runtime gate
or proof that every renderer has identical raster behavior.
"""
import collections
import hashlib
import json
import pathlib
import struct
import zipfile
from p8_canvas_audit import class_file
from pg_scene_source_audit import normalize
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402


def digest(value):return hashlib.sha256(json.dumps(value,separators=(',',':')).encode()).hexdigest()


def main():
    profiles=json.loads(pathlib.Path('output/mobile-pg-scene-profile-bindings.json').read_text())['variants']
    census={r['package']:r for r in json.loads(pathlib.Path('output/mobile-pg-scene-census.json').read_text())['variants']}
    inventory=json.loads(pathlib.Path('output/mobile-pg-scene-canvas-inventory.json').read_text())
    rows=[];proof={};groups=collections.defaultdict(list);placement_groups=collections.defaultdict(list)
    for row in profiles:
        renderer=row['sceneRenderer'];method=inventory['proof'][renderer['methodSha256']];code=method[2]
        lower=next(i for i,op in enumerate(code) if op['offset']==row['canvas']['secondFillOffset'])
        assert code[lower+1]['literal']==0
        start=lower+1
        assert code[start+3]['literal']==6 and code[start+4]['op']==162
        end=next(i for i,op in enumerate(code) if op['offset']==code[start+4]['branchTarget'])
        assert code[end-2]['op']==132 and code[end-1]['op']==167 and code[end-1]['branchTarget']==code[start+2]['offset']
        # Keep the target sentinel so all relative branch labels remain real.
        sliced=(method[0],method[1],code[start:end+1])
        with zipfile.ZipFile(package_in(pathlib.Path('Sample/Builds', census[row['package']]['outputPath']))) as jar:
            raw=jar.read(renderer['sourceClass'])
        assert hashlib.sha256(raw).hexdigest()==renderer['classSha256']
        _,pool=class_file(raw,include_pool=True)
        normalized,aliases=normalize(sliced,pool,renderer['sourceClass'][:-6],'z',{})
        strict=digest(normalized);proof.setdefault(strict,dict(original=sliced,normalized=normalized,aliases=aliases))
        switch=code[start+6];assert switch['op']==171
        raw=bytes.fromhex(switch['operandHex']);padding=(-(switch['offset']+1))%4
        jump,count,key,rider=struct.unpack('>iiii',raw[padding:]);assert (count,key)==(1,4)
        placement_start=next(i for i,op in enumerate(code) if op['offset']==switch['offset']+jump)
        # Resolve all exits to distinct original sentinels so branch targets stay
        # explicit when comparing this non-rider branch independently of its caller.
        placement_code=code[placement_start:end-2]
        offsets={op['offset'] for op in placement_code}
        targets=sorted({op['branchTarget'] for op in placement_code if op['branchTarget'] is not None and op['branchTarget'] not in offsets})
        assert targets==[code[end-2]['offset']],targets
        placement_slice=(method[0],method[1],placement_code+[code[end-2]])
        placements,pa=normalize(placement_slice,pool,renderer['sourceClass'][:-6],'z',{})
        placement_hash=digest(placements);proof.setdefault(placement_hash,dict(original=placement_slice,normalized=placements,aliases=pa))
        rows.append(dict(package=row['package'],sourceClass=renderer['sourceClass'],sourceSha256=renderer['classSha256'],
            method=method[:2],start=code[start]['offset'],end=code[end]['offset'],instructions=end-start,
            normalizedSha256=strict,placementInstructions=len(placement_code),placementSha256=placement_hash,
            canvas=row['canvas'],mode=row['pointChainMode']))
        groups[strict].append(row['package'])
        placement_groups[placement_hash].append(row['package'])
    report=dict(packages=len(rows),exactShapes=len(groups),placementShapes=len(placement_groups),groups=dict(groups),
        placementGroups=dict(placement_groups),variants=rows,proof=proof,
        limitation='Isolated source loops retain rider/state branches and all exact arithmetic; no blanket raster approval.')
    pathlib.Path('output/mobile-pg-scene-loop-audit.json').write_text(json.dumps(report,indent=2))
    print(json.dumps({k:v for k,v in report.items() if k not in('groups','placementGroups','variants','proof')},indent=2))


if __name__=='__main__':main()

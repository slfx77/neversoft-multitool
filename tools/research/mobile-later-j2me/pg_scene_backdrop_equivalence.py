"""Exact native PG backdrop bodies across the 62 present and 14 absent variants."""
import collections
import copy
import json
import pathlib
from pg_scene_inlined_equivalence import framework_names
from pg_scene_placement_diff import local_names


def main():
    audit=json.loads(pathlib.Path('output/mobile-pg-scene-backdrop-audit.json').read_text());templates={}
    for row in audit['variants']:
        code=audit['proof'][row['bodySha256']]['normalized'];canvas=row['canvas']
        key=f"{len(code)}-"+('framework' if row['package'].startswith(('bde8','da88')) else 'monolithic')
        if key in templates:continue
        metrics={canvas[k]:k for k in ('width','height','centerX','centerY','projection')}
        if len(metrics)!=5:continue
        body=copy.deepcopy(code);positions={}
        for i,op in enumerate(body):
            if op[0]=='INTEGER' and op[1] in metrics:
                positions[i]=metrics[op[1]];op[1]=['metric',metrics[op[1]]]
        templates[key]=dict(package=row['package'],classSha256=row['classSha256'],body=body,metricPositions=positions)
    assert set(templates)=={'117-monolithic','123-monolithic','187-monolithic','187-framework'}
    results=[]
    for row in audit['variants']:
        code=audit['proof'][row['bodySha256']]['normalized']
        key=f"{len(code)}-"+('framework' if row['package'].startswith(('bde8','da88')) else 'monolithic')
        template=templates[key];expected=copy.deepcopy(template['body'])
        for op in expected:
            if isinstance(op[1],list):op[1]=row['canvas'][op[1][1]]
        actual=local_names(framework_names(code),preserve_targets=True)
        expected=local_names(framework_names(expected),preserve_targets=True)
        assert expected==actual,(row['package'],[(i,a,b) for i,(a,b) in enumerate(zip(expected,actual)) if a!=b][:10])
        assert (len(code)==187)==(row['backdrops']==4)
        results.append(dict(package=row['package'],template=template['package'],sourceSha256=row['classSha256'],
            sourceBodySha256=row['bodySha256'],backdrops=row['backdrops'],canvas=row['canvas']))
    output=dict(packages=len(results),variants=results,templates=templates,
        scope='Exact horizon, upper/lower fills and original repeating backdrop body; source-native viewport constants only.')
    pathlib.Path('output/mobile-pg-scene-backdrop-equivalence.json').write_text(json.dumps(output,indent=2))
    print(dict(packages=len(results),counts=dict(collections.Counter(r['backdrops'] for r in results))))


if __name__=='__main__':main()

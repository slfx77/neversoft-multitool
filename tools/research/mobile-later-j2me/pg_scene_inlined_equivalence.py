"""Retain and compare the inlined PG placement templates and authored variants.

This audit does not approve arbitrary raster revisions. Special rectangle
repairs and the Nokia triangle API remain distinct source templates.
"""
import copy
import json
import pathlib
from pg_scene_factored_equivalence import remove_dead_init,select
from pg_scene_placement_diff import local_names


def metrics(code, canvas):
    local=local_names(code);result={}
    assert len({canvas[k] for k in ('width','height','centerX','centerY','projection')})==5
    for i,op in enumerate(local):
        if op[0]!='INTEGER':continue
        value=op[1];following=local[i+1][0]
        if value==canvas['projection']:result[i]='projection'
        elif value==canvas['height']:result[i]='height'
        elif value==canvas['centerY']:result[i]='centerY'
        elif value==canvas['width'] and following in ('ILOAD','ISTORE','INTEGER',104,162,164):result[i]='width'
        elif value==canvas['centerX'] and following=='ILOAD':result[i]='centerX'
    return result


def framework_names(code):
    names={};result=[]
    for raw in code:
        op=copy.deepcopy(raw);ref=op[2]
        if ref and ref[0] in ('n','w','ab','ag','v','q'):
            key=tuple(ref)
            if key not in names:names[key]=sum(k[0]==key[0] and k[2]==key[2] for k in names)
            op[2]=[ref[0],str(names[key]),ref[2]]
        result.append(op)
    return result


def main():
    report=json.loads(pathlib.Path('output/mobile-pg-scene-loop-audit.json').read_text());rows=report['variants'];proof=report['proof']
    templates=[]
    descriptions=[('06fc','ordinary-direct',True),('10ad','ordinary-cached',True),('1abd','x-clipped-rectangle-direct',True),
        ('0d80','brown-full-width-and-dark-area7-repair',True),('cfd3','nokia-direct-triangle',True),
        ('bde8','framework-cached',True)]
    for prefix,kind,has_moving in descriptions:
        row=next(r for r in rows if r['package'].startswith(prefix));code=proof[row['placementSha256']]['normalized']
        for moving in ((True,False) if has_moving else (False,)):
            body=copy.deepcopy(code);positions=metrics(body,row['canvas'])
            for index,role in positions.items():body[index][1]=['metric',role]
            if has_moving and not moving:
                start=next(i for i,op in enumerate(body) if op[2] and op[2][2]=='Z')-4
                assert body[start+1][1]==3 and body[start+7][1]==7 and body[start+10][1]==6 and body[start+13][1]==5
                body=select(body,[i for i in range(len(body)) if not start<=i<start+25])
            templates.append(dict(kind=kind,moving=moving,code=body,metricPositions=positions,source=row['package'],sourceSha256=row['sourceSha256']))
    results=[];unmatched=[]
    for row in rows:
        if row['method'][1]=='(Ljavax/microedition/lcdui/Graphics;IIII)V':continue
        original=proof[row['placementSha256']]['normalized'];actual,dead=remove_dead_init(original)
        actual=local_names(framework_names(actual),preserve_targets=True);matches=[]
        for template in templates:
            expected=copy.deepcopy(template['code'])
            for op in expected:
                if isinstance(op[1],list) and op[1][0]=='metric':op[1]=row['canvas'][op[1][1]]
            if local_names(framework_names(expected),preserve_targets=True)==actual:matches.append(template)
        if len(matches)!=1:unmatched.append(dict(package=row['package'],instructions=len(actual),matches=len(matches)));continue
        match=matches[0]
        results.append(dict(package=row['package'],classSha256=row['sourceSha256'],sourceMethod=row['method'],
            originalPlacementSha256=row['placementSha256'],template=match['source'],kind=match['kind'],
            movingPickupOffset=match['moving'],deadInitialization=dead,canvas=row['canvas'],pointChainMode=row['mode']))
    output=dict(packages=len(results),variants=results,templates=templates,unmatched=unmatched,
        scope='Complete inlined placement branches, with explicit platform triangle APIs and authored rectangle repairs.')
    pathlib.Path('output/mobile-pg-scene-inlined-equivalence.json').write_text(json.dumps(output,indent=2))
    print(json.dumps(dict(packages=len(results),unmatched=unmatched),indent=2))


if __name__=='__main__':main()

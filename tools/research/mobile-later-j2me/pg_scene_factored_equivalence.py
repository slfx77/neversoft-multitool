"""Compare complete factored non-rider PG branches against inspected templates.

Only explicit viewport/projection constants, a dead zero initialization and
the documented optional pickup-offset block vary. Branch targets, field/method
descriptors, native operators and complete template bodies remain compared.
"""
import copy
import hashlib
import json
import pathlib
from pg_scene_placement_diff import local_names


def select(code, retained):
    mapping={old:new for new,old in enumerate(retained)};result=[]
    for old in retained:
        op=copy.deepcopy(code[old]);target=op[3]
        if isinstance(target,list) and target[0]=='instruction':
            assert target[1] in mapping,(old,target)
            target[1]=mapping[target[1]]
        result.append(op)
    return result


def remove_dead_init(code):
    if code[20][0]=='INTEGER' and code[20][1]==0:
        assert code[21][0] in (54,59,60,61,62)
        store=code[21];slot=int(store[3],16) if store[0]==54 else store[0]-59
        overwritten=False
        for op,literal,ref,operand in code[22:]:
            # The source initialization must be overwritten before any use or
            # control-flow split; a merely similar zero assignment is not erased.
            assert not(isinstance(op,int) and 153<=op<=171)
            if op in (21,54):kind,index=op,int(operand,16)
            elif isinstance(op,int) and 26<=op<=29:kind,index=21,op-26
            elif isinstance(op,int) and 59<=op<=62:kind,index=54,op-59
            elif op==132:
                assert bytes.fromhex(operand)[0]!=slot
                continue
            else:continue
            if index==slot:
                assert kind==54
                overwritten=True;break
        assert overwritten
        return select(code,[i for i in range(len(code)) if i not in (20,21)]),True
    return code,False


def metric_positions(code, canvas):
    positions={}
    local=local_names(code)
    for i,op in enumerate(local):
        if op[0]!='INTEGER':continue
        value=op[1]
        if value==canvas['projection']:positions[i]='projection'
        elif value==canvas['height']:positions[i]='height'
        elif value==canvas['height']//2:positions[i]='centerY'
        elif value==canvas['width'] and local[i+1][0] in ('ILOAD','ISTORE',164):positions[i]='width'
        elif value==canvas['width']//2 and local[i+1][0]=='ILOAD':positions[i]='centerX'
    return positions


def main():
    report=json.loads(pathlib.Path('output/mobile-pg-scene-loop-audit.json').read_text());rows=report['variants'];proof=report['proof']
    templates=[]
    for prefix,clipped in [('1768',False),('a160',True)]:
        row=next(r for r in rows if r['package'].startswith(prefix));code=proof[row['placementSha256']]['normalized']
        metrics=metric_positions(code,row['canvas']);assert len(metrics)==(17 if clipped else 15),(prefix,metrics)
        for moving in (True,False):
            body=copy.deepcopy(code)
            for index,role in metrics.items():body[index][1]=['metric',role]
            if not moving:
                start=755 if clipped else 736
                assert body[start][0] in (21,26,27,28,29) and body[start+1][1]==3
                assert body[start+4][2][2]=='Z' and body[start+7][1]==7 and body[start+10][1]==6 and body[start+13][1]==5
                body=select(body,[i for i in range(len(body)) if not start<=i<start+25])
            templates.append(dict(clipped=clipped,moving=moving,code=body,source=row['package'],sourceSha256=row['sourceSha256']))
    results=[]
    for row in rows:
        if row['method'][1]!='(Ljavax/microedition/lcdui/Graphics;IIII)V':continue
        original=proof[row['placementSha256']]['normalized'];actual,dead=remove_dead_init(original);actual=local_names(actual,preserve_targets=True)
        matches=[]
        for template in templates:
            expected=copy.deepcopy(template['code'])
            for op in expected:
                if isinstance(op[1],list) and op[1][0]=='metric':op[1]=row['canvas'][op[1][1]]
            if local_names(expected,preserve_targets=True)==actual:matches.append(template)
        assert len(matches)==1,(row['package'],len(matches),len(actual))
        match=matches[0]
        results.append(dict(package=row['package'],classSha256=row['sourceSha256'],sourceMethod=row['method'],
            originalPlacementSha256=row['placementSha256'],template=match['source'],
            movingPickupOffset=match['moving'],clipColoredRectangleX=match['clipped'],deadInitialization=dead,
            canvas=row['canvas'],pointChainMode=row['mode']))
    output=dict(packages=len(results),variants=results,templates=templates,
        scope='Complete factored placement branches only; referenced draw helpers and backdrop callers require their own proof.')
    pathlib.Path('output/mobile-pg-scene-factored-equivalence.json').write_text(json.dumps(output,indent=2))
    print(json.dumps(dict(packages=len(results),moving=sum(r['movingPickupOffset'] for r in results),
        clipped=sum(r['clipColoredRectangleX'] for r in results),dead=sum(r['deadInitialization'] for r in results))))


if __name__=='__main__':main()

"""Prove the PG body's two projection expressions and special foot centers.

Only verified literal operands are parameterized; all remaining branches,
native calls and arithmetic stay in the retained composition templates.
"""
import collections
import copy
import json
from pathlib import Path

from pg_pose_evaluation_audit import digest


def main():
    audit=json.loads(Path('output/mobile-pg-body-drawing-audit.json').read_text())
    scene={row['package']:row for row in json.loads(Path('output/mobile-pg-scene-render-bindings.json').read_text())['variants']}
    rows=[];proof={};groups=collections.defaultdict(list)
    for row in audit['variants']:
        code=copy.deepcopy(audit['proof'][row['normalizedSha256']]['normalized'])
        projections=[];feet=[];adjustments=[]
        for i,op in enumerate(code):
            if op[0]==108 and code[i-1][1] in (6000,7500):
                assert [v[0] for v in code[i-6:i-4]]==['ILOAD','INTEGER']
                assert code[i-4][0] in (104,120)
                assert [v[0] for v in code[i-3:i+3]]==['INTEGER',96,'INTEGER',108,96 if not projections else 100,'ISTORE']
                scale=code[i-5][1] if code[i-4][0]==104 else 1<<code[i-5][1]
                denominator=code[i-1][1];bias=code[i-3][1];assert bias*2==denominator
                dynamic=code[i-7][0]!='INTEGER'
                if dynamic:
                    assert not projections
                    assert [v[0] for v in code[i-10:i-6]]==['ALOAD',182,'INTEGER',122]
                    assert code[i-9][2]==['javax/microedition/lcdui/Displayable','getWidth','()I'] and code[i-8][1]==1
                    center=scene[row['package']]['canvas']['width']//2
                else:
                    center=code[i-7][1];code[i-7][1]=['BODY_CENTER',len(projections)]
                projections.append(dict(axis='x' if not projections else 'y',center=center,dynamicWidth=dynamic,
                    scale=scale,bias=bias,denominator=denominator,screenLocal=code[i+2][3],
                    sourceInstructions=audit['proof'][row['normalizedSha256']]['original'][2][i-10:i+3]))
                code[i-5][1]=['BODY_SCALE',len(projections)-1];code[i-4][0]=104
                code[i-3][1]=['BODY_BIAS',len(projections)-1];code[i-1][1]=['BODY_DENOMINATOR',len(projections)-1]
        assert len(projections)==2,(row['package'],projections)
        assert projections[0]['scale']==projections[1]['scale'] and projections[0]['denominator']==projections[1]['denominator']
        for i,op in enumerate(code):
            if op[1] in (29,35):
                assert [v[0] for v in code[i-3:i+4]]==['INTEGER','ALOAD',180,'INTEGER',46,'INTEGER',104]
                assert code[i-1][2][2]=='[I' and code[i+2][1]==10 and code[i-3][1] in (-25,0)
                feet.append(dict(joint=op[1]//2,offset=code[i-3][1],sourceInstructions=audit['proof'][row['normalizedSha256']]['original'][2][i-3:i+11]))
                code[i-3][1]=['FOOT_CENTER',len(feet)-1]
        assert len(feet)==2 and feet[0]['offset']==feet[1]['offset']
        for i in range(len(code)-5):
            p=code[i:i+6]
            if [op[0] for op in p]==['ILOAD','INTEGER',160,'IINC',167,'IINC'] and p[1][1]==10:
                assert p[2][3]==['instruction',i+5] and p[4][3]==['instruction',i+6]
                assert p[3][3]==[projections[1]['screenLocal'],2] and p[5][3]==[projections[1]['screenLocal'],1]
                adjustments.append(dict(component10=2,other=1,sourceInstructions=audit['proof'][row['normalizedSha256']]['original'][2][i:i+6]))
        assert len(adjustments)<=1
        key=digest(code);proof.setdefault(key,code);groups[key].append(row['package'])
        rows.append(dict(package=row['package'],sourceClass=row['sourceClass'],classSha256=row['classSha256'],method=row['method'],
            originalShape=row['normalizedSha256'],compositionShape=key,projections=projections,feet=feet,screenYAdjustments=adjustments,
            helpers=row['helpers'],virtualDispatch=row['virtualDispatch']))
    Path('output/mobile-pg-body-draw-bindings.json').write_text(json.dumps(dict(packages=len(rows),groups=dict(groups),variants=rows,proof=proof),indent=2)+'\n')
    print(json.dumps(dict(packages=len(rows),groups=[dict(sha256=h,count=len(ps),representative=ps[0],instructions=len(proof[h])) for h,ps in groups.items()]),indent=2))


if __name__=='__main__':main()

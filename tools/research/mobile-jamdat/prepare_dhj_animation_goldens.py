"""Independent native-clock histories plus every sampled model vertex/normal.

Uses original-JAR hashes, the complete independent MBAC/MTRA reader, the small
source clock reference and NumPy poses. Does not call production exporters.
"""
import base64
import hashlib
import importlib.util
import json
from pathlib import Path
import zipfile
from dhj_animation_clock_reference import Clock

ROOT = Path(__file__).resolve().parents[3]
spec = importlib.util.spec_from_file_location('pose', ROOT/'tools/research/mobile-later-j2me/mascot_pose_reference.py')
poses = importlib.util.module_from_spec(spec); spec.loader.exec_module(poses)


def encoded(data): return base64.b64encode(data).decode()


def model_fields(data, raw):
    return dict(formats=encoded(bytes(data['formats'])),
        patterns=[dict(triangleCount=p[1][0], quadCount=p[1][1]) for p in data['patterns']],
        vertices=[dict(zip(('x','y','z'), row)) for row in data['vertices']],
        normals=[dict(zip(('x','y','z'), row)) for row in data['normals']],
        polygons=[dict(bitOffset=p['bitOffset'],material=p['material'],indices=p['indices'],
                       uv=[dict(u=u,v=v) for u,v in p['uv']],patternIndex=p['patternIndex'],textureIndex=p['textureIndex']) for p in data['polygons']],
        bones=data['bones'], sectionPadding=data['padding'], footer=encoded(bytes.fromhex(data['footer']['hex'])),
        footerOffset=data['footer']['offset'],
        **{name+'Offset':data['offsets'][key] for name,key in [('vertex','vertices'),('normal','normals'),('polygon','polygons'),('bone','bones')]},
        materialBits=raw[data['offsets']['polygons']],indexBits=raw[data['offsets']['polygons']+1],uvBits=raw[data['offsets']['polygons']+2],
        triangleCount=data['counts']['texturedTriangles'],quadCount=data['counts']['texturedQuads'])


def action_fields(data):
    actions=[]
    for action in data['actions']:
        bones=[]
        for b in action['bones']:
            row=dict(offset=b['offset'],type=b['type'],affineRaw=b.get('affineRaw'),
                     translationConstant=b.get('translationConstant'),rollConstant=b.get('rollConstant'))
            for field in ('translation','scale','rotationAxis','roll'):
                row[field]=None if field not in b else [dict(frame=k[0],values=k[1:]) for k in b[field]]
            bones.append(row)
        actions.append(dict(frameCount=action['frameCount'],bones=bones,
                            dynamicPatterns=[dict(frame=f,mask=m) for f,m in action['dynamic']]))
    return dict(boneCount=data['boneCount'],declaredDataSize=data['declaredDataSize'],transformCounts=data['transformCounts'],
                actions=actions,footerOffset=data['footer']['offset'],footer=encoded(bytes.fromhex(data['footer']['hex'])))


def main():
    corpus=json.loads((ROOT/'output/mobile-mascot-capsule.json').read_text())
    original=corpus['packages'][0]; package=original['sha256']
    path=ROOT/original['path']; assert hashlib.sha256(path.read_bytes()).hexdigest()==package
    members={l['member']:l['sha256'] for l in corpus['locations'] if l['packageSha256']==package}
    rows=[]
    with zipfile.ZipFile(path) as jar:
        assert jar.testzip() is None
        for member, digest in sorted(members.items()):
            if not member.endswith('.mtra') or member.endswith('/sprx.mtra'):continue
            model_member=member[:-5]+'.mbac'; model_hash=members[model_member]
            table=corpus['resources'][digest]['data']; model=corpus['resources'][model_hash]['data']
            assert len(table['actions'])==1
            action=table['actions'][0]; endpoint=action['frameCount']
            caller='rider' if '/misc/' in member else 'prop'; units=80 if caller=='rider' else 30
            cycle=((endpoint+1)*32+units-1)//units
            ticks=[0,1,2,cycle-1,cycle,cycle+1,cycle+2,cycle*2+1]
            clock=Clock(endpoint); updates=[]
            for order,tick in enumerate(ticks):
                state=clock.update(tick*units)
                updates.append(dict(order=order,tick=tick,sourceClock=state['sourceClock'],frame=state['frame'],
                    clockOrigin=state['origin'],active=state['active'],loopReset=order>0 and state['origin']==tick*units))
            distinct=sorted({u['frame'] for u in updates})
            raw=jar.read(model_member); assert hashlib.sha256(raw).hexdigest()==model_hash
            action_raw=jar.read(member);assert hashlib.sha256(action_raw).hexdigest()==digest
            rows.append(dict(modelMember=model_member,modelSha256=model_hash,actionMember=member,actionSha256=digest,
                caller=caller,ticks=ticks,model=model_fields(model,raw),action=action_fields(table),
                timeline=dict(caller=caller,clockUnitsPerTick=units,sourceFrameDivisor=32,sourceFrameCount=endpoint,
                    first=0,last=endpoint,mode=2,updates=updates),
                poses=[poses.pose(model,action,frame) for frame in distinct]))
    assert len(rows)==13
    output=dict(packageSha256=package,positionTolerance=0.01,normalTolerance=0.002,
        omittedBinding=dict(member='data/3d/misc/sprx.mtra',reason='effect caller supplies constant40/45 clocks; ordinary prop/rider inference is not applied'),
        bindings=rows)
    target=ROOT/'output/mobile-dhj-animation-stage/DhjAnimationPoses.json'
    target.write_text(json.dumps(output,separators=(',',':'))+'\n',encoding='utf-8',newline='\n')
    print(json.dumps(dict(bindings=len(rows),updates=sum(len(r['ticks']) for r in rows),distinctPoses=sum(len(r['poses']) for r in rows),bytes=target.stat().st_size)))


if __name__=='__main__':main()

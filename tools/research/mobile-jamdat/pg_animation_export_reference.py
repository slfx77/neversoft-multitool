"""Independent PG timed sprites, full source/graph/render metadata and CLI check.

The clock reference uses NumPy integer arrays; the pose/cell reference uses
source-derived Python math and Pillow composition. Only the optional --dll
executes the multitool, never original Java code.
"""
import argparse
import collections
import hashlib
import json
from pathlib import Path
import subprocess
import sys
from PIL import Image

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / 'tools/research/mobile-later-j2me'))
from pg_pose_body_reference import atlas_images, select, route
from pg_pose_joint_reference import sample, i32
from pg_animation_timeline_reference import durations, history, FIELDS


def sha(raw): return hashlib.sha256(raw).hexdigest()
def load(name): return json.loads((ROOT / 'output' / (name + '.json')).read_text())
def by_package(name): return {r['package']:r for r in load(name)['variants']}
def method(row, classes=None):
    return dict(classEntry=row['sourceClass'], classSha256=row.get('classSha256', row.get('sourceSha256')) or classes[row['sourceClass']],
        name=row['method'][0], descriptor=row['method'][1], methodSha256=row['normalizedSha256'])


def profiles():
    revisions = by_package('mobile-pg-scene-profile-bindings')
    scene = by_package('mobile-pg-scene-render-bindings'); scene_counts = by_package('mobile-pg-scene-census')
    graph = by_package('mobile-pg-animation-graph-census'); timing = by_package('mobile-pg-animation-source-audit')
    body = by_package('mobile-pg-body-source-inventory'); bindings = load('mobile-pg-body-draw-bindings')['variants']
    drawing = load('mobile-pg-body-drawing-audit'); draw = {r['package']:r for r in drawing['variants']}
    cache = by_package('mobile-pg-body-cache-audit'); evaluation = by_package('mobile-pg-pose-evaluation-audit')
    output = {}; shared_methods = {}
    for row in bindings:
        package = row['package']; classes = revisions[package]['requiredOriginalClasses']
        hashes = {c['entry']:c['sha256'] for c in classes}
        revision = sha(json.dumps([(c['entry'],c['sha256']) for c in classes], separators=(',',':')).encode())
        clock = dict(sourceRevisionSha256=revision, resourceId=graph[package]['resource']['id'],
            sceneCount=len(scene_counts[package]['levels']), loader=method(graph[package]['source']),
            methods={role:method(value) for role,value in timing[package]['methods'].items()})
        native = body[package]; loader = native['loaderCandidates'][0]; evaluator = native['evaluator']
        body_profile = dict(sourceRevisionSha256=revision,resourceBase=loader['calls'][0]['resourceId'],
            angleBits=evaluator['angleBits'],frameBytes=evaluator['frameBytes'],loader=method(loader),evaluator=method(evaluator,hashes))
        provenance = [dict(sourceClass=row['sourceClass'],classSha256=row['classSha256'],method=row['method'],normalizedSha256=row['originalShape'])]
        provenance += [cache[package]['loader'],evaluation[package]] + row['helpers'] + cache[package]['helpers'] + evaluation[package]['helpers']
        ids = set()
        for value in provenance:
            item = method(value); key = tuple(item.values())
            assert hashes[item['classEntry']] == item['classSha256']
            if key not in shared_methods: shared_methods[key] = (len(shared_methods),item)
            ids.add(shared_methods[key][0])
        source_methods = [item for index,item in shared_methods.values() if index in ids]
        canvas = scene[package]['canvas']; px,py = row['projections']; adjustment = row['screenYAdjustments']; mode = route(draw[package],drawing)
        render = dict(sourceRevisionSha256=revision,nativeWidth=canvas['width'],nativeHeight=canvas['height'],
            centerX=px['center'],centerY=py['center'],scale=px['scale'],bias=px['bias'],denominator=px['denominator'],
            footCenterOffset=row['feet'][0]['offset'],component10Y=adjustment[0]['component10'] if adjustment else 0,
            otherY=adjustment[0]['other'] if adjustment else 0,mode={'midp-cropped':0,'nokia-cropped':1,'cached-cells':2,'cached-sheet':3}[mode],
            sourceMethods=source_methods)
        output[package] = dict(animation=clock,body=body_profile,render=render,binding=row,canvas=canvas,mode=mode)
    return output


def choose_cases(rows, graphs, bodies):
    candidates = {}; chosen = []
    for index,row in enumerate(rows):
        package = row['package']; graph = graphs[package]; body = bodies[package]; available = []
        for area in graph['areas']:
            for local in range(area['nodeCount']):
                node = graph['nodes'][area['nodeStart']+local]; action = graph['actions'][node['action']]
                if action['kind'] not in (0,1,4,5,6): continue
                available.append(dict(package=package,area=area['index'],node=local,absoluteNode=node['index'],action=action['index']))
        candidates[package] = available
        preferred = [c for c in available if graph['actions'][c['action']]['kind'] == (0,1,4,5,6)[index%5]]
        chosen.append(dict((preferred or available)[index % len(preferred or available)],speed=index%5+1,viewport=index%4==0))
    def tags(case):
        graph = graphs[case['package']]; body = bodies[case['package']]; action = graph['actions'][case['action']]
        _,clips = durations(graph,body,action,case['speed']); node = graph['nodes'][case['absoluteNode']]
        return {('kind',action['kind']),('speed',case['speed']),('paired',bool(action['flags']&32)),('mirror',node['mirrorCode']!=0),
            ('clipCount',len(clips)),*{('mode',c['mode']) for c in clips},*{('clip24',True) for c in clips if c['clipId']==24}}
    requirements = {('kind',n) for n in (0,1,4,5,6)}|{('speed',n) for n in range(1,6)}|{('mode',n) for n in (0,2)}
    requirements |= {('paired',n) for n in (False,True)}|{('mirror',n) for n in (False,True)}|{('clipCount',n) for n in (1,2)}|{('clip24',True)}
    for requirement in sorted(requirements,key=str):
        if any(requirement in tags(c) for c in chosen): continue
        found = next(dict(c,speed=5,viewport=False) for available in candidates.values() for c in available
            if requirement in tags(dict(c,speed=5)))
        chosen.append(found)
    for case in chosen:
        graph = graphs[case['package']]; body = bodies[case['package']]; action = graph['actions'][case['action']]
        _,clips = durations(graph,body,action,case['speed']); end = sum(c['duration'] for c in clips)
        times = {0,1,end//2,end-1,end}; boundary=0
        for clip in clips:
            boundary += clip['duration']; times.update(t for t in (boundary-1,boundary,boundary+1) if 0<=t<=end)
        case['times'] = sorted(times)
        # Retain a duplicate admitted update in every two-clip history.
        if len(clips)>1: case['times'].insert(len(case['times'])-1,case['times'][-2])
        case['name'] = f'{case["package"][:12]}-a{case["area"]}-n{case["node"]}-s{case["speed"]}'
    assert len({c['name'] for c in chosen}) == len(chosen)
    assert requirements <= set().union(*(tags(c) for c in chosen))
    return chosen


def timeline_for(case,graph,body):
    action = graph['actions'][case['action']]; node = graph['nodes'][case['absoluteNode']]
    total,clips,values = history(graph,body,action,case['speed'],case['times']); samples = []
    for order,row in enumerate(values):
        fields = dict(zip(FIELDS,map(int,row))); mx,my = fields['motionX'],fields['motionY']; mirror = node['mirrorCode']!=0
        samples.append(dict(order=order,**fields,playerX=i32(node['x']*10+(-mx if mirror else mx)),playerY=i32(node['y']*10+my),mirror=mirror))
    return dict(area=case['area'],nodeIndex=case['node'],absoluteNode=case['absoluteNode'],speed=case['speed'],
        actionIndex=case['action'],actionDuration=total,finalClipEnd=sum(c['duration'] for c in clips),clips=clips,samples=samples)


def frame(body,state,profile,images,viewport):
    pose = sample(body,state['clipId'],state['phase'],state['mirror']); pose['mirror'] = state['mirror']
    commands,world = select(body,pose,profile['binding'],(state['x'],state['y'],state['cameraX'],state['cameraY']))
    draws = []
    nullable = ('orientation','cell','turn','variantMirror','x','y','width','height','transform','nativeSheetX','nativeSheetWidth','nativeSheetHeight')
    for command in commands:
        if 'orientation' in command:
            asset = images[(command['part'],command['variant'],command['orientation'])]
            x,y = command['center'][0]+asset['x'],command['center'][1]+asset['y']
            command.update(x=x,y=y,width=asset['image'].width,height=asset['image'].height,transform=asset['transform'])
            if profile['mode']=='cached-sheet': command.update(nativeSheetX=asset['sheetX'],nativeSheetWidth=asset['sheetWidth'],nativeSheetHeight=asset['sheetHeight'])
            draws.append((x,y,asset['image']))
        for key in nullable: command.setdefault(key,None)
    if draws:
        left,top = min(x for x,y,img in draws),min(y for x,y,img in draws)
        bounds = dict(x=left,y=top,width=max(x+img.width for x,y,img in draws)-left,height=max(y+img.height for x,y,img in draws)-top)
    else: bounds = dict(x=0,y=0,width=1,height=1)
    view = dict(x=0,y=0,width=profile['canvas']['width'],height=profile['canvas']['height']) if viewport else bounds
    png = Image.new('RGBA',(view['width'],view['height']))
    for x,y,img in draws: png.alpha_composite(img,(x-view['x'],y-view['y']))
    evaluated = dict(clipId=state['clipId'],clipOffset=body['clipOffsets'][state['clipId']],requestedPhase=state['phase'],phase=pose['phase'],
        firstKeyIndex=pose['firstKey'],nextKeyIndex=pose['nextKey'],wrap=pose['wrap'],fraction256=pose['fraction256'],
        orderKey=pose['orderKey'],orderIndex=pose['order'],mirror=state['mirror'],components=pose['components'],
        positionsQ8=[dict(joint=i,x=x,y=y) for i,(x,y) in enumerate(pose['positionsQ8'])],
        decisions=[dict(joint=d['joint'],selector=d['selector'],sourceAngle=d['sourceAngle'],targetAngle=d['targetAngle'],
            sourceRadius256=d['sourceRadius256'],targetRadius256=d['targetRadius256'],fraction256=d['fraction'],
            offsetXQ8=d['offsetQ8'][0],offsetYQ8=d['offsetQ8'][1]) for d in pose['decisions']])
    cells = {(c['part'],c['variant'],c['cell']) for c in commands if c['orientation'] is not None}
    atlases = {(a['part'],a['variant']):a for a in body['atlases']}
    retained = sum(atlases[(p,v)]['cells'][c]['width']*atlases[(p,v)]['cells'][c]['height'] for p,v,c in cells)
    render = dict(retainedCellPixels=retained,retainedCellBytes=retained*4,profile=profile['render'],pose=evaluated,state=state,bounds=bounds,view=view,
        worldBounds=dict(zip(('left','top','right','bottom'),world)),components=commands)
    return png,render


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dll',type=Path); parser.add_argument('--validate-only',action='store_true')
    parser.add_argument('--output',type=Path,default=ROOT/'output/mobile-pg-animation-smoke')
    parser.add_argument('--package-prefix'); args = parser.parse_args()
    rows = load('mobile-pg-animation-graph-census')['variants']; by_id={r['package']:r for r in rows}
    graphs={r['package']:json.loads((ROOT/'output/mobile-pg-animation-graph-reference'/(r['package']+'.json')).read_text()) for r in rows}
    bodies={r['package']:json.loads((ROOT/'output/mobile-pg-body-reference'/(r['package']+'.json')).read_text()) for r in rows}
    bound=profiles(); cases=choose_cases(rows,graphs,bodies)
    if args.package_prefix: cases=[c for c in cases if c['package'].startswith(args.package_prefix)]
    reference=ROOT/'output/mobile-pg-animation-render-reference'; reference.mkdir(parents=True,exist_ok=True)
    assert not args.output.resolve().is_relative_to((ROOT/'Sample').resolve())
    originals={str(path):sha(path.read_bytes()) for row in rows for path in (ROOT/row['path']).parent.iterdir() if path.is_file()}
    assert all(originals[str(ROOT/row['path'])]==row['package'] for row in rows)
    records=[]; current=None; images=None
    for case in cases:
        package=case['package']; row=by_id[package]; body=bodies[package]; graph=graphs[package]; profile=bound[package]
        if current!=package:
            images=None; images,_=atlas_images(body,ROOT/row['path'],profile['mode']); current=package
        timeline=timeline_for(case,graph,body); frames=[]; directory=reference/case['name']; directory.mkdir(exist_ok=True)
        for state in timeline['samples']:
            request=dict(clipId=state['clipId'],phase=state['requestedPhase'],mirror=state['mirror'],x=state['playerX'],y=state['playerY'],cameraX=137,cameraY=-211)
            png,render=frame(body,request,profile,images,case['viewport'])
            assert render['pose']['phase']==state['normalizedPhase']
            name=f'frame_{state["order"]:04d}.png'; png.save(directory/name)
            frames.append(dict(order=state['order'],file=name,rgbaSha256=sha(png.tobytes()),render=render))
        resource=dict(resourceId=row['resource']['id'],archive=row['resource']['archive'],archiveOffset=row['resource']['offset'],length=row['resource']['length'],sha256=row['resource']['sha256'])
        expected=dict(selection=dict(area=case['area'],node=case['node'],speed=case['speed'],milliseconds=case['times'],viewport=case['viewport'],cameraX=137,cameraY=-211),
            animationProfile=profile['animation'],bodyProfile=profile['body'],graphResource=resource,body=body,graph=graph,timeline=timeline,frames=frames)
        (directory/'reference.json').write_text(json.dumps(expected,separators=(',',':'))+'\n')
        if args.dll:
            destination=args.output/case['name']; args.output.mkdir(parents=True,exist_ok=True)
            if not args.validate_only:
                command=['dotnet',str(args.dll),'pg-animation',str(ROOT/row['path']),'--area',str(case['area']),'--node',str(case['node']),
                    '--speed',str(case['speed']),'--milliseconds',','.join(map(str,case['times'])),'--camera-x','137','--camera-y','-211','-o',str(destination)]
                if case['viewport']: command.append('--viewport')
                result=subprocess.run(command,capture_output=True,timeout=120)
                (args.output/(case['name']+'.log')).write_bytes(result.stdout+result.stderr)
                assert result.returncode==0,(case['name'],result.stdout[-2000:],result.stderr[-2000:])
            actual=json.loads((destination/'animation.json').read_text())
            assert actual['schemaVersion']==1 and actual['sourceSha256']==package
            assert Path(actual['source']).resolve()==(ROOT/row['path']).resolve()
            for key,value in expected.items(): assert actual[key]==value,(case['name'],key,'complete field mismatch')
            for item in frames:
                with Image.open(destination/item['file']) as png:
                    assert sha(png.convert('RGBA').tobytes())==item['rgbaSha256']
                    assert png.size==(item['render']['view']['width'],item['render']['view']['height'])
            assert {p.name for p in destination.iterdir()}=={'animation.json',*(f['file'] for f in frames)}
        records.append(dict(package=package,case=case['name'],area=case['area'],node=case['node'],speed=case['speed'],viewport=case['viewport'],
            graphSha256=resource['sha256'],frames=len(frames),times=case['times'],referenceSha256=sha((directory/'reference.json').read_bytes())))
        print(f'{"Verified" if args.dll else "Prepared"} {len(records)}/{len(cases)} {case["name"]}',flush=True)
    assert originals=={name:sha(Path(name).read_bytes()) for name in originals}
    report=dict(packages=len({r['package'] for r in records}),cases=len(records),frames=sum(r['frames'] for r in records),
        graphPayloads=len({r['graphSha256'] for r in records}),sourceFilesUnchanged=len(originals),variants=records)
    target=ROOT/('output/mobile-pg-animation-validation.json' if args.dll else 'output/mobile-pg-animation-render-reference.json')
    target.write_text(json.dumps(report,indent=2)+'\n')
    print(json.dumps({k:v for k,v in report.items() if k!='variants'},indent=2))


if __name__=='__main__': main()

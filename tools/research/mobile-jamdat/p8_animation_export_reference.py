"""Independent timed P8 sprites and optional complete actual-CLI validation.

All 88 packages are covered, plus any cases needed for every path payload,
repeat count, phase mode and duration-override branch. Original Java is never
executed. Uses the independent vector clock and source-derived joint/cell/PIL
reference; optional --dll invokes only the compiled multitool.
"""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import time
from PIL import Image

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / 'tools/research/mobile-later-j2me'))
from p8_body_cell_census import read
from p8_body_generate_profiles import MODES
from p8_pose_body_reference import images
from p8_pose_joint_reference import sample
from p8_pose_render_export_smoke import commands_at_state, expected_image, resources
from p8_animation_timeline_reference import FIELDS, sample_all


def sha(raw): return hashlib.sha256(raw).hexdigest()
def load(name): return json.loads((ROOT / 'output' / (name + '.json')).read_text())
def rows(name): return {row['package']: row for row in load(name)['variants']}


def cases(corpus, data):
    candidates, selected = [], []
    for index, row in enumerate(corpus):
        package = row['package']; source = data[package]
        for level in source['levels']:
            resource = next(resource for resource in source['resources'] if resource['id'] == level['resourceId'])
            for strip in level['strips']:
                for segment_index, segment in enumerate(strip['segments']):
                    if segment['kind'] < 3 or segment['kind'] == 28: continue
                    clip = next(clip for clip in source['clips'] if clip['offset'] == segment['clipOffset'])
                    candidates.append(dict(package=package, level=level['index'], strip=strip['index'], segmentIndex=segment_index,
                        segment=segment, clip=clip, pathSha256=resource['sha256']))
        available = [case for case in candidates if case['package'] == package and case['level'] == index % 5]
        preferred = [case for case in available if case['segment']['durationOverrideUnits50Ms'] is not None] if index % 3 == 0 else []
        if not preferred: preferred = [case for case in available if case['segment']['repetitions'] > 1]
        selected.append((preferred or available)[0])
    requirements = [('path', value) for value in sorted({case['pathSha256'] for case in candidates})]
    requirements += [('repeat', value) for value in (1,2,3,4)] + [('mode', value) for value in (0,2)]
    requirements += [('override', value) for value in (False, True)]
    def matches(case, kind, value):
        return {'path': case['pathSha256'], 'repeat': case['segment']['repetitions'], 'mode': case['clip']['mode'],
                'override': case['segment']['durationOverrideUnits50Ms'] is not None}[kind] == value
    for kind, value in requirements:
        if not any(matches(case, kind, value) for case in selected):
            selected.append(next(case for case in candidates if matches(case, kind, value)))
    for case in selected:
        segment = case['segment']; duration = segment['durationMilliseconds']; repeat = segment['repetitions']
        case['times'] = sorted({0,1,(duration + 256 * repeat - 1) // (256 * repeat),duration // 2,duration - 1,duration})
        case['name'] = f'{case["package"][:12]}-l{case["level"]}-s{case["strip"]}-n{case["segmentIndex"]}'
    assert len({case['name'] for case in selected}) == len(selected)
    return selected


def profiles(package, row, pose, body, trig, projection, viewport):
    audit, part, trigonometry, projected, canvas = pose[package], body[package], trig[package], projection[package], viewport[package]
    source = dict(classSha256=audit['classSha256'], resourceBase=row['base'], frameBytes=audit['frameBytes'],
        angleBitWidth=audit['angleBitWidth'], evaluatorSha256=audit['evaluatorSha256'],
        timingMotionControllerSha256=audit['timingMotionControllerSha256'])
    assembly = dict(classSha256=audit['classSha256'], resourceBase=row['base'], viewportWidth=canvas['width'], viewportHeight=canvas['height'],
        projectionNumerator=projected['projection']['numerator'], centerSource=projected['projection']['centerSource'],
        cacheMode=MODES[part['cropAndStrideSha256']], componentDrawSha256=projected['componentDrawSha256'],
        frontSelectionSha256=projected['frontSelectionSha256'], cacheBuilderSha256=part['cropAndStrideSha256'],
        cacheDrawSha256=part['drawSha256'], sinSha256=trigonometry['helpers'][0]['sourceSha256'],
        cosSha256=trigonometry['helpers'][1]['sourceSha256'])
    return source, assembly


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dll', type=Path, help='Root-coordinated isolated CLI snapshot; omit to generate references only')
    parser.add_argument('--validate-only', action='store_true')
    parser.add_argument('--output', type=Path, default=ROOT / 'output/mobile-p8-animation-smoke')
    args = parser.parse_args()
    corpus = load('mobile-p8-body-cell-census')['variants']; by_package = {row['package']: row for row in corpus}
    data = {row['package']: json.loads((ROOT / 'output/mobile-p8-pose-reference' / (row['package'] + '.json')).read_text()) for row in corpus}
    pose = rows('mobile-p8-pose-source-audit'); body = rows('mobile-p8-body-source-audit')
    trig = rows('mobile-p8-pose-trig-audit'); projection = rows('mobile-p8-pose-body-source-audit'); viewport = rows('mobile-p8-canvas-audit')
    work = cases(corpus, data); references = ROOT / 'output/mobile-p8-animation-reference'
    references.mkdir(parents=True, exist_ok=True)
    assert not args.output.resolve().is_relative_to((ROOT / 'Sample/Builds').resolve())
    before = {row['path']: sha((ROOT / row['path']).read_bytes()) for row in corpus}
    assert all(before[row['path']] == row['package'] for row in corpus)
    checked, reference_records, pixel_cache = [], [], {}
    for case in work:
        started = time.monotonic(); package = case['package']; row = by_package[package]; source = data[package]
        directory = references / case['name']; directory.mkdir(parents=True, exist_ok=True)
        if package not in pixel_cache:
            # Bound retained reference sprites to one current package.
            pixel_cache.clear()
            pixel_cache[package] = images(read(row['path'], row['base'], include_pixels=True), MODES[body[package]['cropAndStrideSha256']])
        vector = sample_all(case['segment'], case['clip']['mode'])
        samples = [dict(order=index, **{field: bool(value) if field == 'mirror' else int(value)
                    for field, value in zip(FIELDS, vector[elapsed])}) for index, elapsed in enumerate(case['times'])]
        timeline = dict(level=case['level'], strip=case['strip'], segmentIndex=case['segmentIndex'],
            segment=case['segment'], clip=case['clip'], samples=samples)
        frames = []
        for state in samples:
            request = dict(clipId=case['segment']['kind'], phase=state['requestedPhase'], mirror=state['mirror'], viewport=False,
                playerX=state['playerX'], playerY=state['playerY'], cameraX=137, cameraY=-211)
            joint = sample(source, case['clip'], request['phase'], request['mirror'])
            positions = joint['positionsQ8']
            evaluated = dict(clipId=request['clipId'], clipOffset=case['clip']['offset'], requestedPhase=request['phase'], mirror=request['mirror'], **joint)
            evaluated['positionsQ8'] = [dict(joint=index,x=x,y=y) for index,(x,y) in enumerate(positions)]
            commands = commands_at_state(row['data'], positions, projection[package]['projection'], request)
            png, bounds, view = expected_image(commands, pixel_cache[package], viewport[package], False)
            filename = f'frame_{state["order"]:04}.png'; png.save(directory / filename)
            frames.append(dict(order=state['order'],file=filename,rgbaSha256=sha(png.tobytes()),
                render=dict(pose=evaluated,request=request,bounds=bounds,view=view,components=commands)))
        expected = dict(packageSha256=package, sourcePath=row['path'], timeline=timeline, frames=frames)
        (directory / 'reference.json').write_text(json.dumps(expected,separators=(',',':'))+'\n',encoding='utf-8',newline='\n')
        reference_records.append(dict(packageSha256=package,case=case['name'],pathSha256=case['pathSha256'],
            level=case['level'],strip=case['strip'],segmentIndex=case['segmentIndex'],times=case['times'],
            frames=len(frames),referenceSha256=sha((directory/'reference.json').read_bytes())))
        if args.dll:
            output = args.output.resolve() / case['name']
            if not args.validate_only:
                result = subprocess.run(['dotnet',str(args.dll),'p8-animation',str(ROOT/row['path']),
                    '--level',str(case['level']),'--strip',str(case['strip']),'--segment',str(case['segmentIndex']),
                    '--milliseconds',','.join(map(str,case['times'])),'--camera-x','137','--camera-y','-211','-o',str(output)],capture_output=True)
                args.output.mkdir(parents=True,exist_ok=True)
                (args.output / (case['name'] + '.cli.log')).write_bytes(result.stdout+result.stderr)
                assert result.returncode==0,(case['name'],result.returncode,result.stdout[-2500:],result.stderr[-2500:])
            actual=json.loads((output/'animation.json').read_text())
            expected_pose, expected_assembly=profiles(package,row,pose,body,trig,projection,viewport)
            assert actual['schemaVersion']==1 and actual['sourceSha256']==package
            assert Path(actual['source']).resolve()==(ROOT/row['path']).resolve()
            assert actual['poseProfile']==expected_pose and actual['assemblyProfile']==expected_assembly
            assert actual['resources']==resources(row['path'],row['base'])
            assert actual['phaseCallerSha256']=='609a5a2f1e987d9111cb18cd0bea04f06f7b2b0904f5749cbe596f025ebc8896'
            assert actual['placementSha256']=='5e4e8a1f8db7bfb2c818df26768ee9bdd1bbab630363137705539fc3e09508bd'
            assert actual['timeline']==timeline and actual['poseData']==source and actual['body']==row['data']
            assert actual['frames']==frames,(case['name'],'complete ordered render metadata')
            assert any('No wall-clock rate or FPS inferred' in limit for limit in actual['limitations'])
            for frame in frames:
                with Image.open(output/frame['file']) as png:
                    assert sha(png.convert('RGBA').tobytes())==frame['rgbaSha256']
                    assert png.size==(frame['render']['view']['width'],frame['render']['view']['height'])
            assert {path.name for path in output.iterdir()}=={'animation.json',*(frame['file'] for frame in frames)}
            checked.append(dict(**reference_records[-1],seconds=time.monotonic()-started))
        print(f'{"Validated" if args.dll else "Prepared"} {len(reference_records)}/{len(work)} timed P8 cases',flush=True)
    after={row['path']:sha((ROOT/row['path']).read_bytes()) for row in corpus}
    assert before==after
    summary=dict(packages=88,cases=len(work),frames=sum(row['frames'] for row in reference_records),
        pathPayloads=len({row['pathSha256'] for row in reference_records}),originalPackagesUnchanged=88)
    report=dict(summary=summary,referenceCases=reference_records,actualCases=checked)
    target=ROOT/('output/mobile-p8-animation-validation.json' if args.dll else 'output/mobile-p8-animation-render-reference.json')
    target.write_text(json.dumps(report,indent=2)+'\n',encoding='utf-8',newline='\n')
    print(json.dumps(summary,indent=2))


if __name__=='__main__':main()

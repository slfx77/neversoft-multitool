"""Actual CLI validation of all thirteen ordinary DHJ animated model bindings.

Compares full original/parsed metadata and native tick state, then reuses the
independent saved-GLB geometry/UV/normal/material/palette verifier through an
in-memory manifest normalization. Actual output files are never rewritten.
"""
import argparse
import base64
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import zipfile
from PIL import Image

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0,str(ROOT/'tools/research/mobile-native'))
from validate_mascot_model_export import validate


def sha(data):return hashlib.sha256(data).hexdigest()


class Text:
    def __init__(self,value):self.value=value
    def read_text(self):return json.dumps(self.value)


class PosePath:
    def __init__(self,path,manifest):self.path,self.manifest=path,manifest
    def with_suffix(self,suffix):return self.path if suffix=='.glb' else Text(self.manifest)
    def __str__(self):return str(self.path)


def legacy_manifest(actual, pose, source, model_raw, texture_raw):
    # Full actual parsed model is independently checked before this adapter.
    # The shared verifier's legacy schema represents the same source fields.
    result=dict(schemaVersion=1,format='MBAC v5',source=actual['modelSource'],sourceSha256=actual['modelSha256'],
        sourceBytes=len(model_raw),glbSha256=pose['glbSha256'],patternMask=pose['patternMask'],
        submittedTriangles=pose['submittedTriangles'],exportTriangles=pose['savedTriangles'],
        omittedCoincidentTriangles=pose['omittedCoincidentTriangles'],
        **{key:source[key] for key in ('formats','vertices','normals','polygons','bones','padding')},
        offsets={**source['offsets'],'footer':source['footer']['offset']},footerHex=source['footer']['hex'],
        polygonBits=dict(zip(('material','index','uv'),model_raw[source['offsets']['polygons']:source['offsets']['polygons']+3])),
        triangleCount=source['counts']['texturedTriangles'],quadCount=source['counts']['texturedQuads'],
        patterns=[dict(index=i,mask=0 if i==0 else 1<<i,selected=i==0 or bool(pose['patternMask']&(1<<i)),
                       triangles=p[1][0],quads=p[1][1]) for i,p in enumerate(source['patterns'])])
    if texture_raw is not None:result['texture']=dict(sha256=sha(texture_raw))
    return result


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('output',type=Path)
    parser.add_argument('--dll',type=Path,required=True,help='Use a root-coordinated isolated CLI snapshot')
    parser.add_argument('--validate-only',action='store_true')
    parser.add_argument('--json',type=Path,required=True)
    args=parser.parse_args()
    golden=json.loads((ROOT/'output/mobile-dhj-animation-stage/DhjAnimationPoses.json').read_text())
    corpus=json.loads((ROOT/'output/mobile-mascot-capsule.json').read_text())
    tracks=json.loads((ROOT/'output/mobile-dhj-tracks.json').read_text())
    audit=json.loads((ROOT/'output/mobile-dhj-animation-audit/source-inventory.json').read_text())
    package=golden['packageSha256']; original=next(p for p in corpus['packages'] if p['sha256']==package)
    jar_path=ROOT/original['path'];assert sha(jar_path.read_bytes())==package
    contents=jar_path.parent/'Contents'; output=args.output.resolve()
    assert not output.is_relative_to((ROOT/'Sample/Builds').resolve())
    before={str(path.relative_to(contents)):sha(path.read_bytes()) for path in contents.rglob('*') if path.is_file()}
    source_classes={k:v for k,v in next(p for p in audit['packages'] if p['package']==package)['classProfiles'].items()
                    if k in ('ct.class','x.class','af.class','bf.class','al.class','az.class','i.class')}
    variant_bindings=[]
    for variant in corpus['packages']:
        path=ROOT/variant['path']; assert sha(path.read_bytes())==variant['sha256']
        with zipfile.ZipFile(path) as variant_jar:
            assert all(sha(variant_jar.read(name))==digest for name,digest in source_classes.items())
            for binding in golden['bindings']:
                assert sha(variant_jar.read(binding['modelMember']))==binding['modelSha256']
                assert sha(variant_jar.read(binding['actionMember']))==binding['actionSha256']
                variant_bindings.append(dict(packageSha256=variant['sha256'],modelMember=binding['modelMember'],
                    modelSha256=binding['modelSha256'],actionMember=binding['actionMember'],actionSha256=binding['actionSha256']))
    assert len(variant_bindings)==169
    checked=[]
    with zipfile.ZipFile(jar_path) as jar:
        for binding in golden['bindings']:
            member=binding['modelMember']; stem=Path(member).stem
            model_raw=jar.read(member); action_raw=jar.read(binding['actionMember'])
            assert sha(model_raw)==binding['modelSha256'] and sha(action_raw)==binding['actionSha256']
            assert model_raw==(contents/member).read_bytes() and action_raw==(contents/binding['actionMember']).read_bytes()
            if binding['caller']=='rider':texture='data/3d/misc/skaters_and_decks.bmp'
            else:
                names={m['texture'] for track in tracks['resources'].values() for m in track['data']['models'] if m['model']==member}
                assert len(names)==1,(member,names)
                texture=next(iter(names))
            texture_raw=jar.read(texture); assert texture_raw==(contents/texture).read_bytes()
            folder=output/stem
            if not args.validate_only:
                result=subprocess.run(['dotnet',str(args.dll),'dhj-animation',str(contents),'--model',member,
                    '--caller',binding['caller'],'--ticks',','.join(map(str,binding['ticks'])),'--texture',texture,'-o',str(folder)],capture_output=True)
                output.mkdir(parents=True,exist_ok=True);(output/(stem+'.cli.log')).write_bytes(result.stdout+result.stderr)
                assert result.returncode==0,(member,result.returncode,result.stdout[-3000:],result.stderr[-3000:])
            actual=json.loads((folder/'animation.json').read_text())
            assert actual['schemaVersion']==1 and actual['modelSource']==member
            assert actual['modelSha256']==binding['modelSha256'] and actual['actionSha256']==binding['actionSha256']
            assert actual['actionSource']==binding['actionMember']
            assert base64.b64decode(actual['originalModel'])==model_raw and base64.b64decode(actual['originalAction'])==action_raw
            assert actual['model']==binding['model'] and actual['action']==binding['action']
            assert actual['timeline']==binding['timeline']
            assert actual['sourceClassSha256']==source_classes and actual['selectedAction']==0 and actual['initialPatternMask']==0
            assert actual['textureSource']==texture and actual['textureSha256']==sha(texture_raw)
            assert base64.b64decode(actual['originalTexture'])==texture_raw
            assert (actual['textureWidth'],actual['textureHeight'])==Image.open(contents/texture).size
            assert 'No seconds or FPS inferred' in actual['timingPolicy'] and 'explicit texture' in actual['runtimeLimits'].lower()
            assert 'portable previews' in actual['materialPolicy']
            assert len(actual['poses'])==len(binding['ticks'])
            reference={p['frame']:p for p in binding['poses']}
            source=corpus['resources'][binding['modelSha256']]['data']
            expected_names={'animation.json'}
            for pose,state in zip(actual['poses'],binding['timeline']['updates'],strict=True):
                assert (pose['order'],pose['tick'],pose['frame'])==(state['order'],state['tick'],state['frame'])
                assert pose['glb']==f'pose_{pose["order"]:04}.glb'
                path=folder/pose['glb'];assert sha(path.read_bytes())==pose['glbSha256']
                expected_names.add(pose['glb'])
                fields=legacy_manifest(actual,pose,source,model_raw,texture_raw)
                result=validate(PosePath(path,fields),model_raw,source,reference[pose['frame']],pose['patternMask'],contents/texture)
                result.update(order=pose['order'],tick=pose['tick'],frame=pose['frame'],modelMember=member)
                checked.append(result)
            assert {p.name for p in folder.iterdir()}==expected_names
            print(f'Validated {len(checked)}/104 actual DHJ selected poses',flush=True)
    after={str(path.relative_to(contents)):sha(path.read_bytes()) for path in contents.rglob('*') if path.is_file()}
    assert before==after and sha(jar_path.read_bytes())==package
    assert all(sha((ROOT/p['path']).read_bytes())==p['sha256'] for p in corpus['packages'])
    assert len(checked)==104
    summary=dict(bindings=13,poses=104,identicalVariantBindings=len(variant_bindings),originalPackagesUnchanged=13,originalFilesUnchanged=len(before),
        savedTriangles=sum(r['triangles'] for r in checked),
        omittedCoincidentTriangles=sum(len(r['omittedCoincidentTriangles']) for r in checked),
        maxPositionError=max(r['maxPositionError'] for r in checked),maxUvError=max(r['maxUvError'] for r in checked),
        changedAuthoredNormalCorners=sum(r['differingNormalCorners'] for r in checked if r['sourceHasNormals']))
    args.json.parent.mkdir(parents=True,exist_ok=True)
    args.json.write_text(json.dumps(dict(packageSha256=package,summary=summary,variantBindings=variant_bindings,poses=checked),indent=2)+'\n',encoding='utf-8',newline='\n')
    print(json.dumps(summary,indent=2))


if __name__=='__main__':main()

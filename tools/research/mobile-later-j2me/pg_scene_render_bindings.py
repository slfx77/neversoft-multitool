"""Consolidate source-proven PG placement/backdrop variation, without raster approval."""
import collections
import json
import pathlib
import struct


def main():
    profiles=json.loads(pathlib.Path('output/mobile-pg-scene-profile-bindings.json').read_text())
    loop=json.loads(pathlib.Path('output/mobile-pg-scene-loop-audit.json').read_text())
    canvases=json.loads(pathlib.Path('output/mobile-pg-scene-canvas-inventory.json').read_text())['proof']
    loops={r['package']:r for r in loop['variants']}
    factored=json.loads(pathlib.Path('output/mobile-pg-scene-factored-equivalence.json').read_text())['variants']
    inlined=json.loads(pathlib.Path('output/mobile-pg-scene-inlined-equivalence.json').read_text())
    assert not inlined['unmatched']
    branches={r['package']:r for r in factored+inlined['variants']};assert len(branches)==76
    backgrounds={r['package']:r for r in json.loads(pathlib.Path('output/mobile-pg-scene-backdrop-equivalence.json').read_text())['variants']}
    rows=[]
    for profile in profiles['variants']:
        package=profile['package'];branch=branches[package];background=backgrounds[package]
        code=loop['proof'][loops[package]['placementSha256']]['normalized']
        # Explicitly join source camera Y across both rendering bodies.
        original=canvases[profile['sceneRenderer']['methodSha256']][2]
        # Shared normalized proof keeps one representative's member names. Join
        # this package's actual fields by its own layer-loop switch default.
        whole=loops[package];start=next(i for i,op in enumerate(original) if op['offset']==whole['start'])
        switch=original[start+6];operand=bytes.fromhex(switch['operandHex']);padding=(-(switch['offset']+1))%4
        jump=struct.unpack('>i',operand[padding:padding+4])[0]
        raw=[op for op in original if switch['offset']+jump<=op['offset']<whole['end']]
        camera_fields=[op['ref'] for op in raw if op['op']==180 and op['ref'][2]=='I'][:2]
        assert camera_fields[1]==profile['canvas']['cameraYField'],(package,camera_fields)
        if background['backdrops']:
            shifts=[op['ref'] for i,op in enumerate(original[:-2]) if
                profile['canvas']['firstFillOffset']<op['offset']<profile['canvas']['secondFillOffset'] and
                op['op']==180 and op['ref'][2]=='I' and original[i+1]['literal']==8 and original[i+2]['op']==120]
            assert shifts==[camera_fields[0]],(package,shifts,camera_fields)
        calls=[]
        if profile['pointChainMode']=='direct-triangles':
            bodies=[code]+[profiles['helperProof'][h['normalizedSha256']] for h in profile['helpers']
                if h['method'][1]=='(Ljavax/microedition/lcdui/Graphics;IIIII)V']
            for body in bodies:
                for op,literal,ref,operand in body:
                    if ref and ref[1]=='fillTriangle' and ref not in calls:calls.append(ref)
            assert len(calls)==1 and calls[0][0] in ('javax/microedition/lcdui/Graphics','com/nokia/mid/ui/DirectGraphics'),(package,calls)
        kind=branch.get('kind','factored')
        clipped=branch.get('clipColoredRectangleX',False) or kind=='x-clipped-rectangle-direct'
        rows.append(dict(package=package,canvas=profile['canvas'],sourceClasses=profile['requiredOriginalClasses'],
            selectedAreaLoader=profile['selectedAreaLoader'],sceneRenderer=profile['sceneRenderer'],
            placementBodySha256=branch['originalPlacementSha256'],placementTemplate=branch['template'],
            backdropBodySha256=background['sourceBodySha256'],backdropTemplate=background['template'],
            backdropImages=background['backdrops'],cameraXField=camera_fields[0],cameraYField=camera_fields[1],
            movingPickupOffset=branch['movingPickupOffset'],clipColoredRectangleX=clipped,
            rectangleRepair='brown-full-width-and-dark-area7' if kind=='brown-full-width-and-dark-area7-repair' else 'none',
            pointChainMode=profile['pointChainMode'],triangleCall=calls[0] if calls else None,
            imageLoadPolicy=profile['imageLoadPolicy'],unusedImageCachePolicy=profile['unusedImageCachePolicy'],
            sourceAudit='complete selected-area loader, image/cache helpers, non-rider placement branch and backdrop body',
            rasterApproved=False))
    counts=dict(packages=len(rows),pointChainModes=dict(collections.Counter(r['pointChainMode'] for r in rows)),
        triangleApis=dict(collections.Counter(r['triangleCall'][0] if r['triangleCall'] else 'cached-images' for r in rows)),
        clippedRectangles=sum(r['clipColoredRectangleX'] for r in rows),repairedRectangles=sum(r['rectangleRepair']!='none' for r in rows),
        movingPickupOffsets=sum(r['movingPickupOffset'] for r in rows),backdropPackages=sum(r['backdropImages']!=0 for r in rows))
    pathlib.Path('output/mobile-pg-scene-render-bindings.json').write_text(json.dumps(dict(counts=counts,variants=rows,
        limitation='Source proof preserves explicit native variants. Independent draw-call/pixel references still authorize production raster profiles.'),indent=2))
    print(json.dumps(counts,indent=2))


if __name__=='__main__':main()

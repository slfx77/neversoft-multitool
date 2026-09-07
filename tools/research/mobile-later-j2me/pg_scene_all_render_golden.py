"""Compact all-76 PG native-view golden with exact source-call canonical hashes."""
import base64
import collections
import hashlib
import json
import pathlib


def digest(data):return hashlib.sha256(data).hexdigest()


def canonical(call):
    kind=call['kind'];fields=[call['layer'],call['placement'],kind,*call['clip']]
    assert kind in ('fillRect','drawImage','fillTriangle')
    fields+=['-']*4 if kind=='fillTriangle' else [call[k] for k in ('x','y','width','height')]
    fields+=[bytes(call['color']).hex() if kind!='drawImage' else '-']
    if kind=='drawImage':
        source=call['source']
        if isinstance(source[0],int):source_fields=['bank',source[0],source[1],-1]
        elif source[0]=='backdrop':source_fields=['backdrop',-1,source[1],-1]
        else:
            assert source[0]=='chain' and len(source)==4
            source_fields=source
        fields+=source_fields
    else:fields+=['-']*4
    fields+=[call['api'] if kind=='fillTriangle' else '-']
    fields+=[','.join(str(value) for point in call['points'] for value in point) if kind=='fillTriangle' else '-']
    assert len(fields)==18
    return '|'.join(map(str,fields))+'\n'


def main():
    assert canonical(dict(layer=2,placement=3,kind='drawImage',clip=[0,0,128,160],x=4,y=5,width=6,height=7,source=[2,9])) == \
        '2|3|drawImage|0|0|128|160|4|5|6|7|-|bank|2|9|-1|-|-\n'
    assert canonical(dict(layer=3,placement=1,kind='fillTriangle',clip=[0,0,128,160],color=[65,47,18],
        api='com/nokia/mid/ui/DirectGraphics',points=[[0,1],[2,3],[4,5]])) == \
        '3|1|fillTriangle|0|0|128|160|-|-|-|-|412f12|-|-|-|-|com/nokia/mid/ui/DirectGraphics|0,1,2,3,4,5\n'
    root=pathlib.Path('output/mobile-pg-scene-all-render-reference')
    reference=json.loads((root/'summary.json').read_text());assert len(reference)==3600
    census={row['package']:row for row in json.loads(pathlib.Path('output/mobile-pg-scene-census.json').read_text())['variants']}
    bindings=json.loads(pathlib.Path('output/mobile-pg-scene-render-bindings.json').read_text())['variants']
    profiles=[dict(package=row['package'],outputPath=census[row['package']]['outputPath'],
        viewport=[row['canvas']['width'],row['canvas']['height']],projection=row['canvas']['projection'],
        pointChainMode=row['pointChainMode'],triangleApi=row['triangleCall'][0] if row['triangleCall'] else None,
        clipColoredRectangleX=row['clipColoredRectangleX'],rectangleRepair=row['rectangleRepair'],
        movingPickupOffset=row['movingPickupOffset'],backdropImages=row['backdropImages']) for row in bindings]
    views=[];pixels=0;calls=collections.Counter();apis=collections.Counter()
    for path in sorted(root.glob('*/area_*/*/calls.json')):
        row=json.loads(path.read_text());png=path.with_name('view.png').read_bytes()
        lines=''.join(canonical(call) for call in row['calls']).encode('ascii')
        triangles=[call['points'] for call in row['calls'] if call['kind']=='fillTriangle']
        views.append(dict(package=row['package'],area=row['area'],camera=row['camera'],viewport=row['viewport'],
            cameraSelectionSource=row['cameraSelectionSource'],pngBase64=base64.b64encode(png).decode('ascii'),
            pngSha256=digest(png),rgbaSha256=row['rgbaSha256'],orderedCallsSha256=digest(lines),
            drawCalls=len(row['calls']),trianglePoints=triangles))
        pixels+=row['viewport'][0]*row['viewport'][1]
        for call in row['calls']:
            calls[call['kind']]+=1
            if call['kind']=='fillTriangle':apis[call['api']]+=1
    assert len(views)==3600 and sum(calls.values())==189297
    output=dict(packages=76,viewCount=len(views),pixels=pixels,drawCalls=sum(calls.values()),callKinds=dict(calls),triangleApis=dict(apis),
        canonicalFormat='layer|placement|kind|clipL|clipT|clipR|clipB|x|y|w|h|colorHex|sourceKind|sourceLayer|sourceIndex|sourceSegment|api|pointsCSV; ASCII, LF after every call',
        trianglePolicy='Pillow reference coverage; compare declared MIDP/Nokia edges separately. Cached images have exact procedural coverage.',
        profiles=profiles,views=views)
    target=pathlib.Path('output/mobile-pg-render-staging/MobilePgSceneAllViews.json');target.parent.mkdir(exist_ok=True)
    target.write_text(json.dumps(output,separators=(',',':')))
    print(json.dumps(dict(path=str(target),bytes=target.stat().st_size,packages=76,views=len(views),pixels=pixels,calls=sum(calls.values()))))


if __name__=='__main__':main()

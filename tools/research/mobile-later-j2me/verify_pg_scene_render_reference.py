"""Verify complete PG native reference artifacts and unchanged initial 96 views."""
import collections
import hashlib
import json
import pathlib
from PIL import Image


def main():
    root=pathlib.Path('output/mobile-pg-scene-all-render-reference')
    summary=json.loads((root/'summary.json').read_text())
    assert len(summary)==3600 and len({row['package'] for row in summary})==76
    indexed={(row['package'],row['area'],tuple(row['camera'])):row for row in summary}
    assert len(indexed)==3600
    old=pathlib.Path('output/mobile-pg-scene-render-reference')
    previous=json.loads((old/'summary.json').read_text());assert len(previous)==96
    for expected in previous:
        actual=indexed[expected['package'],expected['area'],tuple(expected['camera'])]
        assert actual['rgbaSha256']==expected['rgbaSha256']
        directory=old/expected['package'][:8]/f"area_{expected['area']:02d}"
        candidates=[path for path in directory.glob('*/calls.json') if json.loads(path.read_text())['camera']==expected['camera']]
        assert len(candidates)==1
        reference=json.loads(candidates[0].read_text())['calls']
        current=json.loads((root/candidates[0].relative_to(old)).read_text())['calls']
        assert reference==[{k:v for k,v in call.items() if k!='api'} for call in current]
    calls=collections.Counter();apis=collections.Counter();selections=collections.Counter()
    cached=0;pixels=0;views=0
    for path in root.glob('*/area_*/*/calls.json'):
        row=json.loads(path.read_text());key=row['package'],row['area'],tuple(row['camera'])
        assert key in indexed
        with Image.open(path.with_name('view.png')) as encoded:
            image=encoded.convert('RGBA');assert list(image.size)==row['viewport']
            assert hashlib.sha256(image.tobytes()).hexdigest()==row['rgbaSha256']==indexed[key]['rgbaSha256']
        assert len(row['calls'])==indexed[key]['drawCalls']
        pixels+=image.width*image.height;views+=1;selections[row['cameraSelectionSource']]+=1
        for call in row['calls']:
            calls[call['kind']]+=1
            if 'api' in call:apis[call['api']]+=1
            if call['kind']=='drawImage' and call['source'][0]=='chain':cached+=1
    assert views==3600 and sum(calls.values())==189297
    result=dict(packages=76,views=views,original96Unchanged=96,pixels=pixels,calls=dict(calls),
        triangleApis=dict(apis),cachedDraws=cached,cameraSelections=dict(selections))
    (root/'verification.json').write_text(json.dumps(result,indent=2))
    print(json.dumps(result,indent=2))


if __name__=='__main__':main()

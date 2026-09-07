"""Package independent Java-consumer draw calls and Pillow PNGs for C# comparison.

This copies previously source-verified reference output; it never invokes the
production renderer. Triangle coverage is checked separately from authored calls.
"""
import base64
import hashlib
import json
import pathlib


def main():
    root = pathlib.Path('output/mobile-pg-scene-render-reference')
    summary = json.loads((root / 'summary.json').read_text())
    typed = {row['package']: row for row in json.loads(pathlib.Path(
        'tests/NeversoftMultitool.Tests/GoldenFiles/MobilePgScenes.json').read_text())['variants']}
    views = []
    for path in sorted(root.rglob('calls.json')):
        proof = json.loads(path.read_text())
        png = (path.parent / 'view.png').read_bytes()
        proof['referencePng'] = base64.b64encode(png).decode('ascii')
        proof['referencePngSha256'] = hashlib.sha256(png).hexdigest()
        views.append(proof)
    assert len(views) == len(summary) == 96
    assert sum(len(view['calls']) for view in views) == 4638
    result = dict(profiles=[typed[sha] for sha in sorted({view['package'] for view in views})], views=views)
    output = pathlib.Path('output/mobile-pg-render-staging/MobilePgSceneRenders.json')
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(result, separators=(',', ':')))
    print(json.dumps(dict(views=len(views), calls=sum(len(view['calls']) for view in views), bytes=output.stat().st_size)))


if __name__ == '__main__':
    main()

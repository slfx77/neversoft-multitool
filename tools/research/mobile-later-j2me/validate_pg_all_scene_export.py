"""Run all 76 PG originals through the CLI and compare all 900 origin-camera scenes."""
import argparse
import base64
import io
import json
import pathlib
import subprocess

import numpy as np
from PIL import Image
from pg_scene_all_render_golden import canonical
from validate_pg_scene_export import binary, digest, near_edge, read, validate_data
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402


def native_call(call):
    result = dict(layer=call['layer'], placement=call['placement'], kind=call['kind'],
        clip=[call['clip'][key] for key in ('left', 'top', 'right', 'bottom')])
    if call['kind'] == 'fillTriangle':
        result.update(points=[[p['x'], p['y']] for p in call['points']], api=call['api'])
    else:
        result.update({key: call[key] for key in ('x', 'y', 'width', 'height')})
    if call['kind'] == 'drawImage':
        source = call['source']
        if source['kind'] == 'chain': result['source'] = ['chain', source['layer'], source['index'], source['segment']]
        elif source['kind'] == 'backdrop': result['source'] = ['backdrop', source['index']]
        else:
            assert source['kind'] == 'bank'
            result['source'] = [source['layer'], source['index']]
    else: result['color'] = list(binary(call['color']))
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dll', type=pathlib.Path, required=True)
    parser.add_argument('--output', type=pathlib.Path, default=pathlib.Path('output/mobile-pg-all-scene-cli-smoke'))
    args = parser.parse_args()
    args.output.mkdir(parents=True, exist_ok=True)
    goldens = pathlib.Path('tests/NeversoftMultitool.Tests/GoldenFiles')
    golden = read(goldens / 'MobilePgSceneAllViews.json')
    rows = read(goldens / 'MobilePgScenes.json')['variants']
    references = {(row['package'], row['area']): row for row in golden['views'] if row['camera'] == [0, 0]}
    assert len(references) == 900
    profiles = {row['package']: row for row in golden['profiles']}
    packages = []; views = []
    for row in rows:
        original = package_in(pathlib.Path('Sample/Builds', row['outputPath']))
        before = {str(path): digest(path.read_bytes()) for path in original.parent.iterdir() if path.is_file()}
        assert before[str(original)] == row['package']
        destination = args.output / row['package'][:12]
        result = subprocess.run(['dotnet', str(args.dll.resolve()), 'pg-scene', str(original), '-o', str(destination)], capture_output=True, text=True)
        assert result.returncode == 0, (row['package'], result.stdout, result.stderr)
        assert before == {str(path): digest(path.read_bytes()) for path in original.parent.iterdir() if path.is_file()}
        packages.append(validate_data(destination, row))
        manifest = read(destination / 'scene-data.json')
        for selected in manifest['views']:
            reference = references[(row['package'], selected['area'])]
            plan = read(destination / selected['file'])
            assert plan['camera'] == dict(x=0, y=0)
            calls = [native_call(call) for call in plan['calls']]
            assert len(calls) == reference['drawCalls']
            assert digest(''.join(canonical(call) for call in calls).encode('ascii')) == reference['orderedCallsSha256'], (row['package'], selected['area'], 'calls')
            png_bytes = base64.b64decode(reference['pngBase64'])
            assert digest(png_bytes) == reference['pngSha256']
            with Image.open(io.BytesIO(png_bytes)) as png: expected = np.asarray(png.convert('RGBA'))
            with Image.open(destination / f"area_{selected['area']:02d}/scene.png") as png: actual = np.asarray(png.convert('RGBA'))
            assert actual.shape == expected.shape
            assert digest(expected.tobytes()) == reference['rgbaSha256']
            differences = np.argwhere(np.any(actual != expected, axis=2))
            if profiles[row['package']]['pointChainMode'] == 'cached-indexed-triangles': assert len(differences) == 0
            for y, x in differences:
                assert near_edge(int(x), int(y), reference['trianglePoints']), (row['package'], selected['area'], int(x), int(y))
            views.append(dict(package=row['package'], area=selected['area'], calls=len(calls), pixels=actual.shape[0] * actual.shape[1],
                rgbaSha256=digest(actual.tobytes()), triangleEdgeDifferences=len(differences)))
        if len(packages) % 8 == 0: print(f'Verified {len(packages)} packages and {len(views)} views', flush=True)
    assert len(packages) == 76 and len(views) == 900
    assert sum(row['generatedImages'] for row in packages) == 420
    report = dict(packages=packages, views=views, originalsUnchanged=True,
        policy='Ordered source calls exact; cached views exact; direct-triangle differences restricted to declared one-pixel edges.')
    (args.output / 'verification.json').write_text(json.dumps(report, indent=2))
    print(json.dumps(dict(packages=len(packages), views=len(views), calls=sum(row['calls'] for row in views),
        pixels=sum(row['pixels'] for row in views), generatedImages=420, edgeDifferences=sum(row['triangleEdgeDifferences'] for row in views))), flush=True)


if __name__ == '__main__': main()

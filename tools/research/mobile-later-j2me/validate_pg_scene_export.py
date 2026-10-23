"""Actual PG CLI outputs versus independently decoded originals and source draw calls."""
import argparse
import base64
import hashlib
import json
import pathlib
import subprocess
from PIL import Image
import sys as _sys
_sys.path.insert(0, str(__import__('pathlib').Path(__file__).resolve().parents[2] / 'common'))
from sample_paths import mobile_package, mobile_packages, package_in  # noqa: E402


def digest(raw): return hashlib.sha256(raw).hexdigest()
def binary(value): return bytes(value) if isinstance(value, list) else base64.b64decode(value)
def read(path): return json.loads(path.read_text(encoding='utf-8-sig'))


def canonical(data, directory):
    lines = []
    def add(*values): lines.append('|'.join('-' if value is None else str(value) for value in values) + '\n')
    def image(item):
        add('image', item['index'], item['resourceId'], item['offset'], item['recordLength'], item['encodedLength'],
            item['width'], item['height'], item['encodedSha256'], item['rgbaSha256'])
    b = data['bindings']
    add('bindings', b['matrixResource'], b['imageBanksResource'], b['imageOffsetsResource'], b['visibilityResource'])
    add('scales', *[value for pair in data['scales'] for value in (pair['x'], pair['y'])])
    add('visibility', *binary(data['visibility']))
    for group in data['definitions']:
        add('group', group['layer'], group['offset'], group['end'], len(group['records']))
        for record in group['records']:
            add('definition', record['index'], record['offset'], record['flags'], int(record['placeholder']),
                binary(record['rawBytes']).hex(), binary(record['color']).hex(), record['slopeRun'], record['slopeRise'], len(record['points']))
            for point in record['points']: add('point', point['x'], point['y'])
    for area in data['areas']:
        add('area', area['index'], area['backdrop'])
        for layer in area['layers']:
            add('layer', layer['index'], layer['resourceId'], len(layer['placements']))
            for p in layer['placements']:
                add('placement', p['index'], p['offset'], p['end'], p['flags'], p['definition'], p['definitionOffset'],
                    p['rawX24'], p['rawY24'], p['x'], p['y'], p['extentX'], p['extentY'], binary(p['rawBytes']).hex())
    for backdrop in data['backdrops']:
        add('backdrop', backdrop['index'], binary(backdrop['upperColor']).hex(), binary(backdrop['lowerColor']).hex(), int(backdrop['image'] is not None))
        if backdrop['image'] is not None: image(backdrop['image'])
    for bank in data['imageBanks']:
        add('bank', bank['slot'], bank['atlasResource'], bank['offsetsResource'], len(bank['images']))
        for item in bank['images']: image(item)
    for item in data['collectibles']:
        add('collectible', item['slot'], item['globalSlot']); image(item['image'])
    for item in data['resources']:
        raw = (directory / f"resources/resource_{item['resourceId']:03d}.bin").read_bytes()
        assert digest(raw) == item['sha256']
        add('resource', item['resourceId'], len(raw), item['sha256'])
    return digest(''.join(lines).encode('ascii'))


def validate_data(directory, row):
    manifest = read(directory / 'scene-data.json')
    assert manifest['schemaVersion'] == 1 and manifest['knownOriginalPackage']
    assert manifest['sourceSha256'] == row['package']
    assert canonical(manifest['data'], directory) == row['completeDataSha256']
    expected = {'scene-data.json'}
    for source in manifest['resourceRoutes']:
        name = f"resources/resource_{source['resourceId']:03d}.bin"; expected.add(name)
        raw = (directory / name).read_bytes()
        assert len(raw) == source['length'] and digest(raw) == source['sha256']
    for image in manifest['images']:
        expected.add(image['file'])
        with Image.open(directory / image['file']) as png:
            assert list(png.size) == [image['source']['width'], image['source']['height']]
            assert digest(png.convert('RGBA').tobytes()) == image['source']['rgbaSha256']
    caches = manifest.get('pointChainCaches', [])
    if caches:
        cache_rows = read(pathlib.Path('tests/NeversoftMultitool.Tests/GoldenFiles/MobilePgPointChains.json'))['variants']
        proof = next(item for item in cache_rows if item['package'] == row['package'])
        assert len(caches) == len(proof['pointChains'])
        for chain, original in zip(caches, proof['pointChains']):
            assert chain['layer'] == original['layer'] and chain['definition'] == original['index']
            assert [chain['nativeBounds']['x'], chain['nativeBounds']['y']] == original['nativeBounds']
            assert chain['sourceScaleIndex'] == 8 and chain['projectionDivisor'] == proof['projection']
            assert len(chain['segments']) == len(original['cachedSegments'])
            for segment, reference in zip(chain['segments'], original['cachedSegments']):
                assert [segment['index'], segment['width'], segment['height'], segment['generated']] == [reference[k] for k in ('segment', 'width', 'height', 'generated')]
                if not segment['generated']: assert segment['file'] is None; continue
                expected.add(segment['file'])
                assert segment['rgbaSha256'] == reference['rgbaSha256'] and segment['drawAnchor'] == 36
                with Image.open(directory / segment['file']) as png:
                    assert list(png.size) == [reference['width'], reference['height']]
                    assert digest(png.convert('RGBA').tobytes()) == reference['rgbaSha256']
    for view in manifest['views']:
        expected.add(view['file']); prefix = f"area_{view['area']:02d}/"
        expected.update(prefix + name for name in ['backdrop.png', 'scene.png', *[f'layer_{layer:02d}.png' for layer in range(6)]])
    assert {path.relative_to(directory).as_posix() for path in directory.rglob('*') if path.is_file()} == expected
    return dict(package=row['package'], files=len(expected), images=len(manifest['images']), resources=len(manifest['resourceRoutes']),
        generatedImages=sum(segment['generated'] for chain in caches for segment in chain['segments']))


def native_call(call):
    result = dict(layer=call['layer'], placement=call['placement'], kind=call['kind'],
        clip=[call['clip'][key] for key in ('left', 'top', 'right', 'bottom')])
    if call['kind'] == 'fillTriangle': result['points'] = [[p['x'], p['y']] for p in call['points']]
    else: result.update({key: call[key] for key in ('x', 'y', 'width', 'height')})
    if call['kind'] == 'drawImage':
        source = call['source']; result['source'] = ['backdrop' if source['kind'] == 'backdrop' else source['layer'], source['index']]
    else: result['color'] = list(binary(call['color']))
    return result


def near_edge(x, y, triangles):
    for triangle in triangles:
        for a, b in zip(triangle, triangle[1:] + triangle[:1]):
            if not(min(a[0], b[0])-1 <= x <= max(a[0], b[0])+1 and min(a[1], b[1])-1 <= y <= max(a[1], b[1])+1): continue
            dx, dy = b[0]-a[0], b[1]-a[1]
            if abs(dx*(y-a[1])-dy*(x-a[0])) <= abs(dx)+abs(dy): return True
    return False


def main():
    parser = argparse.ArgumentParser(); parser.add_argument('--dll', type=pathlib.Path, required=True)
    parser.add_argument('--output', type=pathlib.Path, default=pathlib.Path('output/mobile-pg-scene-cli-smoke'))
    parser.add_argument('--cached-only', action='store_true', help='Validate the added cache outputs across all21 cached originals')
    args = parser.parse_args(); args.output.mkdir(parents=True, exist_ok=True)
    rows = read(pathlib.Path('tests/NeversoftMultitool.Tests/GoldenFiles/MobilePgScenes.json'))['variants']
    by_hash = {row['package']: row for row in rows}
    if args.cached_only:
        cached = {row['package'] for row in read(pathlib.Path('tests/NeversoftMultitool.Tests/GoldenFiles/MobilePgPointChains.json'))['variants']}
        rows = [row for row in rows if row['package'] in cached]
    def run(row, destination, options):
        original = package_in(pathlib.Path('Sample/Builds', row['outputPath']))
        assert digest(original.read_bytes()) == row['package']
        completed = subprocess.run(['dotnet', str(args.dll), 'pg-scene', str(original), '-o', str(destination), *options], capture_output=True, text=True)
        assert completed.returncode == 0, (row['package'], completed.stdout, completed.stderr)
        assert digest(original.read_bytes()) == row['package']
    data_outputs = []
    for row in rows:
        destination = args.output / 'data' / row['package'][:12]
        run(row, destination, ['--data-only'])
        data_outputs.append(validate_data(destination, row))
        if len(data_outputs) % 16 == 0: print(f'verified {len(data_outputs)} original data exports', flush=True)
    view_outputs = []
    for reference_path in ([] if args.cached_only else sorted(pathlib.Path('output/mobile-pg-scene-render-reference').rglob('calls.json'))):
        reference = read(reference_path); row = by_hash[reference['package']]
        destination = args.output / 'views' / reference_path.parent.relative_to('output/mobile-pg-scene-render-reference')
        options = ['--area', str(reference['area']), '--camera-x', str(reference['camera'][0]), '--camera-y', str(reference['camera'][1])]
        run(row, destination, options); validate_data(destination, row)
        view = read(destination / f"area_{reference['area']:02d}/scene.json")
        assert [native_call(call) for call in view['calls']] == reference['calls']
        with Image.open(destination / f"area_{reference['area']:02d}/scene.png") as png: actual = png.convert('RGBA').tobytes()
        with Image.open(reference_path.parent / 'view.png') as png: expected = png.convert('RGBA').tobytes()
        assert digest(expected) == reference['rgbaSha256'] and len(actual) == len(expected)
        triangles = [call['points'] for call in reference['calls'] if call['kind'] == 'fillTriangle']
        differences = 0; width = reference['viewport'][0]
        for offset in range(0, len(actual), 4):
            if actual[offset:offset+4] == expected[offset:offset+4]: continue
            pixel = offset//4; assert near_edge(pixel % width, pixel//width, triangles), (reference_path, pixel)
            differences += 1
        view_outputs.append(dict(package=row['package'], area=reference['area'], camera=reference['camera'],
            calls=len(view['calls']), rgbaSha256=digest(actual), pixels=len(actual)//4, triangleEdgeDifferences=differences))
    assert len(data_outputs) == (21 if args.cached_only else 76) and len(view_outputs) == (0 if args.cached_only else 96)
    assert sum(row['calls'] for row in view_outputs) == (0 if args.cached_only else 4638)
    assert sum(row['triangleEdgeDifferences'] for row in view_outputs) == (0 if args.cached_only else 219)
    if args.cached_only: assert sum(row['generatedImages'] for row in data_outputs) == 420
    report = dict(dataExports=data_outputs, views=view_outputs, originalsUnchanged=True,
        policy='All ordered calls exact; direct-triangle pixel coverage differences confined to documented one-pixel edges.')
    (args.output / 'verification.json').write_text(json.dumps(report, indent=2))
    print(json.dumps(dict(dataExports=len(data_outputs), nativeViews=len(view_outputs), calls=sum(row['calls'] for row in view_outputs),
        pixels=sum(row['pixels'] for row in view_outputs), edgeDifferences=sum(row['triangleEdgeDifferences'] for row in view_outputs),
        generatedImages=sum(row['generatedImages'] for row in data_outputs))), flush=True)


if __name__ == '__main__': main()

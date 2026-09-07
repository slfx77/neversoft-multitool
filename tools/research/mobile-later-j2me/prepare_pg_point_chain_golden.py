"""Retain the independent original cache-image proofs needed by corpus tests."""
import json
import pathlib


def main():
    inventory = json.loads(pathlib.Path('output/mobile-pg-scene-cache-reference/inventory.json').read_text())
    sources = {row['package']: row for row in json.loads(pathlib.Path(
        'tests/NeversoftMultitool.Tests/GoldenFiles/MobilePgScenes.json').read_text())['variants']}
    rows = [dict(package=row['package'], outputPath=sources[row['package']]['outputPath'],
        projection=row['projection'], pointChains=row['pointChains'])
        for row in inventory['variants'] if row['mode'] == 'cached-indexed-triangles']
    segments = [segment for row in rows for chain in row['pointChains'] for segment in chain['cachedSegments'] if segment['generated']]
    assert len(rows) == 21 and len(segments) == 420
    assert sum(segment['width'] * segment['height'] for segment in segments) == 136961
    output = pathlib.Path('output/mobile-pg-render-staging/MobilePgPointChains.json')
    output.write_text(json.dumps(dict(variants=rows), separators=(',', ':')))
    print(json.dumps(dict(packages=len(rows), images=len(segments), pixels=136961, bytes=output.stat().st_size)))


if __name__ == '__main__': main()

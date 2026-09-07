"""Check complete p8-sprites manifests and every actual PNG independently.

Usage: python p8_body_export_reference.py ORIGINAL.jar EXPORT_DIRECTORY
Only reads the game JAR and exported files; never executes game classes.
"""
import hashlib
import json
import pathlib
import sys
import zipfile
from PIL import Image
from p8_body_cell_census import read
from p8_body_generate_profiles import MODES


def verify(package, output):
    package, output = pathlib.Path(package), pathlib.Path(output)
    with zipfile.ZipFile(package) as jar:
        canvas_hash = hashlib.sha256(jar.read('a.class')).hexdigest()
    audit = json.loads(pathlib.Path('output/mobile-p8-body-source-audit.json').read_text())
    profile = next(row for row in audit['variants'] if row['classSha256'] == canvas_hash)
    base = profile['routes']['-1']['resourceId'] + 1
    expected = read(package, base, include_pixels=True)
    manifest = json.loads((output / 'body.json').read_text())
    assert manifest['sourceSha256'] == hashlib.sha256(package.read_bytes()).hexdigest()
    assert manifest['cacheMode'] == MODES[profile['cropAndStrideSha256']]
    assert manifest['data'] == expected['data'], 'complete typed metadata differs'
    hashes, files = {}, {'body.json'}
    for source, atlas in zip(expected['records'], expected['data']['atlases']):
        items = [(atlas['fileName'], source['rgba'], atlas['width'], atlas['height'])] if atlas['encodedLength'] else []
        items += [(cell['fileName'], image['rgba'], cell['width'], cell['height'])
                  for cell, image in zip(atlas['cells'], source['cropped'])]
        for name, rgba, width, height in items:
            with Image.open(output / name) as image:
                assert image.size == (width, height), name
                assert image.convert('RGBA').tobytes() == rgba, name
            files.add(name)
            hashes[name] = hashlib.sha256(rgba).hexdigest()
    actual = {path.relative_to(output).as_posix() for path in output.rglob('*') if path.is_file()}
    assert actual == files, dict(missing=sorted(files - actual), extra=sorted(actual - files))
    return dict(package=manifest['sourceSha256'], cacheMode=manifest['cacheMode'],
                atlasCount=expected['counts']['atlases'], cellCount=expected['counts']['cells'],
                typedSha256=expected['typedSha256'], pngCount=len(hashes), rgbaHashes=hashes)


if __name__ == '__main__':
    print(json.dumps(verify(sys.argv[1], sys.argv[2]), indent=2))

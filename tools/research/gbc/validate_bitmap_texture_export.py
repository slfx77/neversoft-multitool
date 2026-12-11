"""Check actual Windows Texture PNGs against independent source/native references.

Schema 2 verifies exact per-route names, metadata counts and every RGBA pixel hash
against the original reference, not hashes emitted by the application. Retained
schema 1 reports use their previously independently checked preview inventory.
"""
from __future__ import annotations

import argparse
from collections import Counter
import hashlib
import json
from pathlib import Path

from PIL import Image


def verify_combined(root: Path, report: dict, snapshot: Path | None = None) -> dict:
    reference = Path(report['independentReference'])
    if snapshot is not None:
        reference = snapshot / 'references' / reference.name
    raw = reference.read_bytes()
    assert hashlib.sha256(raw).hexdigest() == report['independentReferenceSha256']
    golden = json.loads(raw)
    golden_root = (snapshot / 'goldens') if snapshot is not None else Path(__file__).resolve().parents[3] / 'tests/NeversoftMultitool.Tests/GoldenFiles'
    for name, digest in golden['inputGoldenSha256'].items():
        assert hashlib.sha256((golden_root / name).read_bytes()).hexdigest() == digest, name
    entries = golden['entries']
    sprite_anchors=sum(entry['kind']=='sprite' and entry['objectAnchorX'] is not None for entry in entries)
    empty_previews=[entry for entry in entries if entry['sourceKind']=='source-bound-empty-generic-sprite']
    for entry in empty_previews:
        assert entry['kind']=='sprite' and entry['width']==entry['height']==1
        assert entry['rgbaSha256']==hashlib.sha256(bytes(4)).hexdigest()
        assert all(entry[key] is None for key in ('minimumOamOffsetX','minimumOamOffsetY','pixelOriginOffsetX','pixelOriginOffsetY','objectAnchorX','objectAnchorY'))
    fonts=golden.get('fontAtlasCount',0)
    assert len(entries) == golden['bitmapCount'] + golden['spriteFrameCount'] + fonts == report['actualWindowsTextureCount']
    assert [entry['index'] for entry in entries] == list(range(len(entries)))
    appended = sum(entry['sourceKind'] == 'extra-scrolling' for entry in entries)
    prefix = golden['bitmapCount'] - appended
    appended_sprites=sum(entry['sourceKind']=='source-bound-group0-sprite' for entry in entries)
    prefix_sprites=golden['spriteFrameCount']-appended_sprites
    appended_bitmap_start=prefix+prefix_sprites+fonts
    assert all(entry['kind'] == ('bitmap' if index < prefix else 'sprite' if index < prefix+prefix_sprites else 'font' if index < appended_bitmap_start else 'bitmap' if index < appended_bitmap_start+appended else 'sprite')
               for index, entry in enumerate(entries))
    assert all(entry['sourceKind'] == 'extra-scrolling' for entry in entries[appended_bitmap_start:appended_bitmap_start+appended])
    assert all(entry['sourceKind'] == 'source-bound-group0-sprite' for entry in entries[len(entries)-appended_sprites:])
    assert report['bitmapCount'] == golden['bitmapCount']
    assert report['spriteFrameCount'] == golden['spriteFrameCount']
    assert report.get('fontAtlasCount',0)==fonts
    assert report['originalsUnchanged'] and report['changedSourceRejected']
    for key, digest in [('input', report['sourceHash']), ('folderFixture', report['sourceHash']),
                        ('archiveFixture', report['archiveHash'])]:
        if report[key] is not None:
            assert hashlib.sha256(Path(report[key]).read_bytes()).hexdigest() == digest, key
    wanted = {}; route_rows = []
    route_names = [route['name'] for route in report['routes']]
    assert route_names == (['direct', 'folder', 'archive'] if report['archiveFixture'] else ['direct', 'folder'])
    for route in report['routes']:
        assert route['images'] == route['childCount'] == route['pngsWritten'] == len(entries)
        assert route['bitmapCount'] == golden['bitmapCount'] and route['spriteFrameCount'] == golden['spriteFrameCount']
        assert route['spriteAnchorsChecked'] == sprite_anchors
        assert route.get('emptySpritePreviewsChecked',0) == len(empty_previews)
        assert route.get('fontAtlasCount',0)==fonts
        extended='fontSheetIndex' in entries[0]
        assert route['facadeMetadataFieldsChecked'] == (23 if extended else 21) * len(entries)
        assert route['rowMetadataFieldsChecked'] == (14 if extended else 12) * len(entries)
        assert route['bitmapPrefixPreserved'] and route['cacheIdentityPreserved'] and route['cancellationRejected']
        assert route['supportedCartridges'] == 1
        assert route['rejectedCartridges'] == (2 if route['name'] == 'archive' else 0)
        assert route['previewPixels'] == golden['pixels']
        # Reproduce documented StandardImagePaths handling independently.
        parts = route['sourceRelativePath'].replace('\\', '/').split('::')
        if len(parts) > 1:
            parts[0] = parts[0].rsplit('/', 1)[-1]
        title_id = 'thps-gbc' if golden['title'] == 1 else f"thps{golden['title']}-gbc"
        directory = route['name'] + '/' + '/'.join(parts) + '-images/' + title_id
        assert route['outputDirectory'] == directory
        for entry in entries:
            relative = directory + '/' + entry['relativePngPath']
            assert relative not in wanted
            resolved = (root / relative).resolve()
            assert resolved.is_relative_to(root.resolve())
            wanted[relative] = entry
        route_rows.append(dict(name=route['name'], pngCount=len(entries), pixels=golden['pixels'],
                               spriteAnchors=sprite_anchors,emptySpritePreviews=len(empty_previews)))
    actual_paths = {path.relative_to(root).as_posix() for path in root.rglob('*.png')}
    assert actual_paths == set(wanted), dict(missing=sorted(set(wanted) - actual_paths), extra=sorted(actual_paths - set(wanted)))
    rows = []
    for relative, entry in wanted.items():
        with Image.open(root / relative) as image:
            assert image.size == (entry['width'], entry['height']), relative
            digest = hashlib.sha256(image.convert('RGBA').tobytes()).hexdigest()
        assert digest == entry['rgbaSha256'], relative
        rows.append(dict(path=relative, width=entry['width'], height=entry['height'], rgbaSha256=digest,
                         kind=entry['kind'], index=entry['index']))
    pixels = sum(row['width'] * row['height'] for row in rows)
    assert len(rows) == report['pngsWritten']
    assert pixels == report['actualWindowsPreviewPixels'] == golden['pixels'] * len(route_rows)
    return dict(schemaVersion=2, passed=True, independentReference=report['independentReference'],
                independentReferenceSha256=report['independentReferenceSha256'],
                pngCount=len(rows), pixels=pixels, routes=route_rows, rasters=rows)


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("export", type=Path)
    parser.add_argument('--snapshot',type=Path,help='Immutable references/goldens snapshot for a retained historical run')
    args = parser.parse_args()
    report = json.loads((args.export / "ui-route-verification.json").read_text())
    assert report["passed"]
    if report.get('schemaVersion') == 2:
        output = verify_combined(args.export, report, args.snapshot)
        (args.export / 'png-verification.json').write_text(json.dumps(output, indent=2) + '\n')
        print(f"Verified {output['pngCount']} actual Windows PNGs, {output['pixels']} pixels across {len(output['routes'])} routes.")
        return
    expected = Counter((p["width"], p["height"], p["rgbaSha256"]) for p in report["previews"])
    actual = Counter()
    rows = []
    for path in sorted(args.export.rglob("*.png")):
        with Image.open(path) as image:
            width, height = image.size
            digest = hashlib.sha256(image.convert("RGBA").tobytes()).hexdigest()
        actual[(width, height, digest)] += 1
        rows.append(dict(path=path.relative_to(args.export).as_posix(), width=width, height=height,
                         rgbaSha256=digest))
    assert actual == expected
    assert len(rows) == report["pngsWritten"] == report["actualWindowsTextureCount"]
    pixels = sum(p["width"] * p["height"] for p in rows)
    assert pixels == report["actualWindowsPreviewPixels"]
    output = dict(passed=True, pngCount=len(rows), pixels=pixels, rasters=rows)
    (args.export / "png-verification.json").write_text(json.dumps(output, indent=2) + "\n")
    print(f"Verified {len(rows)} actual Windows PNGs, {pixels} pixels.")


if __name__ == "__main__":
    main()

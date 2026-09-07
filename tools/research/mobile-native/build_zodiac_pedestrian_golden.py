#!/usr/bin/env python3
"""Compact independently derived pedestrian tables, pixels and clock fixtures."""
import hashlib
import json
from pathlib import Path
import struct


def digest(rows):
    return hashlib.sha256(b''.join(struct.pack('<8i', *row) for row in rows)).hexdigest()


census = json.loads(Path('output/mobile-zodiac-pedestrian-bank/census.json').read_text())
raster = json.loads(Path('output/mobile-zodiac-pedestrian-raster-reference/reference.json').read_text())
clock = json.loads(Path('output/mobile-zodiac-pedestrian-clock-reference/reference.json').read_text())
assert census['armSha256'] == raster['armSha256'] == clock['armSha256']
assert census['bankSha256'] == raster['bankSha256'] == clock['bankSha256']
configs = []
for source in clock['configs']:
    config = {key: value for key, value in source.items() if key != 'clips'}
    config['clips'] = []
    for source_clip in source['clips']:
        clip = {key: value for key, value in source_clip.items() if key != 'samples'}
        clip['samples'] = len(source_clip['samples'])
        clip['stateSha256'] = digest((sample['update'], sample['cursor'], clip['step'], int(sample['crossedEnd']),
                                     sample['tick'], sample['frameReference'], sample['physicalFrame'], sample['frameOffset'])
                                    for sample in source_clip['samples'])
        config['clips'].append(clip)
    configs.append(config)
views = []
for source in raster['records']:
    view = {key: value for key, value in source.items() if key not in ('draws', 'file')}
    view['draws'] = len(source['draws'])
    view['drawSha256'] = digest((draw['component'], draw['tileRow'], draw['tileColumn'], draw['sourceOffset'],
                                draw['x'], draw['y'], int(draw['flipX']), int(draw['flipY'])) for draw in source['draws'])
    views.append(view)
golden = dict(armSha256=census['armSha256'], bankSha256=census['bankSha256'], counts=census['counts'],
              tables=census['tables'], frames=census['frames'], configs=configs, views=views, levels=clock['levels'],
              paletteRawHex=raster['paletteRawHex'], paletteRgb565=raster['paletteRgb565'],
              clockComparisons=clock['clockComparisons'], tileDecisions=raster['tileDecisions'], pixels=raster['pixels'])
output = Path('output/mobile-zodiac-pedestrian-staging/ZodiacPedestrians.json')
output.parent.mkdir(parents=True, exist_ok=True)
output.write_text(json.dumps(golden, separators=(',', ':')) + '\n')
print(output, output.stat().st_size, 'bytes', 'clock states', clock['clockComparisons'], 'raster views', len(views))

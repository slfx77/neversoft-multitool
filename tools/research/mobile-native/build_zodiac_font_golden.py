"""Compact the independent font reference into the retained corpus fixture."""
import json
from pathlib import Path

source = Path('output/mobile-zodiac-font-research/reference.json')
destination = Path('tests/NeversoftMultitool.Tests/GoldenFiles/ZodiacFonts.json')
data = json.loads(source.read_text())
for key in ('prcPath', 'archivePath', 'originalHashes'):
    data.pop(key)
for font in data['fonts']:
    for stream in font['streams']:
        stream.pop('tokens')
destination.write_text(json.dumps(data, separators=(',', ':')) + '\n')
print(destination, destination.stat().st_size)

"""Contact sheet from verified CLI outputs; nearest-neighbor display scaling only."""
import argparse
import json
from pathlib import Path

from PIL import Image, ImageDraw


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--input', type=Path,
                        default=Path('output/mobile-zodiac-pedestrian-smoke/full-bank'))
    parser.add_argument('--output', type=Path,
                        default=Path('output/mobile-zodiac-pedestrian-smoke/actual-contact.png'))
    args = parser.parse_args()
    manifest = json.loads((args.input / 'zodiac-pedestrians-manifest.json').read_text())
    selected = [next(row for row in manifest['images']
                     if row['configIndex'] == index and row['drawFlags'] == 0)
                for index in range(31)]
    columns, cell_width, cell_height, scale = 8, 176, 190, 2
    sheet = Image.new('RGB', (columns * cell_width, 4 * cell_height + 40), '#171c27')
    draw = ImageDraw.Draw(sheet)
    draw.text((12, 12), 'Zodiac pedestrian export: first physical frame per configuration / 2x nearest', fill='white')
    for index, row in enumerate(selected):
        x, y = (index % columns) * cell_width, 40 + (index // columns) * cell_height
        draw.rectangle((x + 2, y + 2, x + cell_width - 3, y + cell_height - 3), fill='#29313e')
        draw.text((x + 8, y + 8), f"Config {index:02} / frame {row['physicalFrameIndex']:04}", fill='#eff4ff')
        sprite = Image.open(args.input / row['outputName']).convert('RGBA')
        sprite = sprite.resize((sprite.width * scale, sprite.height * scale), Image.Resampling.NEAREST)
        assert sprite.width <= cell_width - 8 and sprite.height <= cell_height - 25
        sheet.paste(sprite, (x + (cell_width - sprite.width) // 2,
                            y + 24 + (cell_height - 25 - sprite.height) // 2), sprite)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    sheet.save(args.output)
    print(args.output)


if __name__ == '__main__':
    main()

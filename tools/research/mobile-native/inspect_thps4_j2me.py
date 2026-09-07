"""Static THPS4 J2ME BOX/SEQ reference, following i.class and j.class.

Does not execute the MIDlet or normalize damaged source files. Pixel hashes
come from independent Pillow PNG decoding and Java-derived clip rectangles.
"""
import argparse
import hashlib
import json
import pathlib
import struct

from PIL import Image


def signed(value):
    return (value + 128) % 256 - 128


def inspect(directory, contact_path=None):
    cells = {"tl": (25, 29), "tr": (25, 29), "hb": (34, 14), "vb": (9, 33)}
    for number, size in enumerate(zip([23, 24, 24, 20, 20], [20, 17, 18, 26, 19]), 1):
        for direction in "lr":
            cells[f"ss{number}{direction}"] = size
    report, previews = [], []
    for path in sorted(directory.glob("*.box")):
        box, seq, png = [path.with_suffix(suffix).read_bytes() for suffix in (".box", ".seq", ".png")]
        entry = {"stem": path.stem, "sourceSha256": [hashlib.sha256(data).hexdigest() for data in (box, seq, png)]}
        report.append(entry)
        if len(box) != 1 + 4 * box[0]:
            entry.update(status="invalid-box-length", actualBytes=len(box), expectedBytes=1 + 4 * box[0])
            continue
        image = Image.open(path.with_suffix(".png")).convert("RGBA")
        cell_width, cell_height = cells[path.stem]
        assert image.size == (cell_width * box[0], cell_height)
        frames, sprite_digest = [], hashlib.sha256()
        for index in range(box[0]):
            x, y, width, height = struct.unpack_from("4b", box, 1 + index * 4)
            assert width > 0 and height > 0
            source_x = index * cell_width
            assert source_x + width <= image.width and height <= image.height
            crop = image.crop((source_x, 0, source_x + width, height))
            sprite_digest.update(crop.tobytes())
            frames.append({"index": index, "x": x, "y": y, "width": width, "height": height,
                           "sourceX": source_x, "rgbaSha256": hashlib.sha256(crop.tobytes()).hexdigest()})
            previews.append(crop)
        count = seq[0]
        assert count >= 2 and len(seq) >= count + 1
        starts = list(seq[1:count + 1])
        lengths = [signed(starts[i + 1] - starts[i]) for i in range(count - 1)]
        lengths.append(lengths[-1])
        assert all(length > 0 for length in lengths)
        cursor, animations, animation_digest = count + 1, [], hashlib.sha256()
        for index, length in enumerate(lengths):
            program = list(seq[cursor:cursor + length])
            assert len(program) == length and all(frame < len(frames) for frame in program)
            bounds = [min(frames[f]["x"] for f in program), min(frames[f]["y"] for f in program),
                      max(frames[f]["x"] + frames[f]["width"] for f in program),
                      max(frames[f]["y"] + frames[f]["height"] for f in program)]
            hashes = []
            for f in program:
                frame = frames[f]
                canvas = Image.new("RGBA", (bounds[2] - bounds[0], bounds[3] - bounds[1]))
                crop = image.crop((frame["sourceX"], 0, frame["sourceX"] + frame["width"], frame["height"]))
                # Copy source RGBA, including RGB below alpha zero. No invented
                # background or quantization is applied by this Java draw path.
                canvas.paste(crop, (frame["x"] - bounds[0], frame["y"] - bounds[1]))
                animation_digest.update(canvas.tobytes())
                hashes.append(hashlib.sha256(canvas.tobytes()).hexdigest())
            animations.append({"index": index, "frames": program, "bounds": bounds, "rgbaSha256": hashes})
            cursor += length
        assert cursor == len(seq)
        entry.update(status="valid", cellWidth=cell_width, cellHeight=cell_height, frames=frames,
                     animations=animations, rawStarts=starts, spriteRgbaSha256=sprite_digest.hexdigest(),
                     animationRgbaSha256=animation_digest.hexdigest())
    if contact_path:
        columns, step = 20, 40
        sheet = Image.new("RGBA", (columns * step, ((len(previews) + columns - 1) // columns) * step), "#707070")
        for index, preview in enumerate(previews):
            sheet.alpha_composite(preview, ((index % columns) * step, (index // columns) * step))
        contact_path.parent.mkdir(parents=True, exist_ok=True)
        sheet.save(contact_path)
    return report


def scene_reference(directory, report, output):
    """Source-defined rider reset coordinates, applied to each baked background.

    This is a rider/background layer reference, excluding HUD and simulation.
    c.l resets al/aV=27/75 (8.8), facing x=1, selector S=1. i.a(IZ)
    resets the step cursor, while i.a(II), c.run and j.a(Graphics) produce
    the final BOX-relative anchor (37,84). The caller controls later steps.
    """
    bank = next(item for item in report if item["stem"] == "tr")
    frame_id = bank["animations"][1]["frames"][0]
    frame = bank["frames"][frame_id]
    sprite = Image.open(directory / "tr.png").convert("RGBA").crop(
        (frame["sourceX"], 0, frame["sourceX"] + frame["width"], frame["height"]))
    target = (37 + frame["x"], 84 + frame["y"])
    output.mkdir(parents=True, exist_ok=True)
    results = []
    for index, name in enumerate(("alc", "cal")):
        background = Image.open(directory / f"{name}.png").convert("RGBA")
        assert background.size == (176, 208)
        background.alpha_composite(sprite, target)
        background.save(output / f"{name}-rider.png")
        results.append(dict(index=index, background=name + ".png", rider="tr", sequence=1,
                            step=0, sprite=frame_id, x=target[0], y=target[1],
                            rgbaSha256=hashlib.sha256(background.tobytes()).hexdigest()))
    (output / "reference.json").write_text(json.dumps(results, indent=2) + "\n")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--output", type=pathlib.Path)
    parser.add_argument("--contact", type=pathlib.Path)
    parser.add_argument("--scene-reference", type=pathlib.Path)
    args = parser.parse_args()
    root = pathlib.Path("Sample/Builds")
    catalog = json.loads((root / "mobile-catalog.json").read_text(encoding="utf-8-sig"))
    variants = [v for v in catalog["variants"] if v["status"] == "imported" and v["title"]["id"] == "thps4-j2me"]
    assert len(variants) == 1
    directory = root / variants[0]["outputPath"] / "Contents"
    report = inspect(directory, args.contact)
    if args.scene_reference:
        scene_reference(directory, report, args.scene_reference)
    output = json.dumps(report, indent=2) + "\n"
    if args.output:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(output, encoding="utf-8")
    else:
        print(output)


if __name__ == "__main__":
    main()

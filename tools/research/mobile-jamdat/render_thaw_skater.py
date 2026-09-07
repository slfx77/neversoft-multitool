"""Render seven numbered THAW skater parts at authored key times, without gameplay.

h.m() supplies sprite roots and track channels. Generated parts are appended in
creation order; h.a(IZe) adds half the bank for positive native direction, and
i.a(Ih) applies signed remainder before s.a performs its crop/offset draw.
Unpositioned shadow/HUD resources are not part of this isolated skater view.
"""
import argparse
import io
import json
from pathlib import Path

from PIL import Image

from inspect_thaw_tracks import inspect
from render_thaw_container import Renderer
from resolve_thaw_graph import resolved, digest


def render(first, output):
    report, readers = resolved(first, return_readers=True)
    tracks = inspect(first)
    helper = Renderer(readers, 1, 1)
    tables = {(table["binding"]["memberIndex"], table["binding"]["nodeIndex"]): table for table in tracks["tables"]}
    parts, images = [], {}
    for part in tracks["skaterParts"]:
        bank = readers[part["bank"]["memberIndex"]].nodes[part["bank"]["nodeIndex"]]
        fields = helper.fields(bank)
        frames = helper.target(fields["s.m"])["values"]
        source = helper.target(fields["s.b"])
        key = source["memberIndex"], source["index"]
        images[key] = Image.open(io.BytesIO(source["png"])).convert("RGBA")
        parts.append((part, frames, key))
    viewport_node = readers[18].roots[0]
    fields = helper.fields(viewport_node)
    width, height = fields["m.bB"]["value"], fields["m.aQ"]["value"]
    assert (width, height) == (140, 110)
    output.mkdir(parents=True, exist_ok=True)
    previews = Image.new("RGBA", (width * 8, height * 8))
    poses = []
    for sequence in tracks["skaterSequences"]:
        table = tables[(sequence["table"]["memberIndex"], sequence["table"]["nodeIndex"])]
        assert table["interpolation"] == 0 and table["fractionalBits"] == 0
        for positive in (False, True):
            for key_index, time in enumerate(table["keyMilliseconds"]):
                image = Image.new("RGBA", (width, height))
                draws = []
                for part_index in tracks["skaterCreationOrder"]:
                    part, frames, source_key = parts[part_index]
                    authored = table["channels"][part["trackIndex"]]["keyValues"][key_index][0]
                    native_frame = (authored + (part["positiveDirectionFrameOffset"] if positive else 0)) % (len(frames) // 8)
                    sx, sy, sw, sh, ox, oy, logical_w, logical_h = frames[native_frame * 8:native_frame * 8 + 8]
                    assert (logical_w, logical_h) == (width, height)
                    assert 0 <= ox <= ox + sw <= width and 0 <= oy <= oy + sh <= height
                    image.alpha_composite(images[source_key].crop((sx, sy, sx + sw, sy + sh)), (ox, oy))
                    draws.append(dict(partIndex=part_index, bank=part["bank"], frameIndex=native_frame,
                                      authoredValue=authored, sourceRectangle=[sx, sy, sw, sh], destination=[ox, oy, sw, sh]))
                pose = dict(sequenceIndex=sequence["index"], positiveDirection=positive, keyIndex=key_index,
                            milliseconds=time, periodMilliseconds=table["periodMilliseconds"], draws=draws,
                            rgbaSha256=digest(image.tobytes()))
                poses.append(pose)
                if key_index == 0:
                    cell = sequence["index"] * 2 + int(positive)
                    previews.alpha_composite(image, (cell % 8 * width, cell // 8 * height))
    previews.save(output / "first-key-poses.png")
    result = dict(profile=report["profile"], loaderSha256=report["classSha256"], joinedSha256=report["joinedSha256"],
                  width=width, height=height, definition="isolated seven-part skater at authored key times; both native direction offsets",
                  poses=poses)
    (output / "poses.json").write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8", newline="\n")
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("game_zero", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    result = render(args.game_zero, args.output)
    print(json.dumps(dict(profile=result["profile"], poses=len(result["poses"]))))
